using System.Collections.Concurrent;
using System.IO;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using PearlPhotos.Workers;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// Background services of an open library: the thumbnail service (previews by viewport priority), the library
/// folder monitor (index-in-place folders kept in sync with the disk) and the metadata job loop. Nothing here
/// runs on the UI thread except applying results; nothing here writes to media files.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    private const int ThumbnailsAwaitedAfterImport = CatalogPageSize;

    private readonly SynchronizationContext? uiContext = SynchronizationContext.Current;
    private readonly ConcurrentQueue<ThumbnailUpdate> pendingThumbnailUpdates = new();
    private readonly SemaphoreSlim backgroundJobsSignal = new(0);
    private ThumbnailService? thumbnailService;
    private LibraryFolderMonitor? folderMonitor;
    private CancellationTokenSource? libraryServicesCancellation;
    private Task? backgroundJobsLoop;
    private int thumbnailFlushScheduled;
    private int catalogRefreshScheduled;
    private bool catalogRefreshPending;
    private bool isLibraryIndexing;
    private string libraryIndexingStatus = "";
    private AsyncRelayCommand? addFolderInPlaceCommand;
    private RelayCommand? retryThumbnailCommand;

    /// <summary>
    /// Enables the long-running parts: backlog thumbnails, folder watching and periodic reconciliation, the
    /// metadata job loop. The desktop app turns this on; view model tests keep it off and await work explicitly.
    /// </summary>
    public bool EnableBackgroundWork { get; set; }

    public ICommand AddFolderInPlaceCommand
        => addFolderInPlaceCommand ??= new AsyncRelayCommand(AddFolderInPlaceAsync, () => HasLibrary && HasImportSourcePath && !isLibraryIndexing);

    /// <summary>T100 stage C (D29): "Set date…" on a DVD movie: the date the person gives it, in Pearl's catalog only.</summary>
    public ICommand SetDvdDateCommand
        => setDvdDateCommand ??= new RelayCommand(parameter =>
        {
            if ((parameter as LibraryAssetTileViewModel ?? ContextAsset) is { IsDvdMovie: true } tile)
            {
                ObserveBackgroundFault(SetDvdDateAsync(tile));
            }
        });

    private ICommand? setDvdDateCommand;

    /// <summary>Asks for the date (a test sets this), null when the person cancels.</summary>
    internal Func<DateTimeOffset?, (bool Changed, DateTimeOffset? Date)> AskDvdDate { get; set; } = DvdDateWindow.Ask;

    private async Task SetDvdDateAsync(LibraryAssetTileViewModel tile)
    {
        if (currentPaths is not { } paths)
        {
            return;
        }

        var store = new DvdMovieStore(paths);
        var movie = await Task.Run(() => store.FindAsync(tile.AssetId)).ConfigureAwait(true);
        if (movie is null)
        {
            return;
        }

        var (changed, date) = AskDvdDate(movie.UserDateUtc);
        if (!changed)
        {
            return;
        }

        await Task.Run(() => store.SetUserDateAsync(tile.AssetId, date)).ConfigureAwait(true);
        StatusMessage = date is { } given
            ? PearlText.Format(Strings.DvdDate_Saved, PearlText.Date(given.ToLocalTime(), "d MMMM yyyy"))
            : Strings.DvdDate_Cleared;
        await RefreshCatalogAsync().ConfigureAwait(true);
    }

    public ICommand RetryThumbnailCommand
        => retryThumbnailCommand ??= new RelayCommand(parameter =>
        {
            if ((parameter as LibraryAssetTileViewModel ?? ContextAsset) is { } tile)
            {
                ObserveBackgroundFault(RetryThumbnailAsync(tile));
            }
        });

    public bool IsLibraryIndexing
    {
        get => isLibraryIndexing;
        private set
        {
            if (SetProperty(ref isLibraryIndexing, value))
            {
                UpdateBackgroundHold();
                addFolderInPlaceCommand?.RaiseCanExecuteChanged();
                RaiseLibraryLifecycleCommands();
            }
        }
    }

    public string LibraryIndexingStatus
    {
        get => libraryIndexingStatus;
        private set
        {
            if (SetProperty(ref libraryIndexingStatus, value))
            {
                OnPropertyChanged(nameof(HasLibraryIndexingStatus));
            }
        }
    }

    public bool HasLibraryIndexingStatus => !string.IsNullOrWhiteSpace(LibraryIndexingStatus);

    /// <summary>Folder Import page: add the chosen folder to the library, indexed where it is.</summary>
    public Task AddFolderInPlaceAsync()
    {
        if (string.IsNullOrWhiteSpace(ImportSourcePath))
        {
            StatusMessage = "Choose a folder first.";
            return Task.CompletedTask;
        }

        return IndexFolderInPlaceCoreAsync(ImportSourcePath, fromImportPage: true);
    }

    /// <summary>
    /// Called by the photo grid with the tiles on screen and the ones just outside it. Visible tiles are
    /// generated first; tiles that scrolled away drop back to the backlog.
    /// </summary>
    public void ReportViewport(IReadOnlyList<string> visibleAssetIds, IReadOnlyList<string> nearbyAssetIds, bool isNearTop)
    {
        ViewportReports++;
        NoteViewportReport();
        // T105: a tile whose thumbnail the service already answered for in this session is not asked for again. Each
        // ask is a catalog read and a look at the original's size and date (on a hard disk, a seek), and the grid
        // reports what is on screen several times a second while it scrolls.
        thumbnailService?.Prioritize(Unsettled(visibleAssetIds), Unsettled(nearbyAssetIds));
        if (catalogRefreshPending)
        {
            // A refresh was skipped while Pearl was busy: the grid is looked at again, so it goes now.
            ScheduleCatalogRefresh();
        }
    }

    /// <summary>
    /// Tiles whose small thumbnail the service answered for in this session: made, found already made and current, or
    /// final as failed or unsupported (T105). Each is checked against its original once a session, not at every scroll.
    /// </summary>
    private readonly HashSet<string> settledThumbnails = new(StringComparer.Ordinal);

    private List<string> Unsettled(IReadOnlyList<string> assetIds)
        => assetIds.Where(id => !settledThumbnails.Contains(id)).ToList();

    /// <summary>The tile's thumbnail must be looked at again (its cache file is gone, a retry, the photo changed).</summary>
    internal void UnsettleThumbnail(string assetId) => settledThumbnails.Remove(assetId);

    /// <summary>How many times the grid told the thumbnail service what is on screen (tests, performance harness; T95).</summary>
    internal int ViewportReports { get; private set; }

    /// <summary>Stops background work for the open library (window closing, another library opened).</summary>
    public async Task ShutdownAsync()
    {
        // iPhone thumbnails are only for the open scan: their temporary files go with Pearl.
        iphoneThumbnails?.Dispose();
        iphoneThumbnails = null;
        // Reading the iPhone stops; what it read is saved, and the next connection goes on from there (T73b).
        iphoneCheckStop?.Cancel();
        await iphoneCheckTask.ConfigureAwait(true);
        await StopLibraryServicesAsync().ConfigureAwait(true);
        // T203: a country map on its way stops; what came stays and it goes on at the next start.
        await CloseCountryMapsAsync().ConfigureAwait(true);
        coordinator.CloseLibrarySession();
    }

    private async Task StartLibraryServicesAsync(LibraryPaths paths, CancellationToken cancellationToken)
    {
        await StopLibraryServicesAsync().ConfigureAwait(true);
        settledThumbnails.Clear();
        libraryServicesCancellation = new CancellationTokenSource();
        var service = new ThumbnailService(
            paths,
            options: new ThumbnailServiceOptions { EnableBacklog = EnableBackgroundWork, ImportPassFeedsThumbnails = EnableBackgroundWork });
        service.ThumbnailUpdated += OnThumbnailUpdated;
        service.ImprovingPreviewsChanged += (_, improving) => ReportActivity(BackgroundActivityFeed.Kinds.PreviewsImprove, improving, 0, 0);
        await service.StartAsync(cancellationToken).ConfigureAwait(true);
        service.IsBacklogPaused = IsBackgroundHeld;
        thumbnailService = service;
        // T88: the details pass reads each new file once and hands it here for its small thumbnail.
        coordinator.ThumbnailSink = EnableBackgroundWork ? service.OfferSourceAsync : null;
        await coordinator.RecoverInterruptedJobsAsync(paths, cancellationToken).ConfigureAwait(true);
        // T126: records of folders removed before D38 leave the catalog, in the background, once.
        RemovedFolderCleanup = CleanRemovedFolderLeftoversAsync(paths);
        // Library Health: the stored result ("Checked today 14:02") is read in the background; a check runs later.
        StartLibraryHealth(paths);
        // Links Live Photo stills and movies already in the catalog (existing libraries) and anything added since.
        await coordinator.RequestLivePhotoLinkAsync(paths, cancellationToken).ConfigureAwait(true);
        // New pairs update the loaded grid right away (the movie tile goes, the photo gets its LIVE badge).
        coordinator.LivePhotosLinked -= OnLivePhotosLinked;
        coordinator.LivePhotosLinked += OnLivePhotosLinked;
        coordinator.LivePhotoLinking -= OnLivePhotoLinking;
        coordinator.LivePhotoLinking += OnLivePhotoLinking;
        coordinator.MetadataProgress -= OnMetadataProgress;
        coordinator.MetadataProgress += OnMetadataProgress;
        // The Duplicates screen follows the background check (its progress, the groups it finds, the counter).
        coordinator.DuplicateHashProgress -= OnDuplicateHashProgress;
        coordinator.DuplicateHashProgress += OnDuplicateHashProgress;
        UpdatePhotoDetailsProgress(await coordinator.CountPendingMetadataAsync(paths, cancellationToken).ConfigureAwait(true));

        if (!EnableBackgroundWork)
        {
            return;
        }

        var monitor = new LibraryFolderMonitor(paths, coordinator, new LibraryFolderMonitorOptions
        {
            PostponePeriodic = () => isLibraryIndexing || photoDetailsRemaining > 0 || isBackgroundWorkPaused || isIPhoneImportInProgress
        });
        monitor.Reconciled += OnLibraryFolderReconciled;
        monitor.Progress += OnLibraryFolderProgress;
        monitor.ReconcileFailed += OnLibraryFolderReconcileFailed;
        folderMonitor = monitor;
        // Startup reconciliation runs in the background; the catalog is usable meanwhile.
        await monitor.StartAsync(cancellationToken).ConfigureAwait(true);
        var token = libraryServicesCancellation.Token;
        backgroundJobsLoop = Task.Run(() => BackgroundJobsLoopAsync(paths, token), CancellationToken.None);
        // T114: the photo backups follow while Pearl runs.
        StartPhotoBackups(paths);
        // T203: country maps the person asked for before go on (nothing new is downloaded).
        ResumeCountryMaps();
        // T205: People's face search goes on where it stopped (nothing when People is off); D60: on a laptop's battery the
        // first look waits, as the settings say.
        coordinator.People.PauseOnBattery = appSettings.PeoplePauseOnBattery;
        _ = coordinator.StartPeopleSearchAsync(paths);
    }

    private async Task StopLibraryServicesAsync()
    {
        coordinator.LivePhotosLinked -= OnLivePhotosLinked;
        coordinator.MetadataProgress -= OnMetadataProgress;
        coordinator.DuplicateHashProgress -= OnDuplicateHashProgress;
        await StopPhotoBackupsAsync().ConfigureAwait(true);
        // T160: the Similar photos search stops with the library (what it found is saved).
        await StopSimilarSearchAsync().ConfigureAwait(true);
        // T205: and People's face search (what it found is saved; it goes on next time).
        await coordinator.StopPeopleSearchAsync().ConfigureAwait(true);
        libraryServicesCancellation?.Cancel();
        backgroundJobsSignal.Release();
        try
        {
            // T126: a cleanup of removed folders in progress finishes its transaction before the library closes.
            await RemovedFolderCleanup.ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
        }

        await StopLibraryHealthAsync().ConfigureAwait(true);
        if (folderMonitor is { } monitor)
        {
            folderMonitor = null;
            monitor.Reconciled -= OnLibraryFolderReconciled;
            monitor.Progress -= OnLibraryFolderProgress;
            monitor.ReconcileFailed -= OnLibraryFolderReconcileFailed;
            ClearFolderWalks();
            await monitor.DisposeAsync().ConfigureAwait(true);
        }

        coordinator.ThumbnailSink = null;
        if (thumbnailService is { } service)
        {
            thumbnailService = null;
            service.ThumbnailUpdated -= OnThumbnailUpdated;
            ReportActivity(BackgroundActivityFeed.Kinds.PreviewsImprove, false, 0, 0);
            await service.DisposeAsync().ConfigureAwait(true);
        }

        if (backgroundJobsLoop is { } loop)
        {
            backgroundJobsLoop = null;
            try
            {
                await loop.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
            {
            }
        }

        libraryServicesCancellation?.Dispose();
        libraryServicesCancellation = null;
        while (pendingThumbnailUpdates.TryDequeue(out _))
        {
        }
    }

    /// <summary>
    /// Adds a folder to the library, indexed where it is. From the Folder Import page (<paramref name="fromImportPage"/>)
    /// the page shows the progress and the result; from Preferences only the status line does.
    /// </summary>
    private async Task IndexFolderInPlaceCoreAsync(string folderPath, bool fromImportPage = false)
    {
        LibraryPaths paths;
        try
        {
            paths = RequirePaths();
        }
        catch (InvalidOperationException ex)
        {
            StatusMessage = ex.Message;
            return;
        }

        if (IsLibraryIndexing)
        {
            StatusMessage = "A folder is already being indexed. Wait for it to finish.";
            return;
        }

        IsLibraryIndexing = true;
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folderPath));
        LibraryIndexingStatus = PearlText.Format(Strings.FolderImport_Adding, name);
        StatusMessage = $"Adding {folderPath} to the library. Files stay where they are; nothing is copied.";
        var showOnPage = fromImportPage ? BeginFolderAddOnPage(folderPath) : null;
        // T121: the result counts снимки as the grid does: the library before the walk and after it.
        var countsBefore = fromImportPage ? await TryGetLibraryCountsAsync(paths).ConfigureAwait(true) : null;
        // The import page's Stop (T55, I8): what was added stays, and so does the folder. T137: an add from Settings can be
        // stopped too, by "Remove" of the same folder (its walk stops before its records go).
        var stop = new CancellationTokenSource();
        var adding = new FolderBeingAdded(folderPath, stop);
        folderBeingAdded = adding;
        folderAddStop = fromImportPage ? stop : null;
        isFolderAddStopping = false;
        RaiseFolderImportState();
        var lastAdded = 0;
        var lastSeen = 0;
        var lastRefresh = DateTime.UtcNow;
        var finished = false;
        var statusGate = new object();
        var progress = new Progress<LibraryRootReconcileProgress>(value =>
        {
            lock (statusGate)
            {
                if (finished)
                {
                    // Progress reports are delivered asynchronously (without a UI thread, on another thread): a late
                    // one must not replace the final status, so the check and the write go together.
                    return;
                }

                LibraryIndexingStatus = value.Added > 0
                    ? PearlText.Format(Strings.FolderImport_AddingFilesChecked, value.FolderName, value.FilesSeen) + " · " + PearlText.Format(Strings.FolderImport_AddingAdded, value.Added)
                    : PearlText.Format(Strings.FolderImport_AddingFilesChecked, value.FolderName, value.FilesSeen);
                (lastAdded, lastSeen) = (value.Added, value.FilesSeen);
            }

            showOnPage?.Invoke(value);
            if (value.Added > 0 && DateTime.UtcNow - lastRefresh > TimeSpan.FromSeconds(2))
            {
                // New items appear while the walk is still running: they are written as they are found (T94), except, on
                // a folder seen before, files that may be a known file under a new path (written at the end).
                lastRefresh = DateTime.UtcNow;
                ScheduleCatalogRefresh();
            }
        });

        // Watched from before the walk (T97): files copied in meanwhile come in right after it, not with a later full pass.
        using var watchedEarly = folderMonitor?.WatchBeforeAdding(folderPath);
        try
        {
            var (folder, result) = await coordinator.AddAndIndexLibraryFolderAsync(paths, folderPath, progress, stop.Token).ConfigureAwait(true);
            lock (statusGate)
            {
                finished = true;
                LibraryIndexingStatus = PearlText.Format(Strings.Folders_IndexedStatus, folder.DisplayName, result.PresentAssets, result.Added, result.UnsupportedFiles);
            }

            var added = PearlText.Format(Strings.Folders_AddedResult, folder.RootPath, result.Added);
            if (fromImportPage)
            {
                StatusMessage = added;
            }
            else
            {
                ShowResult(added);
            }

            ImportSummary = $"Indexed {result.PresentAssets:N0} items in place from {folder.RootPath}. No files were copied.";
            if (fromImportPage)
            {
                // T120: the result as soon as the folder is listed; the grid and the folder list catch up after it.
                ShowFolderAddResult(result, CountAdded(result, countsBefore, await TryGetLibraryCountsAsync(paths).ConfigureAwait(true)));
            }

            thumbnailService?.NotifyCatalogChanged();
            if (folderMonitor is not null)
            {
                await folderMonitor.RefreshFoldersAsync(justReconciledFolderId: result.IsAvailable ? folder.Id : null).ConfigureAwait(true);
            }

            if (EnableBackgroundWork)
            {
                backgroundJobsSignal.Release();
            }
            else
            {
                await ProcessPendingJobsCoreAsync(CancellationToken.None, result.Added).ConfigureAwait(true);
            }

            await RefreshAllCoreAsync(CancellationToken.None, catalogInPlace: true).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && adding.StoppedForRemoval)
        {
            // T137: stopped for "Remove": the removal says what happened and refreshes the library after it.
            lock (statusGate)
            {
                finished = true;
            }

            PearlLog.Info("folders", $"Adding {folderPath} stopped: the folder is being removed from the library.");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            int added, seen;
            lock (statusGate)
            {
                finished = true;
                (added, seen) = (lastAdded, lastSeen);
                LibraryIndexingStatus = PearlText.Format(Strings.Folders_AddingStopped, name, added);
            }

            StatusMessage = LibraryIndexingStatus;
            thumbnailService?.NotifyCatalogChanged();
            if (folderMonitor is not null)
            {
                await folderMonitor.RefreshFoldersAsync().ConfigureAwait(true);
            }

            await RefreshAllCoreAsync(CancellationToken.None, catalogInPlace: true).ConfigureAwait(true);
            ShowFolderAddStopped(added, seen);
        }
        catch (Exception ex) when (adding.StoppedForRemoval)
        {
            // T137: the folder is leaving the library; what its stopped walk ran into is no news for the person.
            lock (statusGate)
            {
                finished = true;
            }

            PearlLog.Warning("folders", $"Adding {folderPath} ended while the folder was being removed.", ex);
        }
        catch (Exception ex)
        {
            lock (statusGate)
            {
                finished = true;
                LibraryIndexingStatus = PearlText.Format(Strings.Folders_CouldNotAdd, name, Reason(ex));
            }

            if (fromImportPage)
            {
                ShowFolderImportError(ex is LibraryLockException
                    ? Strings.FolderImport_ErrorLibraryBusy
                    : PearlText.Format(Strings.Folders_CouldNotAddThis, Reason(ex)));
            }

            var failure = DescribeFailure(Strings.Folders_AddFailed, ex);
            if (fromImportPage)
            {
                StatusMessage = failure;
            }
            else
            {
                ShowError(failure, ex);
            }
        }
        finally
        {
            if (ReferenceEquals(folderAddStop, stop))
            {
                folderAddStop = null;
            }

            if (ReferenceEquals(folderBeingAdded, adding))
            {
                folderBeingAdded = null;
            }

            stop.Dispose();
            isFolderAddStopping = false;
            IsLibraryIndexing = false;
            RaiseFolderImportState();
            adding.Done.TrySetResult();
        }
    }

    private async Task BackgroundJobsLoopAsync(LibraryPaths paths, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                // T128: with no jobs left, it waits for news (a change signals it) and looks on its own every 5 minutes;
                // it used to ask the catalog every 30 s.
                await backgroundJobsSignal.WaitAsync(lastJobsRunFoundWork ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(5), cancellationToken).ConfigureAwait(false);
                // T126: no job works on a record the cleanup of removed folders is deleting.
                await RemovedFolderCleanup.ConfigureAwait(false);
                // T94: the walk of a folder being added has the disk to itself (its rows reach the grid as it goes;
                // thumbnails on screen still come). The work starts the moment the walk ends.
                // T123: paused from the tray, the jobs (photo details, duplicate checks) wait like during indexing.
                // T132: and while a folder is walked or an iPhone import runs (IsBackgroundHeld).
                while (IsBackgroundHeld)
                {
                    await Task.Delay(100, cancellationToken).ConfigureAwait(false);
                }

                // T128: while the person scrolls, the jobs wait (the grid's own reads come first).
                if (InteractionGovernor.IsInteracting)
                {
                    await InteractionGovernor.WaitForQuietAsync(cancellationToken).ConfigureAwait(false);
                }

                var processed = await coordinator.RunBackgroundJobsAsync(paths, 200, includeDuplicateHashing: true, cancellationToken).ConfigureAwait(false);
                lastJobsRunFoundWork = processed > 0 || coordinator.DuplicateHashingHasMore;
                if (processed == 0 && coordinator.DuplicateHashingHasMore)
                {
                    // Duplicate candidates are left: continue with the next slice (nothing visible changed).
                    backgroundJobsSignal.Release();
                }
                else if (processed > 0)
                {
                    // T205: new or changed photos (an import, a folder): People looks at them (nothing when People is off).
                    _ = coordinator.StartPeopleSearchAsync(paths);
                    RequestHealthBackgroundRefresh();
                    PostToUi(() =>
                    {
                        JobsProcessedLastRun = processed;
                        ObserveBackgroundFault(RefreshJobsCoreAsync(CancellationToken.None));
                        ScheduleCatalogRefresh();
                    });
                    // More may be waiting; go again without sleeping.
                    backgroundJobsSignal.Release();
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                // Library busy or a transient I/O problem: the next tick retries. The reason goes to Diagnostics.
                await coordinator.ReportBackgroundFailureAsync(paths, "Background metadata jobs", ex).ConfigureAwait(false);
            }
        }
    }

    /// <summary>A walk that failed holds nothing any more (T132).</summary>
    private void OnLibraryFolderReconcileFailed(object? sender, Exception exception) => ClearFolderWalks();

    private void OnLibraryFolderReconciled(object? sender, LibraryRootReconcileResult result)
    {
        NoteFolderWalk(result.FolderId, running: false);
        ReportActivity(BackgroundActivityFeed.Kinds.FolderWalk, false, 0, 0);
        if (!result.HasCatalogChanges && result.IsAvailable)
        {
            return;
        }

        thumbnailService?.NotifyCatalogChanged();
        backgroundJobsSignal.Release();
        photoBackups?.RequestPass();
        PostToUi(() =>
        {
            if (!result.IsAvailable)
            {
                StatusMessage = "Library folder unavailable. Its items stay in the catalog and reappear when the folder is back.";
            }
            else if (result.HasCatalogChanges)
            {
                StatusMessage = $"Library folder updated: {result.Added:N0} added, {result.Changed:N0} changed, {result.Renamed:N0} moved, {result.Missing:N0} missing.";
            }

            ObserveBackgroundFault(RefreshSettingsCoreAsync(CancellationToken.None));
            ScheduleCatalogRefresh();
        });
    }

    private void OnMetadataProgress(object? sender, MetadataProgressUpdate update)
        => PostToUi(() =>
        {
            UpdatePhotoDetailsProgress(update.Remaining, update.Processed);
            if (update.Remaining == 0)
            {
                // T128: previews that waited for their details are looked for now (the backlog sleeps when it finds none).
                thumbnailService?.NotifyCatalogChanged();
            }
            RequestHealthBackgroundRefresh();
            // Capture dates move photos to where they belong; the grid follows (it waits while scrolled down).
            ScheduleCatalogRefresh();
            if (SelectedAsset is { } selected)
            {
                ObserveBackgroundFault(LoadAssetDetailsCoreAsync(selected.AssetId, CancellationToken.None));
            }
        });

    private void OnLivePhotosLinked(object? sender, LivePhotoLinkResult result)
    {
        if (result.MediaTypesCorrected > 0)
        {
            // Videos that turned out to be images need a photo preview and their details read again.
            thumbnailService?.NotifyCatalogChanged();
            backgroundJobsSignal.Release();
        }

        PostToUi(async () =>
        {
            try
            {
                await SyncLivePhotoTilesAsync(CancellationToken.None).ConfigureAwait(true);
            }
            catch (Exception)
            {
                // The deferred full refresh below still brings the grid up to date.
            }

            ScheduleCatalogRefresh();
        });
    }

    /// <summary>
    /// Brings the loaded tiles in line with the Live Photo pairs right away, without reloading or moving the
    /// grid: the movie of a Live Photo leaves the grid and its photo becomes the Live Photo (LIVE badge).
    /// Movies whose pair was undone come back with the next full refresh.
    /// </summary>
    internal async Task SyncLivePhotoTilesAsync(CancellationToken cancellationToken)
    {
        if (currentPaths is not { } paths)
        {
            return;
        }

        var pairs = await coordinator.ListCompleteLivePhotoPairsAsync(paths, cancellationToken).ConfigureAwait(true);
        var motionToStill = pairs.ToDictionary(pair => pair.MotionAssetId, pair => pair.StillAssetId, StringComparer.Ordinal);
        var stills = pairs.Select(pair => pair.StillAssetId).ToHashSet(StringComparer.Ordinal);
        var selectedId = SelectedAsset?.AssetId;
        string? reselectId = null;
        var changed = false;

        foreach (var group in TimelineGroups.ToList())
        {
            foreach (var tile in group.Items.ToList())
            {
                if (motionToStill.TryGetValue(tile.AssetId, out var stillId))
                {
                    group.RemoveItem(tile);
                    changed = true;
                    if (string.Equals(tile.AssetId, selectedId, StringComparison.Ordinal))
                    {
                        reselectId = stillId;
                    }
                }
                else if (stills.Contains(tile.AssetId) != tile.Asset.IsLivePhoto
                         && await coordinator.GetAssetViewAsync(paths, tile.AssetId, cancellationToken).ConfigureAwait(true) is { } view)
                {
                    var replacement = new LibraryAssetTileViewModel(view, paths);
                    group.ReplaceItem(tile, replacement);
                    changed = true;
                    if (string.Equals(tile.AssetId, selectedId, StringComparison.Ordinal))
                    {
                        reselectId = tile.AssetId;
                    }
                }
            }

            if (group.Count == 0)
            {
                TimelineGroups.Remove(group);
            }
        }

        if (!changed)
        {
            return;
        }

        CatalogLoadedCount = TimelineGroups.Sum(group => group.Count);
        OnPropertyChanged(nameof(VisibleAssetCountLabel));
        if (reselectId is not null)
        {
            var tile = TimelineGroups.SelectMany(group => group.Items)
                .FirstOrDefault(item => string.Equals(item.AssetId, reselectId, StringComparison.Ordinal));
            SelectedAsset = tile;
            if (tile is null)
            {
                AssetDetails = AssetDetailsPanelViewModel.Empty;
            }
            else
            {
                await LoadAssetDetailsCoreAsync(tile.AssetId, cancellationToken).ConfigureAwait(true);
            }
        }

        await RefreshLibrarySummaryCoreAsync(cancellationToken).ConfigureAwait(true);
    }

    private void OnLivePhotoLinking(object? sender, bool running) => ReportActivity(BackgroundActivityFeed.Kinds.LivePhotos, running, 0, 0);

    private void OnLibraryFolderProgress(object? sender, LibraryRootReconcileProgress progress)
    {
        NoteFolderWalk(progress.FolderId, !progress.IsCompleted);
        // T128: the walk of a folder, by its name, with the files seen so far (the total is not known ahead).
        ReportActivity(BackgroundActivityFeed.Kinds.FolderWalk, !progress.IsCompleted, progress.FilesSeen, 0,
            title: PearlText.Format(Strings.Activity_FolderWalkNamed, progress.FolderName));
        if (progress.IsCompleted || progress.FilesSeen % 2000 != 0)
        {
            return;
        }

        PostToUi(() => LibraryIndexingStatus = PearlText.Format(Strings.Folders_CheckingProgress, progress.FolderName, progress.FilesSeen));
    }

    /// <summary>
    /// Brings the grid up to date after background changes (rows of a folder being added, capture dates, Live Photos):
    /// at most every 1.5 s, merged in place around the photo on screen, also while the person is scrolled down (T95).
    /// </summary>
    internal void ScheduleCatalogRefresh()
    {
        if (currentPaths is null)
        {
            return;
        }

        catalogRefreshPending = true;
        if (Interlocked.Exchange(ref catalogRefreshScheduled, 1) != 0)
        {
            return;
        }

        PostToUi(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1.5)).ConfigureAwait(true);
                if (!catalogRefreshPending || currentPaths is null)
                {
                    return;
                }

                if (IsBusy)
                {
                    return;
                }

                catalogRefreshPending = false;
                await RefreshCatalogInPlaceAsync(CancellationToken.None).ConfigureAwait(true);
                await RefreshLibrarySummaryCoreAsync(CancellationToken.None).ConfigureAwait(true);
            }
            catch (Exception)
            {
                catalogRefreshPending = true;
            }
            finally
            {
                Interlocked.Exchange(ref catalogRefreshScheduled, 0);
            }
        });
    }

    private void OnThumbnailUpdated(object? sender, ThumbnailUpdate update)
    {
        if (uiContext is null)
        {
            // No dispatcher (tests): callers await their thumbnails and reload tiles from the catalog.
            return;
        }

        pendingThumbnailUpdates.Enqueue(update);
        if (Interlocked.Exchange(ref thumbnailFlushScheduled, 1) == 0)
        {
            // Batch updates so a fast backlog does not flood the dispatcher with one post per thumbnail.
            PostToUi(async () =>
            {
                await Task.Delay(60).ConfigureAwait(true);
                Interlocked.Exchange(ref thumbnailFlushScheduled, 0);
                FlushThumbnailUpdates();
            });
        }
    }

    private void FlushThumbnailUpdates()
    {
        var latest = new Dictionary<(string, ThumbnailVariant), ThumbnailUpdate>();
        while (pendingThumbnailUpdates.TryDequeue(out var update))
        {
            latest[(update.AssetId, update.Variant)] = update;
        }

        if (latest.Count == 0)
        {
            return;
        }

        RequestHealthBackgroundRefresh();
        var tiles = TimelineGroups.SelectMany(group => group.Items)
            .Concat(AlbumAssets)
            .GroupBy(tile => tile.AssetId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        foreach (var update in latest.Values)
        {
            if (update.Variant == ThumbnailVariant.Small)
            {
                if (update.Status is ThumbnailStatus.Completed or ThumbnailStatus.Failed or ThumbnailStatus.Unsupported)
                {
                    settledThumbnails.Add(update.AssetId);
                }
                else
                {
                    settledThumbnails.Remove(update.AssetId);
                }
            }

            if (update.Variant == ThumbnailVariant.Small && tiles.TryGetValue(update.AssetId, out var matches))
            {
                foreach (var tile in matches)
                {
                    tile.ApplyThumbnail(update.Status, update.AbsolutePath, update.DurationMs, fileWritten: !update.FromCache, errorCategory: update.ErrorCategory);
                }
            }

            if (update.Variant == ThumbnailVariant.Medium && update.Status == ThumbnailStatus.Completed
                && SelectedAsset?.AssetId == update.AssetId
                && !string.Equals(AssetDetails.PreviewThumbnailPath, update.AbsolutePath, StringComparison.OrdinalIgnoreCase))
            {
                ObserveBackgroundFault(LoadAssetDetailsCoreAsync(update.AssetId, CancellationToken.None));
            }
        }
    }

    /// <summary>Queues previews for tiles that were just loaded; the viewport report then refines the order.</summary>
    private void RequestPageThumbnails(IEnumerable<LibraryAssetTileViewModel> tiles)
    {
        // Only with background work: without it (view model tests) callers await their thumbnails explicitly,
        // and no work may outlive the operation that started it.
        if (!EnableBackgroundWork || thumbnailService is not { } service)
        {
            return;
        }

        foreach (var tile in tiles.Where(tile => tile.NeedsThumbnail))
        {
            ObserveBackgroundFault(service.RequestAsync(tile.AssetId, ThumbnailVariant.Small, ThumbnailPriority.Page));
        }
    }

    /// <summary>After an explicit import, waits (off the UI thread) until the first page of new items has previews.</summary>
    private async Task WaitForThumbnailsAsync(IEnumerable<string> assetIds)
    {
        if (thumbnailService is not { } service)
        {
            return;
        }

        var requests = assetIds
            .Take(ThumbnailsAwaitedAfterImport)
            .Select(id => service.RequestAsync(id, ThumbnailVariant.Small, ThumbnailPriority.Page))
            .ToList();
        try
        {
            await Task.WhenAll(requests).WaitAsync(TimeSpan.FromSeconds(90)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            // The rest finishes in the background; tiles update as previews arrive.
        }
    }

    /// <summary>The info panel shows the medium preview; generate it now if it is missing.</summary>
    private async Task<bool> EnsureMediumThumbnailAsync(string assetId, TimeSpan wait)
    {
        if (thumbnailService is not { } service)
        {
            return false;
        }

        var request = service.RequestAsync(assetId, ThumbnailVariant.Medium, ThumbnailPriority.Visible);
        ObserveBackgroundFault(request);
        var finished = await Task.WhenAny(request, Task.Delay(wait)).ConfigureAwait(true);
        return finished == request && request.Status == TaskStatus.RanToCompletion && request.Result.Status == ThumbnailStatus.Completed;
    }

    private async Task RetryThumbnailAsync(LibraryAssetTileViewModel tile)
    {
        if (thumbnailService is not { } service)
        {
            return;
        }

        tile.ApplyThumbnail(ThumbnailStatus.Pending, null);
        UnsettleThumbnail(tile.AssetId);
        if (currentPaths is { } paths && tile.Asset.MediaType == MediaType.Photo && tile.Asset.AbsoluteLibraryPath is { } file)
        {
            // T130: a Live Photo's movie saved as ".HEIC" or ".JPG" is a video: its preview is made as a movie's.
            await Task.Run(async () =>
            {
                if (MediaContentSniffer.IsMovieDisguiseExtension(Path.GetExtension(file)) && MediaContentSniffer.SniffFile(file) == SniffedContent.Movie)
                {
                    await new MediaTypeCorrectionStore(paths).ReclassifyAsVideosAsync([tile.AssetId]).ConfigureAwait(false);
                }
            }).ConfigureAwait(true);
        }

        await service.RetryAsync(tile.AssetId).ConfigureAwait(true);
        var update = await service.RequestAsync(tile.AssetId, ThumbnailVariant.Small, ThumbnailPriority.Visible).ConfigureAwait(true);
        tile.ApplyThumbnail(update.Status, update.AbsolutePath, update.DurationMs, errorCategory: update.ErrorCategory);
        // T130: the result is said, with the reason when it did not work.
        StatusMessage = update.Status == ThumbnailStatus.Completed
            ? PearlText.Format(Strings.Shell_PreviewRetryReady, tile.OriginalFilename)
            : PearlText.Format(Strings.Shell_PreviewRetryFailed, tile.OriginalFilename, PreviewFailureReason(update.ErrorCategory, tile.Asset.FileSize));
    }

    /// <summary>T130: why a preview could not be made, in the person's words.</summary>
    internal static string PreviewFailureReason(string? category, long fileSize) => category switch
    {
        PearlPhotos.Media.ThumbnailErrorCategories.Damaged => LibraryAssetTileViewModel.DamagedText(fileSize),
        PearlPhotos.Media.ThumbnailErrorCategories.SourceMissing => Strings.Shell_PreviewReasonMissing,
        PearlPhotos.Media.ThumbnailErrorCategories.SourceLocked => Strings.Shell_PreviewReasonLocked,
        PearlPhotos.Media.ThumbnailErrorCategories.DecoderUnavailable or PearlPhotos.Media.ThumbnailErrorCategories.UnsupportedFormat => Strings.Shell_PreviewReasonNoDecoder,
        PearlPhotos.Media.ThumbnailErrorCategories.TooLarge => Strings.Shell_PreviewReasonTooLarge,
        _ => Strings.Shell_PreviewReasonNotReadable,
    };

    private void PostToUi(Action action)
    {
        if (uiContext is null)
        {
            action();
            return;
        }

        uiContext.Post(_ => action(), null);
    }

    private void PostToUi(Func<Task> action)
    {
        if (uiContext is null)
        {
            ObserveBackgroundFault(action());
            return;
        }

        uiContext.Post(_ => ObserveBackgroundFault(action()), null);
    }
}
