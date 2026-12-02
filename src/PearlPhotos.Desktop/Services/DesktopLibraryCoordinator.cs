using System.IO;
using PearlPhotos.Core;
using PearlPhotos.Diagnostics;
using PearlPhotos.Import;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>Folders an iPhone doesn't show now (T73c): which, how many it does show, and whether this is news of this visit.</summary>
public sealed record IPhoneHiddenFolders(string DeviceRowId, IReadOnlySet<string> Paths, int Shown, bool NewThisVisit, int Unreadable = 0);

public sealed class DesktopLibraryCoordinator
{
    private readonly ILibraryLayoutService layoutService;
    private readonly ILibraryManifestService manifestService;
    private readonly ILibraryDatabaseService databaseService;
    private readonly ILibraryCatalogService catalogService;
    private readonly ITrashService trashService;
    private readonly IDiagnosticService diagnosticService;
    private readonly ILibraryBackupService backupService;
    private readonly ILibraryStorageSummaryService storageSummaryService;
    private readonly IIPhoneDeviceDetector iphoneDeviceDetector;
    private readonly WindowsDeviceSurveyor? windowsDeviceSurveyor;
    private readonly IPhoneReadyGate? iphoneReady;
    private readonly IIPhoneMediaScanner iphoneMediaScanner;
    private readonly IIPhoneImportExecutor iphoneImportExecutor;
    private readonly IIPhoneWpdHelperProcessService iphoneWpdHelperProcessService;
    private readonly IIPhoneThumbnailReader? iphoneThumbnailReader;
    private readonly IFolderImportPreviewService folderImportPreviewService;
    private readonly ILibraryLockService lockService;
    private readonly IRecycleBin? duplicateRecycleBin;
    private int activeImports;
    private LibraryPaths? sessionPaths;
    private LibrarySession? openSession;
    private readonly bool useInProcessIPhoneScanner;
    private readonly bool useInProcessIPhoneImportExecutor;

    public DesktopLibraryCoordinator(
        ILibraryLayoutService? layoutService = null,
        ILibraryManifestService? manifestService = null,
        ILibraryDatabaseService? databaseService = null,
        ILibraryCatalogService? catalogService = null,
        ITrashService? trashService = null,
        IDiagnosticService? diagnosticService = null,
        ILibraryBackupService? backupService = null,
        ILibraryStorageSummaryService? storageSummaryService = null,
        IIPhoneDeviceDetector? iphoneDeviceDetector = null,
        IIPhoneMediaScanner? iphoneMediaScanner = null,
        IIPhoneImportExecutor? iphoneImportExecutor = null,
        IIPhoneWpdHelperProcessService? iphoneWpdHelperProcessService = null,
        IFolderImportPreviewService? folderImportPreviewService = null,
        ILibraryLockService? lockService = null,
        IIPhoneThumbnailReader? iphoneThumbnailReader = null,
        IRecycleBin? duplicateRecycleBin = null,
        WindowsDeviceSurveyor? windowsDeviceSurveyor = null)
    {
        this.layoutService = layoutService ?? new LibraryLayoutService();
        this.manifestService = manifestService ?? new LibraryManifestService();
        this.databaseService = databaseService ?? new LibraryDatabaseService();
        this.catalogService = catalogService ?? new LibraryCatalogService();
        this.trashService = trashService ?? new TrashService();
        this.diagnosticService = diagnosticService ?? new DiagnosticService();
        this.backupService = backupService ?? new LibraryBackupService();
        this.storageSummaryService = storageSummaryService ?? new LibraryStorageSummaryService();
        this.iphoneDeviceDetector = iphoneDeviceDetector ?? new WindowsIPhoneDeviceDetector();
        // T136: what Windows sees, for the log. Only with Windows' own detection: a pretend iPhone never asks the real one.
        this.windowsDeviceSurveyor = windowsDeviceSurveyor ?? (iphoneDeviceDetector is null ? new WindowsDeviceSurveyor() : null);
        iphoneReady = iphoneMediaScanner is null ? new IPhoneReadyGate() : null;
        this.iphoneMediaScanner = iphoneMediaScanner ?? new WindowsIPhoneMediaScanner(this.iphoneDeviceDetector);
        this.iphoneImportExecutor = iphoneImportExecutor ?? new IPhoneImportExecutor(this.iphoneMediaScanner);
        this.iphoneWpdHelperProcessService = iphoneWpdHelperProcessService ?? new IPhoneWpdHelperProcessService();
        this.folderImportPreviewService = folderImportPreviewService ?? new FolderImportPreviewService();
        this.lockService = lockService ?? new LibraryLockService();
        useInProcessIPhoneScanner = iphoneMediaScanner is not null;
        useInProcessIPhoneImportExecutor = iphoneImportExecutor is not null;
        this.iphoneThumbnailReader = iphoneThumbnailReader;
        // Tests and the design capture pass a pretend Recycle Bin; the app uses the Windows one (null).
        this.duplicateRecycleBin = duplicateRecycleBin;
    }

    public async Task<LibraryPaths> OpenOrCreateLibraryAsync(
        string libraryPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(libraryPath))
        {
            throw new ArgumentException("Library path cannot be empty.", nameof(libraryPath));
        }

        var paths = await layoutService.CreateLayoutAsync(libraryPath, cancellationToken).ConfigureAwait(false);

        // One interactive session per library: a second Pearl Photos process is refused here, and the session marker
        // tells whether the previous session ended normally.
        var session = AcquireSession(paths);
        var assessment = await new CatalogRecoveryService().AssessAsync(paths, session.PreviousShutdown, cancellationToken).ConfigureAwait(false);
        LastOpenAssessment = assessment;
        switch (assessment.State)
        {
            case LibraryOpenState.NeedsRecovery:
                throw new LibraryNeedsRecoveryException(paths, assessment);
            case LibraryOpenState.Busy:
                throw new InvalidOperationException(PearlText.Format(Strings.Storage_CatalogBusyOnOpen, assessment.Reason));
            case LibraryOpenState.ReadOnly:
                throw new InvalidOperationException(PearlText.Format(Strings.Storage_NeedsToWriteCatalog, StorageErrors.AccessDeniedMessage, paths.Database));
        }

        try
        {
            await OpenCheckedCatalogAsync(paths, session, assessment, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (StorageErrors.IsCatalogDamaged(ex))
        {
            // T12: the open-time check passed (after a clean shutdown it does not read every page), but SQLite found the
            // catalog damaged once Pearl used it. The recovery screen, as for damage found by the check, not a failure.
            session.ReleaseCatalog();
            var checkedNow = await new CatalogRecoveryService().AssessAsync(paths, PreviousShutdown.Abnormal, cancellationToken).ConfigureAwait(false);
            LastOpenAssessment = checkedNow with
            {
                State = LibraryOpenState.NeedsRecovery,
                Reason = checkedNow.State == LibraryOpenState.NeedsRecovery ? checkedNow.Reason : PearlText.Format(Strings.Health_CatalogDamagedDetail, ex.Message)
            };
            throw new LibraryNeedsRecoveryException(paths, LastOpenAssessment, ex);
        }

        // T137: the previous session's last line in this library's work log, read before this session writes there.
        var firstOpen = !session.PreviousShutdownReported;
        var lastLine = firstOpen && session.PreviousShutdown == PreviousShutdown.Abnormal ? PreviousSessionClues.LastLogLine(paths.Logs) : null;

        // T110: the work log moves to the library's Logs folder.
        PearlLog.UseLibrary(paths.Root);
        PearlLog.Started("Pearl Photos");
        if (firstOpen)
        {
            // T137: how the previous session ended, with what is known of it; a library opened again in this same
            // session (another library and back, a restore) does not report it again as if it were a new start.
            session.PreviousShutdownReported = true;
            PearlLog.Info("library", $"Opened {paths.Root} (previous session ended {session.DescribePreviousShutdown()}).");
            if (session.PreviousShutdown == PreviousShutdown.Abnormal)
            {
                PreviousSessionClues.Log(session.PreviousMarker, lastLine);
            }
        }
        else
        {
            PearlLog.Info("library", $"Opened {paths.Root} again in this session.");
        }

        return paths;
    }

    private async Task OpenCheckedCatalogAsync(LibraryPaths paths, LibrarySession session, LibraryOpenAssessment assessment, CancellationToken cancellationToken)
    {
        await manifestService.CreateManifestAsync(paths, cancellationToken).ConfigureAwait(false);
        try
        {
            await databaseService.InitializeAsync(paths, cancellationToken).ConfigureAwait(false);
        }
        catch (CatalogMissingException ex)
        {
            throw new LibraryNeedsRecoveryException(paths, assessment with { State = LibraryOpenState.NeedsRecovery, Reason = ex.Message }, ex);
        }

        var layoutValidation = layoutService.ValidateLayout(paths.Root);
        if (!layoutValidation.IsValid)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, layoutValidation.Errors));
        }

        var manifest = await manifestService.ReadManifestAsync(paths, cancellationToken).ConfigureAwait(false);
        var manifestValidation = manifestService.ValidateManifest(paths, manifest);
        if (!manifestValidation.IsValid)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, manifestValidation.Errors));
        }

        var databaseValidation = await databaseService.ValidateAsync(paths, cancellationToken).ConfigureAwait(false);
        if (!databaseValidation.IsValid)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, databaseValidation.Errors));
        }

        // T87: the catalog is checked and current; from here one idle connection stays open until the library closes.
        session.KeepCatalogOpen(paths);
        await RunStartupRecoveryAsync(paths, session.PreviousShutdown, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The result of the last open check (null before any library was opened).</summary>
    public LibraryOpenAssessment? LastOpenAssessment { get; private set; }

    /// <summary>What startup recovery did for the open library (interrupted imports, thumbnails, jobs, staging).</summary>
    public LibraryStartupRecoveryReport? LastStartupRecovery { get; private set; }

    /// <summary>
    /// T137: Pearl begins to close (<paramref name="reason"/>, for the next start if this one is ended before its close is
    /// recorded).
    /// </summary>
    public void NoteSessionClosing(string reason)
    {
        PearlLog.Info("library", $"Closing: {reason}.");
        openSession?.NoteClosing(reason);
    }

    /// <summary>T137: the library's work has stopped: the close is recorded before the rest of the exit.</summary>
    public void NoteSessionWorkStopped() => openSession?.NoteWorkStopped();

    /// <summary>Records a normal close of the open library (application exit or switching libraries).</summary>
    public void CloseLibrarySession()
    {
        if (sessionPaths is { } open)
        {
            sessionPaths = null;
            openSession = null;
            LibrarySessionRegistry.Release(open);
            PearlLog.Info("library", $"Closed {open.Root}.");
            PearlLog.UseLibrary(null);
        }
    }

    private LibrarySession AcquireSession(LibraryPaths paths)
    {
        if (sessionPaths is { } open && !string.Equals(Path.GetFullPath(open.Root), Path.GetFullPath(paths.Root), StringComparison.OrdinalIgnoreCase))
        {
            CloseLibrarySession();
        }

        try
        {
            var session = LibrarySessionRegistry.Acquire(paths);
            if (sessionPaths is null)
            {
                sessionPaths = paths;
                openSession = session;
            }
            else
            {
                // Already held by this coordinator: give back the extra use.
                LibrarySessionRegistry.Release(paths);
            }

            return session;
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new InvalidOperationException(PearlText.Format(Strings.Storage_NeedsToWriteCatalog, StorageErrors.AccessDeniedMessage, paths.Database), ex);
        }
    }

    private async Task RunStartupRecoveryAsync(LibraryPaths paths, PreviousShutdown previousShutdown, CancellationToken cancellationToken)
    {
        try
        {
            LastStartupRecovery = await new LibraryStartupRecoveryService(
                    writeGate: (write, token) => WithWriteLockAsync(paths, "Startup recovery", write, token))
                .RunAsync(paths, previousShutdown, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (LibraryLockException)
        {
            // Another writer (for example a long CLI import) holds the library; recovery runs on the next start.
            LastStartupRecovery = null;
        }
    }

    /// <summary>Restores the newest validated catalog backup; the damaged catalog is preserved in Database/Recovery.</summary>
    public async Task<CatalogRecoveryResult> RestoreLatestCatalogBackupAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var reason = LastOpenAssessment?.Reason ?? "Restore requested by the user.";
        return await WithWriteLockAsync(
                paths,
                "Catalog recovery",
                () => new CatalogRecoveryService().RestoreLatestValidBackupAsync(paths, reason, cancellationToken),
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Restores the backup the person chose (T50); the current catalog is kept first as a "Before restore" backup. The
    /// library must be closed (CloseLibrarySession); the write lock keeps other Pearl processes out meanwhile.
    /// </summary>
    public Task<CatalogRestore> RestoreChosenBackupAsync(LibraryPaths paths, string backupPath, CancellationToken cancellationToken = default)
        => WithWriteLockAsync(
            paths,
            "Catalog restore",
            () => new CatalogRecoveryService().RestoreChosenAsync(paths, backupPath, cancellationToken),
            cancellationToken);

    /// <summary>The newest backup that passes its check, or null.</summary>
    public Task<CatalogBackupFile?> FindLatestValidBackupAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
        => Offload(async () => (await new CatalogBackupService().FindLatestValidAsync(paths, cancellationToken).ConfigureAwait(false))?.Backup);

    /// <summary>
    /// The Library Health monitor of an open library: every check of the app runs through it (one at a time), and it
    /// stores the result under the library write lock.
    /// </summary>
    public LibraryHealthMonitor CreateLibraryHealthMonitor(LibraryPaths paths, LibraryHealthMonitorOptions? options = null)
        => new(paths, (options ?? new LibraryHealthMonitorOptions()) with
        {
            WriteGate = options?.WriteGate ?? ((write, token) => WithWriteLockAsync(paths, "Library health result", write, token))
        });

    public Task<SafeRepairResult> ApplySafeRepairsAsync(
        LibraryPaths paths,
        IReadOnlyCollection<SafeRepairKind> kinds,
        CancellationToken cancellationToken = default)
        => new SafeRepairService(
                writeGate: (write, token) => WithWriteLockAsync(paths, "Library health repair", write, token),
                reconcileFolder: async (libraryPaths, folderId, token) =>
                {
                    await ReconcileLibraryFolderAsync(libraryPaths, folderId, cancellationToken: token).ConfigureAwait(false);
                    return 1;
                })
            .ApplyAsync(paths, kinds, cancellationToken);

    /// <summary>
    /// T121: the numbers of the library as a person sees them, all from one pass: tiles in All photos, of them photos
    /// (RAW included) and videos, Live Photos, the files the library holds and the files still being read.
    /// </summary>
    public Task<LibraryCounts> GetLibraryCountsAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
        => Offload(() => new LibraryCountsQuery(paths).GetAsync(cancellationToken));

    public Task<LibraryCatalogSummary> GetSummaryAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default)
        => Offload(() => catalogService.GetSummaryAsync(paths, cancellationToken));

    public Task<IReadOnlyList<LibraryTimelineGroup>> GetTimelineAsync(
        LibraryPaths paths,
        LibraryCatalogQuery query,
        CancellationToken cancellationToken = default)
        => Offload(() => catalogService.GetTimelineAsync(paths, query, cancellationToken));

    /// <summary>Where the photo is in the query's order now (0 is the first); null when it is not there.</summary>
    public Task<long?> GetCatalogPositionAsync(
        LibraryPaths paths,
        LibraryCatalogQuery query,
        string assetId,
        CancellationToken cancellationToken = default)
        => Offload(() => catalogService.GetPositionAsync(paths, query, assetId, cancellationToken));

    /// <summary>Every photo of the query, in its order (Select all).</summary>
    public Task<IReadOnlyList<string>> ListCatalogAssetIdsAsync(
        LibraryPaths paths,
        LibraryCatalogQuery query,
        CancellationToken cancellationToken = default)
        => Offload(() => catalogService.ListAssetIdsAsync(paths, query, cancellationToken));

    public Task<IReadOnlyList<LibraryDateTimelineEntry>> GetDateTimelineAsync(
        LibraryPaths paths,
        LibraryCatalogQuery query,
        CancellationToken cancellationToken = default)
        => Offload(() => catalogService.GetDateTimelineAsync(paths, query, cancellationToken));

    public Task<IReadOnlyList<RecentImportView>> GetRecentImportsAsync(
        LibraryPaths paths,
        int limit = 20,
        CancellationToken cancellationToken = default)
        => Offload(() => catalogService.ListRecentImportsAsync(paths, limit, cancellationToken));

    public Task<IReadOnlyList<RecentImportView>> GetImportHistoryAsync(
        LibraryPaths paths,
        int limit = 500,
        CancellationToken cancellationToken = default)
        => Offload(() => catalogService.ListImportHistoryAsync(paths, limit, cancellationToken));

    /// <summary>Small thumbnails of the given assets, in one query (the Duplicates screen's copies).</summary>
    public Task<IReadOnlyList<ImportPreviewView>> GetAssetPreviewsAsync(
        LibraryPaths paths,
        IReadOnlyCollection<string> assetIds,
        CancellationToken cancellationToken = default)
        => Offload(() => catalogService.ListAssetPreviewsAsync(paths, assetIds, cancellationToken));

    public Task<IReadOnlyList<ImportPreviewView>> GetImportPreviewsAsync(
        LibraryPaths paths,
        string importSessionId,
        int limit = 8,
        CancellationToken cancellationToken = default)
        => Offload(() => catalogService.ListImportPreviewsAsync(paths, importSessionId, limit, cancellationToken));

    public Task<IReadOnlyList<ImportFailureView>> GetImportFailuresAsync(
        LibraryPaths paths,
        string importSessionId,
        int limit = 200,
        CancellationToken cancellationToken = default)
        => Offload(() => catalogService.ListImportFailuresAsync(paths, importSessionId, limit, cancellationToken));

    public Task<IReadOnlyList<LibraryAssetView>> GetAssetsByImportSessionAsync(
        LibraryPaths paths,
        string importSessionId,
        int limit = 200,
        CancellationToken cancellationToken = default)
        => Offload(() => catalogService.ListAssetsByImportSessionAsync(paths, importSessionId, limit, cancellationToken: cancellationToken));

    public Task<AssetDetailsView?> GetAssetDetailsAsync(
        LibraryPaths paths,
        string assetId,
        CancellationToken cancellationToken = default)
        => Offload(() => catalogService.GetAssetDetailsAsync(paths, assetId, cancellationToken));

    public Task<IReadOnlyList<AlbumSummary>> ListAlbumsAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default)
        => Offload(() => new AlbumRepository(paths).ListAsync(cancellationToken));

    public Task<int> GetFavoriteCountAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default)
        => Offload(() => new AssetRepository(paths).CountFavoritesAsync(cancellationToken));

    public async Task<AlbumSummary> CreateAlbumAsync(
        LibraryPaths paths,
        string name,
        CancellationToken cancellationToken = default)
    {
        AlbumSummary? created = null;
        await WithWriteLockAsync(
                paths,
                "Desktop album creation",
                async () => created = await new AlbumRepository(paths).CreateAsync(name, cancellationToken).ConfigureAwait(false),
                cancellationToken)
            .ConfigureAwait(false);
        return created ?? throw new InvalidOperationException("Album creation did not complete.");
    }

    public Task AddAssetToAlbumAsync(
        LibraryPaths paths,
        string albumId,
        string assetId,
        CancellationToken cancellationToken = default)
        => WithWriteLockAsync(
            paths,
            "Desktop add asset to album",
            () => new AlbumRepository(paths).AddAssetAsync(albumId, assetId, cancellationToken),
            cancellationToken);

    public async Task<int> AddAssetsToAlbumAsync(
        LibraryPaths paths,
        string albumId,
        IReadOnlyCollection<string> assetIds,
        CancellationToken cancellationToken = default)
    {
        var added = 0;
        await WithWriteLockAsync(
                paths,
                "Desktop add assets to album",
                async () => added = await new AlbumRepository(paths).AddAssetsAsync(albumId, assetIds, cancellationToken).ConfigureAwait(false),
                cancellationToken)
            .ConfigureAwait(false);
        return added;
    }

    public async Task<AlbumSummary> RenameAlbumAsync(
        LibraryPaths paths,
        string albumId,
        string newName,
        CancellationToken cancellationToken = default)
    {
        AlbumSummary? renamed = null;
        await WithWriteLockAsync(
                paths,
                "Desktop album rename",
                async () => renamed = await new AlbumRepository(paths).RenameAsync(albumId, newName, cancellationToken).ConfigureAwait(false),
                cancellationToken)
            .ConfigureAwait(false);
        return renamed ?? throw new InvalidOperationException("Album rename did not complete.");
    }

    /// <summary>Deletes the album only: its photos stay in the library and their files are not touched.</summary>
    public Task DeleteAlbumAsync(
        LibraryPaths paths,
        string albumId,
        CancellationToken cancellationToken = default)
        => WithWriteLockAsync(
            paths,
            "Desktop album delete",
            () => new AlbumRepository(paths).DeleteAsync(albumId, cancellationToken),
            cancellationToken);

    public async Task<int> RemoveAssetsFromAlbumAsync(
        LibraryPaths paths,
        string albumId,
        IReadOnlyCollection<string> assetIds,
        CancellationToken cancellationToken = default)
    {
        var removed = 0;
        await WithWriteLockAsync(
                paths,
                "Desktop remove assets from album",
                async () => removed = await new AlbumRepository(paths).RemoveAssetsAsync(albumId, assetIds, cancellationToken).ConfigureAwait(false),
                cancellationToken)
            .ConfigureAwait(false);
        return removed;
    }

    public Task<ViewerAssetView?> GetViewerAssetAsync(
        LibraryPaths paths,
        string assetId,
        CancellationToken cancellationToken = default)
        => Offload(() => catalogService.GetViewerAssetAsync(paths, assetId, cancellationToken));

    public Task<ViewerNavigationContext> GetViewerNavigationContextAsync(
        LibraryPaths paths,
        LibraryCatalogQuery query,
        string currentAssetId,
        CancellationToken cancellationToken = default)
        => Offload(() => catalogService.GetNavigationContextAsync(paths, query, currentAssetId, cancellationToken));

    public async Task SetFavoriteAsync(
        LibraryPaths paths,
        string assetId,
        bool isFavorite,
        CancellationToken cancellationToken = default)
    {
        await WithWriteLockAsync(
                paths,
                "Desktop favorite update",
                async () =>
                {
                    await new AssetRepository(paths).SetFavoriteAsync(assetId, isFavorite, cancellationToken).ConfigureAwait(false);
                    await new DiagnosticEventRepository(paths).AddAsync(
                            new DiagnosticEvent(
                                Id: AssetId.New().Value,
                                Severity: DiagnosticSeverity.Info,
                                Module: DiagnosticModules.Library,
                                EventCode: DiagnosticEventCodes.FavoriteChanged,
                                Message: $"Favorite state changed for asset {assetId}: {isFavorite}.",
                                CreatedAtUtc: DateTimeOffset.UtcNow,
                                AssetId: assetId),
                            cancellationToken)
                        .ConfigureAwait(false);
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<IReadOnlyList<TrashItemView>> GetTrashAsync(
        LibraryPaths paths,
        int limit = 200,
        int offset = 0,
        CancellationToken cancellationToken = default)
        => Offload(() => trashService.ListTrashAsync(paths, limit, offset, cancellationToken));

    public Task<int> GetTrashCountAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default)
        => Offload(() => trashService.CountTrashAsync(paths, cancellationToken));

    public Task<DiagnosticSummaryView> GetDiagnosticSummaryAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default)
        => Offload(() => diagnosticService.GetSummaryAsync(paths, cancellationToken));

    public Task<IReadOnlyList<DiagnosticEventView>> GetDiagnosticsAsync(
        LibraryPaths paths,
        bool errorsOnly,
        int limit = 200,
        CancellationToken cancellationToken = default)
        => Offload(() => errorsOnly
            ? diagnosticService.ListErrorsAsync(paths, limit, cancellationToken)
            : diagnosticService.ListRecentAsync(paths, limit, cancellationToken));

    public Task<string> ExportDiagnosticsAsync(
        LibraryPaths paths,
        bool includeFilePaths = false,
        CancellationToken cancellationToken = default)
        => Offload(() => diagnosticService.ExportReportAsync(
            paths,
            new DiagnosticExportOptions(IncludeFilePaths: includeFilePaths),
            cancellationToken));

    public async Task<IPhoneDetectionResult> DetectIPhonesAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default)
    {
        var writer = new DiagnosticEventWriter(new DiagnosticEventRepository(paths).AddAsync);
        await IPhoneDetectionDiagnosticReporter.WriteStartedAsync(writer, cancellationToken).ConfigureAwait(false);

        try
        {
            var result = await iphoneDeviceDetector.DetectAsync(cancellationToken).ConfigureAwait(false);
            await IPhoneDetectionDiagnosticReporter.WriteResultAsync(writer, result, cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await IPhoneDetectionDiagnosticReporter.WriteFailureAsync(
                    writer,
                    $"iPhone detection failed: {ex.Message}",
                    cancellationToken)
                .ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// T136: what Windows sees (the portable devices WPD lists, Apple's devices on USB, Apple's USB driver) into the work
    /// log, when the iPhone page opens and when a check starts. Null when it couldn't be asked (or in tests without it).
    /// </summary>
    public async Task<WindowsDeviceSurvey?> SurveyWindowsDevicesAsync(string when, bool log = true, CancellationToken cancellationToken = default)
    {
        if (windowsDeviceSurveyor is not { } surveyor)
        {
            return null;
        }

        try
        {
            var survey = await Task.Run(() => surveyor.SurveyAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
            if (log)
            {
                PearlLog.Info("iphone", survey.ToLogLine(when));
            }

            return survey;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PearlLog.Warning("iphone", $"Windows devices could not be listed ({when}).", ex);
            return null;
        }
    }

    /// <summary>
    /// Whether an iPhone is plugged in now (T75): the iPhone page looks every few seconds so a pulled cable shows at
    /// once. Detection only (it reads nothing from the iPhone), and no diagnostics are written for these looks. With the gate
    /// these looks every 2 s did no harm (T73c: 118 of 118 folders, 2 of 2): no device is opened.
    /// </summary>
    public async Task<bool> IsIPhoneConnectedAsync(CancellationToken cancellationToken = default)
    {
        var result = await Task.Run(() => iphoneDeviceDetector.DetectAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        return result.DeviceCount > 0;
    }

    /// <param name="found">Media files found so far (T64), reported while the isolated helper scans.</param>
    /// <param name="detail">Where a scan that saves as it goes stands (T73b): folders read of all, files known.</param>
    /// <param name="step">One step of such a scan (T73b): how long to read, and whether it is the quiet check.</param>
    private async Task<T> WaitThenAsync<T>(Func<Task<T>> read)
    {
        await WaitForIPhoneReadyAsync(CancellationToken.None).ConfigureAwait(false);
        return await read().ConfigureAwait(false);
    }

    /// <summary>Every read of an iPhone goes through this: not in the first moments after a device came or went (T73c).</summary>
    private Task WaitForIPhoneReadyAsync(CancellationToken cancellationToken)
        => iphoneReady?.WaitAsync(cancellationToken) ?? Task.CompletedTask;

    public async Task<IPhoneMediaScanResult> ScanIPhoneMediaAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default,
        IProgress<int>? found = null,
        IProgress<IPhoneScanProgress>? detail = null,
        IPhoneScanStep? step = null)
    {
        if (!useInProcessIPhoneScanner)
        {
            // The helper replaces the list on screen when its scan returns (a scan that saves as it goes keeps it
            // importable while it reads, T73b).
            await WaitForIPhoneReadyAsync(cancellationToken).ConfigureAwait(false);
            var helperResult = await iphoneWpdHelperProcessService
                .ScanAsync(paths.Root, limit: 0, timeout: found is null ? TimeSpan.FromMinutes(15) : null, cancellationToken, found, detail, step)
                .ConfigureAwait(false);
            var result = FromHelperScanResult(helperResult);
            return await HydrateHelperScanCandidatesAsync(paths, result, cancellationToken).ConfigureAwait(false);
        }

        var sessions = new ImportSessionRepository(paths);
        var remembering = (iphoneMediaScanner as WindowsIPhoneMediaScanner)?.RememberingScanner;
        if (remembering is null)
        {
            await sessions.InvalidateActionableIPhoneSessionsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        else
        {
            remembering.Options = new IPhoneRememberOptions(
                step?.RecheckUnchanged ?? false,
                RecheckReadBeforeUtc: step?.RecheckReadBeforeUtc,
                ReadFor: step is { ReadForSeconds: > 0 } ? TimeSpan.FromSeconds(step.ReadForSeconds) : null,
                AcceptShortListing: step?.AcceptShortListing ?? false,
                FreshSinceUtc: step?.FreshSinceUtc);
        }

        var writer = new DiagnosticEventWriter(new DiagnosticEventRepository(paths).AddAsync);
        await IPhoneMediaScanDiagnosticReporter.WriteStartedAsync(writer, cancellationToken).ConfigureAwait(false);

        try
        {
            var result = await iphoneMediaScanner.ScanFirstAvailableAsync(paths, cancellationToken).ConfigureAwait(false);
            if (remembering is not null && !string.IsNullOrWhiteSpace(result.ImportSessionId))
            {
                await sessions.InvalidateActionableIPhoneSessionsAsync(result.ImportSessionId, CancellationToken.None).ConfigureAwait(false);
            }

            await IPhoneMediaScanDiagnosticReporter.WriteResultAsync(writer, result, cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await IPhoneMediaScanDiagnosticReporter.WriteFailureAsync(
                    writer,
                    $"iPhone media scan failed: {ex.Message}",
                    cancellationToken)
                .ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// The saved list of an iPhone Pearl has read before (T73b), planned as a scan's list, without asking the iPhone
    /// anything: what a known iPhone shows at once while it is checked. Null when Pearl knows nothing of it.
    /// </summary>
    public async Task<IPhoneMediaScanResult?> PlanSavedIPhoneListAsync(LibraryPaths paths, IPhoneDeviceView device, CancellationToken cancellationToken = default)
    {
        var planned = await new IPhoneRememberingScanner(api: null).PlanSavedAsync(paths, device, cancellationToken).ConfigureAwait(false);
        if (planned is { ImportSessionId: { Length: > 0 } sessionId })
        {
            await new ImportSessionRepository(paths).InvalidateActionableIPhoneSessionsAsync(sessionId, cancellationToken).ConfigureAwait(false);
        }

        return planned;
    }

    /// <summary>
    /// The list on screen can be imported from again (T73b): a reading step stopped for an import may have left a newer,
    /// unused list behind it. A complete list, or one whose incompleteness was confirmed, is actionable; the others not.
    /// </summary>
    public async Task ReactivateIPhoneListAsync(LibraryPaths paths, string sessionId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        var repository = new ImportSessionRepository(paths);
        if (await repository.GetByIdAsync(sessionId, cancellationToken).ConfigureAwait(false) is not { } session)
        {
            return;
        }

        var completed = string.Equals(session.ScanStatus, IPhoneMediaScanStatuses.Completed, StringComparison.Ordinal)
                        && string.Equals(session.ScanTerminationReason, IPhoneScanTerminationReasons.Exhausted, StringComparison.Ordinal);
        if (completed || session.PartialImportAcknowledged)
        {
            await repository.UpdateAsync(session with { IsActionable = true }, cancellationToken).ConfigureAwait(false);
        }

        await repository.InvalidateActionableIPhoneSessionsAsync(sessionId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Lists of earlier reading steps that were never imported from (T73b): they go, so the catalog doesn't grow.</summary>
    public Task DropUnusedIPhoneListsAsync(LibraryPaths paths, string keepSessionId, CancellationToken cancellationToken = default)
        => new ImportSessionRepository(paths).DeleteUnusedIPhoneListsAsync(keepSessionId, cancellationToken);

    /// <summary>
    /// The files that came to this iPhone since its previous visit (T73b, D: "New since last time"), by key: not changed on
    /// the phone, not imported, and not old files merely read for the first time (T73c).
    /// </summary>
    public async Task<IReadOnlySet<string>> GetIPhoneNewSinceLastVisitAsync(LibraryPaths paths, string deviceId, CancellationToken cancellationToken = default)
    {
        var store = new IPhoneMemoryStore(paths);
        if (await store.FindDeviceAsync(deviceId, cancellationToken).ConfigureAwait(false) is not { } device)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        return (await store.ListNewSinceLastVisitAsync(device, cancellationToken).ConfigureAwait(false))
            .Select(file => IPhoneMemoryKeys.File(file.Facts.FolderPath, file.Facts.Name, file.Facts.Size, file.Facts.CreatedAtUtc))
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The folders this iPhone doesn't show now though Pearl has seen them (T73c), and how many it does show.</summary>
    public async Task<IPhoneHiddenFolders?> GetIPhoneHiddenFoldersAsync(LibraryPaths paths, string deviceId, CancellationToken cancellationToken = default)
    {
        var store = new IPhoneMemoryStore(paths);
        if (await store.FindDeviceAsync(deviceId, cancellationToken).ConfigureAwait(false) is not { } device)
        {
            return null;
        }

        var folders = (await store.ListFoldersAsync(device.Id, cancellationToken).ConfigureAwait(false)).Where(folder => folder.AbsentSinceUtc is null).ToList();
        var hidden = folders.Where(folder => folder.MissingSinceUtc is not null).ToList();
        var since = device.PreviousVisitUtc ?? device.FirstSeenUtc;
        return new IPhoneHiddenFolders(
            device.Id,
            hidden.Select(folder => folder.Path).ToHashSet(StringComparer.Ordinal),
            folders.Count - hidden.Count,
            hidden.Any(folder => folder.MissingSinceUtc > since),
            folders.Where(folder => folder.MissingSinceUtc is null && folder.ReadAtUtc is not null && folder.ReadCount > 0).Sum(folder => Math.Max(0, (folder.ChildCount ?? 0) - folder.ReadCount)));
    }

    /// <summary>"Forget these months" (T73c, T77): Pearl's record only; the iPhone and the library don't change.</summary>
    public Task<int> ForgetHiddenIPhoneFoldersAsync(LibraryPaths paths, string id, CancellationToken cancellationToken = default)
        => new IPhoneMemoryStore(paths).ForgetHiddenFoldersAsync(id, cancellationToken);

    /// <summary>The iPhones Pearl has read from (Settings, T73b), the last connected first.</summary>
    public async Task<IReadOnlyList<IPhoneKnownDevice>> ListKnownIPhonesAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
        => await new IPhoneMemoryStore(paths).ListDevicesAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>How many files are saved for a known iPhone (Settings).</summary>
    public async Task<int> CountKnownIPhoneFilesAsync(LibraryPaths paths, string id, CancellationToken cancellationToken = default)
        => (await new IPhoneMemoryStore(paths).ListFilesAsync(id, cancellationToken: cancellationToken).ConfigureAwait(false)).Count;

    /// <summary>"Forget this iPhone" (T73b): what Pearl saved about it, from the library only. The iPhone isn't touched.</summary>
    public Task ForgetIPhoneAsync(LibraryPaths paths, string id, CancellationToken cancellationToken = default)
        => new IPhoneMemoryStore(paths).ForgetAsync(id, cancellationToken);

    public async Task<WpdDiagnosticDumpResult> GetIPhoneWpdDiagnosticsAsync(
        LibraryPaths paths,
        int maxDepth = 5,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        if (!useInProcessIPhoneScanner)
        {
            var helperResult = await iphoneWpdHelperProcessService
                .DumpAsync(paths.Root, maxDepth, limit, TimeSpan.FromSeconds(20), cancellationToken)
                .ConfigureAwait(false);
            return FromHelperDumpResult(helperResult);
        }

        var writer = new DiagnosticEventWriter(new DiagnosticEventRepository(paths).AddAsync);
        await writer.InfoAsync(
                DiagnosticModules.DeviceImport,
                DiagnosticEventCodes.IPhoneWpdEnumerationStarted,
                "iPhone WPD diagnostics requested from Desktop Import page.",
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        var result = await new WpdDiagnostics().DumpAsync(maxDepth, limit, cancellationToken).ConfigureAwait(false);
        await writer.InfoAsync(
                DiagnosticModules.DeviceImport,
                result.WarningCode ?? DiagnosticEventCodes.IPhoneWpdEnumerationCompleted,
                result.WarningMessage
                    ?? $"iPhone WPD diagnostics completed. Devices: {result.Devices.Count}, media samples: {result.Devices.Sum(device => device.SampleMedia.Count)}.",
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// The iPhone's own thumbnails of some items of a scan session, read into <paramref name="outputDirectory"/> (Pearl's
    /// temporary folder) by the isolated helper, as the scan and the import are. With an in-process scanner (tests, the
    /// design capture's pretend iPhone) the same reader logic runs here over the given stand-in, or reads nothing.
    /// </summary>
    public Task<IPhoneThumbnailBatchResult> FetchIPhoneThumbnailsAsync(
        LibraryPaths paths,
        string sessionId,
        IReadOnlyList<string> candidateIds,
        string outputDirectory,
        Action<string> onReady,
        CancellationToken cancellationToken = default)
    {
        if (!useInProcessIPhoneScanner)
        {
            return WaitThenAsync(() => iphoneWpdHelperProcessService.ThumbnailsAsync(paths.Root, sessionId, candidateIds, outputDirectory, onReady, cancellationToken));
        }

        if (iphoneThumbnailReader is null)
        {
            return Task.FromResult(new IPhoneThumbnailBatchResult(
                true,
                IPhoneThumbnailBatchStatuses.Completed,
                candidateIds.Select(id => new IPhoneThumbnailItemResult(id, IPhoneThumbnailStatuses.NoThumbnail)).ToArray()));
        }

        return Task.Run(
            () => new IPhonePreviewThumbnailFetcher(iphoneThumbnailReader).FetchAsync(
                paths,
                new IPhoneHelperThumbnailRequest(
                    IPhoneHelperThumbnailRequest.CurrentSchemaVersion,
                    sessionId,
                    candidateIds,
                    outputDirectory,
                    StopFilePath: null,
                    IPhonePreviewThumbnailFetcher.DefaultMaxBytesPerItem,
                    TimeoutSeconds: 60),
                onReady,
                cancellationToken),
            CancellationToken.None);
    }

    public Task<IReadOnlyList<ImportSessionItem>> GetIPhoneScanItemsAsync(
        LibraryPaths paths,
        string sessionId,
        CancellationToken cancellationToken = default)
        => Offload(() => new ImportSessionItemRepository(paths).ListBySessionIdAsync(sessionId, cancellationToken));

    public Task SetIPhoneItemSelectionAsync(
        LibraryPaths paths,
        string sessionId,
        string itemId,
        bool selected,
        CancellationToken cancellationToken = default)
        => WithWriteLockAsync(
            paths,
            "Desktop iPhone item selection",
            () => new ImportSessionItemRepository(paths).SetSelectionAsync(sessionId, itemId, selected, cancellationToken),
            cancellationToken);

    public Task SetIPhoneItemsSelectionAsync(
        LibraryPaths paths,
        string sessionId,
        IReadOnlyCollection<string> itemIds,
        bool selected,
        CancellationToken cancellationToken = default)
        => WithWriteLockAsync(
            paths,
            "Desktop iPhone batch item selection",
            () => new ImportSessionItemRepository(paths).SetSelectionAsync(sessionId, itemIds, selected, cancellationToken),
            cancellationToken);

    public Task<int> SelectIPhoneEligibleAsync(
        LibraryPaths paths,
        string sessionId,
        IReadOnlyCollection<IPhoneMediaPlanningStatus> statuses,
        CancellationToken cancellationToken = default)
        => WithWriteLockAsync(
            paths,
            "Desktop iPhone bulk selection",
            () => new ImportSessionItemRepository(paths).SelectEligibleAsync(sessionId, statuses, cancellationToken),
            cancellationToken);

    public Task ClearIPhoneSelectionAsync(
        LibraryPaths paths,
        string sessionId,
        CancellationToken cancellationToken = default)
        => WithWriteLockAsync(
            paths,
            "Desktop clear iPhone selection",
            () => new ImportSessionItemRepository(paths).ClearSelectionAsync(sessionId, cancellationToken),
            cancellationToken);

    public async Task AcknowledgePartialIPhoneScanAsync(
        LibraryPaths paths,
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        var repository = new ImportSessionRepository(paths);
        var session = await repository.GetByIdAsync(sessionId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The iPhone scan session was not found.");
        if (!string.Equals(session.ScanStatus, IPhoneMediaScanStatuses.Partial, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Only a partial scan requires acknowledgement.");
        }

        await repository.UpdateAsync(session with
        {
            IsActionable = true,
            PartialImportAcknowledged = true
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task<IPhoneImportExecutionResult> ImportIPhoneAsync(
        LibraryPaths paths,
        string importSessionId,
        IReadOnlyList<string> selectedItemIds,
        ImportOptions options,
        bool allowPartialScan,
        CancellationToken cancellationToken = default,
        IPhoneImportRunControl? runControl = null)
    {
        if (!useInProcessIPhoneImportExecutor)
        {
            return TrackImportAsync(() => WaitThenAsync(() => ImportIPhoneViaHelperAsync(paths, importSessionId, selectedItemIds, options, allowPartialScan, cancellationToken, runControl)));
        }

        return TrackImportAsync(() => WithWriteLockAsync(
            paths,
            "Desktop iPhone import",
            () => iphoneImportExecutor.ExecuteAsync(
                paths,
                new IPhoneImportRequest(
                    importSessionId,
                    selectedItemIds,
                    options,
                    ExpectedActiveSessionId: importSessionId,
                    AllowPartialScan: allowPartialScan,
                    ConfirmedDestinationFolderId: options.DestinationFolderId,
                    ConfirmedDestinationFolderPath: options.DestinationFolderPath,
                    ConfirmedSkipExactDuplicates: options.SkipExactDuplicates,
                    RunControl: runControl),
                cancellationToken),
            cancellationToken));
    }

    private async Task<IPhoneImportExecutionResult> ImportIPhoneViaHelperAsync(
        LibraryPaths paths,
        string importSessionId,
        IReadOnlyList<string> selectedItemIds,
        ImportOptions options,
        bool allowPartialScan,
        CancellationToken cancellationToken,
        IPhoneImportRunControl? runControl)
    {
        var helperResult = await iphoneWpdHelperProcessService
            .ImportAsync(paths.Root, importSessionId, selectedItemIds, options, allowPartialScan, limit: null, timeout: null, cancellationToken, runControl)
            .ConfigureAwait(false);
        return FromHelperImportResult(helperResult, options);
    }

    public Task<LibraryStorageSummary> GetStorageSummaryAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default)
        => Offload(() => storageSummaryService.GetStorageSummaryAsync(paths, cancellationToken));

    public Task<IReadOnlyList<LibraryFolder>> GetLibraryFoldersAsync(
        LibraryPaths paths,
        bool includeInactive = false,
        CancellationToken cancellationToken = default)
        => new LibraryFolderService().ListAsync(paths, includeInactive, cancellationToken);

    public Task<LibraryFolder> AddOrReactivateLibraryFolderAsync(
        LibraryPaths paths,
        string folderPath,
        LibraryFolderKind kind,
        bool makeDefaultImportDestination,
        CancellationToken cancellationToken = default)
        => WithWriteLockAsync(
            paths,
            "Desktop add library folder",
            () => new LibraryFolderService().AddOrReactivateAsync(
                paths,
                folderPath,
                kind,
                makeDefaultImportDestination,
                cancellationToken),
            cancellationToken);

    /// <summary>T127: the chosen folder takes the iPhone imports (a folder in the library, or inside one, as it is).</summary>
    public Task<(LibraryFolder Folder, bool AlreadyInLibrary)> UseForIPhoneImportsAsync(LibraryPaths paths, string folderPath, CancellationToken cancellationToken = default)
        => WithWriteLockAsync(
            paths,
            "Desktop choose iPhone import folder",
            () => new LibraryFolderService().UseForIPhoneImportsAsync(paths, folderPath, cancellationToken),
            cancellationToken);

    /// <summary>T114: the photo backups of a library, its catalog writes under the library write lock.</summary>
    public PhotoBackupService CreatePhotoBackupService(LibraryPaths paths)
        => new(paths, (write, token) => WithWriteLockAsync(paths, "Photo backups", write, token));

    /// <summary>T126: the folder leaves the library completely (records, previews, jobs), after a catalog backup.</summary>
    /// <param name="progress">T172: how far it is, 0 to 1 (see <see cref="LibraryFolderRemovalService.RemoveFolderAsync"/>).</param>
    public Task RemoveLibraryFolderAsync(
        LibraryPaths paths,
        string folderIdOrPath,
        CancellationToken cancellationToken = default,
        IProgress<double>? progress = null)
        => WithWriteLockAsync(
            paths,
            "Desktop remove library folder",
            () => Task.Run(() => new LibraryFolderService().RemoveAsync(paths, folderIdOrPath, cancellationToken, progress), cancellationToken),
            cancellationToken);

    /// <summary>
    /// T159 (D48): Similar photos' "Put N in Pearl Trash" for a month's groups, one transaction under the library write
    /// lock: the shots to remove go to Pearl Trash, the kept ones take over their albums and favorite. Keep the result
    /// for <see cref="UndoKeepAndTrashAsync"/> (Ctrl+Z).
    /// </summary>
    public Task<KeepAndTrashAction> KeepAndTrashAsync(LibraryPaths paths, IReadOnlyList<KeepAndTrashGroup> groups, CancellationToken cancellationToken = default)
        => Offload(() => new KeepAndTrashService(paths, (write, token) => WithWriteLockAsync(paths, "Similar photos", write, token)).ApplyAsync(groups, cancellationToken));

    /// <summary>T159: Ctrl+Z of <see cref="KeepAndTrashAsync"/>: its shots back from Pearl Trash, what it gave taken back.</summary>
    public Task<KeepAndTrashUndoResult> UndoKeepAndTrashAsync(LibraryPaths paths, KeepAndTrashAction action, CancellationToken cancellationToken = default)
        => Offload(() => new KeepAndTrashService(paths, (write, token) => WithWriteLockAsync(paths, "Similar photos", write, token)).UndoAsync(action, cancellationToken));

    /// <summary>The numbers for "Remove folder"'s question (T126).</summary>
    public Task<LibraryFolderRemovalPreview> PreviewLibraryFolderRemovalAsync(LibraryPaths paths, string folderId, CancellationToken cancellationToken = default)
        => Offload(() => new LibraryFolderRemovalService(paths).PreviewAsync(folderId, cancellationToken));

    /// <summary>
    /// T126: records of folders removed before D38 (kept hidden) leave the catalog, once, after a backup. Null when there
    /// were none.
    /// </summary>
    public Task<LibraryFolderRemovalResult?> RemoveRemovedFolderLeftoversAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
        => Offload(() => new LibraryFolderRemovalService(paths, (write, token) => WithWriteLockAsync(paths, "Remove records of removed folders", write, token))
            .RemoveLeftoversAsync(cancellationToken));

    /// <summary>One folder's numbers (its row in Library folders, T126).</summary>
    public Task<LibraryCounts> CountFolderAsync(LibraryPaths paths, string folderId, CancellationToken cancellationToken = default)
        => Offload(() => new LibraryCountsQuery(paths).GetAsync(cancellationToken, folderId));

    /// <summary>
    /// Brings one library folder's catalog in line with the disk: scans off the UI thread and holds the
    /// library write lock only while each batch is written. Never copies, moves or changes media files.
    /// </summary>
    public Task<LibraryRootReconcileResult> ReconcileLibraryFolderAsync(
        LibraryPaths paths,
        string folderId,
        IReadOnlyCollection<string>? scopeRelativeDirectories = null,
        IProgress<LibraryRootReconcileProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var reconciler = new LibraryRootReconciler(
            writeGate: (write, token) => WithWriteLockAsync(paths, "Library folder indexing", write, token));
        return Task.Run(
            () => reconciler.ReconcileAsync(paths, folderId, scopeRelativeDirectories, progress, cancellationToken),
            cancellationToken);
    }

    /// <summary>Adds (or re-adds) an existing folder as an indexed-in-place library folder and indexes it.</summary>
    public async Task<(LibraryFolder Folder, LibraryRootReconcileResult Result)> AddAndIndexLibraryFolderAsync(
        LibraryPaths paths,
        string folderPath,
        IProgress<LibraryRootReconcileProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        PearlLog.Info("import", $"Adding folder {folderPath}");
        var folder = await AddOrReactivateLibraryFolderAsync(
                paths,
                folderPath,
                LibraryFolderKind.UserMedia,
                makeDefaultImportDestination: false,
                cancellationToken)
            .ConfigureAwait(false);
        var result = await ReconcileLibraryFolderAsync(paths, folder.Id, null, progress, cancellationToken).ConfigureAwait(false);
        PearlLog.Info("import", FormattableString.Invariant($"Folder added: {folderPath}: {result.FilesSeen} files seen, {result.Added} new, {result.Changed} changed, {result.Missing} missing, {result.UnsupportedFiles} other files, in {result.Duration.TotalSeconds:0.0} s{(result.IsAvailable ? "" : " (folder not available)")}."));
        return (folder, result);
    }

    /// <summary>
    /// Runs metadata and Live Photo pairing jobs off the UI thread, a small batch per write lock so the
    /// catalog stays writable (favorites, albums) while a large backlog is processed. Thumbnails are not
    /// jobs here: the thumbnail service generates them.
    /// </summary>
    public Task<int> RunBackgroundJobsAsync(
        LibraryPaths paths,
        int limit = 200,
        CancellationToken cancellationToken = default)
        => RunBackgroundJobsAsync(paths, limit, includeDuplicateHashing: false, cancellationToken);

    /// <param name="includeDuplicateHashing">
    /// Also hash duplicate candidates for a short slice (<see cref="DuplicateHashingSlice"/>). Only the background loop
    /// asks for it, so work the user waits for (after an import) is never held up by hashing.
    /// </param>
    public Task<int> RunBackgroundJobsAsync(
        LibraryPaths paths,
        int limit,
        bool includeDuplicateHashing,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var metadata = MetadataRunnerFor(paths);
        return Task.Run(async () =>
        {
            // Metadata first: it gives photos their capture date, camera and orientation, which the user sees at once.
            // Files are read in parallel without the library lock; each batch is written in one short transaction.
            var processed = 0;
            var metadataLeft = 0;
            var countedAt = long.MinValue;
            var store = new MetadataBatchStore(paths);
            try
            {
                while (processed < limit)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // Reading photo details steps aside while the user scrolls (delayed, never skipped).
                    await InteractionGovernor.WaitForQuietAsync(cancellationToken).ConfigureAwait(false);
                    var batch = await metadata.RunBatchAsync(Math.Min(64, limit - processed), cancellationToken).ConfigureAwait(false);
                    if (batch == 0)
                    {
                        metadataLeft = 0;
                        break;
                    }

                    processed += batch;
                    // T94: the waiting files are counted in the catalog every few seconds, and near the end (the count
                    // takes tens of milliseconds on a large library); in between, what this run read is taken off.
                    if (Environment.TickCount64 - countedAt >= MetadataRecountInterval.TotalMilliseconds || metadataLeft <= batch)
                    {
                        metadataLeft = await store.CountPendingAsync(cancellationToken).ConfigureAwait(false);
                        countedAt = Environment.TickCount64;
                    }
                    else
                    {
                        metadataLeft -= batch;
                    }

                    MetadataProgress?.Invoke(this, new MetadataProgressUpdate(batch, metadataLeft));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The catalog was busy or a write failed: the details are retried on the next run, and the duplicate
                // check and the Live Photo pass below still get their turn (they never wait for details that fail).
                await ReportBackgroundFailureAsync(paths, "Reading photo details", ex).ConfigureAwait(false);
                metadataLeft = 0;
            }

            // T87: while photos still wait for their details, the duplicate check and the Live Photo pass (both read
            // many whole files) wait too, so they never take the disk from the dates. The caller comes back at once
            // when this run read details, so they follow as soon as the last photo has its details.
            if (metadataLeft > 0 && processed > 0)
            {
                return processed;
            }

            // Duplicate hashing after photo details (which the user sees) and before the Live Photo pass. It reads only
            // files whose size matches another file, yields to scrolling and pauses during imports; hashes are not
            // shown anywhere yet, so they are not counted as processed jobs (no catalog refresh for them).
            if (includeDuplicateHashing)
            {
                try
                {
                    var hashing = await RunDuplicateHashingAsync(paths, DuplicateHashingSlice, cancellationToken).ConfigureAwait(false);
                    DuplicateHashingHasMore = hashing.HasMore;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    DuplicateHashingHasMore = false;
                    await ReportBackgroundFailureAsync(paths, "Duplicate check", ex).ConfigureAwait(false);
                }
            }

            try
            {
                processed += await LinkLivePhotosIfRequestedAsync(paths, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await ReportBackgroundFailureAsync(paths, "Live Photo pairing", ex).ConfigureAwait(false);
            }

            return processed;
        }, cancellationToken);
    }

    /// <summary>
    /// Where the details pass hands each file it read, so the small thumbnail is made from the same bytes and the file is
    /// opened once (T88). Set by the window while its thumbnail service runs; without it, details are read alone.
    /// </summary>
    public Func<string, byte[]?, CancellationToken, Task>? ThumbnailSink
    {
        get => thumbnailSink;
        set
        {
            lock (metadataRunnerGate)
            {
                thumbnailSink = value;
                metadataRunner = null;
            }
        }
    }

    /// <summary>One details pass per open library: it keeps its reading order (planned once) between runs.</summary>
    private MetadataBatchRunner MetadataRunnerFor(LibraryPaths paths)
    {
        lock (metadataRunnerGate)
        {
            if (metadataRunner is { } runner
                && string.Equals(Path.GetFullPath(runner.Paths.Root), Path.GetFullPath(paths.Root), StringComparison.OrdinalIgnoreCase))
            {
                return runner;
            }

            return metadataRunner = new MetadataBatchRunner(
                paths,
                writeGate: (write, token) => WithWriteLockAsync(paths, "Reading photo details", write, token),
                thumbnailSink: thumbnailSink);
        }
    }

    private readonly object metadataRunnerGate = new();
    private MetadataBatchRunner? metadataRunner;
    private Func<string, byte[]?, CancellationToken, Task>? thumbnailSink;

    /// <summary>Raised (on a background thread) after each batch of photo details has been read.</summary>
    public event EventHandler<MetadataProgressUpdate>? MetadataProgress;

    /// <summary>Longest stretch of duplicate hashing in one background run; the loop comes back for more.</summary>
    public static TimeSpan DuplicateHashingSlice { get; } = TimeSpan.FromSeconds(15);

    /// <summary>How often the files still waiting for their details are counted in the catalog during a run (T94).</summary>
    private static readonly TimeSpan MetadataRecountInterval = TimeSpan.FromSeconds(5);

    /// <summary>Raised (on a background thread) after each file of the duplicate check (for a later progress indicator).</summary>
    public event EventHandler<HashBackfillProgress>? DuplicateHashProgress;

    /// <summary>The last duplicate-hashing slice stopped on time with candidates left.</summary>
    public bool DuplicateHashingHasMore { get; private set; }

    /// <summary>True while a folder or iPhone import runs; duplicate hashing waits until it is over.</summary>
    public bool IsImportRunning => Volatile.Read(ref activeImports) > 0;

    /// <summary>One slice of background duplicate hashing (see <see cref="HashBackfillRunner"/>).</summary>
    public async Task<HashBackfillPassResult> RunDuplicateHashingAsync(LibraryPaths paths, TimeSpan? budget, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var runner = new HashBackfillRunner(
            paths,
            writeGate: (write, token) => WithWriteLockAsync(paths, "Checking for duplicates", write, token),
            isPaused: () => IsImportRunning);
        runner.Progress += (_, progress) => DuplicateHashProgress?.Invoke(this, progress);
        return await Task.Run(() => runner.RunAsync(budget, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>T200 (D54): the map of Places' points, the number without a place, and their version.</summary>
    public Task<PhotoPlaceSet> GetPhotoPlacesAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
        => Task.Run(() => new PhotoPlaceStore(paths).ListAsync(cancellationToken), cancellationToken);

    /// <summary>T200: the photos of a place (a cluster's ids), newest first.</summary>
    public Task<IReadOnlyList<PhotoPlacePoint>> GetPhotoPlacesByIdsAsync(LibraryPaths paths, IReadOnlyCollection<string> assetIds, CancellationToken cancellationToken = default)
        => Task.Run(() => new PhotoPlaceStore(paths).ListByIdsAsync(assetIds, cancellationToken), cancellationToken);

    /// <summary>T200: the photos inside a rectangle of the map, newest first.</summary>
    public Task<IReadOnlyList<PhotoPlacePoint>> GetPhotoPlacesInAsync(LibraryPaths paths, PhotoPlaceBounds bounds, CancellationToken cancellationToken = default)
        => Task.Run(() => new PhotoPlaceStore(paths).ListInBoundsAsync(bounds, cancellationToken), cancellationToken);

    /// <summary>D56: the list behind "N photos without a place", newest first.</summary>
    public Task<IReadOnlyList<PhotoPlacePoint>> GetPhotosWithoutPlaceAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
        => Task.Run(() => new PhotoPlaceStore(paths).ListWithoutPlaceAsync(cancellationToken), cancellationToken);

    /// <summary>T200: the version of the map's data; the map reads its points again only when this moved.</summary>
    public Task<long> GetPhotoPlacesVersionAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
        => new PhotoPlaceStore(paths).GetVersionAsync(cancellationToken);

    private SimilarPhotosService? similarPhotos;

    /// <summary>
    /// T158: "Similar photos" for its screen (T160). Its background search writes under the library's write lock and
    /// waits while an import runs; the screen starts it (<see cref="ISimilarPhotosService.StartSearchAsync"/>), pauses
    /// and resumes it, and stops it when the library closes (<see cref="SimilarPhotosService.StopSearchAsync"/>).
    /// </summary>
    public SimilarPhotosService SimilarPhotos => similarPhotos ??= new SimilarPhotosService(
        writeGate: (paths, write, token) => WithWriteLockAsync(paths, "Finding similar photos", write, token),
        isBusy: () => IsImportRunning);

    private PeopleService? people;

    /// <summary>
    /// T205: People's engine (<see cref="PeopleService.RebuildSuggested"/> says when to offer a rebuild, D60). Off by default; once on, its background face search writes under the library's write lock,
    /// waits while an import runs, starts with the library and after new photos (the shell), and stops when the library
    /// closes. The People* methods below are what the People screen uses.
    /// </summary>
    public PeopleService People => people ??= new PeopleService(
        writeGate: (paths, write, token) => WithWriteLockAsync(paths, "Finding people", write, token),
        isBusy: () => IsImportRunning);

    /// <summary>T205: on or off, "checked N of M", faces, people, questions waiting, and whether people are being put together.</summary>
    public Task<PeopleStatus> GetPeopleStatusAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
        => Task.Run(() => People.GetStatusAsync(paths, cancellationToken), cancellationToken);

    /// <summary>T205: turns People on: the library is looked at once in the background, new photos as they come.</summary>
    public Task EnablePeopleAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
        => Task.Run(() => People.EnableAsync(paths, cancellationToken), cancellationToken);

    /// <summary>T205: "Turn off and erase face data" (answers and names too; the screen warns first).</summary>
    public Task<PeopleEraseResult> DisableAndErasePeopleAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
        => Task.Run(() => People.DisableAndEraseAsync(paths, cancellationToken), cancellationToken);

    /// <summary>T205: the face search goes on (nothing when People is off or every photo is looked at).</summary>
    public Task StartPeopleSearchAsync(LibraryPaths paths)
        => People.StartScanAsync(paths, CancellationToken.None);

    public Task StopPeopleSearchAsync() => people?.StopScanAsync() ?? Task.CompletedTask;

    public void PausePeopleSearch() => People.PauseScan();

    /// <summary>D60: the setting "pause the first look on battery" (Settings changes it; on by default).</summary>
    public void SetPeoplePauseOnBattery(bool pause) => People.PauseOnBattery = pause;

    public void ResumePeopleSearch() => People.ResumeScan();

    /// <summary>T205: "Rebuild people with your answers" (minutes; no file is read): "moved N faces, M left to review".</summary>
    public Task<PeopleRebuildResult> RebuildPeopleAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
        => Task.Run(() => People.RebuildAsync(paths, cancellationToken), cancellationToken);

    /// <summary>T205: "Rescan faces" (in the background, after a new model); answers stay.</summary>
    public Task RescanFacesAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
        => Task.Run(() => People.RescanFacesAsync(paths, cancellationToken), cancellationToken);

    /// <summary>T205: the People page: favorites in order, named, without a name, hidden; each with photos, cover and dates.</summary>
    public Task<PeopleList> ListPeopleAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
        => Task.Run(() => new PeopleStore(paths).ListPeopleAsync(cancellationToken), cancellationToken);

    /// <summary>T205: a person's photos, newest first (asset ids, as the library shows them).</summary>
    public Task<IReadOnlyList<string>> GetPersonPhotosAsync(LibraryPaths paths, string personId, CancellationToken cancellationToken = default)
        => Task.Run(() => new PeopleStore(paths).ListPersonPhotosAsync(personId, cancellationToken), cancellationToken);

    /// <summary>T205: photos with all of these people together, or with any of them; newest first.</summary>
    public Task<IReadOnlyList<string>> GetPhotosWithPeopleAsync(LibraryPaths paths, IReadOnlyCollection<string> personIds, PeopleMatch match, CancellationToken cancellationToken = default)
        => Task.Run(() => new PeopleStore(paths).ListPhotosWithAsync(personIds, match, cancellationToken), cancellationToken);

    /// <summary>T206: "Most often with…": who shares the most photos with this person.</summary>
    public Task<IReadOnlyList<PersonCompanion>> GetPersonCompanionsAsync(LibraryPaths paths, string personId, int limit = 6, CancellationToken cancellationToken = default)
        => Task.Run(() => new PeopleStore(paths).ListCompanionsAsync(personId, limit, cancellationToken), cancellationToken);

    /// <summary>T205: the faces of a photo (boxes on the upright photo, with their people).</summary>
    public Task<IReadOnlyList<PhotoFace>> GetPhotoFacesAsync(LibraryPaths paths, string assetId, CancellationToken cancellationToken = default)
        => Task.Run(() => new PeopleStore(paths).ListPhotoFacesAsync(assetId, cancellationToken), cancellationToken);

    /// <summary>T205: the "Review" page, the most useful questions first.</summary>
    public Task<PeopleQuestionPage> GetPeopleQuestionsAsync(LibraryPaths paths, int offset = 0, int limit = 50, CancellationToken cancellationToken = default)
        => Task.Run(() => new PeopleStore(paths).ListQuestionsAsync(offset, limit, cancellationToken), cancellationToken);

    /// <summary>T205: "Yes, this is them" or "No" (a hard rule) about one face.</summary>
    public Task AnswerFaceAsync(LibraryPaths paths, string faceId, string personId, FaceAnswerKind answer, CancellationToken cancellationToken = default)
        => Task.Run(() => People.AnswerFaceAsync(paths, faceId, personId, answer, cancellationToken), cancellationToken);

    /// <summary>T205: "This is…": not <paramref name="wrongPersonId"/> but <paramref name="personId"/>, or a new person (<paramref name="newName"/>, may be empty).</summary>
    public Task<string> AssignFaceAsync(LibraryPaths paths, string faceId, string? wrongPersonId, string? personId, string? newName, CancellationToken cancellationToken = default)
        => Task.Run(() => People.AssignFaceAsync(paths, faceId, wrongPersonId, personId, newName, cancellationToken), cancellationToken);

    /// <summary>T205: "Merge": <paramref name="fromPersonId"/> becomes part of <paramref name="intoPersonId"/>, for good.</summary>
    public Task MergePeopleAsync(LibraryPaths paths, string fromPersonId, string intoPersonId, CancellationToken cancellationToken = default)
        => Task.Run(() => People.MergeAsync(paths, fromPersonId, intoPersonId, cancellationToken), cancellationToken);

    /// <summary>T205: "Split": these faces are someone else; returns the new person.</summary>
    public Task<string> SplitPersonAsync(LibraryPaths paths, string personId, IReadOnlyCollection<string> faceIds, string? newName, CancellationToken cancellationToken = default)
        => Task.Run(() => People.SplitAsync(paths, personId, faceIds, newName, cancellationToken), cancellationToken);

    /// <summary>T205: "Different people": never asked again whether these two are one.</summary>
    public Task MarkPeopleDifferentAsync(LibraryPaths paths, string personA, string personB, CancellationToken cancellationToken = default)
        => Task.Run(() => People.MarkDifferentAsync(paths, personA, personB, cancellationToken), cancellationToken);

    public Task RenamePersonAsync(LibraryPaths paths, string personId, string? name, CancellationToken cancellationToken = default)
        => Task.Run(() => People.RenameAsync(paths, personId, name, cancellationToken), cancellationToken);

    public Task SetPersonHiddenAsync(LibraryPaths paths, string personId, bool hidden, CancellationToken cancellationToken = default)
        => Task.Run(() => People.SetHiddenAsync(paths, personId, hidden, cancellationToken), cancellationToken);

    public Task SetPersonFavoriteAsync(LibraryPaths paths, string personId, bool favorite, CancellationToken cancellationToken = default)
        => Task.Run(() => People.SetFavoriteAsync(paths, personId, favorite, cancellationToken), cancellationToken);

    public Task ReorderFavoritePeopleAsync(LibraryPaths paths, IReadOnlyList<string> personIds, CancellationToken cancellationToken = default)
        => Task.Run(() => People.ReorderFavoritesAsync(paths, personIds, cancellationToken), cancellationToken);

    /// <summary>T205: the cover, one of the person's faces (that face is confirmed for them too).</summary>
    public Task SetPersonCoverAsync(LibraryPaths paths, string personId, string faceId, CancellationToken cancellationToken = default)
        => Task.Run(() => People.SetCoverAsync(paths, personId, faceId, cancellationToken), cancellationToken);

    /// <summary>T205: the date of birth, if the person wants (null: none).</summary>
    public Task SetPersonBirthDateAsync(LibraryPaths paths, string personId, DateOnly? birthDate, CancellationToken cancellationToken = default)
        => Task.Run(() => People.SetBirthDateAsync(paths, personId, birthDate, cancellationToken), cancellationToken);

    /// <summary>
    /// T207: "Mark a face" in the viewer: a face Pearl did not find, in the box the person drew (fractions of the upright
    /// photo, as <see cref="PhotoFace.Box"/>), for <paramref name="personId"/> or a new person named <paramref name="newName"/>
    /// (both null: a new person without a name). A second or so (the photo is read, the box looked at closer). A box on a
    /// face Pearl had found gives that face to the person (<see cref="MarkedFace.WasFound"/>). Null: People cannot read the
    /// photo (a video, a missing or unreadable file). Works while People's first look runs.
    /// </summary>
    public Task<MarkedFace?> MarkFaceAsync(LibraryPaths paths, string assetId, FaceBox box, string? personId, string? newName, CancellationToken cancellationToken = default)
        => Task.Run(() => People.MarkFaceAsync(paths, assetId, box, personId, newName, cancellationToken), cancellationToken);

    /// <summary>T207: "Remove the marked face" (<see cref="PhotoFace.IsManual"/> faces only; false for one Pearl found).</summary>
    public Task<bool> RemoveMarkedFaceAsync(LibraryPaths paths, string faceId, CancellationToken cancellationToken = default)
        => Task.Run(() => People.RemoveMarkedFaceAsync(paths, faceId, cancellationToken), cancellationToken);

    /// <summary>T207: the tray's "Pause background work" holds People's search too (the shell sets it).</summary>
    public void SetPeopleBackgroundPaused(bool paused) => People.IsBackgroundPaused = paused;

    /// <summary>A page of exact-duplicate groups with each copy's state on disk (for the Duplicates screen).</summary>
    public Task<DuplicateGroupPage> ListDuplicateGroupsAsync(LibraryPaths paths, DuplicateGroupQuery query, CancellationToken cancellationToken = default)
        => Offload(() => new DuplicateGroupService(paths, duplicateRecycleBin).ListAsync(query, checkFiles: true, cancellationToken));

    /// <summary>One duplicate group as it is now, or null when it is no longer a group.</summary>
    public Task<DuplicateGroupView?> GetDuplicateGroupAsync(LibraryPaths paths, string sha256, CancellationToken cancellationToken = default)
        => Offload(() => new DuplicateGroupService(paths, duplicateRecycleBin).GetAsync(sha256, checkFiles: true, cancellationToken));

    /// <summary>The Duplicates screen's summary over every group, from the catalog only (no file is read).</summary>
    public Task<DuplicateSummary> GetDuplicateSummaryAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
        => Offload(async () =>
        {
            const int pageSize = 500;
            var service = new DuplicateGroupService(paths, duplicateRecycleBin);
            int groups = 0, extra = 0, withPearl = 0, onlyFolders = 0;
            long inOriginals = 0, inFolders = 0;
            for (var offset = 0; ; offset += pageSize)
            {
                var page = await service.ListAsync(new DuplicateGroupQuery(Offset: offset, Limit: pageSize), checkFiles: false, cancellationToken).ConfigureAwait(false);
                foreach (var group in page.Groups)
                {
                    groups++;
                    extra += group.CopyCount - 1;
                    inOriginals += group.ReclaimableBytesInOriginals;
                    inFolders += group.ExtraBytesInLibraryFolders;
                    if (group.Copies.Any(copy => copy.Location == DuplicateCopyLocation.PearlOriginals))
                    {
                        withPearl++;
                    }
                    else
                    {
                        onlyFolders++;
                    }
                }

                if (page.Groups.Count < pageSize)
                {
                    return new DuplicateSummary(groups, extra, inOriginals, inFolders, withPearl, onlyFolders);
                }
            }
        });

    /// <summary>How far the duplicate check is: files that may have an exact copy (same size as another) and how many are hashed.</summary>
    public Task<DuplicateCheckStatus> GetDuplicateCheckStatusAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
        => Offload(async () =>
        {
            var (candidates, hashed) = await new HashBackfillStore(paths).CountAsync(cancellationToken).ConfigureAwait(false);
            return new DuplicateCheckStatus(candidates, hashed);
        });

    /// <summary>Removes one copy of a duplicate group (see <see cref="DuplicateActionService"/> for every safety check).</summary>
    public Task<DuplicateActionResult> RemoveDuplicateCopyAsync(
        LibraryPaths paths,
        string sha256,
        string removeAssetId,
        DuplicateRemovalMode mode,
        string? keepAssetId = null,
        bool transferMemberships = true,
        CancellationToken cancellationToken = default)
        => Offload(() => CreateDuplicateActions(paths).RemoveCopyAsync(sha256, removeAssetId, mode, keepAssetId, transferMemberships, cancellationToken));

    /// <summary>Keeps one copy and removes the others (library-folder copies with <paramref name="libraryFolderMode"/>).</summary>
    public Task<DuplicateActionResult> KeepOneDuplicateAsync(
        LibraryPaths paths,
        string sha256,
        string keepAssetId,
        DuplicateRemovalMode libraryFolderMode,
        bool transferMemberships = true,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<string>? confirmedCopyIds = null)
        => Offload(() => CreateDuplicateActions(paths).KeepOneRemoveOthersAsync(sha256, keepAssetId, libraryFolderMode, transferMemberships, cancellationToken, confirmedCopyIds));

    /// <summary>"Keep all": the group is hidden until another copy joins it.</summary>
    public Task<DuplicateActionResult> KeepAllDuplicatesAsync(
        LibraryPaths paths,
        string sha256,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<string>? confirmedCopyIds = null)
        => Offload(() => CreateDuplicateActions(paths).KeepAllAsync(sha256, cancellationToken, confirmedCopyIds));

    private DuplicateActionService CreateDuplicateActions(LibraryPaths paths)
        => new(paths, writeGate: (write, token) => WithWriteLockAsync(paths, "Duplicates", write, token), recycleBin: duplicateRecycleBin);

    private async Task<T> TrackImportAsync<T>(Func<Task<T>> import)
    {
        Interlocked.Increment(ref activeImports);
        var kind = typeof(T) == typeof(IPhoneImportExecutionResult) ? "iPhone import" : "Folder import";
        PearlLog.Info("import", $"{kind} started.");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var result = await import().ConfigureAwait(false);
            PearlLog.Info("import", result switch
            {
                FolderImportExecutionResult folder => FormattableString.Invariant($"{kind} finished in {clock.Elapsed.TotalSeconds:0.0} s: {folder.TotalItems} items, {folder.ImportedCount} imported, {folder.SkippedDuplicates} duplicates skipped, {folder.FailedCount} failed, {folder.UnsupportedCount} unsupported{(folder.Stopped ? ", stopped" : "")}."),
                IPhoneImportExecutionResult phone => FormattableString.Invariant($"{kind} finished in {clock.Elapsed.TotalSeconds:0.0} s: {phone.TotalItems} items, {phone.ImportedCount} imported, {phone.SkippedDuplicates} duplicates skipped, {phone.FailedCount} failed, {phone.InaccessibleCount} not readable, {phone.UnsupportedCount} unsupported."),
                _ => FormattableString.Invariant($"{kind} finished in {clock.Elapsed.TotalSeconds:0.0} s.")
            });
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PearlLog.Error("import", FormattableString.Invariant($"{kind} failed after {clock.Elapsed.TotalSeconds:0.0} s."), ex);
            throw;
        }
        finally
        {
            Interlocked.Decrement(ref activeImports);
        }
    }

    /// <summary>Photo details still waiting to be read.</summary>
    public Task<int> CountPendingMetadataAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
        => Offload(() => new MetadataBatchStore(paths).CountPendingAsync(cancellationToken));

    /// <summary>
    /// Records why background work failed (library busy, unreadable file, ...) in Diagnostics instead of losing it.
    /// The same message is recorded once per session.
    /// </summary>
    public async Task ReportBackgroundFailureAsync(LibraryPaths paths, string operation, Exception exception)
    {
        var message = $"{operation} failed: {exception.GetType().Name}: {exception.Message}";
        if (!reportedBackgroundFailures.TryAdd(message, 0))
        {
            return;
        }

        // T110: with its stack in the work log (the catalog keeps the message).
        PearlLog.Warning("background", message, exception);

        try
        {
            await new DiagnosticEventRepository(paths).AddAsync(
                    new DiagnosticEvent(
                        Id: AssetId.New().Value,
                        Severity: DiagnosticSeverity.Warning,
                        Module: DiagnosticModules.Jobs,
                        EventCode: DiagnosticEventCodes.JobRetrying,
                        Message: message,
                        CreatedAtUtc: DateTimeOffset.UtcNow))
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Diagnostics are best effort; the work is retried on the next tick either way.
        }
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> reportedBackgroundFailures = new(StringComparer.Ordinal);

    /// <summary>Asks for a whole-library Live Photo pass (library opened, folder changed, import finished).</summary>
    public Task RequestLivePhotoLinkAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
        => Offload(() => new LivePhotoLinkStore(paths).RequestLinkAsync(cancellationToken));

    /// <summary>
    /// Runs the Live Photo linker when a pass was requested. Files are read without the library lock; the lock
    /// is held only while each batch of results is written. Returns 1 when a pass ran.
    /// </summary>
    public async Task<int> LinkLivePhotosIfRequestedAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
    {
        var store = new LivePhotoLinkStore(paths);
        if (await store.CountPendingLinkRequestsAsync(cancellationToken).ConfigureAwait(false) == 0)
        {
            return 0;
        }

        var startedAt = DateTimeOffset.UtcNow;
        var linker = new LivePhotoLinker(writeGate: (write, token) => WithWriteLockAsync(paths, "Live Photo linking", write, token));
        LivePhotoLinking?.Invoke(this, true);
        LivePhotoLinkResult result;
        try
        {
            result = await linker.LinkAsync(paths, cancellationToken).ConfigureAwait(false);
            await WithWriteLockAsync(paths, "Live Photo linking", () => store.CompleteLinkRequestsAsync(startedAt, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            LivePhotoLinking?.Invoke(this, false);
        }

        if (result.HasCatalogChanges)
        {
            LivePhotosLinked?.Invoke(this, result);
        }

        return 1;
    }

    /// <summary>Raised (on a background thread) when a Live Photo pass created or undid pairs.</summary>
    public event EventHandler<LivePhotoLinkResult>? LivePhotosLinked;

    /// <summary>T128: a Live Photo pass started (true) or ended (false), for the background work list.</summary>
    public event EventHandler<bool>? LivePhotoLinking;

    /// <summary>Complete Live Photo pairs: which photo is the logical item and which movie is its hidden part.</summary>
    public async Task<IReadOnlyList<(string StillAssetId, string MotionAssetId)>> ListCompleteLivePhotoPairsAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default)
    {
        var rows = await new LivePhotoLinkStore(paths).LoadPairsAsync(cancellationToken).ConfigureAwait(false);
        return rows
            .Where(row => row.Status == nameof(LivePhotoPairingStatus.Complete) && row.StillAssetId is not null && row.MotionAssetId is not null)
            .Select(row => (row.StillAssetId!, row.MotionAssetId!))
            .ToList();
    }

    public Task<LibraryAssetView?> GetAssetViewAsync(LibraryPaths paths, string assetId, CancellationToken cancellationToken = default)
        => Offload(() => catalogService.GetAssetViewByIdAsync(paths, assetId, cancellationToken));

    public Task<int> RecoverInterruptedJobsAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
        => Offload(() => new JobRepository(paths).RecoverInterruptedAsync(TimeSpan.FromMinutes(10), cancellationToken));

    public Task SetDefaultImportFolderAsync(
        LibraryPaths paths,
        string folderIdOrPath,
        CancellationToken cancellationToken = default)
        => WithWriteLockAsync(
            paths,
            "Desktop set default import folder",
            () => new LibraryFolderService().SetDefaultImportDestinationAsync(paths, folderIdOrPath, cancellationToken),
            cancellationToken);

    public Task<BackupStatusView> GetBackupStatusAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default)
        => Offload(() => backupService.GetBackupStatusAsync(paths, cancellationToken));

    public Task<DatabaseBackupInfo> BackupDatabaseAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default)
        => WithWriteLockAsync(
            paths,
            "Desktop database backup",
            () => backupService.BackupDatabaseAsync(paths, cancellationToken),
            cancellationToken);

    /// <summary>
    /// The weekly catalog backup when Pearl closes (only when due and turned on). Never throws: a failure is recorded
    /// and shown by Library Health at the next start.
    /// </summary>
    public async Task<AutomaticBackupOutcome> RunAutomaticCatalogBackupAsync(
        LibraryPaths paths,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        var automatic = new AutomaticCatalogBackup(backupService);
        if (!enabled || !automatic.IsDue(paths))
        {
            return await automatic.RunIfDueAsync(paths, enabled, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            return await WithWriteLockAsync(
                    paths,
                    "Automatic catalog backup",
                    () => automatic.RunIfDueAsync(paths, enabled, cancellationToken),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is LibraryLockException or OperationCanceledException or TimeoutException)
        {
            // The library was busy: recorded like any other failure; the copy is tried again the next time Pearl closes.
            var problem = $"The library was busy: {ex.Message}";
            await AutomaticCatalogBackup.RecordFailureAsync(paths, problem).ConfigureAwait(false);
            return new AutomaticBackupOutcome(AutomaticBackupResult.Failed, Problem: problem);
        }
    }

    /// <summary>Records whose file is gone while their folder is there (looked at on disk now).</summary>
    public Task<IReadOnlyList<MissingItem>> FindMissingItemsAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
        => Offload(() => new MissingItemsService(paths).FindAsync(cancellationToken));

    /// <summary>Removes the chosen records that are still missing, after a catalog backup; the catalog write holds the write lock.</summary>
    public Task<MissingItemsRemoval> RemoveMissingItemsAsync(LibraryPaths paths, IReadOnlyCollection<string> assetIds, CancellationToken cancellationToken = default)
        => Offload(() => new MissingItemsService(paths, (write, token) => WithWriteLockAsync(paths, "Remove missing items", write, token))
            .RemoveAsync(assetIds, cancellationToken));

    public Task<IReadOnlyList<DatabaseBackupInfo>> ListDatabaseBackupsAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default)
        => Offload(() => backupService.ListDatabaseBackupsAsync(paths, cancellationToken));

    public Task<string> ExportManifestAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default)
        => WithWriteLockAsync(
            paths,
            "Desktop manifest export",
            () => backupService.ExportManifestAsync(paths, cancellationToken: cancellationToken),
            cancellationToken);

    public Task MoveToTrashAsync(
        LibraryPaths paths,
        string assetId,
        string? reason = null,
        CancellationToken cancellationToken = default)
        => WithWriteLockAsync(
            paths,
            "Desktop move to trash",
            () => trashService.MoveToTrashAsync(paths, assetId, reason, cancellationToken),
            cancellationToken);

    public Task RestoreFromTrashAsync(
        LibraryPaths paths,
        string assetId,
        CancellationToken cancellationToken = default)
        => WithWriteLockAsync(
            paths,
            "Desktop restore from trash",
            () => trashService.RestoreAsync(paths, assetId, cancellationToken),
            cancellationToken);

    public Task PermanentlyDeleteAsync(
        LibraryPaths paths,
        string assetId,
        CancellationToken cancellationToken = default)
        => WithWriteLockAsync(
            paths,
            "Desktop permanent delete",
            () => trashService.PermanentlyDeleteAsync(paths, assetId, confirmPermanentDelete: true, cancellationToken),
            cancellationToken);

    public async Task<JobSnapshot> GetJobsAsync(
        LibraryPaths paths,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        var repository = new JobRepository(paths);
        var pending = await repository.CountByStatusAsync(JobStatus.Pending, cancellationToken).ConfigureAwait(false)
            + await repository.CountByStatusAsync(JobStatus.Retrying, cancellationToken).ConfigureAwait(false);
        return new JobSnapshot(
            RecentJobs: await repository.ListRecentAsync(limit, cancellationToken).ConfigureAwait(false),
            PendingCount: pending,
            RunningCount: await repository.CountByStatusAsync(JobStatus.Running, cancellationToken).ConfigureAwait(false),
            CompletedCount: await repository.CountByStatusAsync(JobStatus.Completed, cancellationToken).ConfigureAwait(false),
            FailedCount: await repository.CountByStatusAsync(JobStatus.Failed, cancellationToken).ConfigureAwait(false));
    }

    public Task<int> RetryFailedJobsAsync(
        LibraryPaths paths,
        int limit = 100,
        CancellationToken cancellationToken = default)
        => WithWriteLockAsync(
            paths,
            "Desktop retry failed jobs",
            async () =>
            {
                var retried = await new JobRepository(paths).RetryFailedAsync(limit, cancellationToken).ConfigureAwait(false);
                await new DiagnosticEventRepository(paths).AddAsync(
                        new DiagnosticEvent(
                            Id: AssetId.New().Value,
                            Severity: DiagnosticSeverity.Info,
                            Module: DiagnosticModules.Jobs,
                            EventCode: DiagnosticEventCodes.FailedJobsRetried,
                            Message: $"Retryable failed jobs requeued from Desktop: {retried}.",
                            CreatedAtUtc: DateTimeOffset.UtcNow),
                        cancellationToken)
                    .ConfigureAwait(false);
                return retried;
            },
            cancellationToken);

    /// <summary>
    /// Copies a folder into the library (Staging, verification, SHA-256, duplicate policy). <paramref name="control"/>
    /// receives progress after each file and can stop the copy between files.
    /// </summary>
    public Task<FolderImportExecutionResult> ImportFolderAsync(
        LibraryPaths paths,
        string sourceFolderPath,
        ImportOptions? options = null,
        CancellationToken cancellationToken = default,
        FolderImportRunControl? control = null)
    {
        var planner = new FolderImportPlanner();
        var executor = new FolderImportExecutor(planner: planner);
        return TrackImportAsync(() => WithWriteLockAsync(
            paths,
            "Desktop folder import",
            () => executor.PlanAndExecuteAsync(paths, sourceFolderPath, options ?? ImportOptions.Default, control, cancellationToken),
            cancellationToken));
    }

    /// <summary>Counts and samples a folder before import; <paramref name="filesFound"/> hears the running file count.</summary>
    /// <summary>
    /// How many of a folder's files are already in the library, from the catalog alone (path, or name and size; no file
    /// is read): said before an import, as the iPhone page does (T55, I16).
    /// </summary>
    public Task<int> CountAlreadyInLibraryAsync(
        LibraryPaths paths,
        IReadOnlyCollection<FolderImportPreviewFile> files,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return Task.Run(
            () => new AlreadyInLibraryLookup(paths).CountAsync(files.Select(file => (file.SourcePath, file.Filename, file.FileSize)).ToArray(), cancellationToken),
            cancellationToken);
    }

    public Task<FolderImportPreview> PreviewFolderImportAsync(
        LibraryPaths paths,
        string sourceFolderPath,
        CancellationToken cancellationToken = default,
        IProgress<int>? filesFound = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var fullSource = Path.GetFullPath(sourceFolderPath);
        ImportSourceSafetyGuard.EnsureFolderSourceIsOutsideLibrary(paths, fullSource);
        return folderImportPreviewService is FolderImportPreviewService service
            ? Task.Run(() => service.PreviewAsync(fullSource, filesFound, cancellationToken), cancellationToken)
            : folderImportPreviewService.PreviewAsync(fullSource, cancellationToken);
    }

    public Task RefreshAssetMetadataAsync(
        LibraryPaths paths,
        string assetId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (string.IsNullOrWhiteSpace(assetId))
        {
            throw new ArgumentException("Asset id cannot be empty.", nameof(assetId));
        }

        return WithWriteLockAsync(paths, "Refresh asset metadata", async () =>
        {
            var repository = new JobRepository(paths);
            var existing = (await repository.ListByAssetIdAsync(assetId, cancellationToken).ConfigureAwait(false))
                .Where(job => job.JobType == JobTypes.ExtractMetadata)
                .OrderByDescending(job => job.CreatedAtUtc)
                .FirstOrDefault();
            var now = DateTimeOffset.UtcNow;
            Job refreshJob;
            if (existing is null)
            {
                refreshJob = new Job(
                    Id: AssetId.New().Value,
                    JobType: JobTypes.ExtractMetadata,
                    Status: JobStatus.Pending,
                    CreatedAtUtc: now,
                    UpdatedAtUtc: now,
                    AssetId: assetId,
                    Priority: int.MaxValue);
                await repository.AddAsync(refreshJob, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                refreshJob = existing with
                {
                    Status = JobStatus.Pending,
                    Priority = int.MaxValue,
                    AttemptCount = 0,
                    LastError = null,
                    UpdatedAtUtc = now
                };
                await repository.UpdateAsync(refreshJob, cancellationToken).ConfigureAwait(false);
            }

            var runner = new JobRunner(
                paths,
                [new ExtractMetadataJobHandler(paths)],
                repository,
                skipUnhandledJobs: true);
            await runner.RunPendingAsync(1, cancellationToken).ConfigureAwait(false);
            var completed = await repository.GetByIdAsync(refreshJob.Id, cancellationToken).ConfigureAwait(false);
            if (completed?.Status != JobStatus.Completed)
            {
                throw new InvalidOperationException(completed?.LastError ?? "Metadata extraction did not complete.");
            }
        }, cancellationToken);
    }

    private static IPhoneMediaScanResult FromHelperScanResult(IPhoneWpdHelperResult result)
    {
        var now = DateTimeOffset.UtcNow;
        var device = result.Devices.Count == 0
            ? null
            : ToDeviceView(result.Devices[0], now);
        var candidates = result.Candidates
            .Select(candidate => ToMediaCandidate(candidate, device))
            .ToArray();
        var warnings = result.Warnings
            .Select(warning => new IPhoneMediaScanWarning(
                result.ErrorCode ?? DiagnosticEventCodes.IPhoneWpdEnumerationFailed,
                warning,
                IPhoneDeviceStatusMessages.GetRecommendedAction(IPhoneDeviceAccessStatus.MediaNotAccessible)))
            .ToArray();
        if (!result.Ok && warnings.Length == 0)
        {
            warnings =
            [
                new IPhoneMediaScanWarning(
                    result.ErrorCode ?? DiagnosticEventCodes.IPhoneWpdHelperCrashed,
                    result.ErrorMessage ?? Strings.IPhoneHelper_Failed,
                    Strings.IPhoneHelper_FailedAction)
            ];
        }

        return new IPhoneMediaScanResult(
            ScanId: AssetId.New().Value,
            Device: device,
            StartedAtUtc: now.AddMilliseconds(-Math.Max(0, result.ElapsedMs)),
            FinishedAtUtc: now,
            Candidates: candidates,
            Warnings: warnings,
            UserMessage: result.ErrorMessage ?? BuildHelperScanMessage(result),
            ImportSessionId: result.ImportSessionId,
            BackendName: result.Backend,
            ScanStatus: result.Status switch
            {
                IPhoneWpdHelperStatuses.Completed when result.TerminationReason == IPhoneScanTerminationReasons.Exhausted => IPhoneMediaScanStatuses.Completed,
                IPhoneWpdHelperStatuses.Partial => IPhoneMediaScanStatuses.Partial,
                IPhoneWpdHelperStatuses.TimedOut => IPhoneMediaScanStatuses.TimedOut,
                IPhoneWpdHelperStatuses.Cancelled => IPhoneMediaScanStatuses.Cancelled,
                _ => IPhoneMediaScanStatuses.Failed
            },
            IsFreshScan: result.IsFreshScan,
            TraversalLimit: result.TraversalLimit,
            ObjectsVisited: result.ObjectCount,
            FoldersVisited: result.FolderCount,
            TerminationReason: result.TerminationReason,
            DepthLimit: result.DepthLimit,
            DepthLimitReached: result.DepthLimitReached,
            Provenance: result.Provenance);
    }

    private static async Task<IPhoneMediaScanResult> HydrateHelperScanCandidatesAsync(
        LibraryPaths paths,
        IPhoneMediaScanResult result,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(result.ImportSessionId))
        {
            return result;
        }

        var items = await new ImportSessionItemRepository(paths)
            .ListBySessionIdAsync(result.ImportSessionId, cancellationToken)
            .ConfigureAwait(false);
        if (items.Count == 0)
        {
            return result;
        }

        var device = result.Device;
        var provenance = result.Provenance is null
            ? null
            : result.Provenance with
            {
                CandidatesHydratedByDesktop = items.Count,
                CandidatesVisibleInDesktop = items.Count,
                HydrationFilter = "none"
            };
        if (provenance is not null)
        {
            var sessionRepository = new ImportSessionRepository(paths);
            var session = await sessionRepository.GetByIdAsync(result.ImportSessionId, cancellationToken).ConfigureAwait(false);
            if (session is not null)
            {
                await sessionRepository.UpdateAsync(
                    session with { ScanProvenanceJson = System.Text.Json.JsonSerializer.Serialize(provenance) },
                    cancellationToken).ConfigureAwait(false);
            }
        }

        return result with
        {
            Candidates = items.Select(item => ToMediaCandidate(item, device)).ToArray(),
            Provenance = provenance
        };
    }

    private static WpdDiagnosticDumpResult FromHelperDumpResult(IPhoneWpdHelperResult result)
    {
        var devices = result.Devices
            .Select(device => new WpdDiagnosticDeviceSummary(
                DisplayName: device.DisplayName,
                Manufacturer: device.Manufacturer,
                Description: device.Model,
                StableHashShort: device.DeviceIdHash ?? "-",
                ObjectCount: result.ObjectCount ?? 0,
                RootChildCount: 0,
                DcimObjectCount: result.DcimObjectCount ?? 0,
                MediaObjectCount: result.MediaObjectCount ?? result.CandidateCount,
                ExtensionCounts: result.Candidates
                    .GroupBy(candidate => candidate.Extension.TrimStart('.').ToLowerInvariant())
                    .Where(group => !string.IsNullOrWhiteSpace(group.Key))
                    .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase),
                SampleMedia: result.Candidates
                    .Select(candidate => new WpdObjectInfo(
                        DeviceId: device.DeviceIdHash ?? "-",
                        ObjectId: candidate.ObjectIdHash ?? candidate.CandidateId,
                        ParentObjectId: null,
                        Name: candidate.Filename,
                        OriginalFilename: candidate.Filename,
                        Size: candidate.SizeBytes,
                        ModifiedAtUtc: candidate.TakenAtUtc))
                    .ToArray(),
                WarningCode: result.Ok ? null : result.ErrorCode,
                WarningMessage: result.Ok ? null : result.ErrorMessage))
            .ToArray();
        return new WpdDiagnosticDumpResult(
            CapturedAtUtc: DateTimeOffset.UtcNow,
            Devices: devices,
            WarningCode: result.Ok ? null : result.ErrorCode,
            WarningMessage: result.Ok ? null : result.ErrorMessage);
    }

    private static IPhoneImportExecutionResult FromHelperImportResult(
        IPhoneWpdHelperResult result,
        ImportOptions options)
    {
        var now = DateTimeOffset.UtcNow;
        if (result.ImportReport is not { } report)
        {
            return new IPhoneImportExecutionResult(
                SessionId: result.ImportSessionId ?? "-",
                TotalItems: 0,
                ImportedCount: 0,
                SkippedDuplicates: 0,
                ImportedDuplicatesCount: 0,
                FailedCount: result.Ok ? 0 : 1,
                InaccessibleCount: 0,
                UnsupportedCount: 0,
                SkipExactDuplicates: options.SkipExactDuplicates,
                StartedAtUtc: now,
                FinishedAtUtc: now,
                ImportedAssetIds: [],
                Errors: result.Ok
                    ? []
                    :
                    [
                        new ImportExecutionError(
                            ItemId: "-",
                            SourcePath: null,
                            ErrorCode: result.ErrorCode ?? DiagnosticEventCodes.IPhoneWpdHelperCrashed,
                            Message: result.ErrorMessage ?? Strings.IPhoneHelper_Failed)
                    ],
                Warnings: result.Warnings,
                UserMessage: result.ErrorMessage ?? Strings.IPhoneHelper_NoImportReport);
        }

        var itemResults = report.ItemResults
            .Select(item => new IPhoneImportItemResult(
                CandidateId: item.CandidateId,
                OriginalFilename: item.Filename,
                MediaType: MediaType.Photo,
                FileSize: null,
                Status: Enum.TryParse<IPhoneImportItemStatus>(item.Status, out var status) ? status : IPhoneImportItemStatus.Failed,
                ErrorCode: item.ErrorCode,
                ErrorMessage: item.ErrorMessage,
                RecoveryActions: IPhoneImportErrorAdvisor.GetRecoveryActions(item.ErrorCode)))
            .ToArray();

        return new IPhoneImportExecutionResult(
            SessionId: report.SessionId,
            TotalItems: report.TotalItems,
            ImportedCount: report.ImportedCount,
            SkippedDuplicates: report.SkippedDuplicates,
            ImportedDuplicatesCount: report.ImportedDuplicatesCount,
            FailedCount: report.FailedCount,
            InaccessibleCount: report.InaccessibleCount,
            UnsupportedCount: report.UnsupportedCount,
            SkipExactDuplicates: report.SkipExactDuplicates,
            StartedAtUtc: now.AddMilliseconds(-Math.Max(0, result.ElapsedMs)),
            FinishedAtUtc: now,
            ImportedAssetIds: Enumerable.Range(0, Math.Max(0, report.ImportedCount))
                .Select(index => $"helper-imported-{index}")
                .ToArray(),
            Errors: itemResults
                .Where(item => item.Status is not IPhoneImportItemStatus.Imported and not IPhoneImportItemStatus.SkippedDuplicate and not IPhoneImportItemStatus.ImportedDuplicate)
                .Select(item => new ImportExecutionError(item.CandidateId, null, item.ErrorCode ?? IPhoneImportErrorCodes.Unknown, item.ErrorMessage ?? "iPhone helper import item failed."))
                .ToArray(),
            DeviceDisplayName: result.Devices.FirstOrDefault()?.DisplayName,
            Warnings: report.Warnings,
            UserMessage: report.UserMessage ?? result.ErrorMessage,
            PossiblyICloudCount: report.PossiblyICloudCount,
            DeviceDisconnectedCount: report.DeviceDisconnectedCount,
            AccessDeniedCount: report.AccessDeniedCount,
            ItemResults: itemResults,
            Stopped: report.Stopped,
            NotStartedCount: report.NotStartedCount,
            StopReason: report.StopReason);
    }

    private static IPhoneDeviceView ToDeviceView(IPhoneWpdHelperDevice device, DateTimeOffset lastSeenAtUtc)
    {
        var status = Enum.TryParse<IPhoneDeviceAccessStatus>(device.AccessStatus, out var parsed)
            ? parsed
            : IPhoneDeviceAccessStatus.Unknown;
        return new IPhoneDeviceView(
            DeviceId: $"iphone-{device.DeviceIdHash ?? "helper"}",
            DisplayName: device.DisplayName,
            BackendKind: DeviceImportBackendKind.Wpd,
            AccessStatus: status,
            IsAccessible: status == IPhoneDeviceAccessStatus.Accessible,
            LastSeenAtUtc: lastSeenAtUtc,
            UserMessage: IPhoneDeviceStatusMessages.GetUserMessage(status),
            RecommendedAction: IPhoneDeviceStatusMessages.GetRecommendedAction(status),
            Model: device.Model,
            Manufacturer: device.Manufacturer,
            StableDeviceHash: device.DeviceIdHash);
    }

    private static IPhoneMediaCandidate ToMediaCandidate(
        IPhoneWpdHelperCandidate candidate,
        IPhoneDeviceView? device)
    {
        var planningStatus = Enum.TryParse<IPhoneMediaPlanningStatus>(candidate.PlanningStatus, out var parsedPlanningStatus)
            ? parsedPlanningStatus
            : IPhoneMediaPlanningStatus.Unknown;
        var mediaType = Enum.TryParse<MediaType>(candidate.MediaType, out var parsedMediaType)
            ? parsedMediaType
            : MediaType.Photo;
        return new IPhoneMediaCandidate(
            CandidateId: candidate.CandidateId,
            DeviceId: device?.DeviceId ?? "iphone-helper",
            DeviceDisplayName: device?.DisplayName ?? "iPhone",
            OriginalFilename: candidate.Filename,
            Extension: candidate.Extension.TrimStart('.'),
            MediaTypeGuess: mediaType,
            FastFingerprint: candidate.ObjectIdHash ?? candidate.CandidateId,
            PlanningStatus: planningStatus,
            AccessStatus: IPhoneMediaAccessStatus.Readable,
            SourceObjectId: candidate.ObjectIdHash,
            SourcePath: candidate.ObjectIdHash is null ? null : $"wpd://{candidate.ObjectIdHash}",
            FileSize: candidate.SizeBytes,
            ModifiedAtUtc: candidate.TakenAtUtc);
    }

    private static IPhoneMediaCandidate ToMediaCandidate(
        ImportSessionItem item,
        IPhoneDeviceView? device)
    {
        var planningStatus = Enum.TryParse<IPhoneMediaPlanningStatus>(item.PlanningStatus, out var parsedPlanningStatus)
            ? parsedPlanningStatus
            : IPhoneMediaPlanningStatus.Unknown;
        var mediaType = Enum.TryParse<MediaType>(item.MediaType, out var parsedMediaType)
            ? parsedMediaType
            : MediaType.Photo;
        var accessStatus = Enum.TryParse<IPhoneMediaAccessStatus>(item.AccessStatus, out var parsedAccessStatus)
            ? parsedAccessStatus
            : IPhoneMediaAccessStatus.Unknown;
        return new IPhoneMediaCandidate(
            CandidateId: item.Id,
            DeviceId: device?.DeviceId ?? "iphone-helper",
            DeviceDisplayName: device?.DisplayName ?? "iPhone",
            OriginalFilename: item.SourceName,
            Extension: Path.GetExtension(item.SourceName).TrimStart('.'),
            MediaTypeGuess: mediaType,
            FastFingerprint: item.Id,
            PlanningStatus: planningStatus,
            AccessStatus: accessStatus,
            SourceObjectId: item.SourcePath,
            SourcePath: item.SourcePath,
            ParentPath: item.SourceFolder,
            FileSize: item.FileSize,
            CreatedAtUtc: item.CapturedAtUtc,
            ModifiedAtUtc: item.ModifiedAtUtc,
            WarningCode: item.ErrorCode,
            WarningMessage: item.ErrorMessage);
    }

    private static string BuildHelperScanMessage(IPhoneWpdHelperResult result)
        => result.Status switch
        {
            IPhoneWpdHelperStatuses.NoDevice => IPhoneDeviceStatusMessages.NoDeviceMessage,
            IPhoneWpdHelperStatuses.TimedOut => Strings.IPhoneHelper_ScanTimedOut,
            IPhoneWpdHelperStatuses.Crashed => Strings.IPhoneHelper_ScanCrashed,
            IPhoneWpdHelperStatuses.InvalidJson => Strings.IPhoneHelper_ScanInvalidOutput,
            IPhoneWpdHelperStatuses.MediaNotAccessible => Strings.IPhoneHelper_ScanMediaNotAccessible,
            _ => result.CandidateCount == 0
                ? Strings.IPhoneHelper_ScanFoundNothing
                : Strings.IPhoneHelper_ScanCompleted
        };

    /// <summary>
    /// Runs catalog work on the thread pool. Microsoft.Data.Sqlite executes "async" commands synchronously, so
    /// without this every query awaited by the UI would block the UI thread for its whole duration.
    /// </summary>
    private static Task<T> Offload<T>(Func<Task<T>> work) => Task.Run(work);

    private static Task Offload(Func<Task> work) => Task.Run(work);

    /// <summary>
    /// T137: writes that move or copy files (imports, Trash, duplicates, a catalog restore) and record them item by item:
    /// not one transaction, so never made a second time when they find the catalog busy.
    /// </summary>
    private static readonly HashSet<string> WritesNotRepeated = new(StringComparer.Ordinal)
    {
        "Desktop iPhone import",
        "Desktop folder import",
        "Desktop move to trash",
        "Desktop restore from trash",
        "Desktop permanent delete",
        "Duplicates",
        "Catalog restore",
        "Catalog recovery",
        "Startup recovery"
    };

    /// <summary>
    /// The library write lock, then the write. T137: a write that still finds the catalog busy after SQLite's wait is
    /// made again after a pause (<see cref="CatalogWriteRetry"/>), except <see cref="WritesNotRepeated"/>.
    /// </summary>
    private async Task<T> WithWriteLockAsync<T>(
        LibraryPaths paths,
        string owner,
        Func<Task<T>> action,
        CancellationToken cancellationToken)
    {
        var retryWhenBusy = !WritesNotRepeated.Contains(owner);
        // Off the UI thread: acquiring the lock and the write itself are synchronous file and SQLite work.
        return await Task.Run(
                async () =>
                {
                    await using var handle = await lockService.AcquireAsync(
                            paths,
                            LibraryLockMode.Write,
                            LibraryLockOptions.Default(LibraryLockMode.Write) with { Owner = owner, Timeout = TimeSpan.FromSeconds(5), AllowWait = true },
                            cancellationToken)
                        .ConfigureAwait(false);
                    return retryWhenBusy
                        ? await CatalogWriteRetry.RunAsync(owner, action, cancellationToken).ConfigureAwait(false)
                        : await action().ConfigureAwait(false);
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    private Task WithWriteLockAsync(
        LibraryPaths paths,
        string owner,
        Func<Task> action,
        CancellationToken cancellationToken)
        => WithWriteLockAsync<bool>(
            paths,
            owner,
            async () =>
            {
                await action().ConfigureAwait(false);
                return true;
            },
            cancellationToken);
}

public sealed record JobSnapshot(
    IReadOnlyList<Job> RecentJobs,
    int PendingCount,
    int RunningCount,
    int CompletedCount,
    int FailedCount);

/// <summary>Progress of the photo-details pass: how many were just read and how many still wait.</summary>
public sealed record MetadataProgressUpdate(int Processed, int Remaining);
