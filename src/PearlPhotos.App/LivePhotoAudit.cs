using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Media;
using PearlPhotos.Storage;

namespace PearlPhotos.App;

/// <summary>
/// Read-only Live Photo audit of an existing library: opens the database read-only (no migrations, no writes)
/// and only reads media files. Classifies every standalone .MOV in the catalog and explains, with the Apple
/// metadata actually found in the files, which ones are Live Photo motion resources and why they were not paired.
/// </summary>
internal static class LivePhotoAudit
{
    private static readonly HashSet<string> StillExtensions = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".heic", ".heif" };

    private const string Present = "Present";
    private const string NoMovieHeader = "NoMovieHeader";

    /// <summary>Rows written by the synthetic library builder (performance tests); their files never existed on disk.</summary>
    private const string SyntheticPrefix = "Originals/Synthetic/";

    private static readonly HashSet<string> NotOnDiskStates = new(StringComparer.Ordinal) { "NoPath", "RootUnavailable", "SyntheticNotOnDisk", "FileNotFound" };

    public static async Task<int> RunAsync(string libraryRoot, string[] flags)
    {
        var reportPath = ReadFlag(flags, "--report");
        var focus = ReadFlag(flags, "--find") ?? "IMG_9930";
        var examples = int.TryParse(ReadFlag(flags, "--examples"), out var count) ? count : 8;
        var quick = flags.Contains("--quick", StringComparer.Ordinal);
        var paths = LibraryPaths.FromRoot(Path.GetFullPath(libraryRoot));
        if (!File.Exists(paths.DatabaseFile))
        {
            // Often the photo folder is given instead of the library: find the library it belongs to.
            var owner = await FindLibraryOfFolderAsync(Path.GetFullPath(libraryRoot)).ConfigureAwait(false);
            if (owner is null)
            {
                Console.Error.WriteLine($"Library database not found: {paths.DatabaseFile}");
                Console.Error.WriteLine("Pass the Pearl library folder (the one with Database\\library.sqlite), not a photo folder. The library you used last is shown by --settings-show (last_library_path).");
                return 2;
            }

            Console.WriteLine($"{libraryRoot} is a photo folder of the library {owner.Root}; auditing that library.");
            paths = owner;
        }

        var clock = Stopwatch.StartNew();
        var rows = await LoadCatalogAsync(paths).ConfigureAwait(false);
        var motions = rows.Where(row => row.Extension.Equals(".mov", StringComparison.OrdinalIgnoreCase) && !row.IsDeleted).ToList();
        var stills = rows.Where(row => StillExtensions.Contains(row.Extension) && !row.IsDeleted).ToList();
        var standalone = motions.Where(row => !row.IsCompleteMotionComponent).ToList();
        Console.WriteLine($"Catalog: {rows.Count:N0} assets, {motions.Count:N0} MOV ({standalone.Count:N0} shown as standalone video), {stills.Count:N0} JPEG/HEIC stills.");

        // Whether each file is on disk at all, so missing files (synthetic test rows, an unplugged drive) are never
        // counted as metadata read errors.
        var fileStates = rows.ToDictionary(row => row.Id, FileStateOf, StringComparer.Ordinal);
        var contentKinds = new Dictionary<string, string>(StringComparer.Ordinal);

        var stillsByFolderStem = stills
            .Where(row => row.AbsolutePath is not null)
            .GroupBy(row => Key(Path.GetDirectoryName(row.AbsolutePath!)!, Path.GetFileNameWithoutExtension(row.FileName)), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);
        var stillEvidence = new Dictionary<string, StillLivePhotoEvidence>(StringComparer.Ordinal);
        var motionEvidence = new Dictionary<string, MotionLivePhotoEvidence>(StringComparer.Ordinal);
        var makerNoteTags = new Dictionary<string, int>(StringComparer.Ordinal);
        var quickTimeKeys = new Dictionary<string, int>(StringComparer.Ordinal);

        StillLivePhotoEvidence ReadStillOnce(CatalogRow row)
        {
            if (!stillEvidence.TryGetValue(row.Id, out var evidence))
            {
                evidence = fileStates[row.Id] == Present
                    ? AppleLivePhotoMetadataReader.ReadStill(row.AbsolutePath!)
                    : new StillLivePhotoEvidence(null, null, null, null, null, [], fileStates[row.Id]);
                stillEvidence[row.Id] = evidence;
                foreach (var tag in evidence.AppleMakerNoteTags.Select(tag => tag.Split('=')[0]))
                {
                    makerNoteTags[tag] = makerNoteTags.GetValueOrDefault(tag) + 1;
                }
            }

            return evidence;
        }

        MotionLivePhotoEvidence ReadMotionOnce(CatalogRow row)
        {
            if (!motionEvidence.TryGetValue(row.Id, out var evidence))
            {
                evidence = fileStates[row.Id] == Present
                    ? AppleLivePhotoMetadataReader.ReadMotion(row.AbsolutePath!)
                    : new MotionLivePhotoEvidence(null, false, false, null, null, null, null, null, [], fileStates[row.Id]);
                motionEvidence[row.Id] = evidence;
                if (evidence.ReadError == NoMovieHeader)
                {
                    contentKinds[row.Id] = SniffContent(row.AbsolutePath!);
                }
                foreach (var key in evidence.MetadataKeys.Distinct(StringComparer.Ordinal))
                {
                    quickTimeKeys[key] = quickTimeKeys.GetValueOrDefault(key) + 1;
                }

                if (evidence.HasStillImageTime && !evidence.MetadataKeys.Contains("com.apple.quicktime.still-image-time"))
                {
                    const string timedKey = "com.apple.quicktime.still-image-time (timed metadata track)";
                    quickTimeKeys[timedKey] = quickTimeKeys.GetValueOrDefault(timedKey) + 1;
                }
            }

            return evidence;
        }

        // Every MOV is read (small movie header only), so identifiers of already paired motions are known too.
        var progress = 0;
        foreach (var motion in motions)
        {
            ReadMotionOnce(motion);
            if (++progress % 500 == 0)
            {
                Console.WriteLine($"  read {progress:N0} of {motions.Count:N0} movies...");
            }
        }

        var motionIdIndex = motions
            .Where(row => motionEvidence[row.Id].ContentIdentifier is not null)
            .GroupBy(row => motionEvidence[row.Id].ContentIdentifier!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);

        if (!quick)
        {
            progress = 0;
            foreach (var still in stills)
            {
                ReadStillOnce(still);
                if (++progress % 1000 == 0)
                {
                    Console.WriteLine($"  read {progress:N0} of {stills.Count:N0} stills...");
                }
            }
        }

        var stillIdIndex = stillEvidence
            .Where(pair => pair.Value.ContentIdentifier is not null)
            .GroupBy(pair => pair.Value.ContentIdentifier!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(pair => pair.Key).ToList(), StringComparer.Ordinal);
        var rowsById = rows.ToDictionary(row => row.Id, StringComparer.Ordinal);

        var outcomes = new List<MotionOutcome>();
        foreach (var motion in standalone)
        {
            var motionFacts = Facts(motion, motionEvidence: motionEvidence[motion.Id]);
            if (fileStates[motion.Id] != Present)
            {
                outcomes.Add(new MotionOutcome(motion, motionFacts, "Missing", null, new LivePhotoMatch(LivePhotoMatchLevel.None, $"The file is not on disk ({fileStates[motion.Id]}).")));
                continue;
            }

            if (contentKinds.TryGetValue(motion.Id, out var kind))
            {
                outcomes.Add(new MotionOutcome(motion, motionFacts, "NotAMovie", null, new LivePhotoMatch(LivePhotoMatchLevel.None, $"Not a QuickTime movie: the file is {kind} named .MOV.")));
                continue;
            }

            var candidates = new List<CatalogRow>();
            if (motion.AbsolutePath is not null
                && stillsByFolderStem.TryGetValue(Key(Path.GetDirectoryName(motion.AbsolutePath)!, Path.GetFileNameWithoutExtension(motion.FileName)), out var sameStem))
            {
                candidates.AddRange(sameStem);
            }

            if (motionFacts.Motion?.ContentIdentifier is { } id && stillIdIndex.TryGetValue(id, out var byId))
            {
                candidates.AddRange(byId.Select(stillId => rowsById[stillId]).Where(row => !candidates.Contains(row)));
            }

            var matches = candidates
                .Select(still => (Still: still, Match: LivePhotoMatcher.Evaluate(Facts(still, stillEvidence: ReadStillOnce(still)), motionFacts)))
                .ToList();
            outcomes.Add(Classify(motion, motionFacts, matches));
        }

        // Stills that carry an Apple identifier but whose movie is nowhere in the catalog.
        var orphanStills = quick
            ? []
            : stillEvidence
                .Where(pair => pair.Value.ContentIdentifier is not null && !motionIdIndex.ContainsKey(pair.Value.ContentIdentifier))
                .Select(pair => rowsById[pair.Key])
                .Where(row => !outcomes.Any(outcome => outcome.Still?.Id == row.Id))
                .ToList();
        var orphanStillOutcomes = ExplainOrphanStills(orphanStills, rows, stillEvidence, motionEvidence, contentKinds, fileStates);

        var report = BuildReport(paths, rows, motions, stills, standalone, outcomes, orphanStills, quick, makerNoteTags, quickTimeKeys, stillEvidence, motionEvidence, contentKinds, fileStates, focus, examples, clock.Elapsed)
            + BuildOrphanStillSection(orphanStillOutcomes, quick, examples)
            + await BuildVisibilitySectionAsync(paths, rows, motionEvidence, contentKinds, fileStates, orphanStills).ConfigureAwait(false)
            + BuildOrientationSection(rows, stills, motions, quick, examples)
            + await BuildMetadataSectionAsync(paths).ConfigureAwait(false);
        Console.WriteLine();
        Console.WriteLine(report);
        if (!string.IsNullOrWhiteSpace(reportPath))
        {
            await File.WriteAllTextAsync(reportPath, report).ConfigureAwait(false);
            Console.WriteLine($"Report written to {reportPath}");
        }

        return 0;
    }

    private static MotionOutcome Classify(CatalogRow motion, LivePhotoFileFacts motionFacts, List<(CatalogRow Still, LivePhotoMatch Match)> matches)
    {
        var strong = matches.Where(match => match.Match.Level == LivePhotoMatchLevel.Strong).ToList();
        var fallback = matches.Where(match => match.Match.Level == LivePhotoMatchLevel.Fallback).ToList();
        if (strong.Count == 1)
        {
            return new MotionOutcome(motion, motionFacts, "Strong", strong[0].Still, strong[0].Match);
        }

        if (strong.Count > 1)
        {
            // Duplicate copies of a still (for example the same photo in two folders): the copy next to the movie wins.
            var beside = strong.Where(match => SameFolderAndStem(match.Still, motion)).ToList();
            if (beside.Count == 1)
            {
                return new MotionOutcome(motion, motionFacts, "Strong", beside[0].Still, beside[0].Match);
            }

            return new MotionOutcome(motion, motionFacts, "Ambiguous", strong[0].Still, strong[0].Match with { Reason = $"{strong.Count} stills share the identifier." });
        }

        if (fallback.Count == 1 && matches.All(match => match.Match.Level != LivePhotoMatchLevel.Rejected || ReferenceEquals(match.Still, fallback[0].Still)))
        {
            return new MotionOutcome(motion, motionFacts, "Probable", fallback[0].Still, fallback[0].Match);
        }

        if (fallback.Count > 1 || matches.Any(match => match.Match.Level == LivePhotoMatchLevel.Rejected))
        {
            var first = fallback.FirstOrDefault().Still is not null ? fallback[0] : matches.First(match => match.Match.Level == LivePhotoMatchLevel.Rejected);
            return new MotionOutcome(motion, motionFacts, "Ambiguous", first.Still, first.Match);
        }

        if (IsLivePhotoMotion(motionFacts.Motion))
        {
            return new MotionOutcome(motion, motionFacts, "OrphanMotion", null, new LivePhotoMatch(LivePhotoMatchLevel.None, "Live Photo motion markers (still-image-time or content identifier), but no still in the catalog."));
        }

        var reason = matches.Count > 0
            ? matches[0].Match.Reason
            : motionFacts.Motion is { HasLivePhotoInfo: true }
                ? "Regular video: no still-image-time marker and no content identifier. It carries com.apple.quicktime.live-photo-info, which iPhones write into regular videos too."
                : "No Apple Live Photo markers and no matching still.";
        return new MotionOutcome(motion, motionFacts, "Standalone", null, new LivePhotoMatch(LivePhotoMatchLevel.None, reason));
    }

    /// <summary>The same rule the linker uses (still-image-time marker or content identifier).</summary>
    private static bool IsLivePhotoMotion(MotionLivePhotoEvidence? evidence) => evidence is { LooksLikeLivePhotoMotion: true };

    private static string FileStateOf(CatalogRow row)
    {
        if (row.AbsolutePath is null)
        {
            return "NoPath";
        }

        if (File.Exists(row.AbsolutePath))
        {
            return Present;
        }

        if (row.StorageRoot is not null && !Directory.Exists(row.StorageRoot))
        {
            return "RootUnavailable";
        }

        return row.IsSynthetic ? "SyntheticNotOnDisk" : "FileNotFound";
    }

    /// <summary>What a file that is not a QuickTime movie actually is, from its first bytes.</summary>
    private static string SniffContent(string path)
    {
        try
        {
            var head = new byte[16];
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var read = stream.Read(head, 0, head.Length);
            if (read >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF)
            {
                return "a JPEG image";
            }

            if (read >= 12 && Encoding.ASCII.GetString(head, 4, 4) == "ftyp")
            {
                var brand = Encoding.ASCII.GetString(head, 8, 4);
                return brand is "heic" or "heix" or "mif1" or "msf1" or "hevc" or "heif" ? "a HEIC image" : $"an ISO media file (brand {brand.Trim()}) without a movie header";
            }

            if (read >= 8 && head[0] == 0x89 && Encoding.ASCII.GetString(head, 1, 3) == "PNG")
            {
                return "a PNG image";
            }

            return read == 0 ? "an empty file" : "an unknown file type";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"unreadable ({ex.GetType().Name})";
        }
    }

    /// <summary>
    /// For each still with an Apple content identifier whose movie is not in the catalog: what is actually next to
    /// it on disk. Distinguishes "the movie was never there" from "it is there but was not paired".
    /// </summary>
    private static List<OrphanStillOutcome> ExplainOrphanStills(
        List<CatalogRow> orphanStills,
        List<CatalogRow> rows,
        Dictionary<string, StillLivePhotoEvidence> stillEvidence,
        Dictionary<string, MotionLivePhotoEvidence> motionEvidence,
        Dictionary<string, string> contentKinds,
        Dictionary<string, string> fileStates)
    {
        var rowsByPath = rows
            .Where(row => row.AbsolutePath is not null)
            .GroupBy(row => row.AbsolutePath!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var folders = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        var outcomes = new List<OrphanStillOutcome>();
        foreach (var still in orphanStills.Where(row => fileStates[row.Id] == Present))
        {
            var folder = Path.GetDirectoryName(still.AbsolutePath!)!;
            if (!folders.TryGetValue(folder, out var files))
            {
                files = Directory.EnumerateFiles(folder).ToArray();
                folders[folder] = files;
            }

            // On disk the name may differ from the catalog's original name (copy imports rename files); look for both.
            var stems = new[] { Path.GetFileNameWithoutExtension(still.AbsolutePath!), Path.GetFileNameWithoutExtension(still.FileName) };
            var movie = files.FirstOrDefault(file => Path.GetExtension(file).Equals(".mov", StringComparison.OrdinalIgnoreCase)
                && stems.Contains(Path.GetFileNameWithoutExtension(file), StringComparer.OrdinalIgnoreCase));
            if (movie is null)
            {
                outcomes.Add(new OrphanStillOutcome(still, "NoMovieFile", null, "No .MOV with the photo's name in its folder."));
                continue;
            }

            if (!rowsByPath.TryGetValue(movie, out var movieRow))
            {
                outcomes.Add(new OrphanStillOutcome(still, "MovieNotInCatalog", null, $"`{Path.GetFileName(movie)}` is on disk but not in the catalog."));
                continue;
            }

            if (contentKinds.TryGetValue(movieRow.Id, out var kind))
            {
                outcomes.Add(new OrphanStillOutcome(still, "MovieIsNotAMovie", movieRow, $"`{movieRow.FileName}` is {kind}, not a movie."));
                continue;
            }

            var match = LivePhotoMatcher.Evaluate(
                Facts(still, stillEvidence: stillEvidence.GetValueOrDefault(still.Id)),
                Facts(movieRow, motionEvidence: motionEvidence.GetValueOrDefault(movieRow.Id)));
            outcomes.Add(new OrphanStillOutcome(still, "MovieNotPaired", movieRow, $"`{movieRow.FileName}` is in the catalog but not paired: {match.Level}. {match.Reason}"));
        }

        return outcomes;
    }

    private static string BuildOrphanStillSection(List<OrphanStillOutcome> outcomes, bool quick, int examples)
    {
        var text = new StringBuilder();
        void Line(string value = "") => text.AppendLine(value);
        Line("## Orphan Live Photo stills (Apple identifier, no movie in the catalog)");
        Line();
        if (quick)
        {
            Line("- not scanned (--quick)");
            Line();
            return text.ToString();
        }

        int CountOf(string category) => outcomes.Count(outcome => outcome.Category == category);
        Line("| What is next to the photo on disk | Count |");
        Line("| --- | --- |");
        Line($"| No .MOV with the photo's name in its folder (the movie was not kept with the photo) | {CountOf("NoMovieFile"):N0} |");
        Line($"| The .MOV with the photo's name is an image, not a movie | {CountOf("MovieIsNotAMovie"):N0} |");
        Line($"| A .MOV with the photo's name is on disk but not in the catalog | {CountOf("MovieNotInCatalog"):N0} |");
        Line($"| A movie with the photo's name is in the catalog but not paired | {CountOf("MovieNotPaired"):N0} |");
        Line();
        foreach (var group in outcomes.GroupBy(outcome => outcome.Category))
        {
            Line($"### {group.Key}");
            Line();
            foreach (var outcome in group.Take(examples))
            {
                Line($"- `{outcome.Still.DisplayPath}`: {outcome.Reason}");
            }

            Line();
        }

        return text.ToString();
    }

    private static string BuildReport(
        LibraryPaths paths,
        List<CatalogRow> rows,
        List<CatalogRow> motions,
        List<CatalogRow> stills,
        List<CatalogRow> standalone,
        List<MotionOutcome> outcomes,
        List<CatalogRow> orphanStills,
        bool quick,
        Dictionary<string, int> makerNoteTags,
        Dictionary<string, int> quickTimeKeys,
        Dictionary<string, StillLivePhotoEvidence> stillEvidence,
        Dictionary<string, MotionLivePhotoEvidence> motionEvidence,
        Dictionary<string, string> contentKinds,
        Dictionary<string, string> fileStates,
        string focus,
        int examples,
        TimeSpan elapsed)
    {
        int NotOnDisk(IEnumerable<CatalogRow> items, string state) => items.Count(row => fileStates[row.Id] == state);
        string MissingBreakdown(IEnumerable<CatalogRow> items)
        {
            var list = items.ToList();
            return $"synthetic test rows {NotOnDisk(list, "SyntheticNotOnDisk"):N0}, library folder unavailable {NotOnDisk(list, "RootUnavailable"):N0}, other missing files {NotOnDisk(list, "FileNotFound") + NotOnDisk(list, "NoPath"):N0}";
        }

        string ReadErrors<T>(Dictionary<string, T> evidence, Func<T, string?> error)
        {
            var groups = evidence
                .Where(pair => error(pair.Value) is { } value && !NotOnDiskStates.Contains(value))
                .GroupBy(pair => error(pair.Value) == NoMovieHeader && contentKinds.TryGetValue(pair.Key, out var kind) ? $"not a movie ({kind})" : error(pair.Value)!)
                .OrderByDescending(group => group.Count())
                .Select(group => $"{group.Key} {group.Count():N0}")
                .ToList();
            return groups.Count == 0 ? "none" : string.Join(", ", groups);
        }

        var text = new StringBuilder();
        void Line(string value = "") => text.AppendLine(value);
        int CountOf(string category) => outcomes.Count(outcome => outcome.Category == category);
        bool NoPreview(CatalogRow row) => row.SmallThumbnailStatus is "Unsupported" or "Failed";

        Line("# Live Photo audit (read-only)");
        Line();
        Line($"- Library: {paths.Root}");
        Line($"- Date: {DateTime.Now.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)}, took {elapsed.TotalSeconds:0} s");
        Line($"- Database opened read-only; media files were only read. Nothing was changed.");
        Line();
        Line("## Summary");
        Line();
        Line("| | Count |");
        Line("| --- | --- |");
        Line($"| Catalog assets (not in trash) | {rows.Count(row => !row.IsDeleted):N0} |");
        var live = rows.Where(row => !row.IsDeleted).ToList();
        Line($"| - file not on disk | {live.Count(row => fileStates[row.Id] != Present):N0} ({MissingBreakdown(live)}) |");
        Line($"| JPEG/HEIC stills | {stills.Count:N0} |");
        Line($"| MOV files | {motions.Count:N0} |");
        Line($"| MOV already hidden as Live Photo motion (complete pair) | {motions.Count - standalone.Count:N0} |");
        Line($"| **MOV shown as standalone video** | **{standalone.Count:N0}** |");
        Line($"| - with a strong Live Photo pair (same Apple content identifier) | {CountOf("Strong"):N0} |");
        Line($"| - with a probable pair (same folder and name, Live Photo markers, same capture time) | {CountOf("Probable"):N0} |");
        Line($"| - ambiguous (not paired automatically) | {CountOf("Ambiguous"):N0} |");
        Line($"| - orphan Live Photo motion (still-image-time or content identifier, no still in the catalog) | {CountOf("OrphanMotion"):N0} |");
        Line($"| - regular video (no Live Photo markers) | {CountOf("Standalone"):N0} |");
        Line($"|   - of them with com.apple.quicktime.live-photo-info only (regular iPhone videos carry it too) | {outcomes.Count(outcome => outcome.Category == "Standalone" && outcome.MotionFacts.Motion is { HasLivePhotoInfo: true }):N0} |");
        Line($"| - not a movie: an image file named .MOV | {CountOf("NotAMovie"):N0} |");
        Line($"| - file not on disk | {CountOf("Missing"):N0} ({MissingBreakdown(outcomes.Where(outcome => outcome.Category == "Missing").Select(outcome => outcome.Motion))}) |");
        Line($"| Orphan Live Photo stills (identifier, no movie) | {(quick ? "not scanned (--quick)" : orphanStills.Count.ToString("N0", CultureInfo.InvariantCulture))} |");
        Line();
        Line("## \"No preview\" movies");
        Line();
        var noPreview = outcomes.Where(outcome => NoPreview(outcome.Motion)).ToList();
        Line($"- Standalone MOV whose preview is Unsupported/Failed: {noPreview.Count:N0}");
        Line($"  - Live Photo motion (strong or probable pair): {noPreview.Count(outcome => outcome.Category is "Strong" or "Probable"):N0}");
        Line($"  - orphan Live Photo motion: {noPreview.Count(outcome => outcome.Category == "OrphanMotion"):N0}");
        Line($"  - ambiguous: {noPreview.Count(outcome => outcome.Category == "Ambiguous"):N0}");
        Line($"  - regular videos: {noPreview.Count(outcome => outcome.Category == "Standalone"):N0}");
        Line($"  - not a movie (an image file named .MOV): {noPreview.Count(outcome => outcome.Category == "NotAMovie"):N0}");
        Line($"  - file not on disk: {noPreview.Count(outcome => outcome.Category == "Missing"):N0}");
        var errors = outcomes.GroupBy(outcome => outcome.Motion.SmallThumbnailError ?? "-").OrderByDescending(group => group.Count());
        Line($"- Preview error categories of standalone MOV: {string.Join(", ", errors.Select(group => $"{group.Key} {group.Count()}"))}");
        var codecs = outcomes
            .Where(outcome => fileStates[outcome.Motion.Id] == Present)
            .GroupBy(outcome => contentKinds.ContainsKey(outcome.Motion.Id) ? "not a movie" : QuickTimeVideoCodec.TryRead(outcome.Motion.AbsolutePath!) ?? "no video track")
            .OrderByDescending(group => group.Count());
        Line($"- Video codec of standalone MOV on disk (preview status): {string.Join("; ", codecs.Select(group => $"{group.Key} {group.Count():N0} ({string.Join(", ", group.GroupBy(outcome => outcome.Motion.SmallThumbnailError ?? outcome.Motion.SmallThumbnailStatus ?? "-").Select(status => $"{status.Key} {status.Count():N0}"))})"))}");
        Line();
        Line("## Apple metadata found in the files");
        Line();
        Line($"- Stills: {stillEvidence.Count:N0} in the catalog, {stillEvidence.Values.Count(value => !NotOnDiskStates.Contains(value.ReadError ?? "")):N0} on disk; with Apple content identifier: {stillEvidence.Values.Count(value => value.ContentIdentifier is not null):N0}");
        Line($"  - not on disk (not a read error): {stillEvidence.Values.Count(value => NotOnDiskStates.Contains(value.ReadError ?? "")):N0} ({MissingBreakdown(stills.Where(row => stillEvidence.ContainsKey(row.Id)))})");
        Line($"  - read errors of files on disk: {ReadErrors(stillEvidence, value => value.ReadError)}");
        Line($"- Movies: {motionEvidence.Count:N0} in the catalog, {motionEvidence.Values.Count(value => !NotOnDiskStates.Contains(value.ReadError ?? "")):N0} on disk; with QuickTime content identifier: {motionEvidence.Values.Count(value => value.ContentIdentifier is not null):N0}; with still-image-time marker: {motionEvidence.Values.Count(value => value.HasStillImageTime):N0}; with live-photo-info key: {motionEvidence.Values.Count(value => value.HasLivePhotoInfo):N0}");
        Line($"  - not on disk (not a read error): {motionEvidence.Values.Count(value => NotOnDiskStates.Contains(value.ReadError ?? "")):N0} ({MissingBreakdown(motions)})");
        Line($"  - read errors of files on disk: {ReadErrors(motionEvidence, value => value.ReadError)}");
        Line($"- Apple MakerNote tags in stills: {string.Join(", ", makerNoteTags.OrderByDescending(pair => pair.Value).Select(pair => $"{pair.Key} ({pair.Value:N0})"))}");
        Line($"- QuickTime metadata keys in movies: {string.Join(", ", quickTimeKeys.OrderByDescending(pair => pair.Value).Select(pair => $"{pair.Key} ({pair.Value:N0})"))}");
        Line();
        Line("## Why these pairs were not formed");
        Line();
        var paired = outcomes.Where(outcome => outcome.Category is "Strong" or "Probable" && outcome.Still is not null).ToList();
        Line($"- Pairs found now: {paired.Count:N0}. Of those, the catalog metadata table had a content identifier for the still in {paired.Count(outcome => outcome.Still!.MetadataContentIdentifier is not null):N0} and for the movie in {paired.Count(outcome => outcome.Motion.MetadataContentIdentifier is not null):N0}.");
        var existingRows = paired.GroupBy(outcome => outcome.Motion.ExistingPairStatus ?? outcome.Still!.ExistingPairStatus ?? "no pairing record");
        Line($"- Existing pairing records for them: {string.Join(", ", existingRows.Select(group => $"{group.Key} {group.Count():N0}"))}");
        var oldDeltas = paired
            .Select(outcome => OldAlgorithmDelta(outcome.Still!, outcome.Motion))
            .Where(delta => delta is not null)
            .Select(delta => delta!.Value)
            .ToList();
        if (oldDeltas.Count > 0)
        {
            Line($"- Time difference the previous pairing compared (catalog dates, not Apple capture times): within 3 s for {oldDeltas.Count(delta => delta <= 3):N0}, larger for {oldDeltas.Count(delta => delta > 3):N0} (median {Median(oldDeltas):N0} s).");
        }

        Line();
        foreach (var category in new[] { "Strong", "Probable", "Ambiguous", "OrphanMotion", "Standalone", "NotAMovie", "Missing" })
        {
            var sample = outcomes.Where(outcome => outcome.Category == category).Take(examples).ToList();
            if (sample.Count == 0)
            {
                continue;
            }

            Line($"## Examples: {category}");
            Line();
            foreach (var outcome in sample)
            {
                Line($"- Motion: `{outcome.Motion.DisplayPath}` ({Describe(outcome.MotionFacts.Motion)}; preview {outcome.Motion.SmallThumbnailStatus})");
                if (outcome.Still is not null)
                {
                    Line($"  Still: `{outcome.Still.DisplayPath}` ({Describe(stillEvidence.GetValueOrDefault(outcome.Still.Id))})");
                }

                Line($"  Decision: {outcome.Match.Reason}{(outcome.Match.CaptureDeltaMs is { } delta ? $" Capture delta {delta} ms." : "")}");
            }

            Line();
        }

        var focused = rows.Where(row => row.FileName.Contains(focus, StringComparison.OrdinalIgnoreCase)).Take(20).ToList();
        Line($"## Files matching \"{focus}\"");
        Line();
        if (focused.Count == 0)
        {
            Line("- none in the catalog");
        }

        foreach (var row in focused)
        {
            var outcome = outcomes.FirstOrDefault(item => item.Motion.Id == row.Id || item.Still?.Id == row.Id);
            Line($"- `{row.DisplayPath}`: {row.MediaType}, in trash {row.IsDeleted}, pair record {row.ExistingPairStatus ?? "none"}, preview {row.SmallThumbnailStatus ?? "-"} {row.SmallThumbnailError}");
            if (stillEvidence.TryGetValue(row.Id, out var still))
            {
                Line($"  Still metadata: {Describe(still)}; MakerNote: {string.Join(", ", still.AppleMakerNoteTags)}");
            }

            if (motionEvidence.TryGetValue(row.Id, out var motion))
            {
                Line($"  Movie metadata: {Describe(motion)}; keys: {string.Join(", ", motion.MetadataKeys)}");
            }

            if (outcome is not null)
            {
                Line($"  Audit result: {outcome.Category}. {outcome.Match.Reason}");
            }
        }

        Line();
        return text.ToString();
    }

    private static string Describe(StillLivePhotoEvidence? evidence)
        => evidence is null
            ? "not read"
            : $"{evidence.Make} {evidence.Model}, id {Short(evidence.ContentIdentifier)}, taken {evidence.CaptureLocal?.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture) ?? "-"}{(evidence.CaptureOffset is { } offset ? $" {(offset < TimeSpan.Zero ? "-" : "+")}{offset:hh\\:mm}" : "")}{(evidence.ReadError is null ? "" : $", error {evidence.ReadError}")}";

    private static string Describe(MotionLivePhotoEvidence? evidence)
        => evidence is null
            ? "not read"
            : $"{evidence.Make} {evidence.Model}, id {Short(evidence.ContentIdentifier)}, still-image-time {(evidence.HasStillImageTime ? "yes" : "no")}, created {evidence.CreationDate?.ToString("dd.MM.yyyy HH:mm:ss zzz", CultureInfo.InvariantCulture) ?? evidence.CreationDateUtcFromHeader?.ToString("dd.MM.yyyy HH:mm:ss 'UTC'", CultureInfo.InvariantCulture) ?? "-"}, {(evidence.DurationMs is { } ms ? $"{ms / 1000.0:0.0} s" : "duration -")}{(evidence.ReadError is null ? "" : $", error {evidence.ReadError}")}";

    private static string Short(string? identifier) => identifier is null ? "none" : identifier[..Math.Min(8, identifier.Length)] + "…";

    private static long? OldAlgorithmDelta(CatalogRow still, CatalogRow motion)
    {
        var a = still.TakenAtUtc ?? still.ModifiedAtUtc ?? still.ImportedAtUtc;
        var b = motion.TakenAtUtc ?? motion.ModifiedAtUtc ?? motion.ImportedAtUtc;
        return a is null || b is null ? null : (long)Math.Abs((a.Value - b.Value).TotalSeconds);
    }

    private static long Median(List<long> values)
    {
        var sorted = values.OrderBy(value => value).ToList();
        return sorted[sorted.Count / 2];
    }

    private static LivePhotoFileFacts Facts(CatalogRow row, StillLivePhotoEvidence? stillEvidence = null, MotionLivePhotoEvidence? motionEvidence = null)
        => new(row.Id, row.AbsolutePath is null ? "" : Path.GetDirectoryName(row.AbsolutePath)!, row.FileName, stillEvidence, motionEvidence);

    private static string Key(string directory, string stem) => directory + "|" + stem;

    private static bool SameFolderAndStem(CatalogRow still, CatalogRow motion)
        => still.AbsolutePath is not null && motion.AbsolutePath is not null
            && string.Equals(Path.GetDirectoryName(still.AbsolutePath), Path.GetDirectoryName(motion.AbsolutePath), StringComparison.OrdinalIgnoreCase)
            && string.Equals(Path.GetFileNameWithoutExtension(still.FileName), Path.GetFileNameWithoutExtension(motion.FileName), StringComparison.OrdinalIgnoreCase);

    private static string? ReadFlag(string[] flags, string name)
    {
        var index = Array.IndexOf(flags, name);
        return index >= 0 && index + 1 < flags.Length ? flags[index + 1] : null;
    }

    private static async Task<List<CatalogRow>> LoadCatalogAsync(LibraryPaths paths)
    {
        var builder = new SqliteConnectionStringBuilder { DataSource = paths.DatabaseFile, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
        await using var connection = new SqliteConnection(builder.ToString());
        await connection.OpenAsync().ConfigureAwait(false);
        var hasSourceState = await HasColumnAsync(connection, "assets", "source_state").ConfigureAwait(false);
        var hasThumbnailError = await HasColumnAsync(connection, "thumbnail_status", "small_error").ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"""
             SELECT a.id, a.media_type, a.library_path, a.original_filename, a.extension, a.is_deleted,
                    a.relative_path_within_folder, lf.root_path, a.taken_at_utc, a.modified_at_utc, a.imported_at_utc,
                    {(hasSourceState ? "a.source_state" : "'Present'")},
                    ts.small_status, {(hasThumbnailError ? "ts.small_error" : "NULL")},
                    {(hasThumbnailError ? "ts.cache_version" : "NULL")},
                    am.content_identifier, am.quicktime_content_identifier,
                    (SELECT status FROM live_photos lp WHERE lp.still_asset_id = a.id ORDER BY status = 'Complete' DESC LIMIT 1),
                    (SELECT status FROM live_photos lp WHERE lp.motion_asset_id = a.id ORDER BY status = 'Complete' DESC LIMIT 1),
                    am.orientation,
                    (SELECT motion_asset_id FROM live_photos lp WHERE lp.still_asset_id = a.id AND lp.status = 'Complete' LIMIT 1)
             FROM assets a
             LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
             LEFT JOIN thumbnail_status ts ON ts.asset_id = a.id
             LEFT JOIN asset_metadata am ON am.asset_id = a.id
             WHERE a.deleted_permanently_at_utc IS NULL
               AND (a.storage_folder_id IS NULL OR lf.is_active = 1);
             """;
        var rows = new List<CatalogRow>();
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            string? Text(int index) => reader.IsDBNull(index) ? null : reader.GetValue(index)?.ToString();
            DateTimeOffset? Date(int index) => DateTimeOffset.TryParse(Text(index), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;
            var libraryPath = Text(2) ?? "";
            var relative = Text(6);
            var root = Text(7);
            string? absolute;
            string display;
            string? storageRoot = null;
            if (relative is not null && root is not null)
            {
                var rootPath = AssetOriginalPathResolver.ResolveStorageRoot(paths, root);
                storageRoot = rootPath;
                absolute = Path.GetFullPath(Path.Combine(rootPath, relative.Replace('/', Path.DirectorySeparatorChar)));
                display = $"{Path.GetFileName(rootPath.TrimEnd(Path.DirectorySeparatorChar))}/{relative}";
            }
            else
            {
                absolute = Path.GetFullPath(Path.Combine(paths.Root, libraryPath.Replace('/', Path.DirectorySeparatorChar)));
                display = libraryPath;
            }

            var extension = Text(4) ?? "";
            rows.Add(new CatalogRow(
                Id: reader.GetString(0),
                MediaType: Text(1) ?? "",
                FileName: Text(3) ?? Path.GetFileName(libraryPath),
                Extension: extension.StartsWith('.') ? extension : "." + extension,
                IsDeleted: reader.GetInt64(5) != 0 || Text(11) == "Missing",
                AbsolutePath: absolute,
                DisplayPath: display,
                TakenAtUtc: Date(8),
                ModifiedAtUtc: Date(9),
                ImportedAtUtc: Date(10),
                SmallThumbnailStatus: Text(12),
                SmallThumbnailError: Text(13),
                ThumbnailCacheVersion: int.TryParse(Text(14), NumberStyles.Integer, CultureInfo.InvariantCulture, out var version) ? version : null,
                MetadataContentIdentifier: Text(15) ?? Text(16),
                ExistingPairStatus: Text(17) ?? Text(18),
                IsCompleteMotionComponent: Text(18) == "Complete",
                CatalogOrientation: Text(19),
                PairedMotionId: Text(20),
                StorageRoot: storageRoot,
                IsSynthetic: libraryPath.StartsWith(SyntheticPrefix, StringComparison.OrdinalIgnoreCase)));
        }

        return rows;
    }

    /// <summary>
    /// What the user actually sees: runs the app's own catalog queries (All Photos, Home counts) on a read-only
    /// connection and checks that no Live Photo movie comes back as its own item.
    /// </summary>
    private static async Task<string> BuildVisibilitySectionAsync(
        LibraryPaths paths,
        List<CatalogRow> rows,
        Dictionary<string, MotionLivePhotoEvidence> motionEvidence,
        Dictionary<string, string> contentKinds,
        Dictionary<string, string> fileStates,
        List<CatalogRow> orphanStills)
    {
        var text = new StringBuilder();
        void Line(string value = "") => text.AppendLine(value);
        Line("## What the library shows (the app's own catalog queries)");
        Line();
        try
        {
            var catalog = new LibraryCatalogService(new ReadOnlyConnectionFactory());
            var summary = await catalog.GetSummaryAsync(paths).ConfigureAwait(false);
            var visible = new List<LibraryAssetView>();
            for (var offset = 0; ; offset += 5000)
            {
                var page = await catalog.ListAssetsAsync(paths, new LibraryCatalogQuery(Limit: 5000, Offset: offset)).ConfigureAwait(false);
                visible.AddRange(page);
                if (page.Count < 5000)
                {
                    break;
                }
            }

            var rowsById = rows.ToDictionary(row => row.Id, StringComparer.Ordinal);
            bool IsMov(LibraryAssetView asset) => rowsById.TryGetValue(asset.AssetId, out var row) && row.Extension.Equals(".mov", StringComparison.OrdinalIgnoreCase);
            var pairedMotionIds = rows.Where(row => row.IsCompleteMotionComponent).Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
            var visibleMov = visible.Where(IsMov).ToList();
            var leaked = visible.Where(asset => pairedMotionIds.Contains(asset.AssetId)).ToList();
            Line("| | Count |");
            Line("| --- | --- |");
            Line($"| Items in All Photos (logical assets) | {visible.Count:N0} |");
            Line($"| Home count: all items / photos / videos | {summary.TotalAssets:N0} / {summary.PhotosCount:N0} / {summary.VideosCount:N0} |");
            Line($"| Live Photos (one item each: photo + hidden movie) | {visible.Count(asset => asset.IsLivePhoto):N0} |");
            Line($"| Complete Live Photo pairs in the catalog | {pairedMotionIds.Count:N0} |");
            Line($"| MOV shown as their own item (videos, images named .MOV, missing files) | {visibleMov.Count:N0} |");
            Line($"| **Paired Live Photo movies shown as their own item** | **{leaked.Count:N0}** (must be 0) |");
            // A regular video must never be hidden as the movie of a Live Photo.
            var hiddenRegular = rows
                .Where(row => row.IsCompleteMotionComponent && fileStates[row.Id] == Present
                    && motionEvidence.TryGetValue(row.Id, out var evidence) && evidence.ReadError is null && !IsLivePhotoMotion(evidence))
                .ToList();
            Line($"| **Movies hidden as a Live Photo movie although they carry no Live Photo markers** | **{hiddenRegular.Count:N0}** (must be 0) |");

            // A LIVE badge needs a movie that can be played.
            var badged = visible.Where(asset => asset.IsLivePhoto && asset.IsLivePhotoStillComponent).ToList();
            var badgeWithoutMovie = badged
                .Where(asset => asset.LivePhotoMotionAssetId is not { } motionId
                    || !rowsById.TryGetValue(motionId, out var motionRow)
                    || fileStates[motionRow.Id] != Present
                    || contentKinds.ContainsKey(motionRow.Id))
                .ToList();
            Line($"| **Photos with a LIVE badge whose movie is not on disk or is not a movie** | **{badgeWithoutMovie.Count:N0}** (must be 0) |");
            var orphanIds = orphanStills.Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
            Line($"| **Orphan Live Photo stills (identifier, no movie) shown with a LIVE badge** | **{badged.Count(asset => orphanIds.Contains(asset.AssetId)):N0}** (must be 0) |");
            var visibleMissing = visible.Where(asset => rowsById.TryGetValue(asset.AssetId, out var row) && fileStates[row.Id] != Present).ToList();
            Line($"| Items listed whose file is not on disk | {visibleMissing.Count:N0} ({string.Join(", ", visibleMissing.GroupBy(asset => fileStates[asset.AssetId]).Select(group => $"{group.Key} {group.Count():N0}"))}) |");
            Line($"| Items listed as video that are not movies (image files named .MOV) | {visible.Count(asset => contentKinds.ContainsKey(asset.AssetId)):N0} |");
            foreach (var asset in leaked.Take(10))
            {
                Line($"- still visible: `{asset.OriginalFilename}` ({asset.AssetId})");
            }

            foreach (var row in hiddenRegular.Take(10))
            {
                Line($"- regular video hidden: `{row.DisplayPath}` ({Describe(motionEvidence[row.Id])})");
            }

            foreach (var asset in badgeWithoutMovie.Take(10))
            {
                Line($"- LIVE badge without a playable movie: `{asset.OriginalFilename}` ({asset.AssetId})");
            }
        }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException)
        {
            Line($"- Not available on this database version ({ex.Message}). Open the library once in the current build, then run the audit again.");
        }

        Line();
        return text.ToString();
    }

    /// <summary>
    /// Orientation as stored in the files: EXIF Orientation of stills, track rotation of movies, and whether their
    /// cached thumbnail predates the current renderer (those are made again automatically).
    /// </summary>
    private static string BuildOrientationSection(List<CatalogRow> rows, List<CatalogRow> stills, List<CatalogRow> motions, bool quick, int examples)
    {
        var text = new StringBuilder();
        void Line(string value = "") => text.AppendLine(value);
        Line("## Orientation stored in the files");
        Line();
        if (quick)
        {
            Line("- not scanned (--quick)");
            return text.ToString();
        }

        var stillOrientation = new List<(CatalogRow Row, int Exif)>();
        foreach (var still in stills.Where(row => row.AbsolutePath is not null && File.Exists(row.AbsolutePath)))
        {
            try
            {
                using var image = new ImageMagick.MagickImage();
                image.Ping(still.AbsolutePath!);
                stillOrientation.Add((still, (int)image.Orientation));
            }
            catch (ImageMagick.MagickException)
            {
            }
        }

        var movieRotation = motions
            .Where(row => row.AbsolutePath is not null && File.Exists(row.AbsolutePath))
            .Select(row => (Row: row, Rotation: QuickTimeVideoRotation.TryReadRotationDegrees(row.AbsolutePath!)))
            .ToList();
        var turnedStills = stillOrientation.Where(item => item.Exif is > 1 and <= 8).ToList();
        var turnedMovies = movieRotation.Where(item => item.Rotation is > 0).ToList();
        var current = ThumbnailRenderer.CacheVersion;
        Line($"- Stills read: {stillOrientation.Count:N0}; EXIF Orientation: {string.Join(", ", stillOrientation.GroupBy(item => item.Exif).OrderBy(group => group.Key).Select(group => $"{group.Key} ({group.Count():N0})"))} (0 = no tag, shown as stored; 1 = upright; 6 = turn 90° clockwise; 8 = 270°; 3 = 180°)");
        Line($"- Movies read: {movieRotation.Count:N0}; track rotation: {string.Join(", ", movieRotation.GroupBy(item => item.Rotation?.ToString(CultureInfo.InvariantCulture) ?? "unreadable").OrderBy(group => group.Key).Select(group => $"{group.Key} ({group.Count():N0})"))}");
        Line($"- Turned stills and movies with a thumbnail from before renderer v{current} (made again automatically): {turnedStills.Count(item => item.Row.ThumbnailCacheVersion is < 3) + turnedMovies.Count(item => item.Row.ThumbnailCacheVersion is < 3):N0}");
        var misreadBefore = turnedStills.Count(item => OldViewerRotation(item.Row.CatalogOrientation) != DisplayOrientation.FromExif(item.Exif).RotationDegrees || DisplayOrientation.FromExif(item.Exif).Mirror);
        Line($"- Turned stills the previous viewer showed wrongly (catalog orientation empty or misread; it did not read the file): {misreadBefore:N0} of {turnedStills.Count:N0}; catalog orientation empty for {turnedStills.Count(item => string.IsNullOrWhiteSpace(item.Row.CatalogOrientation)):N0}");
        Line();
        foreach (var (row, exif) in turnedStills.Take(examples))
        {
            Line($"- `{row.DisplayPath}`: EXIF Orientation {exif} → shown turned {DisplayOrientation.FromExif(exif).RotationDegrees}°{(DisplayOrientation.FromExif(exif).Mirror ? " and mirrored" : "")} (previous viewer: {OldViewerRotation(row.CatalogOrientation)}°, catalog orientation \"{row.CatalogOrientation ?? "empty"}\"); thumbnail v{row.ThumbnailCacheVersion?.ToString(CultureInfo.InvariantCulture) ?? "-"}");
        }

        foreach (var (row, rotation) in turnedMovies.Take(examples))
        {
            Line($"- `{row.DisplayPath}`: movie track rotation {rotation}°{(row.IsCompleteMotionComponent ? " (Live Photo movie)" : "")}; thumbnail v{row.ThumbnailCacheVersion?.ToString(CultureInfo.InvariantCulture) ?? "-"}");
        }

        Line();
        return text.ToString();
    }

    /// <summary>
    /// Whether capture date, camera and orientation have been read into the catalog, the state of the metadata
    /// jobs, and the most recent background problems recorded in Diagnostics.
    /// </summary>
    private static async Task<string> BuildMetadataSectionAsync(LibraryPaths paths)
    {
        var text = new StringBuilder();
        void Line(string value = "") => text.AppendLine(value);
        Line("## Metadata (capture date, camera, orientation)");
        Line();
        try
        {
            var builder = new SqliteConnectionStringBuilder { DataSource = paths.DatabaseFile, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
            await using var connection = new SqliteConnection(builder.ToString());
            await connection.OpenAsync().ConfigureAwait(false);

            async Task<List<string[]>> QueryAsync(string sql)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = sql;
                await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
                var rows = new List<string[]>();
                while (await reader.ReadAsync().ConfigureAwait(false))
                {
                    rows.Add(Enumerable.Range(0, reader.FieldCount).Select(index => reader.IsDBNull(index) ? "" : reader.GetValue(index)?.ToString() ?? "").ToArray());
                }

                return rows;
            }

            var visible = $"a.is_deleted = 0 AND a.source_state <> 'Missing' AND {LogicalAssetSql.IsVisible("a")}";
            var coverage = (await QueryAsync(
                $"""
                 SELECT COUNT(*),
                        SUM(CASE WHEN am.asset_id IS NULL THEN 1 ELSE 0 END),
                        SUM(CASE WHEN a.taken_at_utc IS NULL THEN 1 ELSE 0 END),
                        SUM(CASE WHEN a.library_path LIKE 'LibraryFolders/%' AND am.asset_id IS NULL THEN 1 ELSE 0 END)
                 FROM assets a LEFT JOIN asset_metadata am ON am.asset_id = a.id
                 WHERE {visible};
                 """).ConfigureAwait(false))[0];
            Line($"- Items: {coverage[0]}; without extracted metadata: {coverage[1]} (of them in folders indexed in place: {coverage[3]}); without a capture date: {coverage[2]}");
            var jobs = await QueryAsync("SELECT job_type, status, COUNT(*) FROM jobs WHERE job_type IN ('ExtractMetadata', 'PairLivePhoto') GROUP BY job_type, status ORDER BY job_type, status;").ConfigureAwait(false);
            Line($"- Jobs: {string.Join("; ", jobs.Select(row => $"{row[0]} {row[1]} {row[2]}"))}");
            var errors = await QueryAsync("SELECT last_error, COUNT(*) FROM jobs WHERE job_type = 'ExtractMetadata' AND status IN ('Failed', 'Retrying') GROUP BY last_error ORDER BY COUNT(*) DESC LIMIT 5;").ConfigureAwait(false);
            foreach (var row in errors)
            {
                Line($"  - {row[1]} × {row[0]}");
            }

            var recent = await QueryAsync("SELECT created_at_utc, severity, module, message FROM diagnostic_events WHERE severity IN ('Warning', 'Error') ORDER BY created_at_utc DESC LIMIT 8;").ConfigureAwait(false);
            if (recent.Count > 0)
            {
                Line("- Latest background warnings and errors:");
                foreach (var row in recent)
                {
                    Line($"  - {row[0]} {row[1]} {row[2]}: {row[3]}");
                }
            }
        }
        catch (SqliteException ex)
        {
            Line($"- Not available on this database version ({ex.Message}).");
        }

        Line();
        return text.ToString();
    }

    /// <summary>What the viewer before the orientation fix did with the catalog text (substring matching).</summary>
    private static int OldViewerRotation(string? orientation)
    {
        if (string.IsNullOrWhiteSpace(orientation))
        {
            return 0;
        }

        var normalized = orientation.Trim().ToLowerInvariant();
        if (normalized.Contains("270", StringComparison.Ordinal) || normalized.Contains("left", StringComparison.Ordinal))
        {
            return 270;
        }

        if (normalized.Contains("180", StringComparison.Ordinal) || normalized.Contains("bottom", StringComparison.Ordinal))
        {
            return 180;
        }

        if (normalized.Contains("90", StringComparison.Ordinal) || normalized.Contains("right", StringComparison.Ordinal))
        {
            return 90;
        }

        return normalized switch { "3" => 180, "6" => 90, "8" => 270, _ => 0 };
    }

    private sealed class ReadOnlyConnectionFactory : IDatabaseConnectionFactory
    {
        public SqliteConnection CreateConnection(LibraryPaths paths)
            => new(new SqliteConnectionStringBuilder { DataSource = paths.DatabaseFile, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
    }

    /// <summary>The last opened library, when the given folder is one of its library folders (read-only check).</summary>
    private static async Task<LibraryPaths?> FindLibraryOfFolderAsync(string folder)
    {
        var last = (await new AppSettingsService().LoadAsync().ConfigureAwait(false)).LastLibraryPath;
        if (string.IsNullOrWhiteSpace(last))
        {
            return null;
        }

        var library = LibraryPaths.FromRoot(Path.GetFullPath(last));
        if (!File.Exists(library.DatabaseFile))
        {
            return null;
        }

        var builder = new SqliteConnectionStringBuilder { DataSource = library.DatabaseFile, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
        await using var connection = new SqliteConnection(builder.ToString());
        await connection.OpenAsync().ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT root_path FROM library_folders;";
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        var wanted = Path.TrimEndingDirectorySeparator(folder);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            var root = reader.IsDBNull(0) ? null : reader.GetString(0);
            if (root is not null
                && string.Equals(Path.TrimEndingDirectorySeparator(AssetOriginalPathResolver.ResolveStorageRoot(library, root)), wanted, StringComparison.OrdinalIgnoreCase))
            {
                return library;
            }
        }

        return null;
    }

    private static async Task<bool> HasColumnAsync(SqliteConnection connection, string table, string column)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({table});";
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private sealed record CatalogRow(
        string Id,
        string MediaType,
        string FileName,
        string Extension,
        bool IsDeleted,
        string? AbsolutePath,
        string DisplayPath,
        DateTimeOffset? TakenAtUtc,
        DateTimeOffset? ModifiedAtUtc,
        DateTimeOffset? ImportedAtUtc,
        string? SmallThumbnailStatus,
        string? SmallThumbnailError,
        int? ThumbnailCacheVersion,
        string? MetadataContentIdentifier,
        string? ExistingPairStatus,
        bool IsCompleteMotionComponent,
        string? CatalogOrientation,
        string? PairedMotionId,
        string? StorageRoot,
        bool IsSynthetic);

    private sealed record MotionOutcome(CatalogRow Motion, LivePhotoFileFacts MotionFacts, string Category, CatalogRow? Still, LivePhotoMatch Match);

    private sealed record OrphanStillOutcome(CatalogRow Still, string Category, CatalogRow? Movie, string Reason);
}
