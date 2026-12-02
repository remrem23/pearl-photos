using System.Diagnostics;
using PearlPhotos.Core;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Import;

public sealed record LibraryHealthOptions(HealthCheckDepth Depth, bool VerifyManagedOriginalHashes = false, int QuickThumbnailSample = 200)
{
    public static LibraryHealthOptions Quick { get; } = new(HealthCheckDepth.Quick);

    public static LibraryHealthOptions Deep { get; } = new(HealthCheckDepth.Deep);
}

/// <summary>
/// One Library Health report across Database, Library folders, Managed originals, Staging, Thumbnail cache,
/// Live Photos, Background work, Trash, Backups and Storage. It only reads: originals are opened only for the optional
/// hash verification of managed originals in a deep check. Repairs are separate (<see cref="SafeRepairService"/>).
/// </summary>
public sealed class LibraryHealthReportService
{
    public const string DatabaseKey = "database";
    public const string FoldersKey = "folders";
    public const string ManagedKey = "managed";
    public const string StagingKey = "staging";
    public const string CacheKey = "cache";
    public const string LivePhotosKey = "livephotos";
    public const string BackgroundKey = "background";
    public const string TrashKey = "trash";
    public const string BackupsKey = "backups";
    public const string StorageKey = "storage";

    public const int MissingMetadataBatch = 500;
    private const long LowSpaceBytes = 1L * 1024 * 1024 * 1024;

    /// <summary>A catalog backup older than this is worth refreshing.</summary>
    public static readonly TimeSpan StaleBackupAge = TimeSpan.FromDays(14);

    private readonly IFileHashService hashService;

    public LibraryHealthReportService(IFileHashService? hashService = null)
    {
        this.hashService = hashService ?? new FileHashService();
    }

    public async Task<LibraryHealthReport> RunAsync(
        LibraryPaths paths,
        LibraryHealthOptions? options = null,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        options ??= LibraryHealthOptions.Quick;
        var stopwatch = Stopwatch.StartNew();
        var categories = new List<HealthCategoryResult>();

        progress?.Report("Checking the catalog database");
        var database = await CheckDatabaseAsync(paths, options, cancellationToken).ConfigureAwait(false);
        categories.Add(database);
        if (database.Status == HealthStatus.Blocked)
        {
            // Nothing else can be read reliably from a damaged catalog.
            categories.Add(await CheckBackupsAsync(paths, options, cancellationToken).ConfigureAwait(false));
            return new LibraryHealthReport(DateTimeOffset.UtcNow, options.Depth, stopwatch.Elapsed, categories);
        }

        var queries = new CatalogHealthQueries(paths);
        progress?.Report("Checking library folders");
        categories.Add(await CheckFoldersAsync(queries, paths, cancellationToken).ConfigureAwait(false));
        progress?.Report("Checking managed originals");
        categories.Add(await CheckManagedOriginalsAsync(queries, paths, options, cancellationToken).ConfigureAwait(false));
        progress?.Report("Checking staging");
        categories.Add(await CheckStagingAsync(paths, cancellationToken).ConfigureAwait(false));
        progress?.Report("Checking the thumbnail cache");
        categories.Add(await CheckThumbnailCacheAsync(queries, paths, options, cancellationToken).ConfigureAwait(false));
        progress?.Report("Checking Live Photos");
        categories.Add(await CheckLivePhotosAsync(queries, cancellationToken).ConfigureAwait(false));
        progress?.Report("Checking background work");
        categories.Add(await CheckBackgroundWorkAsync(queries, paths, cancellationToken).ConfigureAwait(false));
        progress?.Report("Checking Trash");
        categories.Add(await CheckTrashAsync(queries, paths, options, cancellationToken).ConfigureAwait(false));
        progress?.Report("Checking catalog backups");
        categories.Add(await CheckBackupsAsync(paths, options, cancellationToken).ConfigureAwait(false));
        categories.Add(CheckStorage(paths));

        return new LibraryHealthReport(DateTimeOffset.UtcNow, options.Depth, stopwatch.Elapsed, categories);
    }

    private static async Task<HealthCategoryResult> CheckDatabaseAsync(LibraryPaths paths, LibraryHealthOptions options, CancellationToken cancellationToken)
    {
        var checker = new DatabaseHealthChecker();
        var result = options.Depth == HealthCheckDepth.Deep
            ? await checker.FullCheckAsync(paths.DatabaseFile, cancellationToken).ConfigureAwait(false)
            : await checker.QuickCheckAsync(paths.DatabaseFile, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (result.IsDamaged || result.Status is DatabaseHealthStatus.Missing or DatabaseHealthStatus.Unreadable)
        {
            return new(DatabaseKey, "Database", HealthStatus.Blocked, 1, PearlText.Format(Strings.Health_DbRestoreFromBackup, result.Summary), result.Details, []);
        }

        if (result.Status is DatabaseHealthStatus.ReadOnly or DatabaseHealthStatus.Locked)
        {
            return new(DatabaseKey, "Database", HealthStatus.Blocked, 1, result.Summary, result.Details, []);
        }

        var structure = await CheckLibraryStructureAsync(paths, cancellationToken).ConfigureAwait(false);
        var references = result.ForeignKeyViolations ?? 0;
        var counts = new Dictionary<string, int> { [HealthFacts.References] = references, [HealthFacts.Structure] = structure.Count };
        if (references > 0 || structure.Count > 0)
        {
            var summary = references > 0 ? result.Summary : Strings.Health_DbStructureSummary;
            return new HealthCategoryResult(DatabaseKey, "Database", HealthStatus.Attention, references + structure.Count, summary, [.. result.Details, .. structure], [])
            {
                Counts = counts
            };
        }

        var healthySummary = options.Depth == HealthCheckDepth.Deep
            ? PearlText.Format(Strings.Health_DbSchemaChecked, result.SchemaVersion)
            : PearlText.Format(Strings.Health_DbSchemaOpens, result.SchemaVersion);
        return new HealthCategoryResult(DatabaseKey, "Database", HealthStatus.Healthy, 0, healthySummary, [], []) { Counts = counts };
    }

    /// <summary>The folders every library has and its manifest (pearl-library.json): read only, nothing is created.</summary>
    private static async Task<IReadOnlyList<string>> CheckLibraryStructureAsync(LibraryPaths paths, CancellationToken cancellationToken)
    {
        var problems = new List<string>();
        foreach (var relativeFolder in LibraryPaths.RequiredRelativeFolders)
        {
            if (!Directory.Exists(Path.Combine(paths.Root, relativeFolder)))
            {
                problems.Add(PearlText.Format(Strings.Health_DbFolderMissing, relativeFolder));
            }
        }

        if (!File.Exists(paths.ManifestFile))
        {
            problems.Add(PearlText.Format(Strings.Health_DbManifestMissing, LibraryPaths.ManifestFileName));
            return problems;
        }

        try
        {
            var manifestService = new LibraryManifestService();
            var manifest = await manifestService.ReadManifestAsync(paths, cancellationToken).ConfigureAwait(false);
            problems.AddRange(manifestService.ValidateManifest(paths, manifest).Errors);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            problems.Add(PearlText.Format(Strings.Health_DbManifestUnreadable, LibraryPaths.ManifestFileName, ex.Message));
        }

        return problems;
    }

    private static async Task<HealthCategoryResult> CheckFoldersAsync(CatalogHealthQueries queries, LibraryPaths paths, CancellationToken cancellationToken)
    {
        var roots = (await queries.ListRootsAsync(cancellationToken).ConfigureAwait(false))
            .Where(root => root.Kind != LibraryFolderKind.InternalOriginals)
            .ToList();
        var details = new List<string>();
        var unavailable = 0;
        var missing = 0;
        var mismatch = 0;
        var unavailableNames = new List<string>();
        foreach (var root in roots)
        {
            var absolute = AssetOriginalPathResolver.ResolveStorageRoot(paths, root.RootPath);
            var reachable = IsReadableDirectory(absolute);
            if (!reachable)
            {
                unavailable++;
                unavailableNames.Add(root.DisplayName);
                details.Add(PearlText.Format(Strings.Health_FolderDetailUnavailable, root.DisplayName, root.PresentAssets + root.MissingAssets));
                continue;
            }

            if (root.PresentAssets > 0 && IsEmptyDirectory(absolute))
            {
                // Same rule as the reconciler: an empty folder where the catalog knows files is treated as disconnected.
                unavailable++;
                unavailableNames.Add(root.DisplayName);
                details.Add(PearlText.Format(Strings.Health_FolderDetailEmpty, root.DisplayName, root.PresentAssets));
                continue;
            }

            if (root.StoredAvailability == LibraryFolderAvailability.Unavailable)
            {
                mismatch++;
                details.Add(PearlText.Format(Strings.Health_FolderDetailBack, root.DisplayName));
            }

            if (root.MissingAssets > 0)
            {
                missing += root.MissingAssets;
                details.Add(PearlText.Plural(Strings.Health_FolderDetailFilesMissing, root.MissingAssets, root.DisplayName));
            }
        }

        // T100 stage C: a DVD movie a part of which is gone plays up to the gap; it is named here.
        var incompleteDvds = (await new DvdMovieStore(paths).ListIncompleteAsync(cancellationToken).ConfigureAwait(false)).Count;
        if (incompleteDvds > 0)
        {
            details.Add(PearlText.Plural(Strings.Health_DvdMoviesIncomplete, incompleteDvds));
        }

        var actions = mismatch > 0 || missing > 0
            ? new[] { new SafeRepairAction(SafeRepairKind.RunLibraryFolderReconciliation, Strings.Health_ActionCheckFolders, roots.Count) }
            : [];
        var status = unavailable > 0 ? HealthStatus.Unavailable
            : mismatch > 0 ? HealthStatus.Repairable
            : missing > 0 || incompleteDvds > 0 ? HealthStatus.Attention
            : HealthStatus.Healthy;
        var summary = roots.Count == 0
            ? Strings.Health_FoldersSummaryNone
            : unavailable > 0 ? PearlText.Plural(Strings.Health_FoldersSummaryUnavailable, roots.Count, unavailable)
            : missing > 0 ? PearlText.Format(Strings.Health_FoldersSummaryFilesMissing, PearlText.Plural(Strings.Health_CountFolders, roots.Count), PearlText.Plural(Strings.Count_Files, missing))
            : PearlText.Plural(Strings.Health_FoldersSummaryAvailable, roots.Count);
        return new HealthCategoryResult(FoldersKey, "Library folders", status, unavailable + missing + mismatch, summary, details, actions)
        {
            Counts = new Dictionary<string, int>
            {
                [HealthFacts.Total] = roots.Count,
                [HealthFacts.Unavailable] = unavailable,
                [HealthFacts.Missing] = missing,
                [HealthFacts.ReachableAgain] = mismatch
            },
            Names = unavailableNames
        };
    }

    private async Task<HealthCategoryResult> CheckManagedOriginalsAsync(CatalogHealthQueries queries, LibraryPaths paths, LibraryHealthOptions options, CancellationToken cancellationToken)
    {
        var originals = await queries.ListManagedOriginalsAsync(cancellationToken).ConfigureAwait(false);
        var toCheck = options.Depth == HealthCheckDepth.Deep ? originals : originals.OrderBy(_ => Random.Shared.Next()).Take(50).ToList();
        var missing = 0;
        var sizeMismatch = 0;
        var hashMismatch = 0;
        foreach (var original in toCheck)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path;
            try
            {
                path = original.RootPath is not null && original.RelativePath is not null
                    ? AssetOriginalPathResolver.ResolveInsideDirectory(AssetOriginalPathResolver.ResolveStorageRoot(paths, original.RootPath), original.RelativePath)
                    : AssetOriginalPathResolver.ResolveInsideDirectory(paths.Root, original.LibraryPath);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                missing++;
                continue;
            }

            var info = new FileInfo(path);
            if (!info.Exists)
            {
                missing++;
                continue;
            }

            if (original.FileSize > 0 && info.Length != original.FileSize)
            {
                sizeMismatch++;
            }
            else if (options.VerifyManagedOriginalHashes && original.Sha256 is not null
                     && !string.Equals(await hashService.ComputeSha256Async(path, cancellationToken).ConfigureAwait(false), original.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                hashMismatch++;
            }
        }

        var issues = missing + sizeMismatch + hashMismatch;
        var scope = options.Depth == HealthCheckDepth.Deep
            ? options.VerifyManagedOriginalHashes ? Strings.Health_ScopeAllVerified : Strings.Health_ScopeAll
            : PearlText.Format(Strings.Health_ScopeSample, toCheck.Count);
        var details = new List<string>();
        if (missing > 0)
        {
            details.Add(PearlText.Plural(Strings.Health_ManagedMissingDetail, missing, PearlText.Plural(Strings.Health_CountCheckedFiles, toCheck.Count)));
        }

        if (sizeMismatch > 0)
        {
            details.Add(PearlText.Plural(Strings.Health_ManagedSizeChanged, sizeMismatch));
        }

        if (hashMismatch > 0)
        {
            details.Add(PearlText.Plural(Strings.Health_ManagedHashChanged, hashMismatch));
        }

        details.Add(PearlText.Plural(Strings.Health_ManagedCopiedDetail, originals.Count, scope));
        var checkedCount = toCheck.Count;
        var whole = options.Depth == HealthCheckDepth.Deep;
        var summary = missing > 0
            ? whole ? PearlText.Format(Strings.Health_ManagedSummaryMissing, missing, checkedCount) : PearlText.Format(Strings.Health_ManagedSummaryMissingChecked, missing, checkedCount)
            : sizeMismatch + hashMismatch > 0
                ? whole ? PearlText.Format(Strings.Health_ManagedSummaryChanged, sizeMismatch + hashMismatch, checkedCount)
                        : PearlText.Format(Strings.Health_ManagedSummaryChangedChecked, sizeMismatch + hashMismatch, checkedCount)
                : PearlText.Plural(Strings.Health_ManagedSummaryCopied, originals.Count, scope);
        return new(ManagedKey, "Managed originals", issues > 0 ? HealthStatus.Attention : HealthStatus.Healthy, issues, summary, details, [])
        {
            Counts = new Dictionary<string, int>
            {
                [HealthFacts.Total] = originals.Count,
                [HealthFacts.Checked] = checkedCount,
                [HealthFacts.Missing] = missing,
                [HealthFacts.Changed] = sizeMismatch + hashMismatch
            }
        };
    }

    /// <summary>An unfinished import's file in the page's words (never "Staging").</summary>
    private static string EntryWords(StagingEntryKind kind) => kind switch
    {
        StagingEntryKind.Interrupted => Strings.Health_StagingEntryInterrupted,
        StagingEntryKind.Active => Strings.Health_StagingEntryActive,
        _ => Strings.Health_StagingEntryUnknown
    };

    private static async Task<HealthCategoryResult> CheckStagingAsync(LibraryPaths paths, CancellationToken cancellationToken)
    {
        var report = await new StagingRecoveryService().ScanAsync(paths, cancellationToken).ConfigureAwait(false);
        var safe = report.Count(StagingEntryKind.SafeToClean);
        var unknown = report.Count(StagingEntryKind.Unknown);
        var interrupted = report.Count(StagingEntryKind.Interrupted);
        var active = report.Count(StagingEntryKind.Active);
        var details = report.Entries.Where(entry => entry.Kind != StagingEntryKind.SafeToClean)
            .Take(20).Select(entry => $"{EntryWords(entry.Kind)}: {entry.RelativePath} — {entry.Reason}").ToList();
        var actions = safe > 0
            ? new[] { new SafeRepairAction(SafeRepairKind.CleanPearlStaging, PearlText.Plural(Strings.Health_ActionCleanStaging, safe, report.SafeToCleanBytes / 1024), safe) }
            : [];
        var status = safe > 0 ? HealthStatus.Repairable : unknown + interrupted > 0 ? HealthStatus.Attention : HealthStatus.Healthy;
        var summary = report.Entries.Count == 0
            ? Strings.Health_NoUnfinishedImports
            : PearlText.Format(Strings.Health_StagingSummary, safe, interrupted, active, unknown);
        return new HealthCategoryResult(StagingKey, "Staging", status, safe + unknown + interrupted, summary, details, actions)
        {
            Counts = new Dictionary<string, int>
            {
                [HealthFacts.Leftover] = safe,
                [HealthFacts.Interrupted] = interrupted,
                [HealthFacts.Active] = active,
                [HealthFacts.Unknown] = unknown
            }
        };
    }

    private static async Task<HealthCategoryResult> CheckThumbnailCacheAsync(CatalogHealthQueries queries, LibraryPaths paths, LibraryHealthOptions options, CancellationToken cancellationToken)
    {
        var dead = await queries.CountThumbnailsInStateAsync("Running", cancellationToken).ConfigureAwait(false);
        var rows = await queries.ListCompletedThumbnailsAsync(options.Depth == HealthCheckDepth.Deep ? null : options.QuickThumbnailSample, cancellationToken).ConfigureAwait(false);
        var missing = new List<string>();
        var corrupt = new List<string>();
        foreach (var row in rows)
        {
            foreach (var relative in new[] { row.SmallPath, row.MediumPath }.OfType<string>())
            {
                var file = ThumbnailFile(paths, relative);
                if (file is null || !file.Exists)
                {
                    missing.Add(row.AssetId);
                    break;
                }

                if (options.Depth == HealthCheckDepth.Deep && !LooksLikeJpeg(file))
                {
                    corrupt.Add(row.AssetId);
                    break;
                }
            }
        }

        var orphans = options.Depth == HealthCheckDepth.Deep
            ? FindOrphanThumbnails(paths, await queries.ListReferencedThumbnailPathsAsync(cancellationToken).ConfigureAwait(false)).Count
            : 0;
        var actions = new List<SafeRepairAction>();
        var requeue = missing.Count + corrupt.Count + dead;
        if (requeue > 0)
        {
            actions.Add(new SafeRepairAction(SafeRepairKind.RequeueThumbnails, PearlText.Plural(Strings.Health_ActionRemakeThumbnails, requeue), requeue));
        }

        if (orphans > 0)
        {
            actions.Add(new SafeRepairAction(SafeRepairKind.RemoveOrphanThumbnails, PearlText.Plural(Strings.Health_ActionRemoveOrphanThumbnails, orphans), orphans));
        }

        var details = new List<string>();
        if (dead > 0)
        {
            details.Add(PearlText.Plural(Strings.Health_ThumbnailsInterrupted, dead));
        }

        if (missing.Count > 0)
        {
            details.Add(PearlText.Plural(Strings.Health_ThumbnailsMissingDetail, missing.Count));
        }

        if (corrupt.Count > 0)
        {
            details.Add(PearlText.Plural(Strings.Health_ThumbnailsUnreadable, corrupt.Count));
        }

        if (orphans > 0)
        {
            details.Add(PearlText.Plural(Strings.Health_OldThumbnailFiles, orphans));
        }

        var scope = options.Depth == HealthCheckDepth.Deep ? Strings.Health_ScopeAllThumbnails : PearlText.Format(Strings.Health_ScopeSample, rows.Count);
        return new HealthCategoryResult(CacheKey, "Thumbnail cache", actions.Count > 0 ? HealthStatus.Repairable : HealthStatus.Healthy, requeue + orphans,
            actions.Count > 0 ? PearlText.Format(Strings.Health_ThumbnailsSummaryRemake, scope) : PearlText.Format(Strings.Health_ThumbnailsSummaryOk, scope), details, actions)
        {
            Counts = new Dictionary<string, int>
            {
                [HealthFacts.Total] = rows.Count,
                [HealthFacts.Missing] = missing.Count,
                [HealthFacts.Remake] = requeue,
                [HealthFacts.Orphans] = orphans
            }
        };
    }

    private static async Task<HealthCategoryResult> CheckLivePhotosAsync(CatalogHealthQueries queries, CancellationToken cancellationToken)
    {
        var counts = await queries.CountLivePhotoIssuesAsync(cancellationToken).ConfigureAwait(false);
        var details = new List<string>();
        void Add(int count, string forms)
        {
            if (count > 0)
            {
                details.Add(PearlText.Plural(forms, count));
            }
        }

        Add(counts.CompleteWithMissingStillRow + counts.CompleteWithMissingMotionRow, Strings.Health_LiveBrokenPairRecords);
        Add(counts.CompleteWithStillFileMissing, Strings.Health_LiveStillFileMissing);
        Add(counts.CompleteWithMotionFileMissing, Strings.Health_LiveMotionFileMissing);
        Add(counts.ComponentInSeveralPairs, Strings.Health_LiveFileInSeveralPairs);
        Add(counts.TrashStateMismatch, Strings.Health_LiveTrashMismatch);
        var issues = counts.CompleteWithMissingStillRow + counts.CompleteWithMissingMotionRow + counts.CompleteWithStillFileMissing
            + counts.CompleteWithMotionFileMissing + counts.ComponentInSeveralPairs + counts.TrashStateMismatch;
        // {3}–{5} are the bare numbers, for a language that words the counts its own way.
        var summary = PearlText.Format(Strings.Health_LiveSummary,
            PearlText.Plural(Strings.Health_CountLivePhotos, counts.Complete),
            PearlText.Plural(Strings.Count_Photos, counts.StillOnly),
            PearlText.Plural(Strings.Health_CountMovies, counts.MotionOnly),
            counts.Complete,
            counts.StillOnly,
            counts.MotionOnly);
        return new(LivePhotosKey, "Live Photos", issues > 0 ? HealthStatus.Attention : HealthStatus.Healthy, issues, summary, details, []);
    }

    /// <summary>How many files of items without photo details are looked for on disk (the rest are estimated).</summary>
    private const int NoFileProbeLimit = 2000;

    private static bool Exists(LibraryPaths paths, ManagedOriginalRow file)
    {
        try
        {
            var path = file.RootPath is not null && file.RelativePath is not null
                ? AssetOriginalPathResolver.ResolveInsideDirectory(AssetOriginalPathResolver.ResolveStorageRoot(paths, file.RootPath), file.RelativePath)
                : AssetOriginalPathResolver.ResolveInsideDirectory(paths.Root, file.LibraryPath);
            return File.Exists(path);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>T125: how many failed files Library health names (the rest are counted).</summary>
    private const int FailedFilesShown = 10;

    /// <summary>T125: a job's last error in words a person reads.</summary>
    internal static string FailedReason(string lastError)
        => lastError.Contains("TimedOut", StringComparison.Ordinal) ? Strings.Health_FailedReasonTimedOut
            : lastError.Contains("could not store", StringComparison.Ordinal) ? Strings.Health_FailedReasonNotStored
            : Strings.Health_FailedReasonUnreadable;

    private static async Task<HealthCategoryResult> CheckBackgroundWorkAsync(CatalogHealthQueries queries, LibraryPaths paths, CancellationToken cancellationToken)
    {
        var counts = await queries.CountJobsAsync(cancellationToken).ConfigureAwait(false);
        // Items without photo details whose file is not on disk: reading cannot help them (T46).
        var noFile = 0;
        if (counts.MissingMetadata > 0)
        {
            var files = await queries.ListMissingMetadataFilesAsync(NoFileProbeLimit, cancellationToken).ConfigureAwait(false);
            noFile = files.Count(file => !Exists(paths, file));
            if (files.Count < counts.MissingMetadata && files.Count > 0)
            {
                // A sample: the rest are counted in the same proportion.
                noFile = (int)Math.Round(noFile * (counts.MissingMetadata / (double)files.Count));
            }
        }

        var readable = Math.Max(0, counts.MissingMetadata - noFile);
        var actions = new List<SafeRepairAction>();
        var details = new List<string>();
        if (counts.StaleRunning + counts.RetiredStillOpen > 0)
        {
            actions.Add(new SafeRepairAction(
                SafeRepairKind.ResetDeadJobs,
                counts.RetiredStillOpen > 0
                    ? PearlText.Format(Strings.Health_ActionResetJobsAndClose,
                        PearlText.Plural(Strings.Health_CountInterruptedJobs, counts.StaleRunning),
                        PearlText.Plural(Strings.Health_CountRetiredJobs, counts.RetiredStillOpen))
                    : PearlText.Format(Strings.Health_ActionResetJobs, PearlText.Plural(Strings.Health_CountInterruptedJobs, counts.StaleRunning)),
                counts.StaleRunning + counts.RetiredStillOpen));
        }

        if (counts.Running > 0)
        {
            details.Add(PearlText.Plural(Strings.Health_JobsRunning, counts.Running, counts.StaleRunning, CatalogHealthQueries.StaleRunningJobAge.TotalMinutes));
        }

        if (readable > 0)
        {
            var batch = Math.Min(readable, MissingMetadataBatch);
            actions.Add(new SafeRepairAction(SafeRepairKind.QueueMissingMetadata, PearlText.Plural(Strings.Health_ActionReadDetails, batch), batch));
            details.Add(PearlText.Plural(Strings.Health_ItemsNoDetailsNotQueued, readable));
        }

        if (noFile > 0)
        {
            details.Add(PearlText.Plural(Strings.Health_ItemsNoDetailsNoFile, noFile));
        }

        if (counts.Failed > 0)
        {
            details.Add(PearlText.Plural(Strings.Health_JobsFailed, counts.Failed));
            // T125: which files, and why (a beta tester saw "0 failed" while 61 files were read again and again).
            var failed = await queries.ListFailedDetailsAsync(FailedFilesShown + 1, cancellationToken).ConfigureAwait(false);
            foreach (var (fileName, reason) in failed.Take(FailedFilesShown))
            {
                details.Add(PearlText.Format(Strings.Health_FailedFileLine, fileName, FailedReason(reason)));
            }

            if (counts.Failed > FailedFilesShown && failed.Count > FailedFilesShown)
            {
                details.Add(PearlText.Format(Strings.Health_FailedFilesMore, counts.Failed - FailedFilesShown));
            }
        }

        if (LongWork.Longest() is { } longest)
        {
            // T125: a file that holds the background work up shows by name while it does.
            details.Add(PearlText.Format(Strings.Health_LongFileNow, longest.FileName, (int)longest.Elapsed.TotalSeconds));
        }

        if (counts.RetiredStillOpen > 0)
        {
            details.Add(PearlText.Plural(Strings.Health_RetiredJobsOpen, counts.RetiredStillOpen));
        }

        var status = actions.Count > 0 ? HealthStatus.Repairable : counts.Failed + counts.RetiredStillOpen > 0 ? HealthStatus.Attention : HealthStatus.Healthy;
        return new HealthCategoryResult(BackgroundKey, "Background work", status, counts.StaleRunning + counts.MissingMetadata + counts.RetiredStillOpen + counts.Failed,
            PearlText.Plural(Strings.Health_BackgroundSummary, counts.PendingMetadata, counts.Failed), details, actions)
        {
            Counts = new Dictionary<string, int>
            {
                [HealthFacts.StaleJobs] = counts.StaleRunning,
                [HealthFacts.MissingDetails] = readable,
                [HealthFacts.NoFile] = noFile,
                [HealthFacts.FailedJobs] = counts.Failed,
                [HealthFacts.RetiredJobs] = counts.RetiredStillOpen
            }
        };
    }

    private static async Task<HealthCategoryResult> CheckTrashAsync(CatalogHealthQueries queries, LibraryPaths paths, LibraryHealthOptions options, CancellationToken cancellationToken)
    {
        var counts = await queries.CountTrashIssuesAsync(cancellationToken).ConfigureAwait(false);
        var details = new List<string>();
        var actions = new List<SafeRepairAction>();
        if (counts.RecordsWithoutAsset > 0)
        {
            details.Add(PearlText.Plural(Strings.Health_TrashRecordsWithoutItem, counts.RecordsWithoutAsset));
            actions.Add(new SafeRepairAction(SafeRepairKind.RemoveOrphanTrashRecords, PearlText.Plural(Strings.Health_ActionRemoveTrashRecords, counts.RecordsWithoutAsset), counts.RecordsWithoutAsset));
        }

        if (counts.DeletedAssetsWithoutRecord > 0)
        {
            details.Add(PearlText.Plural(Strings.Health_HiddenWithoutTrashRecord, counts.DeletedAssetsWithoutRecord));
        }

        if (counts.PermanentlyDeletedStillListed > 0)
        {
            details.Add(PearlText.Plural(Strings.Health_DeletedStillInTrash, counts.PermanentlyDeletedStillListed));
        }

        var missingOriginals = 0;
        if (options.Depth == HealthCheckDepth.Deep)
        {
            foreach (var (_, libraryPath, rootPath, relative) in await queries.ListTrashedAssetsAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    var path = rootPath is not null && relative is not null
                        ? AssetOriginalPathResolver.ResolveInsideDirectory(AssetOriginalPathResolver.ResolveStorageRoot(paths, rootPath), relative)
                        : libraryPath is null ? null : AssetOriginalPathResolver.ResolveInsideDirectory(paths.Root, libraryPath);
                    if (path is null || !File.Exists(path))
                    {
                        missingOriginals++;
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    missingOriginals++;
                }
            }

            if (missingOriginals > 0)
            {
                details.Add(PearlText.Plural(Strings.Health_TrashItemsNoFile, missingOriginals));
            }
        }

        var issues = counts.RecordsWithoutAsset + counts.DeletedAssetsWithoutRecord + counts.PermanentlyDeletedStillListed + missingOriginals;
        var status = actions.Count > 0 ? HealthStatus.Repairable : issues > 0 ? HealthStatus.Attention : HealthStatus.Healthy;
        return new(TrashKey, "Trash", status, issues, PearlText.Plural(Strings.Health_TrashSummary, counts.Items), details, actions)
        {
            Counts = new Dictionary<string, int> { [HealthFacts.Missing] = missingOriginals }
        };
    }

    private static async Task<HealthCategoryResult> CheckBackupsAsync(LibraryPaths paths, LibraryHealthOptions options, CancellationToken cancellationToken)
    {
        var service = new CatalogBackupService();
        var backups = service.List(paths);
        var temps = Directory.Exists(paths.DatabaseBackups)
            ? Directory.EnumerateFiles(paths.DatabaseBackups, CatalogBackupService.TempPrefix + "*.tmp")
                .Count(file => DateTime.UtcNow - File.GetLastWriteTimeUtc(file) >= SafeRepairService.StaleBackupTempAge)
            : 0;
        var actions = temps > 0
            ? new[] { new SafeRepairAction(SafeRepairKind.RemoveStaleBackupTemporaryFiles, PearlText.Plural(Strings.Health_ActionRemoveBackupTemps, temps), temps) }
            : [];

        // The weekly automatic backup runs when Pearl closes; if it failed, that shows here until a later backup works.
        var failure = await LatestAutomaticBackupFailureAsync(paths, cancellationToken).ConfigureAwait(false);
        if (failure is { } failed && backups.Count > 0 && backups[0].CreatedAtUtc >= failed.At)
        {
            failure = null;
        }

        var failureDetails = failure is { } shown
            ? new List<string> { PearlText.Format(Strings.Health_BackupFailureDetail, shown.Message, shown.At.UtcDateTime) }
            : [];
        if (backups.Count == 0)
        {
            return new HealthCategoryResult(BackupsKey, "Backups", HealthStatus.Attention, 1,
                Strings.Health_BackupsSummaryNone, failureDetails, actions)
            {
                Counts = new Dictionary<string, int>
                {
                    [HealthFacts.Total] = 0,
                    [HealthFacts.TemporaryFiles] = temps,
                    [HealthFacts.AutomaticFailed] = failure is null ? 0 : 1
                },
                LatestAtUtc = failure?.At
            };
        }

        var latest = backups[0];
        var validation = options.Depth == HealthCheckDepth.Deep
            ? await service.ValidateAsync(latest.Path, cancellationToken).ConfigureAwait(false)
            : null;
        var age = DateTimeOffset.UtcNow - latest.CreatedAtUtc;
        var details = new List<string> { PearlText.Format(Strings.Health_BackupLatestDetail, latest.FileName, CatalogBackupRetention.Label(latest.Kind), latest.SizeBytes / 1024) };
        details.AddRange(failureDetails);
        if (validation is { IsValid: false })
        {
            details.Add(PearlText.Format(Strings.Health_BackupInvalidDetail, validation.Problem));
        }

        var status = validation is { IsValid: false } || age > StaleBackupAge || failure is not null ? HealthStatus.Attention
            : temps > 0 ? HealthStatus.Repairable
            : HealthStatus.Healthy;
        return new HealthCategoryResult(BackupsKey, "Backups", status, (validation is { IsValid: false } ? 1 : 0) + temps + (failure is null ? 0 : 1),
            PearlText.Format(Strings.Health_BackupsSummary,
                PearlText.Plural(Strings.Health_CountCatalogBackups, backups.Count),
                PearlText.Plural(Strings.Health_CountDays, Math.Max(0, (int)age.TotalDays))), details, actions)
        {
            Counts = new Dictionary<string, int>
            {
                [HealthFacts.Total] = backups.Count,
                [HealthFacts.Invalid] = validation is { IsValid: false } ? 1 : 0,
                [HealthFacts.Stale] = age > StaleBackupAge ? 1 : 0,
                [HealthFacts.TemporaryFiles] = temps,
                [HealthFacts.AutomaticFailed] = failure is null ? 0 : 1,
                [HealthFacts.Automatic] = latest.Kind == CatalogBackupKind.Automatic ? 1 : 0
            },
            LatestAtUtc = latest.CreatedAtUtc
        };
    }

    private static async Task<(DateTimeOffset At, string Message)?> LatestAutomaticBackupFailureAsync(LibraryPaths paths, CancellationToken cancellationToken)
    {
        if (!File.Exists(paths.DatabaseFile))
        {
            return null;
        }

        try
        {
            return await new CatalogHealthQueries(paths).GetLatestEventAsync(DiagnosticEventCodes.CatalogAutomaticBackupFailed, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException)
        {
            // A catalog that cannot be read is reported by the Database check.
            return null;
        }
    }

    private static HealthCategoryResult CheckStorage(LibraryPaths paths)
    {
        var details = new List<string>();
        var status = HealthStatus.Healthy;
        var summary = Strings.Health_StorageWritable;
        try
        {
            var probe = Path.Combine(paths.Database, $".pearl-write-probe-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "probe");
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            status = HealthStatus.Blocked;
            summary = StorageErrors.IsDiskFull(ex) ? StorageErrors.DiskFullMessage : Strings.Health_StorageNotWritable;
        }

        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(paths.Root));
            if (!string.IsNullOrWhiteSpace(root))
            {
                var drive = new DriveInfo(root);
                details.Add(PearlText.Format(Strings.Health_StorageFreeSpace, drive.AvailableFreeSpace / (1024 * 1024)));
                if (drive.AvailableFreeSpace < LowSpaceBytes && status == HealthStatus.Healthy)
                {
                    status = HealthStatus.Attention;
                    summary = Strings.Health_StorageAlmostFull;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        return new(StorageKey, "Storage", status, status == HealthStatus.Healthy ? 0 : 1, summary, details, []);
    }

    /// <summary><c>&lt;32 hex&gt;.jpg</c> or <c>&lt;32 hex&gt;_&lt;12 hex&gt;.jpg</c>: an asset id, then the fingerprint of its source.</summary>
    public static bool IsPearlThumbnailName(string fileName)
        => System.Text.RegularExpressions.Regex.IsMatch(fileName, "^[0-9a-fA-F]{32}(_[0-9a-fA-F]{12})?\\.jpg$");

    /// <summary>Cache files not referenced by any row: only *.jpg inside Cache/Thumbnails, never through links.</summary>
    public static IReadOnlyList<string> FindOrphanThumbnails(LibraryPaths paths, HashSet<string> referenced)
    {
        var orphans = new List<string>();
        if (!Directory.Exists(paths.ThumbnailCache))
        {
            return orphans;
        }

        var stack = new Stack<DirectoryInfo>();
        stack.Push(new DirectoryInfo(paths.ThumbnailCache));
        while (stack.Count > 0)
        {
            var directory = stack.Pop();
            foreach (var child in directory.EnumerateDirectories())
            {
                if ((child.Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    stack.Push(child);
                }
            }

            foreach (var file in directory.EnumerateFiles("*.jpg"))
            {
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                // T90: only files named the way Pearl names thumbnails (asset id, then the source fingerprint): a photo
                // someone put into the cache folder keeps its own name and is never counted or removed.
                var relative = Path.GetRelativePath(paths.Root, file.FullName).Replace('\\', '/');
                if (!referenced.Contains(relative) && IsPearlThumbnailName(file.Name))
                {
                    orphans.Add(file.FullName);
                }
            }
        }

        return orphans;
    }

    internal static FileInfo? ThumbnailFile(LibraryPaths paths, string relative)
    {
        try
        {
            var full = AssetOriginalPathResolver.ResolveInsideDirectory(paths.Root, relative);
            return full.StartsWith(Path.GetFullPath(paths.Cache), StringComparison.OrdinalIgnoreCase) ? new FileInfo(full) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    public static bool LooksLikeJpeg(FileInfo file)
    {
        try
        {
            if (file.Length < 4)
            {
                return false;
            }

            using var stream = file.OpenRead();
            Span<byte> header = stackalloc byte[3];
            return stream.Read(header) == 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsReadableDirectory(string path)
    {
        try
        {
            if (!Directory.Exists(path))
            {
                return false;
            }

            using var enumerator = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
            enumerator.MoveNext();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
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
