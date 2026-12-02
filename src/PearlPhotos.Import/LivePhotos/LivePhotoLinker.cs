using System.Globalization;
using PearlPhotos.Core;
using PearlPhotos.Diagnostics;
using PearlPhotos.Media;
using PearlPhotos.Storage;

namespace PearlPhotos.Import;

public sealed record LivePhotoLinkResult(
    int EvidenceRead,
    int StrongMatches,
    int FallbackMatches,
    int Ambiguous,
    int PairsCompleted,
    int PairsDemoted,
    int FavoritesMoved,
    int AlbumMembershipsMoved,
    int MotionsRestoredFromTrash,
    int MotionsMovedToTrash,
    IReadOnlyList<string> AmbiguousReasons,
    int MediaTypesCorrected = 0)
{
    public bool HasCatalogChanges => PairsCompleted + PairsDemoted + MediaTypesCorrected > 0;
}

/// <summary>
/// Turns Apple Live Photo still + motion files in the catalog into one logical Live Photo.
/// Evidence comes from the files themselves (Apple content identifiers first); a filename match alone never pairs,
/// and anything ambiguous stays as two assets. Media files are only read; only catalog rows change.
/// </summary>
public sealed class LivePhotoLinker
{
    private static readonly HashSet<string> StillExtensions = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".heic", ".heif" };

    /// <summary>
    /// Prefix of the cached fingerprint of movie evidence. Changing it makes every movie be read again once.
    /// v2: com.apple.quicktime.live-photo-info no longer counts as a Live Photo marker; evidence cached by an
    /// earlier build marked regular iPhone videos as Live Photo motion.
    /// </summary>
    private const string MotionEvidenceVersion = "motion-v2:";

    private readonly Func<Func<Task>, CancellationToken, Task> writeGate;

    /// <param name="writeGate">Wraps each catalog write, for example in the library write lock.</param>
    public LivePhotoLinker(Func<Func<Task>, CancellationToken, Task>? writeGate = null)
    {
        this.writeGate = writeGate ?? ((write, _) => write());
    }

    public async Task<LivePhotoLinkResult> LinkAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        // 0. Videos that are really images (a JPEG or HEIC saved as ".MOV") become photos first, so they are never
        //    taken for a Live Photo movie.
        var mediaTypesCorrected = await new MediaTypeCorrector(writeGate).CorrectAsync(paths, cancellationToken).ConfigureAwait(false);
        // T100 stage C: each DVD recording's VOBs become one movie (its other parts hidden behind its tile).
        await new DvdMovieCatalog(writeGate).GroupAsync(paths, cancellationToken).ConfigureAwait(false);
        var store = new LivePhotoLinkStore(paths);
        var candidates = await store.LoadCandidatesAsync(cancellationToken).ConfigureAwait(false);

        // 1. Read Apple metadata for files that are new or changed since they were last read.
        var fresh = new List<LivePhotoEvidenceRow>();
        var evidenceRead = 0;
        var evidence = new Dictionary<string, LivePhotoEvidenceRow>(StringComparer.Ordinal);
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fingerprint = candidate.IsMissing || candidate.AbsolutePath is null ? null : EvidenceFingerprint(candidate, ThumbnailCacheLayout.TryFingerprint(candidate.AbsolutePath));
            if (fingerprint is null || (candidate.Evidence is { } cached && cached.SourceFingerprint == fingerprint))
            {
                if (candidate.Evidence is not null)
                {
                    evidence[candidate.AssetId] = candidate.Evidence;
                }

                continue;
            }

            var row = ReadEvidence(candidate, fingerprint);
            evidenceRead++;
            evidence[candidate.AssetId] = row;
            fresh.Add(row);
            if (fresh.Count >= 200)
            {
                var batch = fresh.ToArray();
                fresh.Clear();
                await writeGate(() => store.SaveEvidenceAsync(batch, cancellationToken), cancellationToken).ConfigureAwait(false);
            }
        }

        if (fresh.Count > 0)
        {
            var batch = fresh.ToArray();
            await writeGate(() => store.SaveEvidenceAsync(batch, cancellationToken), cancellationToken).ConfigureAwait(false);
        }

        // 2. Decide pairs among files that are present on disk.
        var present = candidates.Where(candidate => !candidate.IsMissing && candidate.AbsolutePath is not null).ToList();
        var stills = present.Where(IsStill).ToList();
        // A photo with a .mov extension is an image saved under that name, not a movie; a video with a photo extension
        // is a movie saved under that name (T130: "IMG_5055_01.HEIC" from some transfer programs).
        var motions = present.Where(IsMotion).ToList();
        var stillFacts = stills.ToDictionary(still => still.AssetId, still => ToFacts(still, evidence.GetValueOrDefault(still.AssetId)), StringComparer.Ordinal);
        var stillsById = stills
            .Where(still => stillFacts[still.AssetId].Still?.ContentIdentifier is not null)
            .GroupBy(still => stillFacts[still.AssetId].Still!.ContentIdentifier!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        var stillsByFolderStem = stills
            .GroupBy(still => FolderStem(still), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);

        var proposals = new List<(LivePhotoCandidateRow Still, LivePhotoCandidateRow Motion, LivePhotoMatch Match)>();
        var ambiguous = new List<string>();
        foreach (var motion in motions)
        {
            var motionFacts = ToFacts(motion, evidence.GetValueOrDefault(motion.AssetId));
            var pool = new List<LivePhotoCandidateRow>();
            if (motionFacts.Motion?.ContentIdentifier is { } id && stillsById.TryGetValue(id, out var byId))
            {
                pool.AddRange(byId);
            }

            if (stillsByFolderStem.TryGetValue(FolderStem(motion), out var byName))
            {
                pool.AddRange(byName.Where(still => !pool.Contains(still)));
            }

            if (pool.Count == 0)
            {
                continue;
            }

            var evaluated = pool.Select(still => (Still: still, Match: LivePhotoMatcher.Evaluate(stillFacts[still.AssetId], motionFacts))).ToList();
            var chosen = Choose(motion, evaluated, out var reason);
            if (chosen is { } pick)
            {
                proposals.Add((pick.Still, motion, pick.Match));
            }
            else if (reason is not null)
            {
                ambiguous.Add($"{motion.FileName}: {reason}");
            }
        }

        // A still can be the photo of only one movie: duplicate movie copies go to the one beside the still.
        var decisions = new List<(LivePhotoCandidateRow Still, LivePhotoCandidateRow Motion, LivePhotoMatch Match)>();
        foreach (var group in proposals.GroupBy(proposal => proposal.Still.AssetId, StringComparer.Ordinal))
        {
            var items = group.ToList();
            if (items.Count == 1)
            {
                decisions.Add(items[0]);
                continue;
            }

            var beside = items.Where(item => SameFolder(item.Still, item.Motion)).ToList();
            if (beside.Count == 1)
            {
                decisions.Add(beside[0]);
            }
            else
            {
                ambiguous.Add($"{items[0].Still.FileName}: {items.Count} movies qualify; kept separate.");
            }
        }

        // 3. Reconcile with the pairs already in the catalog.
        var existing = await store.LoadPairsAsync(cancellationToken).ConfigureAwait(false);
        var byAssetId = candidates.ToDictionary(candidate => candidate.AssetId, StringComparer.Ordinal);
        var decided = decisions.ToDictionary(decision => decision.Motion.AssetId, StringComparer.Ordinal);
        var statusChanges = new List<LivePhotoStatusChange>();
        foreach (var pair in existing)
        {
            if (pair.StillAssetId is null || pair.MotionAssetId is null)
            {
                continue;
            }

            byAssetId.TryGetValue(pair.StillAssetId, out var still);
            byAssetId.TryGetValue(pair.MotionAssetId, out var motion);
            var stillMissing = still is null || still.IsMissing;
            var motionMissing = motion is null || motion.IsMissing;
            if (pair.Status == "Complete")
            {
                if (pair.PairingMethod == nameof(LivePhotoPairingMethod.FilenameOnly) && !stillMissing && !motionMissing
                    && !(decided.TryGetValue(pair.MotionAssetId, out var decision) && decision.Still.AssetId == pair.StillAssetId)
                    && !decided.Values.Any(other => other.Still.AssetId == pair.StillAssetId))
                {
                    // T106: paired by name when the folder was added, and the Apple metadata does not make them one Live
                    // Photo: the movie is shown again as the video it is. (A pair the evidence gives another photo or movie
                    // is replaced when the decisions are applied.)
                    statusChanges.Add(new LivePhotoStatusChange(pair.Id, "Rejected", "ProvisionalNotConfirmed", "Paired by name only; the Apple metadata does not confirm it."));
                }
                else if (motionMissing && !stillMissing)
                {
                    // The movie is gone: the photo stays a normal photo (no LIVE badge) until the movie returns.
                    statusChanges.Add(new LivePhotoStatusChange(pair.Id, "IncompleteStillOnly", "MotionMissing", "The Live Photo movie is missing on disk."));
                }
                else if (stillMissing && !motionMissing)
                {
                    // The photo is gone: the movie is shown as the plain video it is, never as a Live Photo without a photo.
                    statusChanges.Add(new LivePhotoStatusChange(pair.Id, "IncompleteMotionOnly", "StillMissing", "The Live Photo photo is missing on disk."));
                }
                else if (!stillMissing && !motionMissing && still is not null && motion is not null
                    && LivePhotoMatcher.Evaluate(stillFacts.GetValueOrDefault(still.AssetId) ?? ToFacts(still, evidence.GetValueOrDefault(still.AssetId)), ToFacts(motion, evidence.GetValueOrDefault(motion.AssetId))).Level == LivePhotoMatchLevel.Rejected
                    && evidence.GetValueOrDefault(still.AssetId)?.ContentIdentifier is not null
                    && evidence.GetValueOrDefault(motion.AssetId)?.ContentIdentifier is not null)
                {
                    // Only conflicting Apple identifiers undo an existing pair; missing evidence never does.
                    statusChanges.Add(new LivePhotoStatusChange(pair.Id, "Rejected", "IdentifierMismatch", "Apple content identifiers of the two files differ."));
                }
            }
            else if (pair.Status is "IncompleteStillOnly" or "IncompleteMotionOnly" && !stillMissing && !motionMissing && !decided.ContainsKey(pair.MotionAssetId))
            {
                // Both files are back; re-complete unless the evidence now points elsewhere.
                decisions.Add((still!, motion!, new LivePhotoMatch(LivePhotoMatchLevel.Fallback, "Both resources of a known pair are back.")));
            }
        }

        var linkDecisions = decisions
            .Select(decision => new LivePhotoLinkDecision(
                decision.Still.AssetId,
                decision.Motion.AssetId,
                decision.Match.Level == LivePhotoMatchLevel.Strong ? nameof(LivePhotoPairingMethod.ContentIdentifier) : nameof(LivePhotoPairingMethod.FilenameAndTimestamp),
                decision.Match.Level == LivePhotoMatchLevel.Strong ? 98 : 85,
                evidence.GetValueOrDefault(decision.Motion.AssetId)?.ContentIdentifier ?? evidence.GetValueOrDefault(decision.Still.AssetId)?.ContentIdentifier))
            .ToList();

        LivePhotoLinkApplyResult applied = new(0, 0, 0, 0, 0, 0, 0);
        if (statusChanges.Count > 0 || linkDecisions.Count > 0)
        {
            await writeGate(
                    async () => applied = await store.ApplyAsync(statusChanges, linkDecisions, cancellationToken).ConfigureAwait(false),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        var result = new LivePhotoLinkResult(
            EvidenceRead: evidenceRead,
            StrongMatches: decisions.Count(decision => decision.Match.Level == LivePhotoMatchLevel.Strong),
            FallbackMatches: decisions.Count(decision => decision.Match.Level == LivePhotoMatchLevel.Fallback),
            Ambiguous: ambiguous.Count,
            PairsCompleted: applied.PairsCompleted,
            PairsDemoted: applied.PairsDemoted,
            FavoritesMoved: applied.FavoritesMoved,
            AlbumMembershipsMoved: applied.AlbumMembershipsMoved,
            MotionsRestoredFromTrash: applied.MotionsRestoredFromTrash,
            MotionsMovedToTrash: applied.MotionsMovedToTrash,
            AmbiguousReasons: ambiguous,
            MediaTypesCorrected: mediaTypesCorrected);

        if (result.HasCatalogChanges || result.Ambiguous > 0)
        {
            await WriteDiagnosticAsync(paths, result, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    private static (LivePhotoCandidateRow Still, LivePhotoMatch Match)? Choose(
        LivePhotoCandidateRow motion,
        List<(LivePhotoCandidateRow Still, LivePhotoMatch Match)> evaluated,
        out string? reason)
    {
        reason = null;
        var strong = evaluated.Where(item => item.Match.Level == LivePhotoMatchLevel.Strong).ToList();
        if (strong.Count > 0)
        {
            if (strong.Count == 1)
            {
                return strong[0];
            }

            // The same photo stored twice (a copy import next to an indexed folder): prefer the copy in the movie's
            // folder, then the one with the movie's name.
            var sameFolder = strong.Where(item => SameFolder(item.Still, motion)).ToList();
            if (sameFolder.Count == 1)
            {
                return sameFolder[0];
            }

            var sameName = (sameFolder.Count > 0 ? sameFolder : strong).Where(item => SameStem(item.Still, motion)).ToList();
            if (sameName.Count == 1)
            {
                return sameName[0];
            }

            reason = $"{strong.Count} photos share its Apple identifier.";
            return null;
        }

        var fallback = evaluated.Where(item => item.Match.Level == LivePhotoMatchLevel.Fallback).ToList();
        var rejected = evaluated.Where(item => item.Match.Level == LivePhotoMatchLevel.Rejected).ToList();
        if (fallback.Count == 1 && rejected.Count == 0)
        {
            return fallback[0];
        }

        if (fallback.Count > 1)
        {
            reason = $"{fallback.Count} photos with its name qualify.";
        }
        else if (rejected.Count > 0)
        {
            reason = rejected[0].Match.Reason;
        }

        return null;
    }

    /// <summary>A photo with a still's extension (".JPG", ".HEIC"): the photo of a Live Photo, if any.</summary>
    private static bool IsStill(LivePhotoCandidateRow candidate)
        => StillExtensions.Contains(candidate.Extension) && !IsVideoRow(candidate);

    /// <summary>
    /// A movie that may be a Live Photo's: a ".MOV" that is no image, or (T130) a file with a still's extension that the
    /// catalog knows as a video by its content.
    /// </summary>
    private static bool IsMotion(LivePhotoCandidateRow candidate)
        => (candidate.Extension.Equals(".mov", StringComparison.OrdinalIgnoreCase) && !string.Equals(candidate.MediaType, nameof(MediaType.Photo), StringComparison.Ordinal))
            || (StillExtensions.Contains(candidate.Extension) && IsVideoRow(candidate));

    private static bool IsVideoRow(LivePhotoCandidateRow candidate)
        => string.Equals(candidate.MediaType, nameof(MediaType.Video), StringComparison.Ordinal)
            || string.Equals(candidate.MediaType, nameof(MediaType.LivePhotoMotion), StringComparison.Ordinal);

    private static string? EvidenceFingerprint(LivePhotoCandidateRow candidate, string? fileFingerprint)
        => fileFingerprint is null || IsStill(candidate) ? fileFingerprint : MotionEvidenceVersion + fileFingerprint;

    private static LivePhotoEvidenceRow ReadEvidence(LivePhotoCandidateRow candidate, string fingerprint)
    {
        try
        {
            return ReadEvidenceCore(candidate, fingerprint);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // One unreadable file keeps no evidence (and so is never paired); the pass goes on with every other file.
            // Before T87 one such file stopped the whole pass, for good.
            var role = IsStill(candidate) ? "Still" : "Motion";
            return new LivePhotoEvidenceRow(candidate.AssetId, fingerprint, role, null, false, null, null, null, null, null, null, null, ex.GetType().Name);
        }
    }

    private static LivePhotoEvidenceRow ReadEvidenceCore(LivePhotoCandidateRow candidate, string fingerprint)
        => IsStill(candidate)
            ? StillRow(candidate.AssetId, fingerprint, AppleLivePhotoMetadataReader.ReadStill(candidate.AbsolutePath!))
            : MotionRow(candidate.AssetId, fingerprint, AppleLivePhotoMetadataReader.ReadMotion(candidate.AbsolutePath!));

    /// <summary>
    /// T96: the evidence the import pass read from the bytes it already holds (a photo's whole file, a movie's header),
    /// stored so this pass finds it current and does not open the file again. Null for a file this pass never reads.
    /// </summary>
    /// <param name="fileFingerprint">The file's fingerprint (<see cref="ThumbnailCacheLayout.TryFingerprint"/>).</param>
    public static LivePhotoEvidenceRow? EvidenceFromImportPass(
        string assetId,
        string extension,
        string? fileFingerprint,
        Func<StillLivePhotoEvidence> readStill,
        Func<MotionLivePhotoEvidence> readMotion)
    {
        var normalized = extension.StartsWith('.') ? extension : "." + extension;
        var isStill = StillExtensions.Contains(normalized);
        if (fileFingerprint is null || (!isStill && !normalized.Equals(".mov", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var fingerprint = isStill ? fileFingerprint : MotionEvidenceVersion + fileFingerprint;
        return isStill ? StillRow(assetId, fingerprint, readStill()) : MotionRow(assetId, fingerprint, readMotion());
    }

    private static LivePhotoEvidenceRow StillRow(string assetId, string fingerprint, StillLivePhotoEvidence still)
        => new(
            assetId, fingerprint, "Still", still.ContentIdentifier, false, still.CaptureLocal,
            still.CaptureOffset is { } offset ? (int)offset.TotalMinutes : null, null, null, null, still.Make, still.Model, still.ReadError);

    private static LivePhotoEvidenceRow MotionRow(string assetId, string fingerprint, MotionLivePhotoEvidence motion)
        => new(
            assetId, fingerprint, "Motion", motion.ContentIdentifier, motion.LooksLikeLivePhotoMotion, null, null,
            motion.CreationDate, motion.CreationDateUtcFromHeader, motion.DurationMs, motion.Make, motion.Model, motion.ReadError);

    private static LivePhotoFileFacts ToFacts(LivePhotoCandidateRow candidate, LivePhotoEvidenceRow? evidence)
    {
        var directory = candidate.AbsolutePath is null ? "" : Path.GetDirectoryName(candidate.AbsolutePath) ?? "";
        if (evidence is null)
        {
            return new LivePhotoFileFacts(candidate.AssetId, directory, candidate.FileName);
        }

        return evidence.Role == "Still"
            ? new LivePhotoFileFacts(candidate.AssetId, directory, candidate.FileName, Still: new StillLivePhotoEvidence(
                evidence.ContentIdentifier, evidence.Make, evidence.Model, evidence.CaptureLocal,
                evidence.CaptureOffsetMinutes is { } minutes ? TimeSpan.FromMinutes(minutes) : null, [], evidence.ReadError))
            : new LivePhotoFileFacts(candidate.AssetId, directory, candidate.FileName, Motion: new MotionLivePhotoEvidence(
                evidence.ContentIdentifier, evidence.HasMotionMarkers, false, evidence.Make, evidence.Model, evidence.CreationDate,
                evidence.HeaderCreationUtc, evidence.DurationMs, [], evidence.ReadError));
    }

    // Names are compared by the catalog's original file name: copy imports rename files on disk
    // (20260927_import_<id>.jpg), in-place folders keep the name on disk as the original name.
    private static string FolderStem(LivePhotoCandidateRow candidate)
        => (candidate.AbsolutePath is null ? "" : Path.GetDirectoryName(candidate.AbsolutePath)) + "|" + Path.GetFileNameWithoutExtension(candidate.FileName);

    private static bool SameFolder(LivePhotoCandidateRow left, LivePhotoCandidateRow right)
        => string.Equals(Path.GetDirectoryName(left.AbsolutePath), Path.GetDirectoryName(right.AbsolutePath), StringComparison.OrdinalIgnoreCase);

    private static bool SameStem(LivePhotoCandidateRow left, LivePhotoCandidateRow right)
        => string.Equals(Path.GetFileNameWithoutExtension(left.FileName), Path.GetFileNameWithoutExtension(right.FileName), StringComparison.OrdinalIgnoreCase);

    private static async Task WriteDiagnosticAsync(LibraryPaths paths, LivePhotoLinkResult result, CancellationToken cancellationToken)
    {
        var writer = new DiagnosticEventWriter(new DiagnosticEventRepository(paths).AddAsync);
        await writer.InfoAsync(
                DiagnosticModules.Import,
                DiagnosticEventCodes.LivePhotoPairingCompleted,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Live Photo linking: {result.PairsCompleted} paired ({result.StrongMatches} by Apple identifier, {result.FallbackMatches} by name and capture time), {result.PairsDemoted} updated, {result.Ambiguous} ambiguous kept separate; moved {result.FavoritesMoved} favorites and {result.AlbumMembershipsMoved} album entries to the photo, restored {result.MotionsRestoredFromTrash} movies from Trash, moved {result.MotionsMovedToTrash} to Trash with their photo; {result.MediaTypesCorrected} videos that are images became photos."),
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        foreach (var reason in result.AmbiguousReasons.Take(50))
        {
            await writer.WarningAsync(DiagnosticModules.Import, DiagnosticEventCodes.LivePhotoPairConflict, $"Live Photo kept separate: {reason}", cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
    }
}
