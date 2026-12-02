using PearlPhotos.Core;
using PearlPhotos.Storage;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Import;

public sealed record SafeRepairOutcome(SafeRepairKind Kind, int Changed, string Summary, string? Error = null)
{
    public bool Succeeded => Error is null;
}

public sealed record SafeRepairResult(IReadOnlyList<SafeRepairOutcome> Outcomes)
{
    public bool Succeeded => Outcomes.All(outcome => outcome.Succeeded);
}

/// <summary>
/// Applies only the repairs a health report offers, and each of them touches nothing but Pearl's own derived or
/// temporary data: thumbnail state and files inside <c>Cache/Thumbnails</c>, job rows, leftover temporary import copies
/// inside <c>Staging</c>, unfinished backup temp files inside <c>Backups</c>, and empty Trash records. An original is never
/// deleted, moved, renamed or rewritten; a catalog asset is never removed because its file is missing; Live Photo pairs
/// and user metadata are never changed. Every target is re-computed at apply time (a report can be stale), and each
/// action runs inside the write gate (<see cref="WithLibraryWriteLock"/> takes the library write lock per action).
/// </summary>
public sealed class SafeRepairService
{
    /// <summary>A backup still being written is younger than this; only older temp files count as abandoned.</summary>
    public static readonly TimeSpan StaleBackupTempAge = TimeSpan.FromMinutes(10);

    private readonly Func<Func<Task>, CancellationToken, Task> writeGate;
    private readonly Func<LibraryPaths, string, CancellationToken, Task<int>>? reconcileFolder;

    /// <param name="writeGate">Wraps each repair. Null runs it directly (the caller already holds the write lock).</param>
    /// <param name="reconcileFolder">
    /// Runs a read-only reconciliation of one indexed folder. Null uses <see cref="LibraryRootReconciler"/> directly;
    /// the desktop passes its folder monitor instead.
    /// </param>
    public SafeRepairService(
        Func<Func<Task>, CancellationToken, Task>? writeGate = null,
        Func<LibraryPaths, string, CancellationToken, Task<int>>? reconcileFolder = null)
    {
        this.writeGate = writeGate ?? DefaultWriteGate;
        this.reconcileFolder = reconcileFolder;
    }

    /// <summary>What "Repair safe issues" would do, taken from the report. Shown to the user before anything runs.</summary>
    public static IReadOnlyList<SafeRepairAction> Plan(LibraryHealthReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report.SafeActions.Where(action => action.Count > 0).ToList();
    }

    public async Task<SafeRepairResult> ApplyAsync(
        LibraryPaths paths,
        IReadOnlyCollection<SafeRepairKind> kinds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(kinds);
        var outcomes = new List<SafeRepairOutcome>();
        foreach (var kind in kinds.Distinct().OrderBy(kind => kind))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var changed = 0;
            try
            {
                if (kind == SafeRepairKind.RunLibraryFolderReconciliation)
                {
                    // The reconciler takes the write lock per batch itself; holding it here would block its writes.
                    changed = await ReconcileFoldersAsync(paths, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await writeGate(async () => changed = await ApplyOneAsync(paths, kind, cancellationToken).ConfigureAwait(false), cancellationToken)
                        .ConfigureAwait(false);
                }

                outcomes.Add(new SafeRepairOutcome(kind, changed, Describe(kind, changed)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException or TimeoutException)
            {
                outcomes.Add(new SafeRepairOutcome(kind, changed, Describe(kind, changed), StorageErrors.Describe(ex)));
            }
        }

        return new SafeRepairResult(outcomes);
    }

    private async Task<int> ApplyOneAsync(LibraryPaths paths, SafeRepairKind kind, CancellationToken cancellationToken)
    {
        var queries = new CatalogHealthQueries(paths);
        return kind switch
        {
            SafeRepairKind.RequeueThumbnails => await RequeueThumbnailsAsync(paths, queries, cancellationToken).ConfigureAwait(false),
            SafeRepairKind.RemoveOrphanThumbnails => await RemoveOrphanThumbnailsAsync(paths, queries, cancellationToken).ConfigureAwait(false),
            SafeRepairKind.ResetDeadJobs => await queries.ResetRunningJobsAsync(CatalogHealthQueries.StaleRunningJobAge, cancellationToken).ConfigureAwait(false),
            SafeRepairKind.QueueMissingMetadata => await queries.QueueMissingMetadataAsync(LibraryHealthReportService.MissingMetadataBatch, cancellationToken).ConfigureAwait(false),
            SafeRepairKind.CleanPearlStaging => await new StagingRecoveryService().CleanSafeAsync(paths, cancellationToken).ConfigureAwait(false),
            SafeRepairKind.RemoveStaleBackupTemporaryFiles => new CatalogBackupService().CleanStaleTemporaryFiles(paths, StaleBackupTempAge),
            SafeRepairKind.RemoveOrphanTrashRecords => await queries.RemoveOrphanTrashRecordsAsync(cancellationToken).ConfigureAwait(false),
            _ => 0
        };
    }

    private static async Task<int> RequeueThumbnailsAsync(LibraryPaths paths, CatalogHealthQueries queries, CancellationToken cancellationToken)
    {
        var changed = await new ThumbnailStateStore(paths).RecoverInterruptedAsync(cancellationToken).ConfigureAwait(false);
        var broken = new List<string>();
        foreach (var row in await queries.ListCompletedThumbnailsAsync(sample: null, cancellationToken).ConfigureAwait(false))
        {
            foreach (var relative in new[] { row.SmallPath, row.MediumPath }.OfType<string>())
            {
                var file = LibraryHealthReportService.ThumbnailFile(paths, relative);
                if (file is null || !file.Exists || !LibraryHealthReportService.LooksLikeJpeg(file))
                {
                    broken.Add(row.AssetId);
                    break;
                }
            }
        }

        return changed + await queries.RequeueThumbnailsAsync(broken, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> RemoveOrphanThumbnailsAsync(LibraryPaths paths, CatalogHealthQueries queries, CancellationToken cancellationToken)
    {
        var referenced = await queries.ListReferencedThumbnailPathsAsync(cancellationToken).ConfigureAwait(false);
        var cacheRoot = Path.GetFullPath(paths.ThumbnailCache).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var removed = 0;
        foreach (var path in LibraryHealthReportService.FindOrphanThumbnails(paths, referenced))
        {
            var full = Path.GetFullPath(path);
            // Belt and braces: only a regular file inside Cache/Thumbnails named like Pearl's thumbnails is ever removed.
            if (!full.StartsWith(cacheRoot, StringComparison.OrdinalIgnoreCase)
                || !LibraryHealthReportService.IsPearlThumbnailName(Path.GetFileName(full)))
            {
                continue;
            }

            var info = new FileInfo(full);
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget is not null)
            {
                continue;
            }

            try
            {
                info.Delete();
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return removed;
    }

    private async Task<int> ReconcileFoldersAsync(LibraryPaths paths, CancellationToken cancellationToken)
    {
        var folders = (await new CatalogHealthQueries(paths).ListRootsAsync(cancellationToken).ConfigureAwait(false))
            .Where(root => root.Kind != LibraryFolderKind.InternalOriginals)
            .ToList();
        var passes = 0;
        foreach (var folder in folders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reconcileFolder is not null)
            {
                passes += await reconcileFolder(paths, folder.Id, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await new LibraryRootReconciler(writeGate: writeGate).ReconcileAsync(paths, folder.Id, cancellationToken: cancellationToken).ConfigureAwait(false);
                passes++;
            }
        }

        return passes;
    }

    private static string Describe(SafeRepairKind kind, int changed) => kind switch
    {
        SafeRepairKind.RequeueThumbnails => PearlText.Plural(Strings.Health_RepairedThumbnails, changed),
        SafeRepairKind.RemoveOrphanThumbnails => PearlText.Plural(Strings.Health_RepairedOrphanThumbnails, changed),
        SafeRepairKind.ResetDeadJobs => PearlText.Plural(Strings.Health_RepairedJobs, changed),
        SafeRepairKind.QueueMissingMetadata => PearlText.Plural(Strings.Health_RepairedDetails, changed),
        SafeRepairKind.CleanPearlStaging => PearlText.Plural(Strings.Health_RepairedStaging, changed),
        SafeRepairKind.RemoveStaleBackupTemporaryFiles => PearlText.Plural(Strings.Health_RepairedBackupTemps, changed),
        SafeRepairKind.RemoveOrphanTrashRecords => PearlText.Plural(Strings.Health_RepairedTrashRecords, changed),
        SafeRepairKind.RunLibraryFolderReconciliation => PearlText.Plural(Strings.Health_RepairedFolders, changed),
        _ => PearlText.Plural(Strings.Health_RepairedOther, changed)
    };

    private static Task DefaultWriteGate(Func<Task> action, CancellationToken cancellationToken) => action();

    /// <summary>A service whose repairs each run under the library write lock of <paramref name="paths"/>.</summary>
    public static SafeRepairService WithLibraryWriteLock(LibraryPaths paths, string owner)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return new SafeRepairService(async (action, cancellationToken) =>
        {
            await using var handle = await new LibraryLockService()
                .AcquireAsync(
                    paths,
                    LibraryLockMode.Write,
                    LibraryLockOptions.Default(LibraryLockMode.Write) with { Owner = owner, Timeout = TimeSpan.FromSeconds(10), AllowWait = true },
                    cancellationToken)
                .ConfigureAwait(false);
            await action().ConfigureAwait(false);
        });
    }
}
