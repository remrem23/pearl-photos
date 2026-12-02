using System.IO.Enumeration;
using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Import;

public sealed record LibraryRootReconcileProgress(
    string FolderId,
    string FolderName,
    int FilesSeen,
    int Added,
    int Changed,
    int Missing,
    int Renamed,
    int Restored,
    bool IsCompleted,
    IReadOnlyList<string>? RecentFiles = null);

public sealed record LibraryRootReconcileResult(
    string FolderId,
    bool IsAvailable,
    int FilesSeen,
    int UnsupportedFiles,
    int Added,
    int Changed,
    int Missing,
    int Renamed,
    int Restored,
    int PresentAssets,
    TimeSpan Duration)
{
    public bool HasCatalogChanges => Added + Changed + Missing + Renamed + Restored > 0;

    /// <summary>
    /// T121: the files that are not photos or videos, by kind: the extension in lower case with its dot (".xmp", ".aae"),
    /// <see cref="NoExtension"/> for a file without one, <see cref="DvdMenu"/> for a DVD's menus. Adds up to
    /// <see cref="UnsupportedFiles"/>.
    /// </summary>
    public IReadOnlyDictionary<string, int> SkippedByType { get; init; } = new Dictionary<string, int>();

    /// <summary>The kind of a skipped file without an extension.</summary>
    public const string NoExtension = "";

    /// <summary>The kind of a DVD's menus (VIDEO_TS.VOB, VTS_NN_0.VOB beside their IFO), skipped since T92.</summary>
    public const string DvdMenu = "dvd-menu";
}

/// <summary>
/// Brings the catalog of one indexed-in-place library root in line with the files on disk.
/// Reads the source folder only: originals are never copied, moved, renamed or modified.
/// A root that cannot be reached is marked unavailable and its catalog records are kept.
/// </summary>
public sealed class LibraryRootReconciler
{
    private const int BatchSize = 400;

    /// <summary>
    /// New files are written while the walk goes on (T94): at most this many per transaction, or what the walk found in
    /// <see cref="StreamInterval"/>, so the grid shows them within moments and no write holds the catalog long.
    /// </summary>
    private const int StreamBatchSize = 2_000;

    private static readonly TimeSpan StreamInterval = TimeSpan.FromMilliseconds(250);

    public const string EmptyFolderError = "Library folder is empty; it may be disconnected. Catalog items were kept.";

    private readonly ISupportedMediaTypePolicy mediaTypePolicy;
    private readonly Func<Func<Task>, CancellationToken, Task> writeGate;

    /// <param name="writeGate">
    /// Wraps each catalog write (for example in the library write lock). Scanning the disk happens outside it,
    /// so a long scan never blocks other writers for more than one batch.
    /// </param>
    public LibraryRootReconciler(
        ISupportedMediaTypePolicy? mediaTypePolicy = null,
        Func<Func<Task>, CancellationToken, Task>? writeGate = null)
    {
        this.mediaTypePolicy = mediaTypePolicy ?? new SupportedMediaTypePolicy();
        this.writeGate = writeGate ?? ((write, _) => write());
    }

    /// <param name="scopeRelativeDirectories">
    /// Limit the pass to these folders (relative to the root, recursive). Null reconciles the whole root.
    /// </param>
    public async Task<LibraryRootReconcileResult> ReconcileAsync(
        LibraryPaths paths,
        string folderId,
        IReadOnlyCollection<string>? scopeRelativeDirectories = null,
        IProgress<LibraryRootReconcileProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var started = DateTimeOffset.UtcNow;
        var folderRepository = new LibraryFolderRepository(paths);
        var folder = await folderRepository.GetByIdAsync(folderId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Library folder was not found: {folderId}");
        if (folder.Kind == LibraryFolderKind.InternalOriginals)
        {
            throw new InvalidOperationException("Internal Originals are maintained by imports and are not reconciled.");
        }

        if (!folder.IsActive)
        {
            throw new InvalidOperationException($"Library folder is removed from the catalog: {folder.DisplayName}");
        }

        var root = AssetOriginalPathResolver.ResolveStorageRoot(paths, folder.RootPath);
        if (!Directory.Exists(root))
        {
            await writeGate(
                    () => folderRepository.UpdateReconciliationStateAsync(
                        folder.Id,
                        LibraryFolderAvailability.Unavailable,
                        reconciledAtUtc: null,
                        fileCount: null,
                        lastError: "Library folder unavailable",
                        cancellationToken),
                    cancellationToken)
                .ConfigureAwait(false);
            progress?.Report(new LibraryRootReconcileProgress(folder.Id, folder.DisplayName, 0, 0, 0, 0, 0, 0, IsCompleted: true));
            return new LibraryRootReconcileResult(folder.Id, false, 0, 0, 0, 0, 0, 0, 0, folder.FileCount, DateTimeOffset.UtcNow - started);
        }

        var store = new LibraryRootIndexStore(paths);
        var existing = await store.LoadFolderAssetsAsync(folder.Id, cancellationToken).ConfigureAwait(false);
        if (scopeRelativeDirectories is null
            && existing.Any(row => row.SourceState != AssetSourceState.Missing && !row.IsDeleted)
            && IsEmptyDirectory(root))
        {
            // An empty folder where the catalog knows files is far more likely a disconnected drive, an unmounted share
            // or a re-created folder than the user deleting everything. Nothing is marked missing; the folder is
            // reported unavailable until its files come back.
            await writeGate(
                    () => folderRepository.UpdateReconciliationStateAsync(
                        folder.Id,
                        LibraryFolderAvailability.Unavailable,
                        reconciledAtUtc: null,
                        fileCount: null,
                        lastError: EmptyFolderError,
                        cancellationToken),
                    cancellationToken)
                .ConfigureAwait(false);
            progress?.Report(new LibraryRootReconcileProgress(folder.Id, folder.DisplayName, 0, 0, 0, 0, 0, 0, IsCompleted: true));
            return new LibraryRootReconcileResult(folder.Id, false, 0, 0, 0, 0, 0, 0, 0, folder.FileCount, DateTimeOffset.UtcNow - started);
        }

        var existingByKey = new Dictionary<string, IndexedAssetRow>(StringComparer.Ordinal);
        foreach (var row in existing)
        {
            existingByKey.TryAdd(row.RelativeKey, row);
        }

        // Files the user deleted permanently stay on disk; their rows keep them out of the catalog while unchanged.
        var tombstones = await store.LoadPermanentlyDeletedAsync(folder.Id, cancellationToken).ConfigureAwait(false);
        var tombstonesByKey = tombstones.ToLookup(row => row.RelativeKey, StringComparer.Ordinal);

        // T94: a new file is written while the walk goes on, unless it could still turn out to be a known file under a
        // new path: a rename or move (MatchRenames), a permanently deleted file that moved (MatchMovedTombstones) or the
        // real path of a link alias (MergeLinkedAliasesAsync). All three need the size of a row of this folder, and which
        // rows vanished is known only at the end, so a file of such a size waits for the end as before. On the first add
        // of a folder there are no rows, and every file is written as it is found.
        var heldSizes = new HashSet<long>();
        foreach (var row in existing.Concat(tombstones))
        {
            heldSizes.Add(row.FileSize);
            if (row.SourceSize is { } sourceSize)
            {
                heldSizes.Add(sourceSize);
            }
        }

        var scopes = NormalizeScopes(scopeRelativeDirectories);
        // T135 (D40): the person's folders may be inside the library's folder; only Pearl's own folders are skipped.
        var serviceFolders = LibraryServiceFolders.FullPaths(paths);
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var newFiles = new List<IndexedFileFacts>();
        var changes = new LibraryRootChangeSet();
        var counters = new Counters();

        async Task FlushAsync(bool force)
        {
            if (changes.Count == 0 || (!force && changes.Count < BatchSize))
            {
                return;
            }

            await WriteAsync().ConfigureAwait(false);
        }

        // While new files arrive: every 250 ms or 2,000 files, whichever comes first.
        var lastWrite = Environment.TickCount64;
        async Task StreamAsync()
        {
            if (changes.Count < StreamBatchSize && Environment.TickCount64 - lastWrite < StreamInterval.TotalMilliseconds)
            {
                return;
            }

            await WriteAsync().ConfigureAwait(false);
        }

        async Task WriteAsync()
        {
            var batch = changes;
            await writeGate(() => store.ApplyAsync(folder.Id, batch, DateTimeOffset.UtcNow, cancellationToken), cancellationToken).ConfigureAwait(false);
            counters.Add(changes);
            changes = new LibraryRootChangeSet();
            lastWrite = Environment.TickCount64;
            progress?.Report(counters.ToProgress(folder, isCompleted: false));
        }

        foreach (var scopeDirectory in ResolveScopeDirectories(root, scopes))
        {
            foreach (var listed in EnumerateMediaFiles(scopeDirectory, folder.IsRecursive, serviceFolders))
            {
                cancellationToken.ThrowIfCancellationRequested();
                counters.FilesSeen++;
                var file = listed.Path;
                var name = Path.GetFileName(file);
                if (!mediaTypePolicy.IsSupported(name) || DvdMenuFiles.IsMenu(file))
                {
                    counters.Skip(mediaTypePolicy.IsSupported(name) ? LibraryRootReconcileResult.DvdMenu : Path.GetExtension(name).ToLowerInvariant());
                    continue;
                }

                // Size and time come from the folder listing itself (T94): one request per file less, a seek each on a
                // cold hard disk. An empty size is asked of the file, in case the listing lags behind it.
                var (size, mtimeTicks) = (listed.Size, listed.MtimeTicks);
                if (size == 0)
                {
                    try
                    {
                        var info = new FileInfo(file);
                        if (!info.Exists)
                        {
                            continue;
                        }

                        (size, mtimeTicks) = (info.Length, info.LastWriteTimeUtc.Ticks);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        continue;
                    }
                }

                var relative = LibraryPathKeys.ToStoredRelative(Path.GetRelativePath(root, file));
                var key = LibraryPathKeys.RelativeKey(relative);
                if (!seenKeys.Add(key))
                {
                    continue;
                }

                // The type comes from the extension and no file is opened (T94): an image saved as ".MOV" is found by
                // the details pass, which reads the file anyway, and becomes a photo there.
                var facts = new IndexedFileFacts(
                    relative,
                    name,
                    Path.GetExtension(name),
                    mediaTypePolicy.GetMediaTypeGuess(name),
                    size,
                    mtimeTicks);

                if (existingByKey.TryGetValue(key, out var row))
                {
                    ClassifyExisting(row, facts, changes);
                }
                else if (!tombstonesByKey[key].Any(tombstone => IsSameFile(tombstone, facts)))
                {
                    // A path whose permanently deleted file now has other content (size or time) is a new file.
                    if (heldSizes.Contains(facts.Size))
                    {
                        newFiles.Add(facts);
                    }
                    else
                    {
                        changes.Added.Add((AssetId.New().Value, facts));
                    }
                }

                counters.Remember(file);
                if (counters.FilesSeen % 500 == 0 || counters.IsReportDue())
                {
                    progress?.Report(counters.ToProgress(folder, isCompleted: false));
                }

                if (changes.Added.Count > 0)
                {
                    await StreamAsync().ConfigureAwait(false);
                }
                else
                {
                    await FlushAsync(force: false).ConfigureAwait(false);
                }
            }
        }

        if (!Directory.Exists(root))
        {
            // The folder went away during the scan (drive unplugged, share dropped): that is not a deletion.
            await FlushAsync(force: true).ConfigureAwait(false);
            await writeGate(
                    () => folderRepository.UpdateReconciliationStateAsync(
                        folder.Id,
                        LibraryFolderAvailability.Unavailable,
                        reconciledAtUtc: null,
                        fileCount: null,
                        lastError: "Library folder unavailable",
                        cancellationToken),
                    cancellationToken)
                .ConfigureAwait(false);
            progress?.Report(counters.ToProgress(folder, isCompleted: true));
            return new LibraryRootReconcileResult(
                folder.Id, false, counters.FilesSeen, counters.Unsupported, counters.Added, counters.Changed,
                0, counters.Renamed, counters.Restored, folder.FileCount, DateTimeOffset.UtcNow - started)
            {
                SkippedByType = counters.Skipped
            };
        }

        // Anything the catalog knows inside the scanned scope but the disk no longer has.
        var vanished = existing
            .Where(row => row.SourceState == AssetSourceState.Present
                && !seenKeys.Contains(row.RelativeKey)
                && IsInScope(row.RelativeKey, scopes))
            .ToList();

        MatchRenames(vanished, newFiles, changes);
        MatchMovedTombstones(root, tombstones, seenKeys, newFiles, changes);
        await MergeLinkedAliasesAsync(paths, root, store, vanished, changes, cancellationToken).ConfigureAwait(false);

        foreach (var file in newFiles)
        {
            changes.Added.Add((AssetId.New().Value, file));
            await FlushAsync(force: false).ConfigureAwait(false);
        }

        foreach (var row in vanished)
        {
            changes.Missing.Add(row.Id);
            await FlushAsync(force: false).ConfigureAwait(false);
        }

        await FlushAsync(force: true).ConfigureAwait(false);

        if (counters.Added > 0)
        {
            // The new files go into the search index in a few batches now, not one by one during the walk (T08).
            await CatalogSearch.CatchUpAsync(paths, writeGate, cancellationToken).ConfigureAwait(false);
        }

        // New, changed, moved, missing or returning files can create or break Live Photo pairs.
        if (counters.Added + counters.Changed + counters.Missing + counters.Renamed + counters.Restored > 0)
        {
            await writeGate(
                    () => new JobRepository(paths).AddAsync(
                        new Job(
                            Id: AssetId.New().Value,
                            JobType: JobTypes.PairLivePhoto,
                            Status: JobStatus.Pending,
                            CreatedAtUtc: DateTimeOffset.UtcNow,
                            UpdatedAtUtc: DateTimeOffset.UtcNow,
                            Priority: 5),
                        cancellationToken),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        var present = await store.CountPresentAsync(folder.Id, cancellationToken).ConfigureAwait(false);
        await writeGate(
                () => folderRepository.UpdateReconciliationStateAsync(
                    folder.Id,
                    LibraryFolderAvailability.Available,
                    DateTimeOffset.UtcNow,
                    present,
                    lastError: null,
                    cancellationToken),
                cancellationToken)
            .ConfigureAwait(false);
        progress?.Report(counters.ToProgress(folder, isCompleted: true));

        return new LibraryRootReconcileResult(
            folder.Id,
            IsAvailable: true,
            counters.FilesSeen,
            counters.Unsupported,
            counters.Added,
            counters.Changed,
            counters.Missing,
            counters.Renamed,
            counters.Restored,
            present,
            DateTimeOffset.UtcNow - started)
        {
            SkippedByType = counters.Skipped
        };
    }

    private static void ClassifyExisting(IndexedAssetRow row, IndexedFileFacts facts, LibraryRootChangeSet changes)
    {
        if (row.SourceSize is null || row.SourceMtimeTicks is null)
        {
            // Rows indexed by older builds have no fingerprint yet; record it without regenerating anything.
            changes.FingerprintBackfill.Add((row.Id, facts));
            if (row.SourceState == AssetSourceState.Missing)
            {
                changes.Restored.Add((row.Id, facts));
            }

            return;
        }

        var contentChanged = row.SourceSize != facts.Size || row.SourceMtimeTicks != facts.MtimeTicks;
        if (contentChanged)
        {
            changes.Changed.Add((row.Id, facts));
        }

        if (row.SourceState == AssetSourceState.Missing)
        {
            // Back on disk (possibly as a newer copy, in which case it is also Changed).
            changes.Restored.Add((row.Id, facts));
        }
    }

    /// <summary>
    /// A file that disappeared and a new file with the same extension, size and modification time in the
    /// same pass is treated as a rename or move inside the root, so the asset keeps its id, favorites and albums.
    /// </summary>
    private static void MatchRenames(List<IndexedAssetRow> vanished, List<IndexedFileFacts> newFiles, LibraryRootChangeSet changes)
    {
        if (vanished.Count == 0 || newFiles.Count == 0)
        {
            return;
        }

        var candidates = newFiles
            .GroupBy(file => (file.Size, file.MtimeTicks, Extension: file.Extension.ToUpperInvariant()))
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single());
        var vanishedGroups = vanished
            .Where(row => row.SourceSize is not null && row.SourceMtimeTicks is not null)
            .GroupBy(row => (Size: row.SourceSize!.Value, Mtime: row.SourceMtimeTicks!.Value, Extension: Path.GetExtension(row.RelativePath).ToUpperInvariant()))
            .Where(group => group.Count() == 1);

        foreach (var group in vanishedGroups)
        {
            var row = group.Single();
            if (!candidates.TryGetValue(group.Key, out var file))
            {
                continue;
            }

            changes.Renamed.Add((row.Id, file));
            vanished.Remove(row);
            newFiles.Remove(file);
            candidates.Remove(group.Key);
        }
    }

    /// <summary>
    /// The same file as a permanently deleted row: same size and modification time (or, for rows indexed before
    /// fingerprints existed, the same size).
    /// </summary>
    private static bool IsSameFile(IndexedAssetRow tombstone, IndexedFileFacts facts)
        => tombstone.SourceSize is { } size && tombstone.SourceMtimeTicks is { } mtime
            ? size == facts.Size && mtime == facts.MtimeTicks
            : tombstone.FileSize == facts.Size;

    /// <summary>
    /// A permanently deleted file that was renamed or moved inside the root shows up as a "new" file. It is recognised
    /// with the rule <see cref="MatchRenames"/> uses (same extension, size and modification time, one candidate only)
    /// when the deleted row's own path no longer exists on disk, checked directly so a move into another watched
    /// folder is caught too. The file stays out of the catalog and the row remembers its new path.
    /// </summary>
    private static void MatchMovedTombstones(
        string root,
        IReadOnlyList<IndexedAssetRow> tombstones,
        HashSet<string> seenKeys,
        List<IndexedFileFacts> newFiles,
        LibraryRootChangeSet changes)
    {
        if (tombstones.Count == 0 || newFiles.Count == 0)
        {
            return;
        }

        var candidates = newFiles
            .GroupBy(file => (file.Size, file.MtimeTicks, Extension: file.Extension.ToUpperInvariant()))
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single());
        foreach (var tombstone in tombstones)
        {
            if (tombstone.SourceSize is not { } size || tombstone.SourceMtimeTicks is not { } mtime)
            {
                continue;
            }

            var key = (size, mtime, Path.GetExtension(tombstone.RelativePath).ToUpperInvariant());
            if (!candidates.TryGetValue(key, out var file) || seenKeys.Contains(tombstone.RelativeKey) || OriginalStillExists(root, tombstone))
            {
                continue;
            }

            changes.TombstoneMoved.Add((tombstone.Id, file));
            newFiles.Remove(file);
            candidates.Remove(key);
        }
    }

    private static bool OriginalStillExists(string root, IndexedAssetRow row)
    {
        try
        {
            return File.Exists(AssetOriginalPathResolver.ResolveInsideDirectory(root, row.RelativePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            // Unknown: keep treating the deleted file as present, so nothing is matched to it.
            return true;
        }
    }

    /// <summary>
    /// Files under <paramref name="directory"/>. Junctions, symbolic links and volume mount points (to folders or files)
    /// are not followed: a linked folder would index the same files a second time, or bring Pearl's own folders into a
    /// user folder. Cloud-file placeholders (OneDrive) are reparse points too but not links, so they are indexed.
    /// </summary>
    private static IEnumerable<ListedFile> EnumerateMediaFiles(string directory, bool recursive, IReadOnlyList<string> serviceFolders)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = recursive,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.System | FileAttributes.Temporary,
            ReturnSpecialDirectories = false
        };

        IEnumerable<ListedFile> files;
        try
        {
            files = new FileSystemEnumerable<ListedFile>(
                directory,
                (ref FileSystemEntry entry) => new ListedFile(entry.ToFullPath(), entry.Length, entry.LastWriteTimeUtc.UtcTicks),
                options)
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory && !IsLink(ref entry),
                // Never into Pearl's own folders (Cache, Database, Originals…) when the library lives inside the root.
                ShouldRecursePredicate = (ref FileSystemEntry entry) => !IsLink(ref entry)
                    && LibraryServiceFolders.Containing(serviceFolders, entry.ToFullPath()) is null
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        using var enumerator = files.GetEnumerator();
        while (true)
        {
            ListedFile current;
            try
            {
                if (!enumerator.MoveNext())
                {
                    yield break;
                }

                current = enumerator.Current;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The folder went away mid-scan (for example a drive was unplugged); stop this directory.
                yield break;
            }

            // Never index Pearl's own folders (a scope that starts inside one, too).
            if (LibraryServiceFolders.Containing(serviceFolders, Path.GetDirectoryName(current.Path) ?? current.Path) is not null)
            {
                continue;
            }

            yield return current;
        }
    }

    /// <summary>A file as the folder listing gives it: full path, size and last write time (UTC ticks).</summary>
    private readonly record struct ListedFile(string Path, long Size, long MtimeTicks);

    /// <summary>A junction, symbolic link or mount point; when its kind cannot be read it is treated as a link (not followed).</summary>
    private static bool IsLink(ref FileSystemEntry entry)
        => (entry.Attributes & FileAttributes.ReparsePoint) != 0 && FileSystemLinks.IsLink(entry.ToFullPath()) != false;

    /// <summary>A folder below <paramref name="root"/> reached through a link (a watcher scope inside a linked folder).</summary>
    private static bool PassesThroughLink(string root, string directory)
    {
        var current = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        var top = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        while (current.Length > top.Length && current.StartsWith(top, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0 && FileSystemLinks.IsLink(current) != false)
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return true;
            }

            current = Path.GetDirectoryName(current) ?? top;
        }

        return false;
    }

    private static IReadOnlyList<string>? NormalizeScopes(IReadOnlyCollection<string>? scopes)
    {
        if (scopes is null || scopes.Count == 0)
        {
            return null;
        }

        var keys = scopes
            .Select(LibraryPathKeys.RelativeKey)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (keys.Any(key => key.Length == 0))
        {
            return null;
        }

        // Drop scopes nested inside other scopes.
        return keys
            .Where(key => !keys.Any(other => other != key && key.StartsWith(other + "/", StringComparison.Ordinal)))
            .ToList();
    }

    private static IEnumerable<string> ResolveScopeDirectories(string root, IReadOnlyList<string>? scopes)
    {
        if (scopes is null)
        {
            yield return root;
            yield break;
        }

        foreach (var scope in scopes)
        {
            var directory = AssetOriginalPathResolver.ResolveInsideDirectory(root, scope);
            if (Directory.Exists(directory) && !PassesThroughLink(root, directory))
            {
                yield return directory;
            }
        }
    }

    /// <summary>
    /// Rows indexed by older builds through a junction or symbolic link that is no longer followed: their path still
    /// works (through the link), so the file did not go away. When the same physical file (volume and file id) is in the
    /// catalog under its real path, favorites and albums move to that asset before the alias row becomes Missing. Without
    /// such an asset the alias becomes Missing like any vanished file (its favorites and albums stay on the row).
    /// </summary>
    private static async Task MergeLinkedAliasesAsync(
        LibraryPaths paths,
        string root,
        LibraryRootIndexStore store,
        List<IndexedAssetRow> vanished,
        LibraryRootChangeSet changes,
        CancellationToken cancellationToken)
    {
        var vanishedIds = vanished.Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var row in vanished.ToList())
        {
            string path;
            try
            {
                path = AssetOriginalPathResolver.ResolveInsideDirectory(root, row.RelativePath);
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            if (!File.Exists(path) || FileSystemLinks.TryGetIdentity(path) is not { } identity)
            {
                continue;
            }

            foreach (var candidate in await store.FindPresentBySizeAsync(row.FileSize, vanishedIds, cancellationToken).ConfigureAwait(false))
            {
                string candidatePath;
                try
                {
                    candidatePath = !string.IsNullOrWhiteSpace(candidate.RootPath) && !string.IsNullOrWhiteSpace(candidate.RelativePath)
                        ? AssetOriginalPathResolver.ResolveInsideDirectory(AssetOriginalPathResolver.ResolveStorageRoot(paths, candidate.RootPath), candidate.RelativePath)
                        : AssetOriginalPathResolver.ResolveInsideDirectory(paths.Root, candidate.LibraryPath);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    continue;
                }

                if (FileSystemLinks.TryGetIdentity(candidatePath) is { } candidateIdentity && FileIdentity.SameFile(candidateIdentity, identity))
                {
                    changes.AliasMerged.Add((row.Id, candidate.Id));
                    vanished.Remove(row);
                    break;
                }
            }
        }
    }

    private static bool IsInScope(string relativeKey, IReadOnlyList<string>? scopes)
        => scopes is null || scopes.Any(scope => relativeKey.StartsWith(scope + "/", StringComparison.Ordinal));

    private sealed class Counters
    {
        public int FilesSeen;
        public int Unsupported;
        public readonly Dictionary<string, int> Skipped = new(StringComparer.Ordinal);

        public void Skip(string kind)
        {
            Unsupported++;
            Skipped[kind] = Skipped.GetValueOrDefault(kind) + 1;
        }
        public int Added;
        public int Changed;
        public int Missing;
        public int Renamed;
        public int Restored;
        private readonly Queue<string> recentFiles = new();
        private long lastReportTicks = Environment.TickCount64;

        /// <summary>The last few supported files seen (paths only; nothing is read for them).</summary>
        public void Remember(string path)
        {
            recentFiles.Enqueue(path);
            if (recentFiles.Count > 8)
            {
                recentFiles.Dequeue();
            }
        }

        /// <summary>True every quarter of a second: progress then follows the scan on folders of any size.</summary>
        public bool IsReportDue()
        {
            var now = Environment.TickCount64;
            if (now - lastReportTicks < 250)
            {
                return false;
            }

            lastReportTicks = now;
            return true;
        }

        public void Add(LibraryRootChangeSet changes)
        {
            Added += changes.Added.Count;
            Changed += changes.Changed.Count;
            Missing += changes.Missing.Count + changes.AliasMerged.Count;
            Renamed += changes.Renamed.Count;
            Restored += changes.Restored.Count;
        }

        public LibraryRootReconcileProgress ToProgress(LibraryFolder folder, bool isCompleted)
            => new(folder.Id, folder.DisplayName, FilesSeen, Added, Changed, Missing, Renamed, Restored, isCompleted, recentFiles.ToArray());
    }

    private static bool IsEmptyDirectory(string path)
    {
        try
        {
            return !Directory.EnumerateFileSystemEntries(path).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
