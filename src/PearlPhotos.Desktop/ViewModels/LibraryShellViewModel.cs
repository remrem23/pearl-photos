using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Import;
using PearlPhotos.Media;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

public sealed partial class LibraryShellViewModel : ObservableObject
{
    private const int CatalogPageSize = 200;
    private const int TrashPageSize = 200;

    public const string LibraryPage = "Library";
    public const string ImportPage = "Import";
    public const string ImportIPhonePage = "ImportIPhone";
    public const string ImportFolderPage = "ImportFolder";
    public const string RecentImportsPage = "RecentImports";
    public const string SettingsPage = "Settings";
    /// <summary>Library Health (T27, formerly Diagnostics): the status of the library, background work, and For support.</summary>
    public const string LibraryHealthPage = "LibraryHealth";
    public const string TrashPage = "Trash";
    public const string AlbumsPage = "Albums";
    public const string HomeNavigation = "Home";
    public const string AllPhotosNavigation = "AllPhotos";
    public const string RecentlyAddedNavigation = "RecentlyAdded";
    public const string FavoritesNavigation = "Favorites";
    public const string AlbumsNavigation = "Albums";
    public const string SettingsGeneralSection = "General";
    public const string SettingsLibrarySection = "Library";
    public const string SettingsImportSection = "Import";
    public const string SettingsPrivacySection = "Privacy";
    public const string SettingsBackupsSection = "Backups";
    public const string SettingsAdvancedSection = "Advanced";

    private readonly DesktopLibraryCoordinator coordinator;
    private readonly IUserConfirmationService confirmationService;
    private readonly IAppSettingsService appSettingsService;
    private readonly IViewerWindowService viewerWindowService;
    private readonly IFolderPickerService folderPickerService;
    private readonly IAssetFileActionService assetFileActionService;
    private readonly IFolderActionService folderActionService;
    private readonly IDiagnosticExportDialogService diagnosticExportDialogService;
    private readonly IMissingItemsDialogService missingItemsDialogService;
    private readonly IRestoreBackupDialogService restoreBackupDialogService;
    private readonly IAlbumPickerService albumPickerService;
    private readonly TimeSpan iphoneScanTimeout;
    private int iphoneScanFound;
    private DateTimeOffset iphoneScanActivityAt;
    private DateTimeOffset iphoneScanStartedAt = DateTimeOffset.UtcNow;
    private CancellationTokenSource? iphoneScanCancellation;
    private AppSettings appSettings = AppSettings.CreateDefault();
    private LibraryPaths? currentPaths;
    private string currentPage = LibraryPage;
    private string activeNavigation = HomeNavigation;
    private string settingsSection = SettingsGeneralSection;
    private string libraryPathInput = "";
    private string? currentLibraryPath;
    private string statusMessage = "Open or create a local library.";
    private string searchText = "";
    private MediaFilterOption selectedMediaFilter = MediaFilterOption.Defaults[0];
    private DateFilterOption selectedDateFilter = DateFilterOption.Defaults[0];
    private SortFilterOption selectedSortFilter = SortFilterOption.Defaults[0];
    private ImportSessionFilterOption selectedImportSessionFilter = ImportSessionFilterOption.All;
    private string cameraFilterText = "";
    private string libraryDisplayMode = LibraryDisplayModes.LargeGrid;
    private bool favoriteOnly;
    private bool hasGpsOnly;
    private string importSourcePath = "";
    private string iphoneDestinationFolderPath = "";
    private string importFolderPreviewSummary = "Choose a folder to see its supported photos and videos before import.";
    private string? importFolderPreviewPath;
    private int importFolderPreviewTotalFiles;
    private int importFolderPreviewImportableCount;
    private int importFolderPreviewPhotoCount;
    private int importFolderPreviewVideoCount;
    private int importFolderPreviewRawCount;
    private int importFolderPreviewUnsupportedCount;
    private string importSummary = "No folder import has run in this desktop session.";
    private string iphoneDetectionSummary = "No iPhone detection has run in this desktop session.";
    private string iphoneDetectionStatus = "No iPhone detected";
    private string iphoneDetectionRecommendation = IPhoneDeviceStatusMessages.NoDeviceAction;
    private string iphoneDetectionTime = "Not checked.";
    private string iphoneBackendStatus = "Backend: WPD direct scan first; Shell fallback only if WPD is unavailable.";
    private string iphoneWpdDiagnosticsSummary = "WPD diagnostics have not run in this desktop session.";
    private string iphoneScanSummary = "No read-only iPhone media scan has run in this desktop session.";
    private string iphoneScanMessage = "Connect and refresh an iPhone before scanning. No files are copied during scan.";
    private string iphoneScanProgressText = "";
    private string iphoneScanImportSessionId = "";
    private int iphoneScanTotalFound;
    private int iphoneScanNewCount;
    private int iphoneScanLikelyExistingCount;
    private int iphoneScanUnknownCount;
    private int iphoneScanUnsupportedCount;
    private int iphoneScanInaccessibleCount;
    private int iphoneScanErrorCount;
    private int iphoneSelectedCount;
    private string iphoneSelectionPreset = IPhoneSelectionPresets.Manual;
    private bool? appliedDefaultSkipExactDuplicates;
    private string iphoneScanResultStatus = IPhoneMediaScanStatuses.Failed;
    private string iphoneScanTerminationReason = IPhoneScanTerminationReasons.UnknownFailure;
    private bool iphonePartialImportAcknowledged;
    private bool hasIPhoneScanAttempted;
    private bool isIPhoneImportInProgress;
    private bool hasIPhoneImportCompleted;
    private string iphoneImportSummary = "No iPhone import has run in this desktop session.";
    private int iphoneImportImportedCount;
    private int iphoneImportSkippedDuplicates;
    private int iphoneImportImportedDuplicatesCount;
    private int iphoneImportFailedCount;
    private int iphoneImportPossiblyICloudCount;
    private int iphoneImportUnsupportedCount;
    private int iphoneImportInaccessibleCount;
    private string iphoneImportWarningBanner = "";
    private int iphoneDeviceCount;
    private int iphoneAccessibleCount;
    private bool isBusy;
    private bool isIPhoneScanInProgress;
    private bool isApplyingLibraryNavigation;
    private int assetCount;
    private int photoCount;
    private int videoCount;
    private int rawCount;
    private int albumCount;
    private int favoriteCount;
    private int pendingJobCount;
    private int runningJobCount;
    private int completedJobCount;
    private int failedJobCount;
    private int jobsProcessedLastRun;
    private int jobsRetriedLastRun;
    private int catalogLoadedCount;
    private int catalogPageOffset;
    private int photoDetailsTotal;
    private int photoDetailsRemaining;
    private int photoDetailsRead;
    private long photoTimelineTotalCount;
    private PhotoYearTimeline photoYearTimeline = PhotoYearTimeline.Empty;
    private bool canLoadMoreAssets;
    private int trashCount;
    private bool trashHasLoaded;
    private int diagnosticInfoCount;
    private int diagnosticWarningCount;
    private int diagnosticErrorCount;
    private int diagnosticPendingJobsCount;
    private int diagnosticFailedJobsCount;
    private int diagnosticAssetCount;
    private IReadOnlyList<DiagnosticEventRowViewModel> recentDiagnosticRows = [];
    private IReadOnlyList<DiagnosticEventRowViewModel> errorDiagnosticRows = [];
    private string dashboardLibrarySize = Strings.Library_SizeUnknown;
    private string libraryStorageUsageText = Strings.Library_NoLibraryYet;
    private double libraryDriveUsedFraction;
    private string selectedDiagnosticFilter = "All";
    private string diagnosticExportPath = "";
    private string settingsRootPath = "";
    private string settingsOriginalsPath = "";
    private string settingsDatabasePath = "";
    private string settingsCachePath = "";
    private string settingsThumbnailCachePath = "";
    private string settingsSidecarsPath = "";
    private string settingsLogsPath = "";
    private string settingsTrashPath = "";
    private string backupLastBackup = Strings.Library_NoBackupYetSentence;
    private string backupRecommendation = Strings.Library_BackupOpenLibraryFirst;
    private int backupCount;
    private bool backupRecommended;
    private string backupResult = "";
    private string manifestExportPath = "";
    private bool isOnboardingVisible;
    private int onboardingStepIndex;
    private string onboardingLibraryPath = "";
    private string onboardingMessage = Strings.Onboarding_KeepsLocal;
    private string lastLibraryPathSetting = "Not set.";
    private bool settingsDefaultSkipExactDuplicates = true;
    private bool skipExactDuplicatesForImport = true;
    private ThumbnailCornerStyle selectedThumbnailCornerStyle = ThumbnailCornerStyle.Rounded;
    private LibraryAssetTileViewModel? selectedAsset;
    private LibraryAssetTileViewModel? assetSelectionAnchor;
    private LibraryAssetTileViewModel? contextAsset;
    private readonly HashSet<string> multiSelectedAssetIds = new(StringComparer.Ordinal);
    private int selectedAssetCount;
    private TrashItemRowViewModel? selectedTrashItem;
    private LibraryFolderRowViewModel? selectedLibraryFolder;
    private AssetDetailsPanelViewModel assetDetails = AssetDetailsPanelViewModel.Empty;
    private AlbumCardViewModel? selectedAlbum;

    public LibraryShellViewModel(
        DesktopLibraryCoordinator? coordinator = null,
        IUserConfirmationService? confirmationService = null,
        IAppSettingsService? appSettingsService = null,
        IViewerWindowService? viewerWindowService = null,
        IFolderPickerService? folderPickerService = null,
        IAssetFileActionService? assetFileActionService = null,
        IAlbumPickerService? albumPickerService = null,
        TimeSpan? iphoneScanTimeout = null,
        IDuplicateRemovalDialogService? duplicateRemovalDialogService = null,
        IFolderActionService? folderActionService = null,
        IDiagnosticExportDialogService? diagnosticExportDialogService = null,
        IMissingItemsDialogService? missingItemsDialogService = null,
        IRestoreBackupDialogService? restoreBackupDialogService = null)
    {
        this.coordinator = coordinator ?? new DesktopLibraryCoordinator();
        this.confirmationService = confirmationService ?? new PearlDialogConfirmationService();
        this.appSettingsService = appSettingsService ?? new AppSettingsService();
        this.viewerWindowService = viewerWindowService ?? new ViewerWindowService();
        this.folderPickerService = folderPickerService ?? new WindowsFolderPickerService();
        this.assetFileActionService = assetFileActionService ?? new WindowsAssetFileActionService();
        this.albumPickerService = albumPickerService ?? new AlbumPickerService();
        this.iphoneScanTimeout = iphoneScanTimeout ?? TimeSpan.FromMinutes(15);
        this.duplicateRemovalDialogService = duplicateRemovalDialogService ?? new DuplicateRemovalDialogService();
        this.folderActionService = folderActionService ?? new WindowsFolderActionService();
        this.diagnosticExportDialogService = diagnosticExportDialogService ?? new DiagnosticExportDialogService();
        this.missingItemsDialogService = missingItemsDialogService ?? new MissingItemsDialogService();
        this.restoreBackupDialogService = restoreBackupDialogService ?? new RestoreBackupDialogService();

        NavigationItems =
        [
            new NavigationItemViewModel(LibraryPage, Strings.Nav_Library),
            new NavigationItemViewModel(ImportIPhonePage, Strings.Nav_ImportFromIPhone),
            new NavigationItemViewModel(ImportFolderPage, Strings.Nav_ImportFromFolder),
            new NavigationItemViewModel(RecentImportsPage, Strings.Nav_ImportHistory),
            new NavigationItemViewModel(SettingsPage, Strings.Nav_Settings),
            new NavigationItemViewModel(LibraryHealthPage, Strings.Nav_LibraryHealth),
            new NavigationItemViewModel(DuplicatesPage, Strings.Nav_Duplicates),
            new NavigationItemViewModel(SimilarPage, Strings.Similar_Nav),
            new NavigationItemViewModel(TrashPage, Strings.Nav_Trash)
        ];
        MediaFilters = new ObservableCollection<MediaFilterOption>(MediaFilterOption.Defaults);
        DateFilters = new ObservableCollection<DateFilterOption>(DateFilterOption.Defaults);
        SortFilters = new ObservableCollection<SortFilterOption>(SortFilterOption.Defaults);
        ImportSessionFilters = [ImportSessionFilterOption.All];
        TimelineGroups = [];
        InitializePhotoGrid();
        Albums = [];
        Jobs = [];
        TrashItems = [];
        TrashItems.CollectionChanged += (_, _) => OnPropertyChanged(nameof(TrashSpaceUsedText));
        LibraryFolders = [];
        IPhoneDevices = [];
        IPhoneMediaCandidates = [];
        IPhoneImportRecoveryActions = [];
        IPhoneImportItemResults = [];
        DiagnosticFilters = new ObservableCollection<string>(["All", "Warnings", "Errors"]);
        DiagnosticEvents = [];
        DatabaseBackups = [];
        ThumbnailCornerOptions = new ObservableCollection<ThumbnailCornerStyle>(
            [ThumbnailCornerStyle.Rounded, ThumbnailCornerStyle.Square]);

        OpenLibraryCommand = new AsyncRelayCommand(OpenLibraryFromInputAsync, () => !IsBusy);
        RefreshCommand = new AsyncRelayCommand(RefreshAllAsync, () => HasLibrary && !IsBusy);
        ApplyFiltersCommand = new AsyncRelayCommand(ApplyFiltersAsync, () => HasLibrary && !IsBusy);
        ClearFiltersCommand = new AsyncRelayCommand(ClearFiltersAsync, () => HasLibrary && !IsBusy);
        SetLibraryDisplayModeCommand = new RelayCommand(
            parameter => SetLibraryDisplayMode(parameter?.ToString()),
            () => HasLibrary && !IsBusy);
        LoadMoreAssetsCommand = new AsyncRelayCommand(LoadMoreAssetsAsync, () => HasLibrary && CanLoadMoreAssets && !IsBusy);
        ChooseImportFolderCommand = new AsyncRelayCommand(ChooseImportFolderAsync, () => HasLibrary && !IsBusy);
        ScanImportFolderPreviewCommand = new AsyncRelayCommand(ScanImportFolderPreviewAsync, () => HasLibrary && CanPreviewImportFolder && !IsBusy);
        ImportFolderCommand = new AsyncRelayCommand(ImportFolderAsync, () => HasLibrary && CanImportFolder && !IsBusy);
        ClearImportFolderCommand = new RelayCommand(_ => ClearImportFolder(), () => HasImportSourcePath && !IsBusy);
        ChooseIPhoneDestinationFolderCommand = new AsyncRelayCommand(ChooseIPhoneDestinationFolderAsync, () => HasLibrary && !IsBusy);
        RefreshIPhoneDevicesCommand = new AsyncRelayCommand(RefreshIPhoneDevicesAsync, () => HasLibrary && !IsBusy);
        RefreshIPhoneWpdDiagnosticsCommand = new AsyncRelayCommand(RefreshIPhoneWpdDiagnosticsAsync, () => HasLibrary && !IsBusy);
        // Not while Pearl asks to plug in again: another look at this connection is short again, and that would open the list (T80).
        ScanIPhoneCommand = new AsyncRelayCommand(ScanIPhoneAsync, () => HasLibrary && CanScanIPhone && !IsBusy && !IsIPhoneShortListingWait);
        RecheckIPhoneFromScratchCommand = new AsyncRelayCommand(RecheckIPhoneFromScratchAsync, () => HasLibrary && CanScanIPhone && !IsBusy && !IsIPhoneShortListingWait);
        // The button's IsEnabled binding owns the scan-state transition. Keeping a
        // second command predicate here can leave WPF showing Cancel as disabled
        // while a helper scan is already running.
        CancelIPhoneScanCommand = new RelayCommand(CancelIPhoneScan);
        ImportIPhoneCommand = new AsyncRelayCommand(ImportIPhoneAsync, () => HasLibrary && CanImportIPhone && !IsBusy);
        ClearIPhoneSelectionCommand = new AsyncRelayCommand(ClearIPhoneSelectionAsync, () => CanPickIPhone && IPhoneSelectedCount > 0 && !IsBusy);
        AcknowledgePartialIPhoneScanCommand = new AsyncRelayCommand(
            AcknowledgePartialIPhoneScanAsync,
            () => HasActionableIPhoneSession && IPhoneScanResultStatus == IPhoneMediaScanStatuses.Partial && !IPhonePartialImportAcknowledged && !IsBusy);
        RunJobsCommand = new AsyncRelayCommand(RunJobsAsync, () => HasLibrary && !IsBusy);
        RetryFailedJobsCommand = new AsyncRelayCommand(RetryFailedJobsAsync, () => HasLibrary && FailedJobCount > 0 && !IsBusy);
        MoveSelectedToTrashCommand = new AsyncRelayCommand(MoveSelectedToTrashAsync, () => HasLibrary && HasSelectedAsset && !IsBusy);
        ToggleSelectedFavoriteCommand = new AsyncRelayCommand(ToggleSelectedFavoriteAsync, () => HasLibrary && HasSelectedAsset && !IsBusy);
        OpenSelectedInExplorerCommand = new AsyncRelayCommand(OpenSelectedInExplorerAsync, () => HasLibrary && HasSelectedAsset && !IsBusy);
        ExportSelectedAssetCommand = new AsyncRelayCommand(ExportSelectedAssetAsync, () => HasLibrary && HasSelectedAsset && !IsBusy);
        AddSelectedToAlbumCommand = new AsyncRelayCommand(AddSelectedToAlbumAsync, () => HasLibrary && HasSelectedAsset && !IsBusy);
        RefreshSelectedMetadataCommand = new AsyncRelayCommand(RefreshSelectedMetadataAsync, () => HasLibrary && HasSelectedAsset && !IsBusy);
        ClearAssetSelectionCommand = new RelayCommand(ClearAssetSelection, () => IsAssetSelectionMode && !IsBusy);
        SelectAllVisibleAssetsCommand = new RelayCommand(_ => ObserveBackgroundFault(SelectAllAsync()), () => HasLibrary && CatalogLoadedCount > 0 && !IsBusy);
        OpenContextAssetCommand = new RelayCommand(_ => RunContextAction(OpenContextAsset), () => ContextAsset is not null && !IsBusy);
        ShowContextAssetInFolderCommand = new RelayCommand(_ => RunContextAction(ShowContextAssetInFolder), () => ContextAsset is not null && !IsBusy);
        CopyContextAssetFileCommand = new RelayCommand(_ => RunContextAction(CopyContextAssetFile), () => ContextAsset is not null && !IsBusy);
        CopyContextAssetPathCommand = new RelayCommand(_ => RunContextAction(CopyContextAssetPath), () => ContextAsset is not null && !IsBusy);
        SelectContextAssetCommand = new RelayCommand(_ => SelectContextAsset(), () => ContextAsset is not null && !IsBusy);
        OpenAlbumCommand = new RelayCommand(
            parameter =>
            {
                if (parameter is AlbumCardViewModel album)
                {
                    _ = OpenAlbumAsync(album);
                }
            },
            () => HasLibrary && !IsBusy);
        BackToAlbumsCommand = new RelayCommand(_ => CloseAlbum(), () => HasLibrary && SelectedAlbum is not null && !IsBusy);
        RefreshAlbumsCommand = new AsyncRelayCommand(RefreshAlbumsAsync, () => HasLibrary && !IsBusy);
        RenameAlbumCommand = new RelayCommand(
            parameter => _ = RenameAlbumAsync(parameter as AlbumCardViewModel ?? SelectedAlbum),
            () => HasLibrary && !IsBusy);
        DeleteAlbumCommand = new RelayCommand(
            parameter => _ = DeleteAlbumAsync(parameter as AlbumCardViewModel ?? SelectedAlbum),
            () => HasLibrary && !IsBusy);
        RemoveSelectedFromAlbumCommand = new AsyncRelayCommand(RemoveSelectedFromAlbumAsync, () => HasLibrary && AlbumSelectionCount > 0 && !IsBusy);
        UndoAlbumRemovalCommand = new AsyncRelayCommand(UndoAlbumRemovalAsync, () => HasLibrary && CanUndoAlbumRemoval && !IsBusy);
        ClearAlbumSelectionCommand = new RelayCommand(_ => ClearAlbumSelection(), () => AlbumSelectionCount > 0 && !IsBusy);
        DismissAlbumNoticeCommand = new RelayCommand(_ => DismissAlbumNotice());
        TimelineGroups.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsOpenAlbumEmpty));
        ToggleAssetFavoriteCommand = new RelayCommand(
            parameter =>
            {
                if (parameter is LibraryAssetTileViewModel asset)
                {
                    _ = ToggleAssetFavoriteAsync(asset);
                }
            },
            () => HasLibrary && !IsBusy);
        RefreshTrashCommand = new AsyncRelayCommand(RefreshTrashAsync, () => HasLibrary && !IsBusy);
        LoadMoreTrashCommand = new AsyncRelayCommand(LoadMoreTrashAsync, () => HasLibrary && CanLoadMoreTrash && !IsBusy);
        RestoreTrashItemCommand = new AsyncRelayCommand(RestoreSelectedTrashItemAsync, () => HasLibrary && HasSelectedTrashItem && !IsBusy);
        RestoreTrashRowCommand = new RelayCommand(
            parameter =>
            {
                if (parameter is TrashItemRowViewModel row)
                {
                    SelectedTrashItem = row;
                    _ = RestoreSelectedTrashItemAsync();
                }
            },
            () => HasLibrary && !IsBusy);
        DeleteTrashRowCommand = new RelayCommand(
            parameter =>
            {
                if (parameter is TrashItemRowViewModel row)
                {
                    SelectedTrashItem = row;
                    _ = PermanentlyDeleteSelectedTrashItemAsync();
                }
            },
            () => HasLibrary && !IsBusy);
        PermanentlyDeleteTrashItemCommand = new AsyncRelayCommand(PermanentlyDeleteSelectedTrashItemAsync, () => HasLibrary && HasSelectedTrashItem && !IsBusy);
        RefreshDiagnosticsCommand = new AsyncRelayCommand(RefreshDiagnosticsAsync, () => HasLibrary && !IsBusy);
        ExportDiagnosticsCommand = new AsyncRelayCommand(ExportDiagnosticsAsync, () => HasLibrary && !IsBusy);
        BackupDatabaseCommand = new AsyncRelayCommand(BackupDatabaseAsync, () => HasLibrary && !IsBusy);
        ExportManifestCommand = new AsyncRelayCommand(ExportManifestAsync, () => HasLibrary && !IsBusy);
        OnboardingContinueCommand = new AsyncRelayCommand(ContinueOnboardingAsync, () => !IsBusy && !(IsOnboardingLibraryStep && IsOnboardingLocationRefused));
        OnboardingBackCommand = new RelayCommand(_ => MoveOnboardingBack(), () => IsOnboardingVisible && OnboardingStepIndex > 0 && !IsBusy);
        AddLibraryFolderCommand = new AsyncRelayCommand(AddLibraryFolderAsync, () => HasLibrary && !IsBusy);
        RemoveLibraryFolderCommand = new AsyncRelayCommand(RemoveSelectedLibraryFolderAsync, () => HasLibrary && SelectedLibraryFolder?.CanRemove == true && !IsBusy);
        SetDefaultLibraryFolderCommand = new AsyncRelayCommand(SetDefaultSelectedLibraryFolderAsync, () => HasLibrary && SelectedLibraryFolder is not null && SelectedLibraryFolder.IsActive && !IsBusy);
        NavigateCommand = new RelayCommand(parameter =>
        {
            ClearPassedProblems();
            NavigateToPage(parameter?.ToString());
        });
        SettingsSectionCommand = new RelayCommand(parameter =>
        {
            var section = parameter?.ToString();
            if (section == SettingsBackupsSection && CurrentPage != SettingsPage)
            {
                // D45: Backups is a page of its own; what asks for it from elsewhere (a dialog's "Backups", Restore) opens it.
                NavigateToPage(BackupsPage);
                return;
            }

            if (section == SettingsBackupsSection && HasLibrary)
            {
                // T186: in Settings, a section of its own (the copies' state in short, and the way to the page); the
                // settings menu stays. Its state is read again as it opens.
                SettingsBackupsLoad = RunQuietlyAsync(RefreshBackupsScreenAsync, Strings.Shell_FailSettings);
            }

            if (IsKnownSettingsSection(section))
            {
                if (section != SettingsSection)
                {
                    ClearPassedProblems();
                }

                SettingsSection = section!;
                if (section == SettingsPeopleSection)
                {
                    // T206: People's state is read again as the section opens.
                    OnSettingsPeopleSectionShown();
                }
            }
        });
        InitializeSettingsCommands();
        InitializeOpenWithCommands();
        InitializePeopleSettingsCommands();
        InitializeBackupsScreen();
        SelectAssetCommand = new RelayCommand(
            parameter =>
            {
                if (parameter is LibraryAssetTileViewModel asset)
                {
                    _ = SelectAssetAsync(asset);
                }
            },
            () => HasLibrary && !IsBusy);
        OpenViewerCommand = new RelayCommand(
            parameter =>
            {
                if (parameter is LibraryAssetTileViewModel asset)
                {
                    _ = OpenViewerAsync(asset);
                }
            },
            () => HasLibrary && !IsBusy);
        OpenSelectedViewerCommand = new AsyncRelayCommand(OpenSelectedViewerAsync, () => HasLibrary && HasSelectedAsset && !IsBusy);
    }

    public ObservableCollection<NavigationItemViewModel> NavigationItems { get; }

    public ObservableCollection<MediaFilterOption> MediaFilters { get; }

    public ObservableCollection<DateFilterOption> DateFilters { get; }

    public ObservableCollection<SortFilterOption> SortFilters { get; }

    public ObservableCollection<ImportSessionFilterOption> ImportSessionFilters { get; }

    public ObservableCollection<LibraryTimelineGroupViewModel> TimelineGroups { get; }

    /// <summary>The catalog's date runs for the year scrubber, sorted once when the catalog changes (T25).</summary>
    public PhotoYearTimeline PhotoYearTimeline => photoYearTimeline;

    public bool HasPhotoYearTimeline => !photoYearTimeline.IsEmpty;

    public long PhotoTimelineTotalCount => photoTimelineTotalCount;

    public double PhotoTimelineMaximum => Math.Max(0d, PhotoTimelineTotalCount - 1d);

    public int CatalogPageOffset => catalogPageOffset;

    public ObservableCollection<AlbumCardViewModel> Albums { get; }

    public ObservableCollection<JobRowViewModel> Jobs { get; }

    public ObservableCollection<TrashItemRowViewModel> TrashItems { get; }

    public ObservableCollection<LibraryFolderRowViewModel> LibraryFolders { get; }

    public ObservableCollection<IPhoneDeviceRowViewModel> IPhoneDevices { get; }

    public ObservableCollection<IPhoneMediaCandidateRowViewModel> IPhoneMediaCandidates { get; private set; }

    public ObservableCollection<string> IPhoneImportRecoveryActions { get; }

    public ObservableCollection<string> IPhoneImportItemResults { get; }

    public ObservableCollection<string> DiagnosticFilters { get; }

    public ObservableCollection<DiagnosticEventRowViewModel> DiagnosticEvents { get; }

    public ObservableCollection<DatabaseBackupRowViewModel> DatabaseBackups { get; }

    public ObservableCollection<ThumbnailCornerStyle> ThumbnailCornerOptions { get; }

    public ICommand OpenLibraryCommand { get; }

    public ICommand RefreshCommand { get; }

    public ICommand ApplyFiltersCommand { get; }

    public ICommand ClearFiltersCommand { get; }

    public ICommand SetLibraryDisplayModeCommand { get; }

    public ICommand LoadMoreAssetsCommand { get; }

    public ICommand ImportFolderCommand { get; }

    public ICommand ChooseImportFolderCommand { get; }

    public ICommand ScanImportFolderPreviewCommand { get; }

    public ICommand ClearImportFolderCommand { get; }

    public ICommand ChooseIPhoneDestinationFolderCommand { get; }

    public ICommand RefreshIPhoneDevicesCommand { get; }

    public ICommand RefreshIPhoneWpdDiagnosticsCommand { get; }

    public ICommand ScanIPhoneCommand { get; }

    /// <summary>T133: forget what was saved of this iPhone's check and read all of it again ("Check against the iPhone from scratch").</summary>
    public ICommand RecheckIPhoneFromScratchCommand { get; }

    /// <summary>
    /// T133: a check that keeps old rows (a file changed on the phone, a month read before it ended) starts over: what
    /// Pearl saved of the connected iPhone is forgotten, then every folder is read. Earlier imports stay known (they
    /// are in the import history), so nothing already copied looks new. Read only.
    /// </summary>
    public async Task RecheckIPhoneFromScratchAsync()
    {
        if (IsIPhoneScanInProgress || currentPaths is not { } paths)
        {
            return;
        }

        if (!iphoneCheckTask.IsCompleted)
        {
            StopIPhoneCheck();
            await iphoneCheckTask.ConfigureAwait(true);
        }

        NoteIPhoneDoubt();
        if (IPhoneDevices.FirstOrDefault()?.DeviceId is { } deviceKey
            && await Task.Run(() => new IPhoneMemoryStore(paths).FindDeviceAsync(deviceKey)).ConfigureAwait(true) is { } known)
        {
            await coordinator.ForgetIPhoneAsync(paths, known.Id).ConfigureAwait(true);
            iphoneMemoryDeviceId = null;
        }

        await ScanIPhoneAsync().ConfigureAwait(true);
    }

    public ICommand CancelIPhoneScanCommand { get; }

    public ICommand ImportIPhoneCommand { get; }

    public ICommand ClearIPhoneSelectionCommand { get; }

    public ICommand AcknowledgePartialIPhoneScanCommand { get; }

    public ICommand RunJobsCommand { get; }

    public ICommand RetryFailedJobsCommand { get; }

    public ICommand MoveSelectedToTrashCommand { get; }

    public ICommand ToggleSelectedFavoriteCommand { get; }

    public ICommand OpenSelectedInExplorerCommand { get; }

    public ICommand ExportSelectedAssetCommand { get; }

    public ICommand AddSelectedToAlbumCommand { get; }

    public ICommand RefreshSelectedMetadataCommand { get; }

    public ICommand ClearAssetSelectionCommand { get; }

    public ICommand SelectAllVisibleAssetsCommand { get; }

    public ICommand OpenContextAssetCommand { get; }

    public ICommand ShowContextAssetInFolderCommand { get; }

    public ICommand CopyContextAssetFileCommand { get; }

    public ICommand CopyContextAssetPathCommand { get; }

    public ICommand SelectContextAssetCommand { get; }

    public ICommand OpenAlbumCommand { get; }

    public ICommand BackToAlbumsCommand { get; }

    public ICommand RefreshAlbumsCommand { get; }

    public ICommand ToggleAssetFavoriteCommand { get; }

    public ICommand RefreshTrashCommand { get; }

    public ICommand LoadMoreTrashCommand { get; }

    public ICommand RestoreTrashItemCommand { get; }

    /// <summary>Row-level restore: selects the row, then restores it.</summary>
    public ICommand RestoreTrashRowCommand { get; }

    /// <summary>Row-level permanent delete: selects the row, then asks for confirmation.</summary>
    public ICommand DeleteTrashRowCommand { get; }

    public ICommand PermanentlyDeleteTrashItemCommand { get; }

    public ICommand RefreshDiagnosticsCommand { get; }

    public ICommand ExportDiagnosticsCommand { get; }

    public ICommand BackupDatabaseCommand { get; }

    public ICommand ExportManifestCommand { get; }

    public ICommand OnboardingContinueCommand { get; }

    public ICommand OnboardingBackCommand { get; }



    public ICommand AddLibraryFolderCommand { get; }

    public ICommand RemoveLibraryFolderCommand { get; }

    public ICommand SetDefaultLibraryFolderCommand { get; }

    public ICommand NavigateCommand { get; }

    public ICommand SettingsSectionCommand { get; }

    public ICommand SelectAssetCommand { get; }

    public ICommand OpenViewerCommand { get; }

    public ICommand OpenSelectedViewerCommand { get; }

    /// <summary>The view goes to a place of the library page: the top (Home) or the start of the grid (the gallery anchor).</summary>
    public event EventHandler<LibraryScrollRequest>? ScrollRequested;

    public string CurrentPage
    {
        get => currentPage;
        set
        {
            if (SetProperty(ref currentPage, value))
            {
                RaiseAlbumSelectionState();
                OnPropertyChanged(nameof(IsLibraryPage));
                OnPropertyChanged(nameof(IsHomePage));
                OnPropertyChanged(nameof(IsCatalogViewVisible));
                OnPropertyChanged(nameof(IsImportPage));
                OnPropertyChanged(nameof(IsImportIPhonePage));
                UpdateIPhoneThumbnailPause();
                UpdateIPhonePresenceWatch();
                OnIPhoneMemoryPageChanged();
                OnPropertyChanged(nameof(IsImportFolderPage));
                OnPropertyChanged(nameof(IsRecentImportsPage));
                OnPropertyChanged(nameof(IsSettingsPage));
                OnPropertyChanged(nameof(IsLibraryHealthPage));
                OnPropertyChanged(nameof(IsTrashPage));
                OnPropertyChanged(nameof(IsDuplicatesPage));
                OnPropertyChanged(nameof(IsSimilarPage));
                OnPropertyChanged(nameof(IsPlacesPage));
                OnPropertyChanged(nameof(IsPlacesPhotosActive));
                OnPlacesPageLeft();
                OnPropertyChanged(nameof(IsPeoplePage));
                OnPeoplePageLeft();
                OnPropertyChanged(nameof(IsAlbumsPage));
                OnPropertyChanged(nameof(IsLibraryHeroVisible));
                OnPropertyChanged(nameof(LibraryGridTitle));
                OnPropertyChanged(nameof(HasPhotoYearTimeline));
                OnPropertyChanged(nameof(IsLibraryAnchorPage));
                OnPropertyChanged(nameof(WindowTitle));
                RaiseLibraryGridHeader();
            }
        }
    }

    public string ActiveNavigation
    {
        get => activeNavigation;
        private set
        {
            if (SetProperty(ref activeNavigation, value))
            {
                OnPropertyChanged(nameof(IsHomePage));
                OnPropertyChanged(nameof(IsCatalogViewVisible));
                OnPropertyChanged(nameof(IsLibraryHeroVisible));
                OnPropertyChanged(nameof(LibraryGridTitle));
                OnPropertyChanged(nameof(HasPhotoYearTimeline));
                OnPropertyChanged(nameof(IsLibraryAnchorPage));
                OnPropertyChanged(nameof(WindowTitle));
                OnPropertyChanged(nameof(IsPlacesNavigation));
                OnPropertyChanged(nameof(IsPeopleNavigation));
                OnPropertyChanged(nameof(IsPlacesPhotosActive));
                RaiseLibraryGridHeader();
                RaiseGalleryFilterState();
            }
        }
    }

    public string SettingsSection
    {
        get => settingsSection;
        private set
        {
            if (SetProperty(ref settingsSection, value))
            {
                OnPropertyChanged(nameof(IsSettingsPrivacySection));
                OnPropertyChanged(nameof(IsSettingsGeneralSection));
                OnPropertyChanged(nameof(IsSettingsLibrarySection));
                OnPropertyChanged(nameof(IsSettingsImportSection));
                OnPropertyChanged(nameof(IsSettingsBackupsSection));
                OnPropertyChanged(nameof(IsSettingsAdvancedSection));
                OnPropertyChanged(nameof(IsSettingsPeopleSection));
                OnPropertyChanged(nameof(SettingsSectionTitle));
                OnPropertyChanged(nameof(SettingsSectionSubtitle));
            }
        }
    }

    public string LibraryPathInput
    {
        get => libraryPathInput;
        set => SetProperty(ref libraryPathInput, value);
    }

    public string? CurrentLibraryPath
    {
        get => currentLibraryPath;
        private set
        {
            if (SetProperty(ref currentLibraryPath, value))
            {
                OnPropertyChanged(nameof(HasLibrary));
                RaiseSetupMode();
                OnPropertyChanged(nameof(WindowTitle));
                RaiseCommandState();
            }
        }
    }

    public bool HasLibrary => !string.IsNullOrWhiteSpace(CurrentLibraryPath);

    /// <summary>The screen asking for a library (no first-run steps): once start-up has settled and none is open.</summary>
    public bool WelcomeVisible => isStartupSettled && !HasLibrary && !IsOnboardingVisible && !IsRecoveryVisible;

    public bool IsOnboardingVisible
    {
        get => isOnboardingVisible;
        private set
        {
            if (SetProperty(ref isOnboardingVisible, value))
            {
                RaiseSetupMode();
                OnPropertyChanged(nameof(IsLibraryPage));
                OnPropertyChanged(nameof(IsHomePage));
                OnPropertyChanged(nameof(IsCatalogViewVisible));
                OnPropertyChanged(nameof(IsLibraryHeroVisible));
                OnPropertyChanged(nameof(HasPhotoYearTimeline));
                OnPropertyChanged(nameof(IsLibraryAnchorPage));
                OnPropertyChanged(nameof(WindowTitle));
                RaiseCommandState();
            }
        }
    }

    public int OnboardingStepIndex
    {
        get => onboardingStepIndex;
        private set
        {
            if (SetProperty(ref onboardingStepIndex, value))
            {
                OnPropertyChanged(nameof(IsOnboardingWelcomeStep));
                OnPropertyChanged(nameof(IsOnboardingLibraryStep));
                OnPropertyChanged(nameof(OnboardingContinueText));
                OnPropertyChanged(nameof(OnboardingStepLabel));
                OnPropertyChanged(nameof(OnboardingStepText));
                OnPropertyChanged(nameof(IsOnboardingBackVisible));
                RaiseCommandState();
                RaiseOnboardingLocation();
            }
        }
    }

    public string OnboardingStepLabel => OnboardingStepIndex switch
    {
        0 => Strings.Onboarding_StepWelcome,
        _ => Strings.Onboarding_StepChooseLibrary
    };

    public bool IsOnboardingWelcomeStep => OnboardingStepIndex == 0;

    public bool IsOnboardingLibraryStep => OnboardingStepIndex == 1;

    /// <summary>D41 (T138): Continue on the welcome, Start on the library's place, which opens the library and Home.</summary>
    public string OnboardingContinueText => IsOnboardingLibraryStep ? Strings.MainOnboarding_Start : Strings.MainOnboarding_Continue;

    public string OnboardingLibraryPath
    {
        get => onboardingLibraryPath;
        set
        {
            if (SetProperty(ref onboardingLibraryPath, value))
            {
                RaiseOnboardingLocation();
            }
        }
    }

    /// <summary>A line under a step only when it adds something (never the step's own words again, T53).</summary>
    public string OnboardingMessage
    {
        get => onboardingMessage;
        private set
        {
            if (SetProperty(ref onboardingMessage, value))
            {
                OnPropertyChanged(nameof(HasOnboardingMessage));
            }
        }
    }

    public string StatusMessage
    {
        get => statusMessage;
        private set => SetProperty(ref statusMessage, value);
    }

    /// <summary>
    /// Something the person started is running and the library must not be closed or changed under it. A count, not a
    /// flag (T91): a short refresh that ends while an import, a restore or a switch goes on used to clear it for them.
    /// </summary>
    public bool IsBusy
    {
        get => isBusy;
        private set
        {
            if (SetProperty(ref isBusy, value))
            {
                RaiseIPhonePresentationState();
                RaiseCommandState();
            }
        }
    }

    public string SearchText
    {
        get => searchText;
        set
        {
            if (SetProperty(ref searchText, value))
            {
                OnPropertyChanged(nameof(IsSearchPlaceholderVisible));
                OnSearchTextChangedForPeople();
                // The search box applies with Enter (ApplyFiltersCommand), not on every key.
                OnCatalogFilterPropertyChanged(applyDelayMs: -1);
            }
        }
    }

    public bool IsIPhoneScanInProgress
    {
        get => isIPhoneScanInProgress;
        private set
        {
            if (SetProperty(ref isIPhoneScanInProgress, value))
            {
                OnPropertyChanged(nameof(CanCancelIPhoneScan));
                RaiseIPhonePresentationState();
                RaiseCommandState();
            }
        }
    }

    public bool CanCancelIPhoneScan => IsIPhoneScanInProgress;

    public bool IsSearchPlaceholderVisible => string.IsNullOrWhiteSpace(SearchText);

    public MediaFilterOption SelectedMediaFilter
    {
        get => selectedMediaFilter;
        set
        {
            if (SetProperty(ref selectedMediaFilter, value))
            {
                OnCatalogFilterPropertyChanged();
            }
        }
    }

    public DateFilterOption SelectedDateFilter
    {
        get => selectedDateFilter;
        set
        {
            if (SetProperty(ref selectedDateFilter, value))
            {
                OnCatalogFilterPropertyChanged();
            }
        }
    }

    public SortFilterOption SelectedSortFilter
    {
        get => selectedSortFilter;
        set
        {
            if (SetProperty(ref selectedSortFilter, value))
            {
                OnCatalogFilterPropertyChanged();
            }
        }
    }

    public ImportSessionFilterOption SelectedImportSessionFilter
    {
        get => selectedImportSessionFilter;
        set
        {
            // The Filters panel's list writes null back while its items are replaced: that is "All imports".
            if (SetProperty(ref selectedImportSessionFilter, value ?? ImportSessionFilterOption.All))
            {
                OnCatalogFilterPropertyChanged();
            }
        }
    }

    public string CameraFilterText
    {
        get => cameraFilterText;
        set
        {
            if (SetProperty(ref cameraFilterText, value))
            {
                // Typing: applied when the typing pauses.
                OnCatalogFilterPropertyChanged(applyDelayMs: 350);
            }
        }
    }

    public string LibraryDisplayMode
    {
        get => libraryDisplayMode;
        private set
        {
            if (SetProperty(ref libraryDisplayMode, value))
            {
                OnPropertyChanged(nameof(IsLargeGridDisplayMode));
                OnPropertyChanged(nameof(IsCompactGridDisplayMode));
                OnPropertyChanged(nameof(IsListDisplayMode));
                OnPropertyChanged(nameof(IsGridDisplayMode));
                OnPropertyChanged(nameof(PhotoGridMinItemWidth));
                OnPropertyChanged(nameof(PhotoGridMaxItemWidth));
                OnPropertyChanged(nameof(PhotoGridAspectRatio));
                OnPropertyChanged(nameof(PhotoGridItemSpacing));
            }
        }
    }

    public bool IsLargeGridDisplayMode => LibraryDisplayMode == LibraryDisplayModes.LargeGrid;

    public bool IsCompactGridDisplayMode => LibraryDisplayMode == LibraryDisplayModes.CompactGrid;

    public bool IsListDisplayMode => LibraryDisplayMode == LibraryDisplayModes.List;

    public bool IsGridDisplayMode => !IsListDisplayMode;

    public double PhotoGridMinItemWidth => IsLargeGridDisplayMode ? 220d : IsCompactGridDisplayMode ? 145d : 720d;

    public double PhotoGridMaxItemWidth => IsLargeGridDisplayMode ? 360d : IsCompactGridDisplayMode ? 225d : 2200d;

    public double PhotoGridAspectRatio => IsListDisplayMode ? 0.105d : 0.67d;

    public double PhotoGridItemSpacing => IsListDisplayMode ? 8d : IsCompactGridDisplayMode ? 10d : 14d;

    public bool FavoriteOnly
    {
        get => favoriteOnly;
        set
        {
            if (SetProperty(ref favoriteOnly, value))
            {
                OnCatalogFilterPropertyChanged();
            }
        }
    }

    public bool HasGpsOnly
    {
        get => hasGpsOnly;
        set
        {
            if (SetProperty(ref hasGpsOnly, value))
            {
                OnCatalogFilterPropertyChanged();
            }
        }
    }

    public bool HasActiveCatalogFilters
        => !string.IsNullOrWhiteSpace(SearchText)
           || SelectedMediaFilter != MediaFilterOption.Defaults[0]
           || SelectedDateFilter != DateFilterOption.Defaults[0]
           || SelectedSortFilter != SortFilterOption.Defaults[0]
           || SelectedImportSessionFilter.ImportSessionId is not null
           || !string.IsNullOrWhiteSpace(CameraFilterText)
           || FavoriteOnly
           || HasGpsOnly;

    public string VisibleAssetCountLabel => $"{CatalogLoadedCount} loaded";

    public int CatalogLoadedCount
    {
        get => catalogLoadedCount;
        private set
        {
            if (SetProperty(ref catalogLoadedCount, value))
            {
                OnPropertyChanged(nameof(VisibleAssetCountLabel));
            }
        }
    }

    public bool CanLoadMoreAssets
    {
        get => canLoadMoreAssets;
        private set
        {
            if (SetProperty(ref canLoadMoreAssets, value))
            {
                RaiseCommandState();
            }
        }
    }

    public string ImportSourcePath
    {
        get => importSourcePath;
        set
        {
            if (SetProperty(ref importSourcePath, value))
            {
                importFolderPreviewPath = null;
                ImportFolderPreviewImportableCount = 0;
                ImportFolderPreviewTotalFiles = 0;
                ImportFolderPreviewPhotoCount = 0;
                ImportFolderPreviewVideoCount = 0;
                ImportFolderPreviewRawCount = 0;
                ImportFolderPreviewUnsupportedCount = 0;
                ImportFolderPreviewSummary = "Choose a folder to see its supported photos and videos before import.";
                OnPropertyChanged(nameof(CanImportFolder));
                OnPropertyChanged(nameof(CanPreviewImportFolder));
                OnPropertyChanged(nameof(HasImportSourcePath));
                OnPropertyChanged(nameof(HasNoImportSourcePath));
                OnImportSourcePathChangedForPage();
                RaiseCommandState();
            }
        }
    }

    public bool HasImportSourcePath => !string.IsNullOrWhiteSpace(ImportSourcePath);

    public bool HasNoImportSourcePath => !HasImportSourcePath;

    public bool CanImportFolder
        => !string.IsNullOrWhiteSpace(ImportSourcePath)
            && Directory.Exists(ImportSourcePath)
            && ImportFolderPreviewImportableCount > 0
            && string.Equals(importFolderPreviewPath, Path.GetFullPath(ImportSourcePath), StringComparison.OrdinalIgnoreCase);

    public bool CanPreviewImportFolder
        => !string.IsNullOrWhiteSpace(ImportSourcePath) && Directory.Exists(ImportSourcePath);

    public string IPhoneDestinationFolderPath
    {
        get => iphoneDestinationFolderPath;
        set
        {
            if (SetProperty(ref iphoneDestinationFolderPath, value))
            {
                OnPropertyChanged(nameof(CanImportIPhone));
                RaiseIPhonePresentationState();
                RaiseCommandState();
            }
        }
    }

    public string ImportFolderPreviewSummary
    {
        get => importFolderPreviewSummary;
        private set => SetProperty(ref importFolderPreviewSummary, value);
    }

    public int ImportFolderPreviewTotalFiles
    {
        get => importFolderPreviewTotalFiles;
        private set => SetProperty(ref importFolderPreviewTotalFiles, value);
    }

    public int ImportFolderPreviewImportableCount
    {
        get => importFolderPreviewImportableCount;
        private set => SetProperty(ref importFolderPreviewImportableCount, value);
    }

    public int ImportFolderPreviewPhotoCount
    {
        get => importFolderPreviewPhotoCount;
        private set => SetProperty(ref importFolderPreviewPhotoCount, value);
    }

    public int ImportFolderPreviewVideoCount
    {
        get => importFolderPreviewVideoCount;
        private set => SetProperty(ref importFolderPreviewVideoCount, value);
    }

    public int ImportFolderPreviewRawCount
    {
        get => importFolderPreviewRawCount;
        private set => SetProperty(ref importFolderPreviewRawCount, value);
    }

    public int ImportFolderPreviewUnsupportedCount
    {
        get => importFolderPreviewUnsupportedCount;
        private set => SetProperty(ref importFolderPreviewUnsupportedCount, value);
    }

    public string ImportSummary
    {
        get => importSummary;
        private set => SetProperty(ref importSummary, value);
    }

    public string IPhoneDetectionSummary
    {
        get => iphoneDetectionSummary;
        private set => SetProperty(ref iphoneDetectionSummary, value);
    }

    public string IPhoneDetectionStatus
    {
        get => iphoneDetectionStatus;
        private set => SetProperty(ref iphoneDetectionStatus, value);
    }

    public string IPhoneDetectionRecommendation
    {
        get => iphoneDetectionRecommendation;
        private set => SetProperty(ref iphoneDetectionRecommendation, value);
    }

    public string IPhoneDetectionTime
    {
        get => iphoneDetectionTime;
        private set => SetProperty(ref iphoneDetectionTime, value);
    }

    public string IPhoneBackendStatus
    {
        get => iphoneBackendStatus;
        private set => SetProperty(ref iphoneBackendStatus, value);
    }

    public string IPhoneWpdDiagnosticsSummary
    {
        get => iphoneWpdDiagnosticsSummary;
        private set => SetProperty(ref iphoneWpdDiagnosticsSummary, value);
    }

    public string IPhoneScanSummary
    {
        get => iphoneScanSummary;
        private set => SetProperty(ref iphoneScanSummary, value);
    }

    public string IPhoneScanMessage
    {
        get => iphoneScanMessage;
        private set => SetProperty(ref iphoneScanMessage, value);
    }

    public string IPhoneScanProgressText
    {
        get => iphoneScanProgressText;
        private set
        {
            if (SetProperty(ref iphoneScanProgressText, value))
            {
            }
        }
    }

    public string IPhoneScanImportSessionId
    {
        get => iphoneScanImportSessionId;
        private set
        {
            if (SetProperty(ref iphoneScanImportSessionId, value))
            {
                OnPropertyChanged(nameof(HasActionableIPhoneSession));
                OnPropertyChanged(nameof(CanImportIPhone));
                RaiseIPhonePresentationState();
            }
        }
    }

    public int IPhoneScanTotalFound
    {
        get => iphoneScanTotalFound;
        private set => SetProperty(ref iphoneScanTotalFound, value);
    }

    public int IPhoneScanNewCount
    {
        get => iphoneScanNewCount;
        private set
        {
            if (SetProperty(ref iphoneScanNewCount, value))
            {
                OnPropertyChanged(nameof(CanImportIPhone));
            }
        }
    }

    public int IPhoneScanLikelyExistingCount
    {
        get => iphoneScanLikelyExistingCount;
        private set => SetProperty(ref iphoneScanLikelyExistingCount, value);
    }

    public int IPhoneScanUnknownCount
    {
        get => iphoneScanUnknownCount;
        private set
        {
            if (SetProperty(ref iphoneScanUnknownCount, value))
            {
                OnPropertyChanged(nameof(CanImportIPhone));
            }
        }
    }

    public int IPhoneScanUnsupportedCount
    {
        get => iphoneScanUnsupportedCount;
        private set => SetProperty(ref iphoneScanUnsupportedCount, value);
    }

    public int IPhoneScanInaccessibleCount
    {
        get => iphoneScanInaccessibleCount;
        private set => SetProperty(ref iphoneScanInaccessibleCount, value);
    }

    public int IPhoneScanErrorCount
    {
        get => iphoneScanErrorCount;
        private set => SetProperty(ref iphoneScanErrorCount, value);
    }

    public int IPhoneSelectedCount
    {
        get => iphoneSelectedCount;
        private set
        {
            if (SetProperty(ref iphoneSelectedCount, value))
            {
                OnPropertyChanged(nameof(CanImportIPhone));
                OnPropertyChanged(nameof(IPhoneSelectedSizeDisplay));
                RaiseIPhonePresentationState();
                RaiseCommandState();
            }
        }
    }

    public string IPhoneSelectionPreset
    {
        get => iphoneSelectionPreset;
        private set => SetProperty(ref iphoneSelectionPreset, value);
    }

    /// <summary>The size of what is ticked (the picker keeps it as items are ticked); nothing when no size is known (T55, I11).</summary>
    public string IPhoneSelectedSizeDisplay
        => IPhonePicker.SelectedBytes > 0 ? DesktopMetadataFormatter.FormatFileSize(IPhonePicker.SelectedBytes) : "";

    public string IPhoneScanResultStatus
    {
        get => iphoneScanResultStatus;
        private set
        {
            if (SetProperty(ref iphoneScanResultStatus, value))
            {
                OnPropertyChanged(nameof(IsIPhoneScanPartial));
                OnPropertyChanged(nameof(CanImportIPhone));
                RaiseIPhonePresentationState();
                RaiseCommandState();
            }
        }
    }

    public string IPhoneScanTerminationReason
    {
        get => iphoneScanTerminationReason;
        private set => SetProperty(ref iphoneScanTerminationReason, value);
    }

    public bool IPhonePartialImportAcknowledged
    {
        get => iphonePartialImportAcknowledged;
        private set
        {
            if (SetProperty(ref iphonePartialImportAcknowledged, value))
            {
                OnPropertyChanged(nameof(CanImportIPhone));
                RaiseIPhonePresentationState();
                RaiseCommandState();
            }
        }
    }

    public bool IsIPhoneScanPartial => IPhoneScanResultStatus == IPhoneMediaScanStatuses.Partial;

    public bool HasIPhoneScanAttempted => hasIPhoneScanAttempted;

    public bool IsIPhoneImportInProgress
    {
        get => isIPhoneImportInProgress;
        private set
        {
            if (SetProperty(ref isIPhoneImportInProgress, value))
            {
                // T132: the rest of the background work waits for the import; afterwards it goes on (and the backups
                // copy what the import brought, T114).
                UpdateBackgroundHold();

                RaiseLibraryLifecycleCommands();
                RaiseIPhonePresentationState();
            }
        }
    }

    public bool HasIPhoneImportCompleted
    {
        get => hasIPhoneImportCompleted;
        private set
        {
            if (SetProperty(ref hasIPhoneImportCompleted, value))
            {
                RaiseIPhonePresentationState();
            }
        }
    }

    public bool HasActionableIPhoneSession => !string.IsNullOrWhiteSpace(IPhoneScanImportSessionId);

    public int IPhoneDeviceCount
    {
        get => iphoneDeviceCount;
        private set
        {
            if (SetProperty(ref iphoneDeviceCount, value))
            {
                OnPropertyChanged(nameof(HasIPhoneDevices));
                OnPropertyChanged(nameof(HasNoIPhoneDevices));
                OnPropertyChanged(nameof(CanScanIPhone));
                RaiseIPhonePresentationState();
            }
        }
    }

    public int IPhoneAccessibleCount
    {
        get => iphoneAccessibleCount;
        private set => SetProperty(ref iphoneAccessibleCount, value);
    }

    public bool HasIPhoneDevices => IPhoneDeviceCount > 0;

    public bool HasNoIPhoneDevices => !HasIPhoneDevices;

    public bool CanScanIPhone => IPhoneDevices.Any(device => device.CanAttemptScan);

    public bool CanImportIPhone
        => HasActionableIPhoneSession
           && IPhoneSelectedCount > 0
           && !string.IsNullOrWhiteSpace(IPhoneDestinationFolderPath)
           && Directory.Exists(IPhoneDestinationFolderPath)
           && !IsIPhoneScanInProgress
           // Not while the cable is pulled (T75); once it is back, the list's files are found by key (T73b).
           && !isIPhoneConnectionLost
           // Not from a list the check hasn't finished (T73d). After Stop it can: the question before copying says it's incomplete.
           && !IsIPhoneCheckUnfinished
           && (IPhoneScanResultStatus == IPhoneMediaScanStatuses.Completed
               || (IPhoneScanResultStatus == IPhoneMediaScanStatuses.Partial && (IPhonePartialImportAcknowledged || IsIPhoneReadingOn)));

    public string IPhoneImportSummary
    {
        get => iphoneImportSummary;
        private set
        {
            if (SetProperty(ref iphoneImportSummary, value))
            {
            }
        }
    }

    public int IPhoneImportImportedCount
    {
        get => iphoneImportImportedCount;
        private set => SetProperty(ref iphoneImportImportedCount, value);
    }

    public int IPhoneImportSkippedDuplicates
    {
        get => iphoneImportSkippedDuplicates;
        private set => SetProperty(ref iphoneImportSkippedDuplicates, value);
    }

    public int IPhoneImportImportedDuplicatesCount
    {
        get => iphoneImportImportedDuplicatesCount;
        private set => SetProperty(ref iphoneImportImportedDuplicatesCount, value);
    }

    public int IPhoneImportFailedCount
    {
        get => iphoneImportFailedCount;
        private set => SetProperty(ref iphoneImportFailedCount, value);
    }

    public int IPhoneImportPossiblyICloudCount
    {
        get => iphoneImportPossiblyICloudCount;
        private set => SetProperty(ref iphoneImportPossiblyICloudCount, value);
    }

    public int IPhoneImportUnsupportedCount
    {
        get => iphoneImportUnsupportedCount;
        private set => SetProperty(ref iphoneImportUnsupportedCount, value);
    }

    public int IPhoneImportInaccessibleCount
    {
        get => iphoneImportInaccessibleCount;
        private set => SetProperty(ref iphoneImportInaccessibleCount, value);
    }

    public string IPhoneImportWarningBanner
    {
        get => iphoneImportWarningBanner;
        private set => SetProperty(ref iphoneImportWarningBanner, value);
    }

    public int AssetCount
    {
        get => assetCount;
        private set => SetProperty(ref assetCount, value);
    }

    public int PhotoCount
    {
        get => photoCount;
        private set => SetProperty(ref photoCount, value);
    }

    public int VideoCount
    {
        get => videoCount;
        private set => SetProperty(ref videoCount, value);
    }

    public int RawCount
    {
        get => rawCount;
        private set => SetProperty(ref rawCount, value);
    }

    public int AlbumCount
    {
        get => albumCount;
        private set => SetProperty(ref albumCount, value);
    }

    public int FavoriteCount
    {
        get => favoriteCount;
        private set => SetProperty(ref favoriteCount, value);
    }

    public int PendingJobCount
    {
        get => pendingJobCount;
        private set => SetProperty(ref pendingJobCount, value);
    }

    public int RunningJobCount
    {
        get => runningJobCount;
        private set => SetProperty(ref runningJobCount, value);
    }

    public int CompletedJobCount
    {
        get => completedJobCount;
        private set => SetProperty(ref completedJobCount, value);
    }

    public int FailedJobCount
    {
        get => failedJobCount;
        private set
        {
            if (SetProperty(ref failedJobCount, value))
            {
                RaiseCommandState();
            }
        }
    }

    public int JobsProcessedLastRun
    {
        get => jobsProcessedLastRun;
        private set => SetProperty(ref jobsProcessedLastRun, value);
    }

    public int JobsRetriedLastRun
    {
        get => jobsRetriedLastRun;
        private set => SetProperty(ref jobsRetriedLastRun, value);
    }

    public int TrashCount
    {
        get => trashCount;
        private set
        {
            if (SetProperty(ref trashCount, value))
            {
                OnPropertyChanged(nameof(CanLoadMoreTrash));
                OnPropertyChanged(nameof(HasNoTrashItems));
                OnPropertyChanged(nameof(TrashPageSummary));
                OnPropertyChanged(nameof(TrashSpaceUsedText));
                RaiseTrashActions();
            }
        }
    }

    public bool HasTrashItems => TrashItems.Count > 0;

    /// <summary>Size of the Trash items loaded so far; "+" marks that more pages exist.</summary>
    public string TrashSpaceUsedText
    {
        get
        {
            var size = DesktopMetadataFormatter.FormatFileSize(TrashItems.Sum(item => item.TrashItem.FileSize));
            return TrashItems.Count < TrashCount ? $"{size}+" : size;
        }
    }

    public bool HasNoTrashItems => trashHasLoaded && TrashCount == 0;

    public bool CanLoadMoreTrash => TrashItems.Count < TrashCount;

    public string TrashPageSummary => TrashCount == TrashItems.Count
        ? PearlText.Plural(Strings.Count_Items, TrashCount)
        : PearlText.Format(Strings.Library_TrashShowingOf, TrashItems.Count, TrashCount);

    public int DiagnosticInfoCount
    {
        get => diagnosticInfoCount;
        private set => SetProperty(ref diagnosticInfoCount, value);
    }

    public int DiagnosticWarningCount
    {
        get => diagnosticWarningCount;
        private set => SetProperty(ref diagnosticWarningCount, value);
    }

    public int DiagnosticErrorCount
    {
        get => diagnosticErrorCount;
        private set => SetProperty(ref diagnosticErrorCount, value);
    }

    public int DiagnosticPendingJobsCount
    {
        get => diagnosticPendingJobsCount;
        private set => SetProperty(ref diagnosticPendingJobsCount, value);
    }

    public int DiagnosticFailedJobsCount
    {
        get => diagnosticFailedJobsCount;
        private set => SetProperty(ref diagnosticFailedJobsCount, value);
    }

    public int DiagnosticAssetCount
    {
        get => diagnosticAssetCount;
        private set => SetProperty(ref diagnosticAssetCount, value);
    }

    public string DashboardLibrarySize
    {
        get => dashboardLibrarySize;
        private set => SetProperty(ref dashboardLibrarySize, value);
    }

    /// <summary>Sidebar storage line, e.g. "742.3 GB used of 1 TB" (library size of the drive capacity).</summary>
    public string LibraryStorageUsageText
    {
        get => libraryStorageUsageText;
        private set
        {
            if (SetProperty(ref libraryStorageUsageText, value))
            {
                OnPropertyChanged(nameof(SidebarLibraryStatusText));
                OnPropertyChanged(nameof(SidebarLibraryStatusLabel));
                OnPropertyChanged(nameof(SidebarLibraryStatusCount));
            }
        }
    }

    /// <summary>How full the drive holding the library is, from 0 to 1.</summary>
    public double LibraryDriveUsedFraction
    {
        get => libraryDriveUsedFraction;
        private set
        {
            if (SetProperty(ref libraryDriveUsedFraction, value))
            {
                OnPropertyChanged(nameof(SidebarLibraryFraction));
            }
        }
    }

    /// <summary>True while photo details (capture date, camera, orientation) are being read in the background.</summary>
    public bool IsReadingPhotoDetails => photoDetailsTotal > 0 && photoDetailsRemaining > 0;

    /// <summary>
    /// The sidebar library card: while photo details are read it shows that progress ("Reading photo details ·
    /// 1,234 of 2,400"), otherwise the storage line.
    /// </summary>
    public string SidebarLibraryStatusText => FirstActivity is not null
        ? PearlText.Format(Strings.Library_SidebarStatusLine, SidebarLibraryStatusLabel, SidebarLibraryStatusCount).TrimEnd()
        : LibraryStorageUsageText;

    /// <summary>
    /// The words of the sidebar line (they may be cut with "…"). T128: the first piece of background work (the line
    /// used to end with the photo details while previews and duplicates went on unseen).
    /// </summary>
    public string SidebarLibraryStatusLabel => FirstActivity is { } activity ? activity.Title + ":" : LibraryStorageUsageText;

    /// <summary>The count of the sidebar line: always shown whole ("1 234 of 2 400"); empty when not counted.</summary>
    public string SidebarLibraryStatusCount => FirstActivity is { Total: > 0 } activity
        ? PearlText.Format(Strings.Library_CountOfTotal, activity.Done, activity.Total)
        : "";

    public double SidebarLibraryFraction => FirstActivity is { } activity
        ? activity.Total > 0 ? Math.Clamp(activity.Done / (double)activity.Total, 0, 1) : 0
        : LibraryDriveUsedFraction;

    /// <param name="remaining">Files whose details still wait.</param>
    /// <param name="read">Files read since the last report.</param>
    internal void UpdatePhotoDetailsProgress(int remaining, int read = 0)
    {
        remaining = Math.Max(0, remaining);
        if (remaining == 0 || photoDetailsRemaining == 0)
        {
            // A new round (a folder added, an import) starts counting again.
            photoDetailsTotal = 0;
            photoDetailsRead = 0;
        }

        // T121: the round is what was read in it plus what still waits. Before, the first report came after the first
        // batch of 64 had been read, and the round counted only what still waited: 62,544 of 62,608 files.
        photoDetailsRead += remaining == 0 ? 0 : Math.Max(0, read);
        photoDetailsTotal = remaining == 0 ? 0 : Math.Max(photoDetailsTotal, remaining + photoDetailsRead);
        photoDetailsRemaining = remaining;
        OnPropertyChanged(nameof(IsReadingPhotoDetails));
        OnPropertyChanged(nameof(SidebarLibraryStatusText));
        OnPropertyChanged(nameof(SidebarLibraryStatusLabel));
        OnPropertyChanged(nameof(SidebarLibraryStatusCount));
        OnPropertyChanged(nameof(SidebarLibraryFraction));
        RaiseBackgroundLine();
        ReportActivity(BackgroundActivityFeed.Kinds.Details, IsReadingPhotoDetails, photoDetailsTotal - photoDetailsRemaining, photoDetailsTotal);
    }

    public string SelectedDiagnosticFilter
    {
        get => selectedDiagnosticFilter;
        set
        {
            if (SetProperty(ref selectedDiagnosticFilter, value))
            {
                ApplyDiagnosticFilter();
            }
        }
    }

    public string DiagnosticListSummary => string.Equals(
            SelectedDiagnosticFilter,
            "Errors",
            StringComparison.OrdinalIgnoreCase)
        ? PearlText.Format(Strings.Library_DiagnosticShowingErrors, DiagnosticEvents.Count)
        : PearlText.Format(Strings.Library_DiagnosticShowingEvents, DiagnosticEvents.Count);

    public string DiagnosticExportPath
    {
        get => diagnosticExportPath;
        private set => SetProperty(ref diagnosticExportPath, value);
    }

    public string SettingsRootPath
    {
        get => settingsRootPath;
        private set => SetProperty(ref settingsRootPath, value);
    }

    public string SettingsOriginalsPath
    {
        get => settingsOriginalsPath;
        private set => SetProperty(ref settingsOriginalsPath, value);
    }

    public string SettingsDatabasePath
    {
        get => settingsDatabasePath;
        private set => SetProperty(ref settingsDatabasePath, value);
    }

    public string SettingsCachePath
    {
        get => settingsCachePath;
        private set => SetProperty(ref settingsCachePath, value);
    }

    public string SettingsThumbnailCachePath
    {
        get => settingsThumbnailCachePath;
        private set => SetProperty(ref settingsThumbnailCachePath, value);
    }

    public string SettingsSidecarsPath
    {
        get => settingsSidecarsPath;
        private set => SetProperty(ref settingsSidecarsPath, value);
    }

    public string SettingsLogsPath
    {
        get => settingsLogsPath;
        private set => SetProperty(ref settingsLogsPath, value);
    }

    public string SettingsTrashPath
    {
        get => settingsTrashPath;
        private set => SetProperty(ref settingsTrashPath, value);
    }

    public string BackupLastBackup
    {
        get => backupLastBackup;
        private set => SetProperty(ref backupLastBackup, value);
    }

    public string BackupRecommendation
    {
        get => backupRecommendation;
        private set => SetProperty(ref backupRecommendation, value);
    }

    public int BackupCount
    {
        get => backupCount;
        private set
        {
            if (SetProperty(ref backupCount, value))
            {
                OnPropertyChanged(nameof(CanRestoreLatestBackup));
            }
        }
    }

    public bool BackupRecommended
    {
        get => backupRecommended;
        private set => SetProperty(ref backupRecommended, value);
    }

    public string BackupResult
    {
        get => backupResult;
        private set => SetProperty(ref backupResult, value);
    }

    public string ManifestExportPath
    {
        get => manifestExportPath;
        private set
        {
            if (SetProperty(ref manifestExportPath, value))
            {
                OnPropertyChanged(nameof(HasManifestExportPath));
            }
        }
    }

    public string LastLibraryPathSetting
    {
        get => lastLibraryPathSetting;
        private set => SetProperty(ref lastLibraryPathSetting, value);
    }

    /// <summary>Import: skip exact duplicates by default. Saved as soon as it changes (T26).</summary>
    public bool SettingsDefaultSkipExactDuplicates
    {
        get => settingsDefaultSkipExactDuplicates;
        set
        {
            if (SetProperty(ref settingsDefaultSkipExactDuplicates, value))
            {
                SaveUserSetting(SkipDuplicatesSetting, settings => settings with { DefaultSkipExactDuplicates = value });
            }
        }
    }

    public bool SkipExactDuplicatesForImport
    {
        get => skipExactDuplicatesForImport;
        set
        {
            if (SetProperty(ref skipExactDuplicatesForImport, value))
            {
                // iPhone Import's "Duplicates: not copied / copied again" is this rule (T68).
                if (iphonePicker is { } picker && picker.CopyDuplicates == value)
                {
                    SaveIPhoneTicks(picker.SetCopyDuplicates(!value));
                }

                OnPropertyChanged(nameof(IsIPhoneCopyingDuplicates));
                OnPropertyChanged(nameof(IPhoneDuplicatesText));
                OnPropertyChanged(nameof(IPhoneDuplicatesToolTip));
                OnPropertyChanged(nameof(IPhonePickerDetailText));
            }
        }
    }

    /// <summary>General: photo tile corners. The grid follows at once; saved as soon as it changes (T26).</summary>
    public ThumbnailCornerStyle SelectedThumbnailCornerStyle
    {
        get => selectedThumbnailCornerStyle;
        set
        {
            if (SetProperty(ref selectedThumbnailCornerStyle, value))
            {
                OnPropertyChanged(nameof(IsRoundedTileCorners));
                OnPropertyChanged(nameof(IsSquareTileCorners));
                SaveUserSetting(TileCornersSetting, settings => settings with { ThumbnailCornerStyle = value });
            }
        }
    }

    public LibraryFolderRowViewModel? SelectedLibraryFolder
    {
        get => selectedLibraryFolder;
        set
        {
            if (SetProperty(ref selectedLibraryFolder, value))
            {
                RaiseCommandState();
            }
        }
    }

    public LibraryAssetTileViewModel? SelectedAsset
    {
        get => selectedAsset;
        private set
        {
            if (!ReferenceEquals(selectedAsset, value) && selectedAsset is not null)
            {
                selectedAsset.IsSelected = false;
            }

            if (SetProperty(ref selectedAsset, value))
            {
                if (selectedAsset is not null)
                {
                    selectedAsset.IsSelected = true;
                }

                OnPropertyChanged(nameof(HasSelectedAsset));
                RaiseAlbumSelectionState();
                RaiseCommandState();
            }
        }
    }

    public bool HasSelectedAsset => SelectedAsset is not null;

    public LibraryAssetTileViewModel? ContextAsset
    {
        get => contextAsset;
        private set
        {
            if (SetProperty(ref contextAsset, value))
            {
                RaiseContextCommandState();
                OnPropertyChanged(nameof(ContextFavoriteHeader));
            }
        }
    }

    /// <summary>The menu's favorite item says what it will do (T51): "Add to favorites", or "Remove from favorites".</summary>
    public string ContextFavoriteHeader
    {
        get
        {
            var assets = GetLoadedActionAssets();
            if (assets.Count == 0 && ContextAsset is { } context)
            {
                assets = [context];
            }

            return assets.Count > 0 && assets.All(asset => asset.IsFavorite) ? Strings.Library_RemoveFromFavorites : Strings.Library_AddToFavorites;
        }
    }

    public int SelectedAssetCount
    {
        get => selectedAssetCount;
        private set
        {
            if (SetProperty(ref selectedAssetCount, value))
            {
                OnPropertyChanged(nameof(IsAssetSelectionMode));
                OnPropertyChanged(nameof(IsLibrarySelectionBarVisible));
                OnPropertyChanged(nameof(AssetSelectionSummary));
                OnPropertyChanged(nameof(AddingPhotosHint));
                RaiseAlbumSelectionState();
                RaiseCommandState();
                RaiseAlbumFlowCommands();
            }
        }
    }

    /// <summary>Photos are being chosen: at least one is selected, or the grid was opened to add photos to an album (T52).</summary>
    public bool IsAssetSelectionMode => SelectedAssetCount > 0 || AlbumBeingFilled is not null;

    /// <summary>The library's selection bar; an open album shows its own bar (with Remove from Album) instead.</summary>
    public bool IsLibrarySelectionBarVisible => IsAssetSelectionMode && !IsAlbumSurfaceActive && AlbumBeingFilled is null;

    /// <summary>Sort and filter controls apply to the library, not to an open album.</summary>
    public bool IsCatalogFilterBarVisible => IsCatalogViewVisible && !IsAlbumSurfaceActive;

    public string AssetSelectionSummary => PearlText.Format(Strings.Library_SelectedCount, SelectedAssetCount);

    public AlbumCardViewModel? SelectedAlbum
    {
        get => selectedAlbum;
        private set
        {
            if (SetProperty(ref selectedAlbum, value))
            {
                OnPropertyChanged(nameof(IsAlbumListVisible));
                OnPropertyChanged(nameof(IsAlbumContentsVisible));
                OnPropertyChanged(nameof(AlbumsPageTitle));
                OnPropertyChanged(nameof(IsOpenAlbumEmpty));
                OnPropertyChanged(nameof(IsLibraryAnchorPage));
                OnPropertyChanged(nameof(IsLibraryHeroVisible));
                OnPropertyChanged(nameof(WindowTitle));
                RaiseAlbumSelectionState();
                RaiseCommandState();
            }
        }
    }

    public bool IsAlbumListVisible => !IsAlbumSurfaceActive;

    /// <summary>An album is open: its photos are shown by the library grid, filtered to the album.</summary>
    public bool IsAlbumContentsVisible => IsAlbumSurfaceActive;

    public string AlbumsPageTitle => SelectedAlbum?.Name ?? Strings.Nav_Albums;

    public bool HasAlbums => Albums.Count > 0;

    public bool HasNoAlbums => !HasAlbums;

    public TrashItemRowViewModel? SelectedTrashItem
    {
        get => selectedTrashItem;
        set
        {
            if (SetProperty(ref selectedTrashItem, value))
            {
                OnPropertyChanged(nameof(HasSelectedTrashItem));
                RaiseCommandState();
            }
        }
    }

    public bool HasSelectedTrashItem => SelectedTrashItem is not null;

    public AssetDetailsPanelViewModel AssetDetails
    {
        get => assetDetails;
        private set => SetProperty(ref assetDetails, value);
    }

    /// <summary>Never under a screen without a library (first run, asking for a library, recovery), which it would cover.</summary>
    public bool IsLibraryPage => CurrentPage == LibraryPage && !IsSetupMode;

    /// <summary>The Home anchor of the library page is the one in view (the hero shows; T41).</summary>
    public bool IsHomePage => IsLibraryPage && ActiveNavigation == HomeNavigation;

    /// <summary>The library page always shows its photo grid (Home is the top of the same page as All Photos, T41).</summary>
    public bool IsCatalogViewVisible => IsLibraryPage;

    /// <summary>The hero stands at the top of Home and All Photos (one page with two anchors); not on the other pages.</summary>
    public bool IsLibraryHeroVisible => IsLibraryAnchorPage;

    public string LibraryGridTitle => ActiveNavigation switch
    {
        RecentlyAddedNavigation => Strings.Nav_RecentlyAdded,
        FavoritesNavigation => Strings.Nav_Favorites,
        AlbumsNavigation when SelectedAlbum is not null => SelectedAlbum.Name,
        PlacesPhotosNavigation => PlacesPhotosTitle,
        _ => Strings.Nav_AllPhotos
    };

    public bool IsImportPage => CurrentPage is ImportPage or ImportIPhonePage or ImportFolderPage;

    public bool IsImportIPhonePage => CurrentPage == ImportIPhonePage;

    public bool IsImportFolderPage => CurrentPage == ImportFolderPage;

    public bool IsRecentImportsPage => CurrentPage == RecentImportsPage;

    public bool IsSettingsPage => CurrentPage == SettingsPage;

    public bool IsSettingsGeneralSection => SettingsSection == SettingsGeneralSection;

    public bool IsSettingsLibrarySection => SettingsSection == SettingsLibrarySection;

    public bool IsSettingsImportSection => SettingsSection == SettingsImportSection;

    public bool IsSettingsPrivacySection => SettingsSection == SettingsPrivacySection;

    public bool IsSettingsBackupsSection => SettingsSection == SettingsBackupsSection;

    public bool IsSettingsAdvancedSection => SettingsSection == SettingsAdvancedSection;

    public string SettingsSectionTitle => SettingsSection switch
    {
        SettingsLibrarySection => Strings.Nav_SettingsLibrary,
        SettingsImportSection => Strings.Nav_SettingsImport,
        SettingsPrivacySection => Strings.Nav_SettingsPrivacy,
        SettingsBackupsSection => Strings.Nav_SettingsBackups,
        SettingsAdvancedSection => Strings.Nav_SettingsAdvanced,
        SettingsPeopleSection => Strings.Nav_SettingsPeople,
        _ => Strings.Nav_SettingsGeneral
    };

    /// <summary>One line under the section's title: what the section is for.</summary>
    public string SettingsSectionSubtitle => SettingsSection switch
    {
        SettingsLibrarySection => Strings.Nav_SettingsLibrarySubtitle,
        SettingsImportSection => Strings.Nav_SettingsImportSubtitle,
        SettingsPrivacySection => Strings.Nav_SettingsPrivacySubtitle,
        SettingsBackupsSection => Strings.BackupsScreen_Subtitle,
        SettingsAdvancedSection => Strings.Nav_SettingsAdvancedSubtitle,
        SettingsPeopleSection => Strings.Nav_SettingsPeopleSubtitle,
        _ => Strings.Nav_SettingsGeneralSubtitle
    };

    /// <summary>Settings → About: the version with its channel, for example "0.9.0 Beta 1" (T10).</summary>
    public string AppVersion => PearlRelease.DisplayVersion;

    public bool IsLibraryHealthPage => CurrentPage == LibraryHealthPage;

    public bool IsTrashPage => CurrentPage == TrashPage;

    public bool IsAlbumsPage => CurrentPage == AlbumsPage;

    public async Task StartAsync(string? startupLibraryPath, CancellationToken cancellationToken = default)
    {
        try
        {
            await StartCoreAsync(startupLibraryPath, cancellationToken).ConfigureAwait(true);
        }
        finally
        {
            SettleStartup();
        }

        // T119: the daily check for a new version, only with the person's yes.
        StartUpdateChecks();
    }

    private async Task StartCoreAsync(string? startupLibraryPath, CancellationToken cancellationToken)
    {
        appSettings = await appSettingsService.LoadAsync(cancellationToken).ConfigureAwait(true);
        ApplyAppSettings(appSettings);

        if (!string.IsNullOrWhiteSpace(startupLibraryPath))
        {
            LibraryPathInput = startupLibraryPath;
            IsOnboardingVisible = false;
            await RunGuardedAsync(
                    () => OpenLibraryCoreAsync(startupLibraryPath, saveLastLibrary: true, cancellationToken),
                    Strings.Shell_FailOpenLibrary)
                .ConfigureAwait(true);
            return;
        }

        if (!appSettings.OnboardingCompleted)
        {
            ShowOnboarding();
            return;
        }

        if (!string.IsNullOrWhiteSpace(appSettings.LastLibraryPath))
        {
            try
            {
                EnterBusy();
                await OpenLibraryCoreAsync(appSettings.LastLibraryPath, saveLastLibrary: false, cancellationToken)
                    .ConfigureAwait(true);
                // T110: someone who had Pearl before this version is asked once too.
                if (HasLibrary)
                {
                    await AskToOpenPhotosOnceAsync().ConfigureAwait(true);
                }

                return;
            }
            catch (Exception ex)
            {
                ShowError(IsWrittenForPeople(ex) ? Reason(ex) : PearlText.Format(Strings.Shell_LastLibraryNotOpened, Reason(ex)), ex);
                CurrentLibraryPath = null;
                currentPaths = null;
                return;
            }
            finally
            {
                LeaveBusy();
            }
        }

        IsOnboardingVisible = false;
        NavigateToPage(HomeNavigation);
        StatusMessage = "Open or create a local library.";
    }

    public async Task OpenLibraryFromInputAsync()
    {
        await RunGuardedAsync(
                () => OpenLibraryCoreAsync(LibraryPathInput, saveLastLibrary: true, CancellationToken.None),
                Strings.Shell_FailOpenLibrary)
            .ConfigureAwait(true);
    }

    public async Task OpenLibraryAsync(string libraryPath, CancellationToken cancellationToken = default)
    {
        await RunGuardedAsync(
                () => OpenLibraryCoreAsync(libraryPath, saveLastLibrary: false, cancellationToken),
                Strings.Shell_FailOpenLibrary)
            .ConfigureAwait(true);
    }

    public Task ContinueOnboardingAsync()
        => RunGuardedAsync(async () =>
        {
            if (OnboardingStepIndex == 0)
            {
                OnboardingStepIndex = 1;
                OnboardingMessage = "";
                return;
            }

            // D41 (T138): Start opens the library (asking "Open photos with Pearl?" once) and goes straight to Home, where
            // the empty library offers both ways in. No step makes the person choose how to import first.
            if (await OpenOnboardingLibraryAsync(CancellationToken.None).ConfigureAwait(true))
            {
                await CompleteOnboardingCoreAsync(HomeNavigation).ConfigureAwait(true);
            }
        }, Strings.Shell_FailOnboarding);

    /// <summary>Ends the first run on <paramref name="destinationPage"/> (opening the library first when it isn't open).</summary>
    public Task CompleteOnboardingAsync(string destinationPage)
        => RunGuardedAsync(async () =>
        {
            if (!HasLibrary && !await OpenOnboardingLibraryAsync(CancellationToken.None).ConfigureAwait(true))
            {
                return;
            }

            await CompleteOnboardingCoreAsync(destinationPage).ConfigureAwait(true);
        }, Strings.Shell_FailCompleteOnboarding);

    private async Task CompleteOnboardingCoreAsync(string destinationPage)
    {

            var paths = RequirePaths();
            appSettings = appSettings with
            {
                OnboardingCompleted = true,
                LastLibraryPath = paths.Root
            };
            await appSettingsService.SaveAsync(appSettings).ConfigureAwait(true);
            appSettings = await appSettingsService.LoadAsync().ConfigureAwait(true);
            ApplyAppSettings(appSettings);
            await WriteLocalDiagnosticAsync(
                    DiagnosticEventCodes.OnboardingCompleted,
                    "Desktop onboarding completed for a local library.")
                .ConfigureAwait(true);
            await WriteLocalDiagnosticAsync(
                    DiagnosticEventCodes.PrivacyDefaultsApplied,
                    "Privacy defaults applied: local-first, cloud off, telemetry upload off, OCR/faces/semantic off.")
                .ConfigureAwait(true);

            IsOnboardingVisible = false;
            NavigateToPage(destinationPage);
            StatusMessage = "Onboarding completed. Your Pearl Photos library is local and ready.";
            await RefreshAllCoreAsync(CancellationToken.None).ConfigureAwait(true);
    }

    /// <summary>
    /// Adds an existing folder to the library. It is indexed where it is: nothing is copied, and the folder
    /// stays the source of truth. Runs in the background so the rest of the app stays usable.
    /// </summary>
    public Task AddLibraryFolderAsync()
    {
        var selected = folderPickerService.PickFolder(null);
        if (string.IsNullOrWhiteSpace(selected))
        {
            StatusMessage = "Library folder selection cancelled.";
            return Task.CompletedTask;
        }

        return IndexFolderInPlaceCoreAsync(selected);
    }

    public Task RemoveSelectedLibraryFolderAsync()
        => RunGuardedAsync(async () =>
        {
            // The row asked about is the one removed, even if the list is read again meanwhile (a folder being added, T137).
            var folder = SelectedLibraryFolder ?? throw new InvalidOperationException("Select a library folder before removing it.");

            // T126 (D38): the folder leaves the library completely; the question says how much, with the real numbers.
            var paths = RequirePaths();
            var preview = await coordinator.PreviewLibraryFolderRemovalAsync(paths, folder.Id).ConfigureAwait(true);
            var confirmed = confirmationService.Confirm(
                PearlText.Format(Strings.Library_RemoveFolderTitle, folder.DisplayName),
                RemoveFolderMessage(preview),
                Strings.Library_RemoveFolderButton,
                ConfirmationKind.Destructive,
                PearlIconKind.Folder,
                [new ConfirmationLine(PearlIconKind.Folder, ShortenPathMiddle(folder.RootPath, 60), folder.RootPath)]);
            if (!confirmed)
            {
                StatusMessage = "Library folder removal cancelled.";
                return;
            }

            // T172: the row and the background panel say it is going on (with its photos and a bar), its buttons rest; the
            // window works meanwhile (the removal runs off the UI thread); the end says how many left, and that the files
            // stay. A failure changed nothing (one transaction): it says so.
            var name = folder.SettingsName;
            removingFolder = new RemovingFolder(folder.Id, preview.Items, PearlText.Plural(Strings.Library_RemovingFolder, preview.Items));
            folder.BeginRemoving(removingFolder.Text);
            ReportActivity(BackgroundActivityFeed.Kinds.FolderRemoval, true, 0, 0, title: PearlText.Plural(Strings.Activity_FolderRemovalNamed, preview.Items, name));
            var progress = new Progress<double>(fraction =>
            {
                if (removingFolder is { } removing)
                {
                    removing.Fraction = fraction;
                }

                LibraryFolders.FirstOrDefault(row => row.Id == folder.Id)?.ReportRemoval(fraction);
            });
            try
            {
                if (FolderRemovalHold is { } hold)
                {
                    await hold().ConfigureAwait(true);
                }

                await RemoveFolderCompletelyAsync(paths, folder, progress).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                removingFolder = null;
                LibraryFolders.FirstOrDefault(row => row.Id == folder.Id)?.EndRemoving();
                ShowError(PearlText.Format(Strings.Library_RemoveFolderFailed, name), ex);
                return;
            }
            finally
            {
                ReportActivity(BackgroundActivityFeed.Kinds.FolderRemoval, false, 0, 0);
            }

            removingFolder = null;
            ShowResult(PearlText.Plural(Strings.Library_RemovedFolderDone, preview.Items, name));
            SelectedLibraryFolder = null;
            await RefreshAllCoreAsync(CancellationToken.None).ConfigureAwait(true);
        }, Strings.Shell_FailRemoveLibraryFolder);

    public Task SetDefaultSelectedLibraryFolderAsync()
        => RunGuardedAsync(async () =>
        {
            if (SelectedLibraryFolder is null)
            {
                throw new InvalidOperationException("Select a library folder to use for imports.");
            }

            var paths = RequirePaths();
            await coordinator.SetDefaultImportFolderAsync(paths, SelectedLibraryFolder.Id).ConfigureAwait(true);
            IPhoneDestinationFolderPath = SelectedLibraryFolder.RootPath;
            StatusMessage = $"Imports now go to {SelectedLibraryFolder.RootPath}.";
            await RefreshSettingsCoreAsync(CancellationToken.None).ConfigureAwait(true);
            ShowSettingSaved(ImportFolderSetting);
        }, Strings.Shell_FailSetDefaultFolder);

    public Task ChooseImportFolderAsync()
        => RunGuardedAsync(async () =>
        {
            var selected = folderPickerService.PickFolder(ImportSourcePath);
            if (string.IsNullOrWhiteSpace(selected))
            {
                StatusMessage = "Folder selection cancelled.";
                return;
            }

            ImportSourcePath = selected;
            StatusMessage = $"Folder selected: {selected}. Scanning preview...";
            await ScanImportFolderPreviewCoreAsync(CancellationToken.None).ConfigureAwait(true);
        }, Strings.Shell_FailFolderSelection);

    public Task ImportFolderFromDropAsync(IReadOnlyList<string>? droppedPaths)
        => RunGuardedAsync(async () =>
        {
            if (FolderImportState == FolderImportState.Working)
            {
                StatusMessage = "A folder is being added. Drop the next one when it has finished.";
                return;
            }

            if (droppedPaths is null || droppedPaths.Count != 1 || !Directory.Exists(droppedPaths[0]))
            {
                StatusMessage = "Drop one folder to preview it. Files and multiple folders are not accepted here.";
                return;
            }

            ImportSourcePath = Path.GetFullPath(droppedPaths[0]);
            StatusMessage = $"Folder selected: {ImportSourcePath}. Scanning preview...";
            await ScanImportFolderPreviewCoreAsync(CancellationToken.None).ConfigureAwait(true);
        }, Strings.Shell_FailFolderDrop);

    private void ClearImportFolder()
    {
        ImportSourcePath = "";
        StatusMessage = "Folder selection cleared. No files were copied.";
    }

    public Task ChooseIPhoneDestinationFolderAsync()
        => RunGuardedAsync(async () =>
        {
            var selected = folderPickerService.PickFolder(IPhoneDestinationFolderPath);
            if (string.IsNullOrWhiteSpace(selected))
            {
                StatusMessage = "iPhone destination selection cancelled.";
                return;
            }

            // T127 (the owner): no refusal for a folder already in the library or inside one: it takes the imports as it
            // is, and Pearl says so calmly.
            var paths = RequirePaths();
            var (folder, alreadyInLibrary) = await coordinator.UseForIPhoneImportsAsync(paths, selected).ConfigureAwait(true);
            var importPath = LibraryFolderService.ImportFolderPath(paths, folder);
            IPhoneDestinationFolderPath = importPath;
            StatusMessage = $"iPhone import destination selected: {importPath}.";
            await RefreshSettingsCoreAsync(CancellationToken.None).ConfigureAwait(true);
            ShowSettingSaved(ImportFolderSetting);
            if (alreadyInLibrary)
            {
                ShowResult(PearlText.Format(Strings.IPhone_DestinationAlreadyInLibrary, importPath));
            }
        }, Strings.Shell_FailChooseIPhoneDestination);

    public Task ScanImportFolderPreviewAsync()
        => RunGuardedAsync(() => ScanImportFolderPreviewCoreAsync(CancellationToken.None), Strings.Shell_FailFolderPreview);

    private async Task ScanImportFolderPreviewCoreAsync(CancellationToken cancellationToken)
    {
        var paths = RequirePaths();
        if (string.IsNullOrWhiteSpace(ImportSourcePath))
        {
            ImportFolderPreviewSummary = "Choose a folder to see its supported photos and videos before import.";
            FolderImportState = FolderImportState.Empty;
            return;
        }

        var preview = await ScanFolderForPageAsync(paths, cancellationToken).ConfigureAwait(true);
        if (preview is null)
        {
            ImportFolderPreviewSummary = FolderImportErrorText;
            StatusMessage = $"Folder preview: {FolderImportErrorText}";
            OnPropertyChanged(nameof(CanImportFolder));
            RaiseCommandState();
            return;
        }

        ImportFolderPreviewTotalFiles = preview.TotalFiles;
        ImportFolderPreviewImportableCount = preview.ImportableCount;
        ImportFolderPreviewPhotoCount = preview.PhotoCount;
        ImportFolderPreviewVideoCount = preview.VideoCount;
        ImportFolderPreviewRawCount = preview.RawCount;
        ImportFolderPreviewUnsupportedCount = preview.UnsupportedCount;
        ImportFolderPreviewSummary = preview.Summary;
        importFolderPreviewPath = preview.FolderPath;
        OnPropertyChanged(nameof(CanImportFolder));
        ShowFolderPreviewOnPage(preview);
        RaiseCommandState();
        StatusMessage = preview.HasImportableFiles
            ? $"Folder preview ready: {preview.ImportableCount} supported file(s)."
            : "Folder preview found no supported photo or video files.";
    }

    public void NavigateToPage(string? pageKey)
    {
        if (string.IsNullOrWhiteSpace(pageKey))
        {
            return;
        }

        // Choosing photos for an album ends when the person goes elsewhere (T52).
        if (AlbumBeingFilled is not null && pageKey != AllPhotosNavigation)
        {
            AlbumBeingFilled = null;
        }

        // Home and All Photos are one page with two anchors (T41): on it, choosing either only goes to its anchor (a
        // glide), with the same catalog, filters and selection; the scroll then keeps the highlight right.
        if (pageKey is HomeNavigation or AllPhotosNavigation && IsLibraryAnchorPage && SelectedAlbum is null && HasLibrary
            && (pageKey == HomeNavigation || !HasPendingImportSessionNavigation))
        {
            ActiveNavigation = pageKey;
            StatusMessage = pageKey == HomeNavigation ? "Library dashboard ready." : "All photos grid ready.";
            ScrollRequested?.Invoke(this, new LibraryScrollRequest(pageKey, Smoothly: true));
            // The grid is ready at once (the same rows, nothing reloaded).
            CatalogLoadVersion++;
            return;
        }

        var page = pageKey switch
        {
            HomeNavigation or AllPhotosNavigation or RecentlyAddedNavigation or FavoritesNavigation or PlacesPhotosNavigation => LibraryPage,
            AlbumsNavigation => AlbumsPage,
            ImportPage => ImportFolderPage,
            _ => pageKey
        };

        // The keyboard focus belongs to the grid being left.
        ResetGridFocus();

        // Any navigation closes an open album (Back to Albums is a navigation to the album list).
        if (SelectedAlbum is not null)
        {
            LeaveAlbumSurface();
            SelectedAlbum = null;
        }

        // Trash, imports and settings can change the catalog: coming back from them always reloads it.
        var stayedOnLibraryPage = CurrentPage == LibraryPage && page == LibraryPage;
        CurrentPage = page;
        ActiveNavigation = pageKey switch
        {
            LibraryPage => HomeNavigation,
            ImportPage => ImportFolderPage,
            _ => pageKey
        };

        if (pageKey == SettingsPage)
        {
            SettingsSection = SettingsGeneralSection;
        }

        isApplyingLibraryNavigation = pageKey is
            HomeNavigation or AllPhotosNavigation or RecentlyAddedNavigation or FavoritesNavigation or PlacesPhotosNavigation;

        if (pageKey == HomeNavigation)
        {
            // Home is the top of All Photos: the same filters, without the ones of the page that was left.
            FavoriteOnly = false;
            SelectedSortFilter = SortFilterOption.Defaults[0];
            SelectedImportSessionFilter = ImportSessionFilterOption.All;
        }
        else if (pageKey == AllPhotosNavigation)
        {
            FavoriteOnly = false;
            SelectedSortFilter = SortFilterOption.Defaults[0];
            // Choosing All Photos shows all photos; Show photos (an import's) arrives here with that import (T33).
            ApplyImportSessionNavigation();
        }
        else if (pageKey == RecentlyAddedNavigation)
        {
            FavoriteOnly = false;
            HasGpsOnly = false;
            SearchText = "";
            CameraFilterText = "";
            SelectedMediaFilter = MediaFilterOption.Defaults[0];
            SelectedDateFilter = DateFilterOption.Defaults[0];
            SelectedImportSessionFilter = ImportSessionFilterOption.All;
            SelectedSortFilter = SortFilterOption.Defaults.First(option => option.SortMode == LibraryCatalogSortMode.ImportedNewestFirst);
        }
        else if (pageKey == FavoritesNavigation)
        {
            FavoriteOnly = true;
            SelectedSortFilter = SortFilterOption.Defaults[0];
            SelectedImportSessionFilter = ImportSessionFilterOption.All;
        }
        else if (pageKey == PlacesPhotosNavigation)
        {
            // T201: the photos chosen on Places, all of them: the library's filters are let go.
            FavoriteOnly = false;
            HasGpsOnly = false;
            SearchText = "";
            CameraFilterText = "";
            SelectedMediaFilter = MediaFilterOption.Defaults[0];
            SelectedDateFilter = DateFilterOption.Defaults[0];
            SelectedImportSessionFilter = ImportSessionFilterOption.All;
            SelectedSortFilter = SortFilterOption.Defaults[0];
        }

        isApplyingLibraryNavigation = false;

        StatusMessage = pageKey switch
        {
            HomeNavigation or LibraryPage => "Library dashboard ready.",
            AllPhotosNavigation => "All photos grid ready.",
            RecentlyAddedNavigation => "Recently added photos are sorted by import date.",
            FavoritesNavigation => "Favorites filter ready.",
            AlbumsNavigation or AlbumsPage => "Local albums ready.",
            ImportPage or ImportFolderPage => "Folder import is ready. Exact duplicate policy is user-controlled.",
            ImportIPhonePage => "iPhone USB import can detect, scan, and import supported media locally.",
            RecentImportsPage => "Import history: every copy into this library.",
            SettingsPage => "Settings are saved on this computer as you change them.",
            LibraryHealthPage => "Library Health: checks never change your photos.",
            TrashPage => "Trash is local, reversible, and never auto-emptied.",
            DuplicatesPage => "Exact duplicates: nothing is removed unless you choose it.",
            _ => StatusMessage
        };

        if (HasLibrary && page == LibraryPage)
        {
            // From another page: at once, on the anchor (Home: the top; the others: the start of the grid).
            var landing = new LibraryScrollRequest(
                pageKey == AllPhotosNavigation || pageKey == RecentlyAddedNavigation || pageKey == FavoritesNavigation || pageKey == PlacesPhotosNavigation
                    ? AllPhotosNavigation
                    : HomeNavigation,
                Smoothly: false);
            ScrollRequested?.Invoke(this, landing);
            if (!isOpeningLibrary && (!stayedOnLibraryPage || !IsLoadedCatalogCurrent()))
            {
                PageLoad = RefreshCatalogAndLandAsync(landing);
            }
            else if (!isOpeningLibrary)
            {
                // Already showing this catalog: ready at once.
                CatalogLoadVersion++;
            }
        }
        else if (HasLibrary && page == AlbumsPage)
        {
            // A page's own load does not make Pearl busy (T91): with busy a count, it would close New album, Restore and
            // the rest while it runs, and a click in that moment would do nothing.
            PageLoad = RunQuietlyAsync(() => RefreshAlbumsCoreAsync(CancellationToken.None), Strings.Shell_FailRefreshAlbums);
        }
        else if (HasLibrary && page == RecentImportsPage)
        {
            // Import history is current whenever it opens.
            _ = RunQuietlyAsync(() => RefreshImportHistoryCoreAsync(CancellationToken.None), Strings.Shell_FailImportHistory);
        }
        else if (HasLibrary && page == LibraryHealthPage)
        {
            // Library Health checks itself when its last result is older than a day, and reads its cards again.
            RefreshLibraryHealthPageOnOpen();
        }
        else if (HasLibrary && page is SettingsPage or BackupsPage)
        {
            // D45: the Backups page shows the catalog copies too (read with Settings, as before).
            // Paths, storage, folders and backups are read again whenever Settings opens: no Refresh button.
            SettingsPageLoad = RunQuietlyAsync(() => RefreshSettingsCoreAsync(CancellationToken.None), Strings.Shell_FailSettings);
        }
        else if (HasLibrary && page == DuplicatesPage)
        {
            // Each copy's file is looked at again whenever the page opens (drives come and go).
            DuplicateListLoad = RunQuietlyAsync(() => RefreshDuplicatesCoreAsync(CancellationToken.None), Strings.Shell_FailDuplicates);
        }
        else if (HasLibrary && page == PeoplePage)
        {
            // T206: People's state and list read again; its progress listened to while it shows.
            OnPeoplePageShown();
        }
        else if (HasLibrary && page == PlacesPage)
        {
            // T201: the places read again when they changed; watched while the page shows.
            OnPlacesPageShown();
        }
        else if (HasLibrary && page == SimilarPage)
        {
            // T160: the months read again, and the search goes on (new photos join by themselves).
            SimilarPageLoad = OpenSimilarPageAsync();
        }
        else if (HasLibrary && page == TrashPage)
        {
            // T186: Trash is current whenever it opens (photos moved there from the viewer or another page); no Refresh button.
            TrashPageLoad = RunQuietlyAsync(() => RefreshTrashCoreAsync(CancellationToken.None), Strings.Trash_RefreshFailed);
        }
        else if (HasLibrary && page == ImportFolderPage)
        {
            // T185: the list of your folders says which can't be reached now (a drive taken away since it was read).
            FolderLookLoad = LookForLibraryFoldersAsync(LibraryFolders.ToList());
        }
    }

    /// <summary>
    /// The library page shows the catalog it loaded: coming back to it keeps the loaded grid (and its decoded thumbnails)
    /// instead of reloading it, as long as nothing changed since it was loaded.
    /// </summary>
    private bool IsLoadedCatalogCurrent()
        => loadedCatalogQuery is { } loaded
           && TimelineGroups.Count > 0
           && catalogPageOffset == 0
           && !catalogRefreshPending
           && loaded == BuildCurrentCatalogQuery(0);

    private LibraryCatalogQuery? loadedCatalogQuery;
    private bool isOpeningLibrary;

    private static bool IsKnownSettingsSection(string? section) => section is
        SettingsGeneralSection or
        SettingsLibrarySection or
        SettingsImportSection or
        SettingsPrivacySection or
        SettingsBackupsSection or
        SettingsAdvancedSection or
        SettingsPeopleSection;

    public Task RefreshAllAsync()
        => RunGuardedAsync(() => RefreshAllCoreAsync(CancellationToken.None), Strings.Shell_FailRefresh);

    public Task RefreshCatalogAsync()
        => RunGuardedAsync(() => RefreshCatalogCoreAsync(CancellationToken.None), Strings.Shell_FailRefreshCatalog);

    /// <summary>A page's catalog loads after the view went to its anchor: the anchor again with the page's rows in (the
    /// start of the grid is only known, and scrollable to, once they are).</summary>
    /// <summary>
    /// The load a page started when it opened (the photo grid, Albums): it does not make Pearl busy (T91), so tests and
    /// the performance run wait for this instead.
    /// </summary>
    internal Task PageLoad { get; private set; } = Task.CompletedTask;

    /// <summary>T186: Trash read again as it opened (tests wait for it).</summary>
    internal Task TrashPageLoad { get; private set; } = Task.CompletedTask;

    private async Task RefreshCatalogAndLandAsync(LibraryScrollRequest landing)
    {
        var navigation = ActiveNavigation;
        // The page's own load: not busy (see the Albums page above).
        await RunQuietlyAsync(() => RefreshCatalogCoreAsync(CancellationToken.None), Strings.Shell_FailRefreshCatalog).ConfigureAwait(true);
        if (landing.Target == AllPhotosNavigation && IsLibraryPage && ActiveNavigation == navigation)
        {
            ScrollRequested?.Invoke(this, landing);
        }
    }

    public Task LoadMoreAssetsAsync()
        => RunGuardedAsync(() => LoadMoreCatalogCoreAsync(CancellationToken.None), Strings.Shell_FailLoadMore);

    public Task ClearFiltersAsync()
        => RunGuardedAsync(async () =>
        {
            isApplyingLibraryNavigation = true;
            try
            {
                SearchText = "";
                SelectedMediaFilter = MediaFilterOption.Defaults[0];
                SelectedDateFilter = DateFilterOption.Defaults[0];
                SelectedSortFilter = SortFilterOption.Defaults[0];
                SelectedImportSessionFilter = ImportSessionFilterOption.All;
                CameraFilterText = "";
                FavoriteOnly = false;
                HasGpsOnly = false;
                // Favorites and Recently Added without their own filter are All Photos; Home and All Photos stay.
                if (IsLibraryPage && !IsLibraryAnchorPage && !IsAlbumSurfaceActive)
                {
                    ActiveNavigation = AllPhotosNavigation;
                }
            }
            finally
            {
                isApplyingLibraryNavigation = false;
            }

            await RefreshCatalogCoreAsync(CancellationToken.None).ConfigureAwait(true);
            CatalogFiltered?.Invoke(this, EventArgs.Empty);
        }, Strings.Shell_FailClearFilters);

    public Task ImportFolderAsync()
        => RunGuardedAsync(async () =>
        {
            var paths = RequirePaths();
            if (string.IsNullOrWhiteSpace(ImportSourcePath))
            {
                throw new InvalidOperationException("Enter a source folder path before importing.");
            }

            if (!CanImportFolder)
            {
                throw new InvalidOperationException("Scan the selected folder and review its media preview before importing.");
            }

            var count = ImportFolderPreviewImportableCount;
            var confirmed = confirmationService.Confirm(
                PearlText.Plural(Strings.Library_CopyItemsQuestion, count),
                "",
                PearlText.Plural(Strings.Library_CopyItemsButton, count),
                ConfirmationKind.Normal,
                PearlIconKind.FolderImport,
                BuildFolderCopyConfirmation());
            if (!confirmed)
            {
                StatusMessage = "Folder import cancelled. No files were copied.";
                return;
            }

            await RunFolderCopyAsync(paths).ConfigureAwait(true);
        }, Strings.Shell_FailFolderImport);

    public Task RefreshIPhoneDevicesAsync()
        => RunGuardedAsync(async () =>
        {
            // A look is taking the iPhone in: that is what this would do.
            if (!TryBeginTakingInIPhone())
            {
                return;
            }

            IPhoneDetectionResult result;
            var paths = RequirePaths();
            try
            {
                result = await coordinator.DetectIPhonesAsync(paths).ConfigureAwait(true);
                ApplyIPhoneDetectionResult(result);
                await RefreshIPhoneLastImportAsync().ConfigureAwait(true);
                // A known iPhone: its saved list at once, then the check (T73b).
                await ShowSavedIPhoneListAsync().ConfigureAwait(true);
            }
            finally
            {
                EndTakingInIPhone();
            }

            StatusMessage = result.DeviceCount == 0
                ? IPhoneDeviceStatusMessages.NoDeviceMessage
                : $"Detected {result.DeviceCount} iPhone device(s).";
            // T136: what Windows sees, into the work log, after the list is on screen.
            await SurveyWindowsDevicesAsync("iPhone page").ConfigureAwait(true);
            await RefreshDiagnosticsCoreAsync(CancellationToken.None).ConfigureAwait(true);
        }, Strings.Shell_FailIPhoneDetection);

    public Task RefreshIPhoneWpdDiagnosticsAsync()
        => RunGuardedAsync(async () =>
        {
            var paths = RequirePaths();
            var result = await coordinator.GetIPhoneWpdDiagnosticsAsync(paths).ConfigureAwait(true);
            ApplyIPhoneWpdDiagnosticsResult(result);
            StatusMessage = result.Devices.Count == 0
                ? "WPD diagnostics found no iPhone media device exposed by Windows."
                : $"WPD diagnostics checked {result.Devices.Count} iPhone device(s).";
            await RefreshDiagnosticsCoreAsync(CancellationToken.None).ConfigureAwait(true);
        }, Strings.Shell_FailIPhoneDiagnostics);

    public async Task ScanIPhoneAsync()
    {
        if (IsIPhoneScanInProgress)
        {
            return;
        }

        // A scan from the button replaces any reading in the background (T73b).
        if (!iphoneCheckTask.IsCompleted)
        {
            StopIPhoneCheck();
            await iphoneCheckTask.ConfigureAwait(true);
        }

        if (IPhoneDevices.FirstOrDefault()?.DeviceId is { } scannedDeviceId)
        {
            NoteIPhoneMemoryDevice(scannedDeviceId);
        }

        // T140: Scan again over a list that is there is someone looking for more photos. T136: what Windows sees.
        if (HasActionableIPhoneSession)
        {
            NoteIPhoneDoubt();
        }

        iphoneEmptyAnswers = 0;
        _ = SurveyWindowsDevicesAsync("scan");

        // Scan again over a list: every month is read, also those whose count didn't change (the owner's call, T73c: a
        // connection only reads what changed; this is for the rare file swapped in an old month).
        iphoneRecheckWanted = HasActionableIPhoneSession;
        iphoneRecheckDone = false;
        iphoneRecheckSince = null;
        // T133: the steps of this scan read on from here, never the same month twice.
        iphoneReadSince = DateTimeOffset.UtcNow;
        iphoneWait = IPhoneWait.None;
        iphoneScanFirstPassDone = false;
        iphoneCheckProgress = null;
        iphoneCheckEndedEarly = false;
        iphoneCheckFailures = 0;
        iphoneCheckTally.Reset();
        IPhoneCheckLine = "";
        var readOn = false;
        CancellationTokenSource? cancellation = null;
        CancellationTokenSource? progressCancellation = null;
        Task? progressTask = null;
        var scanStartedAt = DateTimeOffset.UtcNow;
        try
        {
            EnterBusy();
            IPhoneNotice = "";
            iphoneLastScanStopped = false;
            isIPhoneConnectionLost = false;
            IsIPhoneTroubleOpen = false;
            if (iphoneThumbnails is { } thumbnails)
            {
                // The helper lets go of the iPhone before the scan looks at it.
                thumbnails.IsPaused = true;
                await thumbnails.WhenIdleAsync().ConfigureAwait(true);
            }

            IPhoneScanningTitle = "Looking at your iPhone… 0:00";
            IsIPhoneScanInProgress = true;
            hasIPhoneScanAttempted = true;
            HasIPhoneImportCompleted = false;
            IPhoneSelectionPreset = IPhoneSelectionPresets.Manual;
            RaiseIPhonePresentationState();
            cancellation = new CancellationTokenSource();
            iphoneScanCancellation = cancellation;
            var paths = RequirePaths();
            DesktopCrashLogger.SetIPhoneScanActive(true);
            DesktopCrashLogger.SetCurrentAction("iPhone scan through isolated WPD helper");
            InvalidateCurrentIPhoneScanState();
            IPhoneScanMessage = "Fresh iPhone scan started. Keep the iPhone unlocked; large DCIM libraries can take a few minutes.";
            IPhoneScanProgressText = "Starting read-only scan. No files are being copied.";
            StatusMessage = "iPhone scan started.";
            progressCancellation = new CancellationTokenSource();
            progressTask = UpdateIPhoneScanProgressAsync(scanStartedAt, progressCancellation.Token);

            iphoneScanFound = 0;
            iphoneScanActivityAt = DateTimeOffset.UtcNow;
            // The first step is short (T73b): the newest month is on screen soon, and Pearl reads on in the background.
            var scanTask = coordinator.ScanIPhoneMediaAsync(
                paths,
                cancellation.Token,
                new Progress<int>(ReportIPhoneScanFound),
                new Progress<IPhoneScanProgress>(ReportIPhoneScanDetail),
                new IPhoneScanStep(IPhoneFirstStepSeconds, FreshSinceUtc: iphoneReadSince));

            // T64: the limit is time without news from the scan, not time since it started: a large iPhone keeps
            // reporting "found N" and is never cut off while it does.
            while (!scanTask.IsCompleted)
            {
                var quiet = DateTimeOffset.UtcNow - iphoneScanActivityAt;
                if (quiet >= iphoneScanTimeout)
                {
                    break;
                }

                await Task.WhenAny(scanTask, Task.Delay(iphoneScanTimeout - quiet)).ConfigureAwait(true);
            }

            if (!scanTask.IsCompleted)
            {
                cancellation.Cancel();
                ObserveBackgroundFault(scanTask);
                var seconds = Math.Max(1, (int)Math.Ceiling(iphoneScanTimeout.TotalSeconds));
                IPhoneScanMessage = $"iPhone scan helper timed out after {seconds} seconds.";
                IPhoneScanSummary = "Scan timed out. No files were copied by the isolated read-only scan.";
                IPhoneBackendStatus = "Backend: isolated WPD helper timed out; Desktop recovered without blocking.";
                IPhoneScanResultStatus = IPhoneMediaScanStatuses.TimedOut;
                IPhoneScanTerminationReason = IPhoneScanTerminationReasons.TimedOut;
                IPhoneScanProgressText = $"Scan timed out after {FormatElapsed(DateTimeOffset.UtcNow - scanStartedAt)}.";
                StatusMessage = IPhoneScanMessage;
                await RefreshDiagnosticsCoreAsync(CancellationToken.None).ConfigureAwait(true);
                return;
            }

            var result = await scanTask.ConfigureAwait(true);
            iphoneScanFinishedAt = result.FinishedAtUtc ?? DateTimeOffset.UtcNow;
            await ApplyIPhoneScanResultAsync(result, cancellation.Token).ConfigureAwait(true);
            readOn = await AfterIPhoneScanStepAsync(result).ConfigureAwait(true);
            IPhoneScanProgressText = $"Scan finished in {FormatElapsed(DateTimeOffset.UtcNow - scanStartedAt)}.";
            StatusMessage = result.TotalFound == 0
                ? result.UserMessage
                : $"Read-only iPhone scan found {result.TotalFound} item(s). No files were copied.";
            await RefreshRecentImportsCoreAsync(CancellationToken.None).ConfigureAwait(true);
            await RefreshDiagnosticsCoreAsync(CancellationToken.None).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            IPhoneScanMessage = "iPhone scan cancelled.";
            IPhoneScanSummary = "Scan cancelled. No files were copied by the read-only scan.";
            IPhoneScanResultStatus = IPhoneMediaScanStatuses.Cancelled;
            IPhoneScanTerminationReason = IPhoneScanTerminationReasons.Cancelled;
            IPhoneScanProgressText = $"Scan cancelled after {FormatElapsed(DateTimeOffset.UtcNow - scanStartedAt)}.";
            // One status for a stopped scan: the showcase says "Last scan stopped · nothing was copied".
            iphoneLastScanStopped = true;
            StatusMessage = IPhoneScanMessage;
        }
        catch (Exception ex)
        {
            IPhoneScanResultStatus = IPhoneMediaScanStatuses.Failed;
            IPhoneScanTerminationReason = IPhoneScanTerminationReasons.UnknownFailure;
            IPhoneScanProgressText = $"Scan failed after {FormatElapsed(DateTimeOffset.UtcNow - scanStartedAt)}.";
            StatusMessage = ex is LibraryLockException
                ? $"iPhone media scan failed: Library is busy or upgrading. Close the other Pearl Photos process or use Retry in a moment. {ex.Message}"
                : $"iPhone media scan failed: {ex.Message}";
        }
        finally
        {
            progressCancellation?.Cancel();
            if (progressTask is not null)
            {
                try
                {
                    await progressTask.ConfigureAwait(true);
                }
                catch (OperationCanceledException)
                {
                }
            }

            progressCancellation?.Dispose();
            if (ReferenceEquals(iphoneScanCancellation, cancellation))
            {
                iphoneScanCancellation = null;
            }

            cancellation?.Dispose();
            DesktopCrashLogger.SetIPhoneScanActive(false);
            DesktopCrashLogger.SetCurrentAction(null);
            // Reading on starts first: the lock doesn't open for a moment between the first step and the rest.
            if (readOn)
            {
                IsIPhoneChecking = true;
            }

            IsIPhoneScanInProgress = false;
            LeaveBusy();
            importIPhoneNewCommand?.RaiseCanExecuteChanged();
            if (readOn)
            {
                StartIPhoneCheck();
            }

            RaiseIPhoneCheckState();
        }
    }

    public void CancelIPhoneScan()
    {
        iphoneScanCancellation?.Cancel();
        IPhoneScanMessage = "iPhone scan cancellation requested.";
        StatusMessage = IPhoneScanMessage;
    }


    private Task AcknowledgePartialIPhoneScanAsync()
        => RunGuardedAsync(async () =>
        {
            if (!confirmationService.Confirm(
                    Strings.Shell_IPhonePartialTitle,
                    // In plain words (T55, I2): why the list is short is on the page already, never a code like DepthLimit.
                    PearlText.Format(Strings.Shell_IPhonePartialMessage, IPhonePartialText.Split(". ")[0].TrimEnd('.')),
                    Strings.Shell_IPhonePartialButton,
                    ConfirmationKind.Normal,
                    PearlIconKind.Warning))
            {
                return;
            }

            var paths = RequirePaths();
            await coordinator.AcknowledgePartialIPhoneScanAsync(paths, IPhoneScanImportSessionId).ConfigureAwait(true);
            IPhonePartialImportAcknowledged = true;
        }, Strings.Shell_FailPartialScan);

    public Task RunJobsAsync()
        => RunGuardedAsync(async () =>
        {
            RequirePaths();
            await ProcessPendingJobsCoreAsync(CancellationToken.None).ConfigureAwait(true);
            thumbnailService?.NotifyCatalogChanged();
            StatusMessage = $"Jobs processed: {JobsProcessedLastRun}. Previews are generated in the background.";
            await RefreshAllCoreAsync(CancellationToken.None).ConfigureAwait(true);
        }, Strings.Shell_FailRunJobs);

    public Task RetryFailedJobsAsync()
        => RunGuardedAsync(async () =>
        {
            var paths = RequirePaths();
            JobsRetriedLastRun = await coordinator.RetryFailedJobsAsync(paths).ConfigureAwait(true);
            StatusMessage = $"Retryable failed jobs requeued: {JobsRetriedLastRun}";
            await RefreshJobsCoreAsync(CancellationToken.None).ConfigureAwait(true);
            await RefreshDiagnosticsCoreAsync(CancellationToken.None).ConfigureAwait(true);
        }, Strings.Shell_FailRetryJobs);

    public Task SelectAssetAsync(LibraryAssetTileViewModel asset)
        => RunGuardedAsync(async () =>
        {
            ArgumentNullException.ThrowIfNull(asset);
            ClearAssetSelection();
            SelectedAsset = asset;
            assetSelectionAnchor = asset;
            await LoadAssetDetailsCoreAsync(asset.AssetId, CancellationToken.None).ConfigureAwait(true);
        }, Strings.Shell_FailLoadDetails);

    public Task HandleAssetClickAsync(LibraryAssetTileViewModel asset, bool controlPressed, bool shiftPressed)
        => RunQuietlyAsync(async () =>
        {
            ArgumentNullException.ThrowIfNull(asset);
            if (shiftPressed && assetSelectionAnchor is not null)
            {
                SelectAssetRange(assetSelectionAnchor, asset, additive: controlPressed);
            }
            else if (controlPressed || IsAssetSelectionMode)
            {
                // Ctrl+click, the tile's check circle, or any click while photos are selected (selection mode, as in
                // Google Photos): the photo joins the selection or leaves it.
                ToggleAssetSelection(asset);
                assetSelectionAnchor = asset;
            }
            else
            {
                ClearAssetSelection();
                assetSelectionAnchor = asset;
            }

            FocusFromPointer(asset);
            SelectedAsset = asset;
            await LoadAssetDetailsCoreAsync(asset.AssetId, CancellationToken.None).ConfigureAwait(true);
        }, Strings.Shell_FailSelectPhoto);

    public void ApplyMarqueeSelection(IReadOnlyCollection<LibraryAssetTileViewModel> assets, bool additive)
    {
        ArgumentNullException.ThrowIfNull(assets);
        if (!additive)
        {
            ClearAssetSelection();
        }

        foreach (var asset in assets)
        {
            multiSelectedAssetIds.Add(asset.AssetId);
            asset.IsMultiSelected = true;
        }

        if (assets.Count > 0)
        {
            assetSelectionAnchor = assets.Last();
        }

        UpdateSelectionCount();
    }

    public void PrepareContextAsset(LibraryAssetTileViewModel asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        contextAssetOutsideSelection = null;
        if (multiSelectedAssetIds.Count > 0 && !multiSelectedAssetIds.Contains(asset.AssetId))
        {
            if (AlbumBeingFilled is not null)
            {
                // Choosing photos for an album (T104): the photos chosen so far stay chosen (losing them would lose the
                // work), and the menu works on the photo under the mouse only.
                contextAssetOutsideSelection = asset.AssetId;
            }
            else
            {
                // A right click outside the selection makes that photo the one the menu works on, as in Explorer (T91):
                // its Trash, favorite, album and export used to take the selection and leave the photo under the mouse.
                ClearAssetSelection();
                assetSelectionAnchor = asset;
            }
        }

        ContextAsset = asset;
        SelectedAsset = asset;
        ObserveBackgroundFault(LoadAssetDetailsCoreAsync(asset.AssetId, CancellationToken.None));
    }

    public void ClearAssetSelection()
    {
        if (multiSelectedAssetIds.Count > 0)
        {
            foreach (var tile in EnumerateVisibleAssets())
            {
                tile.IsMultiSelected = false;
            }
        }

        multiSelectedAssetIds.Clear();
        selectionGeneration++;
        SelectedAssetCount = 0;
    }

    public long GetCatalogIndexForPageScroll(double pageScrollRatio)
        => PhotoYearTimelineCalculator.MapPagePositionToCatalogIndex(
            catalogPageOffset,
            CatalogLoadedCount,
            PhotoTimelineTotalCount,
            pageScrollRatio);

    public async Task NavigatePhotoTimelineAsync(long targetIndex, CancellationToken cancellationToken = default)
    {
        if (currentPaths is null || PhotoTimelineTotalCount <= 0)
        {
            return;
        }

        var clampedIndex = Math.Clamp(targetIndex, 0, PhotoTimelineTotalCount - 1);
        if (clampedIndex >= catalogPageOffset
            && clampedIndex < catalogPageOffset + CatalogLoadedCount)
        {
            return;
        }

        var maximumOffset = Math.Max(0L, PhotoTimelineTotalCount - CatalogPageSize);
        var requestedOffset = Math.Min((clampedIndex / CatalogPageSize) * CatalogPageSize, maximumOffset);
        await LoadCatalogWindowCoreAsync((int)requestedOffset, cancellationToken).ConfigureAwait(true);
    }

    private void ToggleAssetSelection(LibraryAssetTileViewModel asset)
    {
        if (multiSelectedAssetIds.Remove(asset.AssetId))
        {
            asset.IsMultiSelected = false;
        }
        else
        {
            multiSelectedAssetIds.Add(asset.AssetId);
            asset.IsMultiSelected = true;
        }

        UpdateSelectionCount();
    }

    private void SelectAssetRange(LibraryAssetTileViewModel anchor, LibraryAssetTileViewModel target, bool additive)
    {
        var assets = EnumerateVisibleAssets().ToArray();
        var anchorIndex = Array.FindIndex(assets, item => item.AssetId == anchor.AssetId);
        var targetIndex = Array.FindIndex(assets, item => item.AssetId == target.AssetId);
        if (anchorIndex < 0 || targetIndex < 0)
        {
            ToggleAssetSelection(target);
            return;
        }

        if (!additive)
        {
            ClearAssetSelection();
        }

        var first = Math.Min(anchorIndex, targetIndex);
        var last = Math.Max(anchorIndex, targetIndex);
        for (var index = first; index <= last; index++)
        {
            multiSelectedAssetIds.Add(assets[index].AssetId);
            assets[index].IsMultiSelected = true;
        }

        UpdateSelectionCount();
    }

    private void SelectAllVisibleAssets()
    {
        ClearAssetSelection();
        var assetsToSelect = EnumerateVisibleAssets();
        foreach (var asset in assetsToSelect)
        {
            multiSelectedAssetIds.Add(asset.AssetId);
            asset.IsMultiSelected = true;
        }

        UpdateSelectionCount();
    }

    private void SelectContextAsset()
    {
        if (ContextAsset is not null && !multiSelectedAssetIds.Contains(ContextAsset.AssetId))
        {
            ToggleAssetSelection(ContextAsset);
            assetSelectionAnchor = ContextAsset;
        }
    }

    private void UpdateSelectionCount()
    {
        selectionGeneration++;
        SelectedAssetCount = multiSelectedAssetIds.Count;
    }

    private IEnumerable<LibraryAssetTileViewModel> EnumerateVisibleAssets()
        => TimelineGroups.SelectMany(group => group.Items);

    public Task OpenSelectedViewerAsync()
        => RunGuardedAsync(async () =>
        {
            if (SelectedAsset is null)
            {
                throw new InvalidOperationException("Select an asset before opening the viewer.");
            }

            await OpenViewerCoreAsync(SelectedAsset, CancellationToken.None).ConfigureAwait(true);
        }, Strings.Shell_FailOpenViewer);

    /// <summary>
    /// A menu action on one photo: what Windows refuses (a busy clipboard, no app for the file, a file Pearl does not
    /// open) is said on the bar, not in the crash dialog (T91).
    /// </summary>
    private void RunContextAction(Action action)
    {
        try
        {
            DismissErrorNotice();
            action();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or System.ComponentModel.Win32Exception
                                       or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ShowError(PearlText.Format(Strings.Shell_CouldNotDoThat, Reason(ex)), ex);
        }
    }

    private void OpenContextAsset()
    {
        if (ContextAsset?.AbsoluteLibraryPath is not { Length: > 0 } path || !File.Exists(path))
        {
            ShowError(Strings.Library_CantOpenMissing);
            return;
        }

        assetFileActionService.OpenFile(path);
        StatusMessage = $"Opened {ContextAsset.OriginalFilename}.";
    }

    private void ShowContextAssetInFolder()
    {
        if (ContextAsset?.AbsoluteLibraryPath is not { Length: > 0 } path || !File.Exists(path))
        {
            ShowError(Strings.Library_CantShowMissing);
            return;
        }

        assetFileActionService.RevealInExplorer(path);
        StatusMessage = $"Selected in Explorer: {ContextAsset.OriginalFilename}.";
    }

    private void CopyContextAssetFile()
    {
        if (ContextAsset?.AbsoluteLibraryPath is not { Length: > 0 } path || !File.Exists(path))
        {
            ShowError(Strings.Library_CantCopyMissing);
            return;
        }

        assetFileActionService.CopyFileToClipboard(path);
        ShowResult(PearlText.Format(Strings.Library_CopiedFile, ContextAsset.OriginalFilename));
    }

    private void CopyContextAssetPath()
    {
        if (ContextAsset?.AbsoluteLibraryPath is not { Length: > 0 } path || !File.Exists(path))
        {
            ShowError(Strings.Library_CantCopyPathMissing);
            return;
        }

        assetFileActionService.CopyPathToClipboard(path);
        ShowResult(Strings.Library_CopiedPath);
    }

    public Task OpenSelectedInExplorerAsync()
        => RunGuardedAsync(() =>
        {
            if (SelectedAsset is null || string.IsNullOrWhiteSpace(AssetDetails.AbsoluteLibraryPath))
            {
                throw new InvalidOperationException("Select an available local asset before opening Explorer.");
            }

            assetFileActionService.RevealInExplorer(AssetDetails.AbsoluteLibraryPath);
            StatusMessage = $"Opened in Explorer: {SelectedAsset.OriginalFilename}";
            return Task.CompletedTask;
        }, Strings.Shell_FailShowInExplorer);

    public Task ExportSelectedAssetAsync()
        => RunGuardedAsync(async () =>
        {
            var assetIds = GetActionAssetIds();
            if (assetIds.Count == 0)
            {
                throw new InvalidOperationException("Select one or more available local assets before exporting.");
            }

            var destination = folderPickerService.PickFolder(
                title: Strings.Library_ExportPickerTitle);
            if (string.IsNullOrWhiteSpace(destination))
            {
                StatusMessage = "Export cancelled.";
                return;
            }

            var paths = RequirePaths();
            var exported = 0;
            await foreach (var asset in ReadActionAssetsAsync(paths, assetIds))
            {
                if (string.IsNullOrWhiteSpace(asset.AbsoluteLibraryPath))
                {
                    continue;
                }

                assetFileActionService.ExportCopy(asset.AbsoluteLibraryPath, destination, asset.OriginalFilename);
                exported++;

                // A Live Photo is exported as the pair of originals it is made of: the photo and its movie.
                if (asset.IsLivePhoto
                    && asset.LivePhotoMotionAssetId is { } motionId
                    && await coordinator.GetAssetViewAsync(paths, motionId).ConfigureAwait(true) is { AbsoluteLibraryPath: { } motionPath } motion
                    && File.Exists(motionPath))
                {
                    assetFileActionService.ExportCopy(motionPath, destination, motion.OriginalFilename);
                    exported++;
                }
            }

            ShowResult(PearlText.Plural(Strings.Library_ExportedFiles, exported, destination));
        }, Strings.Shell_FailExport);

    public Task AddSelectedToAlbumAsync()
        => RunGuardedAsync(async () =>
        {
            var paths = RequirePaths();
            var selectedAssets = GetActionAssetIds();
            if (selectedAssets.Count == 0)
            {
                throw new InvalidOperationException("Select one or more assets before adding them to an album.");
            }

            var albums = await coordinator.ListAlbumsAsync(paths).ConfigureAwait(true);
            var selection = albumPickerService.ChooseAlbum(albums);
            if (selection is null)
            {
                StatusMessage = "Add to album cancelled.";
                return;
            }

            AlbumSummary album;
            if (!string.IsNullOrWhiteSpace(selection.NewAlbumName))
            {
                album = await coordinator.CreateAlbumAsync(paths, selection.NewAlbumName).ConfigureAwait(true);
            }
            else
            {
                album = albums.FirstOrDefault(candidate =>
                            string.Equals(candidate.AlbumId, selection.ExistingAlbumId, StringComparison.Ordinal))
                        ?? throw new InvalidOperationException("Choose an existing album or enter a new album name.");
            }

            foreach (var assetId in selectedAssets)
            {
                await coordinator.AddAssetToAlbumAsync(paths, album.AlbumId, assetId).ConfigureAwait(true);
            }

            await RefreshAlbumsCoreAsync(CancellationToken.None).ConfigureAwait(true);
            ShowResult(PearlText.Plural(Strings.Library_AddedToAlbum, selectedAssets.Count, album.Name));
        }, Strings.Shell_FailAddToAlbum);

    public Task RefreshSelectedMetadataAsync()
        => RunGuardedAsync(async () =>
        {
            if (SelectedAsset is null)
            {
                return;
            }

            var paths = RequirePaths();
            await coordinator.RefreshAssetMetadataAsync(paths, SelectedAsset.AssetId, CancellationToken.None).ConfigureAwait(true);
            await LoadAssetDetailsCoreAsync(SelectedAsset.AssetId, CancellationToken.None).ConfigureAwait(true);
            StatusMessage = $"Metadata refreshed. {MetadataExtractorFactory.DescribeAvailability()}";
        }, Strings.Shell_FailRefreshMetadata);

    public Task RefreshAlbumsAsync()
        => RunGuardedAsync(() => RefreshAlbumsCoreAsync(CancellationToken.None), Strings.Shell_FailRefreshAlbums);

    /// <summary>
    /// Opens an album in the library grid, filtered to the album: the same virtualized rows, sliding window and paging
    /// as All Photos, so an album of any size shows all its photos.
    /// </summary>
    public Task OpenAlbumAsync(AlbumCardViewModel album)
        => RunGuardedAsync(async () =>
        {
            ArgumentNullException.ThrowIfNull(album);
            RequirePaths();
            EnterAlbumSurface();
            SetAlbumContentsLoading(true);
            try
            {
                SelectedAlbum = album;
                CurrentPage = LibraryPage;
                ActiveNavigation = AlbumsNavigation;
                // T186: the album has Filters of its own; the library's chosen ones do not carry into it.
                ResetFilterChoicesQuietly();
                ScrollRequested?.Invoke(this, new LibraryScrollRequest(HomeNavigation, Smoothly: false));
                await RefreshCatalogCoreAsync(CancellationToken.None).ConfigureAwait(true);
            }
            finally
            {
                SetAlbumContentsLoading(false);
            }

            StatusMessage = $"Opened album {album.Name}: {PhotoTimelineTotalCount:N0} item(s).";
        }, Strings.Shell_FailOpenAlbum);

    private void CloseAlbum()
    {
        NavigateToPage(AlbumsNavigation);
        StatusMessage = "Albums ready.";
    }

    /// <summary>Enter in the search box: applies the library filters, showing the results in All Photos when the grid is not on screen.</summary>
    public Task ApplyFiltersAsync()
    {
        // Search works from every page (Ctrl+F): from an album or a page without the photo grid, the results show in
        // All Photos.
        if (IsAlbumSurfaceActive || !IsLibraryPage)
        {
            NavigateToPage(AllPhotosNavigation);
            return Task.CompletedTask;
        }

        return RefreshCatalogAsync();
    }

    public Task OpenViewerAsync(LibraryAssetTileViewModel asset)
        => RunGuardedAsync(() => OpenViewerCoreAsync(asset, CancellationToken.None), Strings.Shell_FailOpenViewer);

    public Task ToggleSelectedFavoriteAsync()
        => RunGuardedAsync(async () =>
        {
            var paths = RequirePaths();
            var selectedAssets = GetActionAssetIds();
            if (selectedAssets.Count == 0)
            {
                throw new InvalidOperationException("Select one or more assets before changing favorite state.");
            }

            // Favorite when any selected photo is not one yet, loaded or not (the first such one decides).
            var nextState = false;
            await foreach (var asset in ReadActionAssetsAsync(paths, selectedAssets))
            {
                if (!(FindLoadedTile(asset.AssetId)?.IsFavorite ?? asset.IsFavorite))
                {
                    nextState = true;
                    break;
                }
            }

            foreach (var assetId in selectedAssets)
            {
                await coordinator.SetFavoriteAsync(paths, assetId, nextState).ConfigureAwait(true);
                if (FindLoadedTile(assetId) is { } tile)
                {
                    tile.IsFavorite = nextState;
                }
            }

            var focusedId = SelectedAsset?.AssetId;
            StatusMessage = nextState
                ? $"Added {DescribeItems(selectedAssets.Count)} to favorites."
                : $"Removed {DescribeItems(selectedAssets.Count)} from favorites.";
            await RefreshCatalogCoreAsync(CancellationToken.None).ConfigureAwait(true);
            FavoriteCount = await coordinator.GetFavoriteCountAsync(paths, CancellationToken.None).ConfigureAwait(true);
            var refreshed = EnumerateVisibleAssets()
                .FirstOrDefault(asset => string.Equals(asset.AssetId, focusedId, StringComparison.Ordinal));
            if (refreshed is not null)
            {
                SelectedAsset = refreshed;
                await LoadAssetDetailsCoreAsync(refreshed.AssetId, CancellationToken.None).ConfigureAwait(true);
            }
            else
            {
                SelectedAsset = null;
                AssetDetails = AssetDetailsPanelViewModel.Empty;
            }
        }, Strings.Shell_FailFavorite);

    public Task ToggleAssetFavoriteAsync(LibraryAssetTileViewModel asset)
        => RunGuardedAsync(async () =>
        {
            ArgumentNullException.ThrowIfNull(asset);
            var paths = RequirePaths();
            var nextState = !asset.IsFavorite;
            await coordinator.SetFavoriteAsync(paths, asset.AssetId, nextState).ConfigureAwait(true);
            asset.IsFavorite = nextState;
            if (SelectedAsset?.AssetId == asset.AssetId)
            {
                SelectedAsset.IsFavorite = nextState;
                await LoadAssetDetailsCoreAsync(asset.AssetId, CancellationToken.None).ConfigureAwait(true);
            }

            StatusMessage = nextState
                ? $"Marked favorite: {asset.OriginalFilename}"
                : $"Removed favorite: {asset.OriginalFilename}";
            FavoriteCount = await coordinator.GetFavoriteCountAsync(paths, CancellationToken.None).ConfigureAwait(true);
        }, Strings.Shell_FailFavorite);

    public Task MoveSelectedToTrashAsync()
        => RunGuardedAsync(async () =>
        {
            var paths = RequirePaths();
            var selectedAssets = GetActionAssetIds();
            // The menu of a photo outside the ones chosen for an album (T104): those stay chosen.
            var keepChosen = contextAssetOutsideSelection is not null;
            if (selectedAssets.Count == 0)
            {
                throw new InvalidOperationException("Select one or more assets before moving them to Trash.");
            }

            // One photo is named, so the question says which one goes (T91).
            var question = PearlText.Plural(Strings.Library_MoveItemsToTrashQuestion, selectedAssets.Count);
            if (selectedAssets.Count == 1)
            {
                await foreach (var asset in ReadActionAssetsAsync(paths, selectedAssets))
                {
                    question = PearlText.Format(Strings.Library_MoveNamedToTrashQuestion, asset.OriginalFilename);
                    // T100 stage C: a DVD movie goes with all its parts; the question says how many files.
                    if (await new DvdMovieStore(paths).FindAsync(asset.AssetId).ConfigureAwait(true) is { } movie)
                    {
                        var disc = Path.GetFileName(Path.GetDirectoryName(movie.FolderPath.TrimEnd('\\', '/'))) is { Length: > 0 } name ? name : asset.OriginalFilename;
                        question = PearlText.Plural(Strings.Library_MoveDvdToTrashQuestion, movie.PartAssetIds.Count + 1, disc);
                    }
                }
            }

            var confirmed = confirmationService.Confirm(
                question,
                selectedAssets.Count == 1 ? Strings.Library_RestoreItFromTrash : Strings.Library_RestoreThemFromTrash,
                Strings.Library_MoveToTrashButton,
                ConfirmationKind.Destructive);
            if (!confirmed)
            {
                StatusMessage = "Move to trash cancelled.";
                return;
            }

            foreach (var assetId in selectedAssets)
            {
                await coordinator.MoveToTrashAsync(paths, assetId, reason: "desktop").ConfigureAwait(true);
            }

            var movedCount = selectedAssets.Count;
            if (!keepChosen)
            {
                ClearAssetSelection();
            }

            SelectedAsset = null;
            AssetDetails = AssetDetailsPanelViewModel.Empty;
            ShowResult(PearlText.Plural(Strings.Library_MovedToTrash, movedCount));
            await RefreshAllCoreAsync(CancellationToken.None).ConfigureAwait(true);
        }, Strings.Shell_FailMoveToTrash);

    /// <summary>The loaded tiles of <see cref="GetActionAssetIds"/> (the menu's favorite label only looks at these).</summary>
    private IReadOnlyList<LibraryAssetTileViewModel> GetLoadedActionAssets()
    {
        if (contextAssetOutsideSelection is not null && ContextAsset is { } context)
        {
            return [context];
        }

        if (multiSelectedAssetIds.Count > 0)
        {
            return EnumerateVisibleAssets()
                .Where(asset => multiSelectedAssetIds.Contains(asset.AssetId))
                .ToArray();
        }

        return SelectedAsset is null ? [] : [SelectedAsset];
    }

    public Task RefreshTrashAsync()
        => RunGuardedAsync(() => RefreshTrashCoreAsync(CancellationToken.None), Strings.Shell_FailRefreshTrash);

    public Task LoadMoreTrashAsync()
        => RunGuardedAsync(() => LoadMoreTrashCoreAsync(CancellationToken.None), Strings.Shell_FailLoadMoreTrash);

    public Task RefreshDiagnosticsAsync()
        => RunGuardedAsync(() => RefreshDiagnosticsCoreAsync(CancellationToken.None), Strings.Shell_FailRefreshDiagnostics);

    public Task ExportDiagnosticsAsync()
        => RunGuardedAsync(async () =>
        {
            var paths = RequirePaths();
            DiagnosticExportPath = await coordinator.ExportDiagnosticsAsync(paths).ConfigureAwait(true);
            ShowResult(PearlText.Format(Strings.Library_DiagnosticReportSaved, DiagnosticExportPath));
            await RefreshDiagnosticsCoreAsync(CancellationToken.None).ConfigureAwait(true);
        }, Strings.Shell_FailExportDiagnostics);

    public Task BackupDatabaseAsync()
        => RunGuardedAsync(async () =>
        {
            var paths = RequirePaths();
            ReportActivity(BackgroundActivityFeed.Kinds.CatalogCopy, true, 0, 0);
            PearlPhotos.Core.DatabaseBackupInfo backup;
            try
            {
                backup = await coordinator.BackupDatabaseAsync(paths).ConfigureAwait(true);
            }
            finally
            {
                ReportActivity(BackgroundActivityFeed.Kinds.CatalogCopy, false, 0, 0);
            }

            BackupResult = PearlText.Format(Strings.Library_BackupCreated, DesktopMetadataFormatter.FormatDateInSentence(backup.CreatedAtUtc, DateTimeOffset.Now));
            ShowResult(BackupResult);
            await RefreshSettingsCoreAsync(CancellationToken.None).ConfigureAwait(true);
            // Library health's Catalog backups row says so at once, without a new check (T56).
            healthMonitor?.NoteCatalogBackup(backup.CreatedAtUtc, BackupCount);
            await RefreshDiagnosticsCoreAsync(CancellationToken.None).ConfigureAwait(true);
        }, Strings.Shell_FailCatalogBackup);

    public Task ExportManifestAsync()
        => RunGuardedAsync(async () =>
        {
            var paths = RequirePaths();
            ManifestExportPath = await coordinator.ExportManifestAsync(paths).ConfigureAwait(true);
            ShowResult(PearlText.Format(Strings.Library_ManifestSaved, ManifestExportPath));
            await RefreshSettingsCoreAsync(CancellationToken.None).ConfigureAwait(true);
            await RefreshDiagnosticsCoreAsync(CancellationToken.None).ConfigureAwait(true);
        }, Strings.Shell_FailExportManifest);

    public Task RestoreSelectedTrashItemAsync()
        => RunGuardedAsync(async () =>
        {
            var paths = RequirePaths();
            if (SelectedTrashItem is null)
            {
                throw new InvalidOperationException("Select a Trash item before restoring.");
            }

            var assetId = SelectedTrashItem.AssetId;
            var restoredName = SelectedTrashItem.OriginalFilename;
            await coordinator.RestoreFromTrashAsync(paths, assetId).ConfigureAwait(true);
            SelectedTrashItem = null;
            ShowResult(PearlText.Format(Strings.Library_RestoredFromTrash, restoredName));
            await RefreshAllCoreAsync(CancellationToken.None).ConfigureAwait(true);
        }, Strings.Shell_FailRestoreFromTrash);

    public Task PermanentlyDeleteSelectedTrashItemAsync()
        => RunGuardedAsync(async () =>
        {
            var paths = RequirePaths();
            if (SelectedTrashItem is null)
            {
                throw new InvalidOperationException("Select a Trash item before deleting permanently.");
            }

            var assetId = SelectedTrashItem.AssetId;
            var keepsFile = SelectedTrashItem.TrashItem.OriginalStaysOnDiskAfterPermanentDelete;
            var confirmed = keepsFile
                ? confirmationService.Confirm(
                    Strings.Library_RemoveFromPearlTitle,
                    Strings.Library_RemoveFromPearlMessage,
                    Strings.Library_RemoveFromPearlButton,
                    ConfirmationKind.Destructive)
                : confirmationService.Confirm(
                    Strings.Library_DeletePermanentlyTitle,
                    Strings.Library_DeletePermanentlyMessage,
                    Strings.Library_DeletePermanentlyButton,
                    ConfirmationKind.Destructive);
            if (!confirmed)
            {
                StatusMessage = "Permanent delete cancelled.";
                return;
            }

            var deletedName = SelectedTrashItem?.OriginalFilename ?? Strings.Library_TheItem;
            await coordinator.PermanentlyDeleteAsync(paths, assetId).ConfigureAwait(true);
            SelectedTrashItem = null;
            ShowResult(keepsFile
                ? PearlText.Format(Strings.Library_RemovedFromPearl, deletedName)
                : PearlText.Format(Strings.Library_DeletedPermanently, deletedName));
            await RefreshAllCoreAsync(CancellationToken.None).ConfigureAwait(true);
        }, Strings.Shell_FailPermanentDelete);

    private async Task OpenLibraryCoreAsync(
        string libraryPath,
        bool saveLastLibrary,
        CancellationToken cancellationToken)
    {
        LibraryPaths paths;
        try
        {
            paths = await coordinator.OpenOrCreateLibraryAsync(libraryPath, cancellationToken).ConfigureAwait(true);
        }
        catch (LibraryNeedsRecoveryException ex)
        {
            // Damaged or missing catalog: show "Library needs attention" instead of opening, creating or overwriting anything.
            await StopLibraryServicesAsync().ConfigureAwait(true);
            currentPaths = null;
            CurrentLibraryPath = null;
            ShowRecovery(ex);
            return;
        }

        IsRecoveryVisible = false;
        isNewEmptyLibrary = false;
        ResetDuplicates();
        TrashItems.Clear();
        SelectedTrashItem = null;
        trashHasLoaded = false;
        TrashCount = 0;
        OnPropertyChanged(nameof(HasTrashItems));
        OnPropertyChanged(nameof(HasNoTrashItems));
        OnPropertyChanged(nameof(TrashPageSummary));
        ResetPlaces();
        ResetPeople();
        currentPaths = paths;
        // T206: the people's names for the search box and the People filter.
        ObserveBackgroundFault(RefreshPeopleNamesAsync());
        CurrentLibraryPath = paths.Root;
        DesktopCrashLogger.SetLibraryPath(paths.Root);
        LibraryPathInput = paths.Root;
        OnboardingLibraryPath = paths.Root;
        // The catalog is loaded once below (RefreshAllCoreAsync); navigation must not start a second, parallel load.
        isOpeningLibrary = true;
        try
        {
            NavigateToPage(HomeNavigation);
        }
        finally
        {
            isOpeningLibrary = false;
        }

        StatusMessage = $"Opened local library: {paths.Root}";

        if (saveLastLibrary)
        {
            await appSettingsService.SetLastLibraryPathAsync(paths.Root, cancellationToken).ConfigureAwait(true);
            appSettings = await appSettingsService.LoadAsync(cancellationToken).ConfigureAwait(true);
            ApplyAppSettings(appSettings);
            await WriteLocalDiagnosticAsync(
                    DiagnosticEventCodes.LibrarySelected,
                    "Local library path saved in app settings.",
                    cancellationToken)
                .ConfigureAwait(true);
        }

        await StartLibraryServicesAsync(paths, cancellationToken).ConfigureAwait(true);
        await RefreshAllCoreAsync(cancellationToken).ConfigureAwait(true);
        // The catalog and the first page are shown: Library Health checks itself in the background when it is due.
        ScheduleHealthAutoCheck();
        if (EnableBackgroundWork)
        {
            // Metadata jobs and folder reconciliation continue in the background; the grid is usable now.
            backgroundJobsSignal.Release();
            return;
        }

        await ProcessPendingJobsCoreAsync(cancellationToken).ConfigureAwait(true);
        await RefreshAllCoreAsync(cancellationToken).ConfigureAwait(true);
    }

    /// <summary>Opens or makes the chosen library; false when the person chose another folder after the warning.</summary>
    private async Task<bool> OpenOnboardingLibraryAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(OnboardingLibraryPath))
        {
            throw new InvalidOperationException("Enter a local library folder path before continuing.");
        }

        LibraryLocationPolicy.EnsureCanCreateOrOpen(OnboardingLibraryPath);
        if (!ConfirmLibraryLocation(LibraryLocationPolicy.Check(OnboardingLibraryPath)))
        {
            return false;
        }

        await OpenLibraryCoreAsync(OnboardingLibraryPath, saveLastLibrary: true, cancellationToken).ConfigureAwait(true);
        OnboardingMessage = PearlText.Format(Strings.Onboarding_LibrarySelected, CurrentLibraryPath);
        // T110: once, now that there is a library.
        await AskToOpenPhotosOnceAsync().ConfigureAwait(true);
        return true;
    }

    private void MoveOnboardingBack()
    {
        if (OnboardingStepIndex > 0)
        {
            OnboardingStepIndex--;
            OnboardingMessage = "";
        }
    }

    private void ShowOnboarding()
    {
        IsOnboardingVisible = true;
        NavigateToPage(HomeNavigation);
        OnboardingStepIndex = 0;
        // A new person is offered Pearl Photos Library at the root of the program's drive (T117): the drive chosen in
        // the installer for its space. Settings live in %LOCALAPPDATA%\Pearl Photos.
        OnboardingLibraryPath = appSettings.LastLibraryPath ?? LibraryLocationPolicy.SuggestedNewLibraryPath() ?? "";
        OnboardingMessage = "";
        StatusMessage = "First run: choose or create a local library.";
    }

    private void ApplyAppSettings(AppSettings settings)
    {
        var wasApplying = isApplyingAppSettings;
        isApplyingAppSettings = true;
        try
        {
            ApplyAppSettingsCore(settings);
        }
        finally
        {
            isApplyingAppSettings = wasApplying;
        }
    }

    private void ApplyAppSettingsCore(AppSettings settings)
    {
        var defaultSkipChanged = appliedDefaultSkipExactDuplicates != settings.DefaultSkipExactDuplicates;
        appliedDefaultSkipExactDuplicates = settings.DefaultSkipExactDuplicates;
        appSettings = settings;
        OnPropertyChanged(nameof(IsSimilarNew));
        OnPropertyChanged(nameof(IsPlacesNew));
        OnPropertyChanged(nameof(IsPeopleNew));
        ApplyPeopleSettings(settings);
        // The theme follows the settings on the fly (T14b), chosen in Settings → General (T14c).
        SelectedTheme = settings.Theme;
        ThemeManager.Current?.Apply(settings.Theme);
        LastLibraryPathSetting = string.IsNullOrWhiteSpace(settings.LastLibraryPath)
            ? "Not set."
            : settings.LastLibraryPath;
        SettingsDefaultSkipExactDuplicates = settings.DefaultSkipExactDuplicates;
        // The import pages start from the default; saving another setting doesn't undo a choice made on the page.
        if (defaultSkipChanged)
        {
            SkipExactDuplicatesForImport = settings.DefaultSkipExactDuplicates;
        }

        SelectedThumbnailCornerStyle = settings.ThumbnailCornerStyle;
        SelectedUiLanguage = settings.UiLanguage;
        SettingsAutomaticCatalogBackup = settings.AutomaticCatalogBackup;
        IPhoneTileSize = settings.IPhoneTileSize;
        ApplyTraySettings(settings);
        ApplyUpdateSettings(settings);
    }

    private async Task WriteLocalDiagnosticAsync(
        string eventCode,
        string message,
        CancellationToken cancellationToken = default,
        DiagnosticSeverity severity = DiagnosticSeverity.Info)
    {
        if (currentPaths is null)
        {
            return;
        }

        try
        {
            await new DiagnosticEventRepository(currentPaths).AddAsync(
                    new DiagnosticEvent(
                        Id: AssetId.New().Value,
                        Severity: severity,
                        Module: DiagnosticModules.Library,
                        EventCode: eventCode,
                        Message: message,
                        CreatedAtUtc: DateTimeOffset.UtcNow),
                    cancellationToken)
                .ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Settings/onboarding diagnostics must never block startup or local library access.
        }
    }

    /// <param name="catalogInPlace">The grid is merged in place around the photo on screen (T95: after a folder was added,
    /// the person may be looking at it), not emptied and loaded from the top.</param>
    private async Task RefreshAllCoreAsync(CancellationToken cancellationToken, bool catalogInPlace = false)
    {
        // The photos first: they are what the user waits for; counts and the other pages follow.
        if (catalogInPlace)
        {
            await RefreshCatalogInPlaceAsync(cancellationToken).ConfigureAwait(true);
        }
        else
        {
            await RefreshCatalogCoreAsync(cancellationToken).ConfigureAwait(true);
        }

        await RefreshLibrarySummaryCoreAsync(cancellationToken).ConfigureAwait(true);
        await RefreshAlbumsCoreAsync(cancellationToken).ConfigureAwait(true);
        await RefreshRecentImportsCoreAsync(cancellationToken).ConfigureAwait(true);
        await RefreshJobsCoreAsync(cancellationToken).ConfigureAwait(true);
        await RefreshTrashCoreAsync(cancellationToken).ConfigureAwait(true);
        await RefreshDiagnosticsCoreAsync(cancellationToken).ConfigureAwait(true);
        await RefreshSettingsCoreAsync(cancellationToken).ConfigureAwait(true);
        // The sidebar's Duplicates counter (catalog only); the page itself loads when it opens.
        await RefreshDuplicateStatusCoreAsync(cancellationToken).ConfigureAwait(true);
        if (IsDuplicatesPage)
        {
            await LoadDuplicateGroupsCoreAsync(merge: true, cancellationToken).ConfigureAwait(true);
        }
    }

    private async Task RefreshLibrarySummaryCoreAsync(CancellationToken cancellationToken)
    {
        var paths = RequirePaths();
        var summary = await coordinator.GetSummaryAsync(paths, cancellationToken).ConfigureAwait(true);
        AssetCount = summary.TotalAssets;
        PhotoCount = summary.PhotosCount;
        VideoCount = summary.VideosCount;
        RawCount = summary.RawCount;
        RaiseHomeCounts();
        AlbumCount = (await coordinator.ListAlbumsAsync(paths, cancellationToken).ConfigureAwait(true)).Count;
        FavoriteCount = await coordinator.GetFavoriteCountAsync(paths, cancellationToken).ConfigureAwait(true);
    }

    private int albumsRefreshVersion;

    private async Task RefreshAlbumsCoreAsync(CancellationToken cancellationToken)
    {
        // Two refreshes can overlap (opening Albums starts one): only the latest one updates the list, in one step
        // after all its queries, and it updates the cards in place by album id, so cards are never duplicated or
        // mixed and the list does not flicker.
        var version = ++albumsRefreshVersion;
        var paths = RequirePaths();
        var summaries = await coordinator.ListAlbumsAsync(paths, cancellationToken).ConfigureAwait(true);
        var cards = new List<(AlbumSummary Summary, string? CoverPath)>(summaries.Count);
        foreach (var summary in summaries)
        {
            var coverGroups = await coordinator.GetTimelineAsync(
                paths,
                new LibraryCatalogQuery(AlbumId: summary.AlbumId, Limit: 1),
                cancellationToken).ConfigureAwait(true);
            var cover = coverGroups.SelectMany(group => group.Items).FirstOrDefault();
            var coverPath = cover is null ? null : new LibraryAssetTileViewModel(cover, paths).ThumbnailPath;
            cards.Add((summary, coverPath));
        }

        if (version != albumsRefreshVersion)
        {
            return;
        }

        ReconcileAlbumCards(cards);
        AlbumCount = Albums.Count;
        OnPropertyChanged(nameof(HasAlbums));
        OnPropertyChanged(nameof(HasNoAlbums));
        if (SelectedAlbum is not null && !Albums.Contains(SelectedAlbum))
        {
            // The open album was deleted elsewhere: back to the list.
            CloseAlbum();
        }

        OnPropertyChanged(nameof(AlbumsPageTitle));
    }

    private async Task ProcessPendingJobsCoreAsync(CancellationToken cancellationToken, int expectedImportedAssets = 0)
    {
        if (currentPaths is null)
        {
            return;
        }

        var limit = Math.Clamp(PendingJobCount + expectedImportedAssets * 4 + 40, 120, 2500);
        var processed = await coordinator.RunBackgroundJobsAsync(currentPaths, limit, cancellationToken)
            .ConfigureAwait(true);
        JobsProcessedLastRun = processed;
        if (processed > 0)
        {
            StatusMessage = $"Background metadata updated: {processed} job(s) processed.";
        }
    }

    private LibraryCatalogQuery BuildCurrentCatalogQuery(int offset = 0)
    {
        if (ActiveNavigation == PlacesPhotosNavigation && placesPhotoIds is not null && SelectedAlbum is null)
        {
            // T201: the photos of a place on the map (or those without one), exactly these.
            return BuildPlacesPhotosQuery(offset);
        }

        if (IsAlbumSurfaceActive)
        {
            // An open album shows its photos in the order chosen in its toolbar (T52), narrowed by its own Filters (T186: the
            // library's are cleared as it opens); not by the search box, which shows its results in All photos.
            // T190: one grid without headers, in the chosen order (by date, a scattered album had a header per photo).
            var (albumFrom, albumTo) = SelectedDateFilter.Resolve(DateTimeOffset.UtcNow);
            return new LibraryCatalogQuery(
                MediaType: SelectedMediaFilter.MediaType,
                ImportSessionId: SelectedImportSessionFilter.ImportSessionId,
                Limit: CatalogPageSize,
                Offset: offset,
                DateFromUtc: albumFrom,
                DateToUtc: albumTo,
                CameraMake: CameraFilterText,
                HasGps: HasGpsOnly ? true : null,
                IsFavorite: FavoriteOnly ? true : null,
                IsLivePhoto: SelectedMediaFilter.IsLivePhotoFilter ? true : null,
                SortMode: SelectedSortFilter.SortMode,
                AlbumId: SelectedAlbum!.AlbumId,
                Grouping: LibraryTimelineGrouping.None);
        }

        var (dateFrom, dateTo) = SelectedDateFilter.Resolve(DateTimeOffset.UtcNow);
        return new LibraryCatalogQuery(
            MediaType: SelectedMediaFilter.MediaType,
            ImportSessionId: SelectedImportSessionFilter.ImportSessionId,
            SearchText: SearchTextForCatalog,
            Limit: CatalogPageSize,
            Offset: offset,
            DateFromUtc: dateFrom,
            DateToUtc: dateTo,
            CameraMake: CameraFilterText,
            HasGps: HasGpsOnly ? true : null,
            IsFavorite: FavoriteOnly ? true : null,
            IsLivePhoto: SelectedMediaFilter.IsLivePhotoFilter ? true : null,
            SortMode: SelectedSortFilter.SortMode,
            // T190: Favorites is one grid without headers (All photos and Recently added keep their days).
            Grouping: ActiveNavigation == FavoritesNavigation ? LibraryTimelineGrouping.None : LibraryTimelineGrouping.Day,
            // T206: the people named in the search or ticked in the People filter: their photos.
            AssetIds: PeopleFilterIdsForCatalog);
    }

    /// <param name="applyDelayMs">When the grid shows the change (T41: filters apply at once, no Apply button): 0 at once,
    /// more after a pause in typing, -1 not on its own (the search box applies with Enter).</param>
    private void OnCatalogFilterPropertyChanged(int applyDelayMs = 0)
    {
        OnPropertyChanged(nameof(HasActiveCatalogFilters));
        RaiseCatalogEmptyState();
        RaiseCatalogFilterBanner();
        RaiseGalleryFilterState();
        if (applyDelayMs >= 0)
        {
            ScheduleFilterApply(applyDelayMs);
        }
    }

    private void SetLibraryDisplayMode(string? mode)
    {
        if (!LibraryDisplayModes.IsValid(mode))
        {
            return;
        }

        LibraryDisplayMode = mode!;
        StatusMessage = mode switch
        {
            LibraryDisplayModes.LargeGrid => "Large photo grid selected.",
            LibraryDisplayModes.CompactGrid => "Compact photo grid selected.",
            LibraryDisplayModes.List => "Photo list selected.",
            _ => StatusMessage
        };
    }

    private async Task RefreshCatalogCoreAsync(CancellationToken cancellationToken)
        => await RefreshCatalogCoreAsync(onlyIfChanged: false, cancellationToken).ConfigureAwait(true);

    /// <summary>
    /// Full catalog loads one at a time (a filter applied on its own may meet an explicit refresh). With
    /// <paramref name="onlyIfChanged"/>: nothing when the grid already shows the current filters from its start.
    /// </summary>
    private async Task<bool> RefreshCatalogCoreAsync(bool onlyIfChanged, CancellationToken cancellationToken)
    {
        // T206: names in the search and the People filter: their photos are read first (nothing when they did not change).
        await UpdatePeopleFilterAsync().ConfigureAwait(true);
        await catalogRefreshGate.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            if (onlyIfChanged && catalogPageOffset == 0 && loadedCatalogQuery is { } loaded && loaded == BuildCurrentCatalogQuery(0))
            {
                return false;
            }

            await LoadCatalogPageCoreAsync(append: false, cancellationToken).ConfigureAwait(true);
            return true;
        }
        finally
        {
            catalogRefreshGate.Release();
        }
    }

    private readonly SemaphoreSlim catalogRefreshGate = new(1, 1);

    private async Task LoadMoreCatalogCoreAsync(CancellationToken cancellationToken)
    {
        if (!CanLoadMoreAssets)
        {
            return;
        }

        await LoadCatalogPageCoreAsync(append: true, cancellationToken).ConfigureAwait(true);
    }

    private async Task LoadCatalogPageCoreAsync(bool append, CancellationToken cancellationToken)
    {
        var paths = RequirePaths();
        if (!append)
        {
            catalogWindowGeneration++;
            loadedCatalogQuery = null;
        }

        var offset = append ? catalogPageOffset + CatalogLoadedCount : 0;
        // One query for the whole load: filters changed meanwhile (they apply on their own, T41) load again after it, and
        // the loaded query says what the grid really shows.
        var query = BuildCurrentCatalogQuery(0);
        if (!append)
        {
            var dateTimeline = await coordinator.GetDateTimelineAsync(
                paths,
                query,
                cancellationToken).ConfigureAwait(true);
            SetPhotoDateTimeline(dateTimeline);
        }

        var groups = await coordinator.GetTimelineAsync(
            paths,
            query with { Offset = offset },
            cancellationToken).ConfigureAwait(true);

        if (!append)
        {
            FullCatalogReloads++;
            TimelineGroups.Clear();
            catalogPageOffset = 0;
            OnPropertyChanged(nameof(CatalogPageOffset));
        }

        AppendTimelineGroups(groups, paths);
        CatalogLoadedCount = TimelineGroups.Sum(group => group.Count);
        CanLoadMoreAssets = catalogPageOffset + CatalogLoadedCount < PhotoTimelineTotalCount;
        RequestPageThumbnails(TimelineGroups.SelectMany(group => group.Items));

        if (SelectedAsset is not null && !append)
        {
            var refreshedSelection = TimelineGroups
                .SelectMany(group => group.Items)
                .FirstOrDefault(asset => string.Equals(asset.AssetId, SelectedAsset.AssetId, StringComparison.Ordinal));

            SelectedAsset = refreshedSelection;
            if (refreshedSelection is null)
            {
                AssetDetails = AssetDetailsPanelViewModel.Empty;
            }
            else
            {
                await LoadAssetDetailsCoreAsync(refreshedSelection.AssetId, cancellationToken, waitForPreview: false).ConfigureAwait(true);
            }
        }

        RaiseCatalogEmptyState();
        OnPropertyChanged(nameof(VisibleAssetCountLabel));
        OnPropertyChanged(nameof(HasActiveCatalogFilters));
        StatusMessage = append
            ? $"Catalog page loaded: {CatalogLoadedCount} assets visible."
            : $"Catalog loaded: {CatalogLoadedCount} assets visible.";
        if (!append)
        {
            loadedCatalogQuery = query;
        }

        FlushPhotoGridRows();
        CatalogLoadVersion++;
        if (!append)
        {
            RaiseGalleryFilterState();
            RefreshMediaFilterCounts();
        }
    }

    /// <summary>Incremented each time the grid is ready after a load, a window move or a navigation (performance harness, tests).</summary>
    internal int CatalogLoadVersion { get; private set; }

    /// <summary>How many times the grid was emptied and loaded again from the top (performance harness, tests; T95).</summary>
    internal int FullCatalogReloads { get; private set; }

    private async Task LoadCatalogWindowCoreAsync(int offset, CancellationToken cancellationToken)
    {
        var paths = RequirePaths();
        catalogWindowGeneration++;
        var profiled = FrameProfiler.Now;

        var groups = await coordinator.GetTimelineAsync(
            paths,
            BuildCurrentCatalogQuery(offset),
            cancellationToken).ConfigureAwait(true);
        var waited = FrameProfiler.Now;

        TimelineGroups.Clear();
        catalogPageOffset = Math.Max(0, offset);
        AppendTimelineGroups(groups, paths);
        RequestPageThumbnails(TimelineGroups.SelectMany(group => group.Items));
        CatalogLoadedCount = TimelineGroups.Sum(group => group.Count);
        CanLoadMoreAssets = catalogPageOffset + CatalogLoadedCount < PhotoTimelineTotalCount;
        OnPropertyChanged(nameof(CatalogPageOffset));
        StatusMessage = $"Catalog window loaded near item {catalogPageOffset + 1:N0}.";
        FlushPhotoGridRows();
        CatalogLoadVersion++;
        FrameProfiler.AddWindowLoad(profiled, waited);
    }

    private void SetPhotoDateTimeline(IReadOnlyList<LibraryDateTimelineEntry> entries)
    {
        // Sorted once here; the year scrubber looks periods up by binary search on every scroll tick.
        photoYearTimeline = new PhotoYearTimeline(entries);
        photoTimelineTotalCount = photoYearTimeline.TotalCount;
        OnPropertyChanged(nameof(PhotoTimelineTotalCount));
        OnPropertyChanged(nameof(CatalogFilterBannerCount));
        OnPropertyChanged(nameof(PhotoTimelineMaximum));
        OnPropertyChanged(nameof(PhotoYearTimeline));
        OnPropertyChanged(nameof(HasPhotoYearTimeline));
    }

    private List<LibraryAssetTileViewModel> AppendTimelineGroups(IReadOnlyList<LibraryTimelineGroup> groups, LibraryPaths paths)
    {
        var added = new List<LibraryAssetTileViewModel>();
        foreach (var group in groups)
        {
            var existing = TimelineGroups.FirstOrDefault(
                current => string.Equals(current.DateKey, group.DateKey, StringComparison.Ordinal));
            if (existing is null)
            {
                var created = new LibraryTimelineGroupViewModel(group, paths);
                ApplySelectionState(created.Items);
                added.AddRange(created.Items);
                TimelineGroups.Add(created);
                continue;
            }

            foreach (var item in group.Items)
            {
                var tile = CreateTile(item, paths);
                existing.AddItem(tile);
                added.Add(tile);
            }
        }

        return added;
    }

    /// <summary>
    /// Shows the photo's details at once, then the larger preview when it is ready. Only the latest selection may
    /// write the panel: a result for a photo that was clicked past (rapid clicks) is dropped.
    /// </summary>
    private async Task LoadAssetDetailsCoreAsync(string assetId, CancellationToken cancellationToken, bool waitForPreview = true)
    {
        var version = ++assetDetailsVersion;
        var paths = RequirePaths();
        var details = await coordinator.GetAssetDetailsAsync(paths, assetId, cancellationToken).ConfigureAwait(true);
        if (version != assetDetailsVersion)
        {
            return;
        }

        AssetDetails = details is null
            ? AssetDetailsPanelViewModel.Empty
            : AssetDetailsPanelViewModel.From(details, paths);
        if (details is null
            || details.MediumThumbnailStatus is ThumbnailStatus.Completed or ThumbnailStatus.Unsupported)
        {
            return;
        }

        var upgrade = ShowMediumPreviewWhenReadyAsync(assetId, version, paths, cancellationToken);
        if (waitForPreview)
        {
            await upgrade.ConfigureAwait(true);
        }
        else
        {
            ObserveBackgroundFault(upgrade);
        }
    }

    private async Task ShowMediumPreviewWhenReadyAsync(string assetId, int version, LibraryPaths paths, CancellationToken cancellationToken)
    {
        // Usually ready within a fraction of a second; the panel already shows the small preview meanwhile.
        if (!await EnsureMediumThumbnailAsync(assetId, TimeSpan.FromSeconds(10)).ConfigureAwait(true) || version != assetDetailsVersion)
        {
            return;
        }

        var details = await coordinator.GetAssetDetailsAsync(paths, assetId, cancellationToken).ConfigureAwait(true);
        if (details is not null && version == assetDetailsVersion)
        {
            AssetDetails = AssetDetailsPanelViewModel.From(details, paths);
        }
    }

    private int assetDetailsVersion;

    private async Task OpenViewerCoreAsync(LibraryAssetTileViewModel asset, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(asset);
        var paths = RequirePaths();
        SelectedAsset = asset;
        // The details panel fills in meanwhile; the viewer does not wait for it.
        ObserveBackgroundFault(LoadAssetDetailsCoreAsync(asset.AssetId, cancellationToken, waitForPreview: false));

        var viewer = CreateViewer(paths, BuildCurrentCatalogQuery());
        // Closing the viewer brings the grid's focus to the photo it was on (it may have moved with its own arrows).
        viewer.Closed += (_, _) => ObserveBackgroundFault(FocusAssetAfterViewerAsync(viewer.CurrentAssetId, viewer.CurrentCatalogIndex));
        await viewer.LoadAsync(asset.AssetId, cancellationToken).ConfigureAwait(true);
        viewerWindowService.ShowViewer(viewer);
        StatusMessage = $"Viewer opened: {asset.OriginalFilename}";
    }

    /// <summary>
    /// A viewer with the details panel as the user left it; showing or hiding it there is remembered for the next one
    /// (T44).
    /// </summary>
    private ViewerViewModel CreateViewer(LibraryPaths paths, LibraryCatalogQuery query)
    {
        var viewer = new ViewerViewModel(coordinator, paths, query, appSettings.ViewerInfoPanelVisible);
        // T201: "Show on the map" opens Places at the photo's place.
        viewer.ShowOnMapRequested += (_, place) => ShowPhotoOnMap(place.AssetId, place.Latitude, place.Longitude);
        // T206: a face corrected in the viewer: People and the search's names follow.
        viewer.PeopleChanged += (_, _) =>
        {
            ((IPeopleHost)this).PeopleChanged();
            if (IsPeoplePage)
            {
                ObserveBackgroundFault(People.RefreshAsync());
            }
        };
        viewer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ViewerViewModel.IsInfoPanelVisible) && viewer.IsInfoPanelVisible != appSettings.ViewerInfoPanelVisible)
            {
                appSettings = appSettings with { ViewerInfoPanelVisible = viewer.IsInfoPanelVisible };
                ObserveBackgroundFault(appSettingsService.SaveAsync(appSettings));
            }
        };
        return viewer;
    }

    /// <summary>After imports and on a full refresh: Import history and the Filters panel's import list.</summary>
    private Task RefreshRecentImportsCoreAsync(CancellationToken cancellationToken)
        => RefreshImportHistoryCoreAsync(cancellationToken);

    private async Task RefreshJobsCoreAsync(CancellationToken cancellationToken)
    {
        var paths = RequirePaths();
        var snapshot = await coordinator.GetJobsAsync(paths, limit: 100, cancellationToken).ConfigureAwait(true);
        PendingJobCount = snapshot.PendingCount;
        RunningJobCount = snapshot.RunningCount;
        CompletedJobCount = snapshot.CompletedCount;
        FailedJobCount = snapshot.FailedCount;

        Jobs.Clear();
        foreach (var job in snapshot.RecentJobs)
        {
            Jobs.Add(new JobRowViewModel(job));
        }
    }

    private async Task RefreshTrashCoreAsync(CancellationToken cancellationToken)
    {
        var paths = RequirePaths();
        var totalCount = await coordinator.GetTrashCountAsync(paths, cancellationToken).ConfigureAwait(true);
        var trashItems = await coordinator.GetTrashAsync(paths, TrashPageSize, cancellationToken: cancellationToken).ConfigureAwait(true);
        var selectedAssetId = SelectedTrashItem?.AssetId;

        // Rows check their thumbnail files: built off the UI thread.
        var rows = await Task.Run(() => trashItems.Select(item => new TrashItemRowViewModel(item, paths)).ToList(), cancellationToken).ConfigureAwait(true);
        TrashItems.Clear();
        foreach (var row in rows)
        {
            TrashItems.Add(row);
        }

        TrashCount = totalCount;
        trashHasLoaded = true;
        OnPropertyChanged(nameof(HasNoTrashItems));
        OnPropertyChanged(nameof(HasTrashItems));
        OnPropertyChanged(nameof(CanLoadMoreTrash));
        OnPropertyChanged(nameof(TrashPageSummary));
        if (selectedAssetId is not null)
        {
            SelectedTrashItem = TrashItems.FirstOrDefault(item => string.Equals(item.AssetId, selectedAssetId, StringComparison.Ordinal));
        }
    }

    private async Task LoadMoreTrashCoreAsync(CancellationToken cancellationToken)
    {
        if (!CanLoadMoreTrash)
        {
            return;
        }

        var paths = RequirePaths();
        var offset = TrashItems.Count;
        var trashItems = await coordinator.GetTrashAsync(paths, TrashPageSize, offset, cancellationToken).ConfigureAwait(true);
        var rows = await Task.Run(() => trashItems.Select(item => new TrashItemRowViewModel(item, paths)).ToList(), cancellationToken).ConfigureAwait(true);
        foreach (var row in rows)
        {
            TrashItems.Add(row);
        }

        TrashCount = await coordinator.GetTrashCountAsync(paths, cancellationToken).ConfigureAwait(true);
        OnPropertyChanged(nameof(HasTrashItems));
        OnPropertyChanged(nameof(CanLoadMoreTrash));
        OnPropertyChanged(nameof(TrashPageSummary));
    }

    private async Task RefreshDiagnosticsCoreAsync(CancellationToken cancellationToken)
    {
        var paths = RequirePaths();
        var summary = await coordinator.GetDiagnosticSummaryAsync(paths, cancellationToken).ConfigureAwait(true);
        DiagnosticInfoCount = summary.InfoCount;
        DiagnosticWarningCount = summary.WarningCount;
        DiagnosticErrorCount = summary.ErrorCount;
        DiagnosticPendingJobsCount = summary.PendingJobsCount;
        DiagnosticFailedJobsCount = summary.FailedJobsCount;
        DiagnosticAssetCount = summary.AssetCount;

        var recentRows = await coordinator.GetDiagnosticsAsync(
                paths,
                errorsOnly: false,
                limit: 200,
                cancellationToken)
            .ConfigureAwait(true);
        var errorRows = await coordinator.GetDiagnosticsAsync(
                paths,
                errorsOnly: true,
                limit: 200,
                cancellationToken)
            .ConfigureAwait(true);

        recentDiagnosticRows = recentRows.Select(row => new DiagnosticEventRowViewModel(row)).ToArray();
        errorDiagnosticRows = errorRows.Select(row => new DiagnosticEventRowViewModel(row)).ToArray();
        ApplyDiagnosticFilter();
    }

    private void ApplyDiagnosticFilter()
    {
        IEnumerable<DiagnosticEventRowViewModel> rows = SelectedDiagnosticFilter switch
        {
            "Warnings" => recentDiagnosticRows.Where(row => row.Severity == DiagnosticSeverity.Warning.ToString()),
            "Errors" => errorDiagnosticRows,
            _ => recentDiagnosticRows
        };

        DiagnosticEvents.Clear();
        foreach (var row in rows)
        {
            DiagnosticEvents.Add(row);
        }

        OnPropertyChanged(nameof(DiagnosticListSummary));
    }

    private async Task RefreshSettingsCoreAsync(CancellationToken cancellationToken)
    {
        appSettings = await appSettingsService.LoadAsync(cancellationToken).ConfigureAwait(true);
        ApplyAppSettings(appSettings);

        var paths = RequirePaths();
        var storage = await coordinator.GetStorageSummaryAsync(paths, cancellationToken).ConfigureAwait(true);
        SettingsRootPath = storage.LibraryRoot;
        SettingsOriginalsPath = storage.OriginalsPath;
        SettingsDatabasePath = storage.DatabasePath;
        SettingsCachePath = storage.CachePath;
        SettingsThumbnailCachePath = storage.ThumbnailCachePath;
        SettingsSidecarsPath = storage.SidecarsPath;
        SettingsLogsPath = storage.LogsPath;
        SettingsTrashPath = storage.TrashPath;
        ApplySettingsStorage(paths, storage);
        // The library's size: the sum of what Settings → Storage lists (T51), so Home, the sidebar and Settings agree.
        DashboardLibrarySize = DesktopMetadataFormatter.FormatFileSize(LibraryTotalBytes(storage));

        var folders = await coordinator.GetLibraryFoldersAsync(paths, includeInactive: true, cancellationToken)
            .ConfigureAwait(true);
        LibraryFolders.Clear();
        // A removed folder simply goes from the list (T115): it used to stay as a row with nothing to press.
        foreach (var folder in folders.Where(folder => folder.IsActive))
        {
            // T126: each row with its items, by the same count as All photos.
            var items = folder.Kind == LibraryFolderKind.InternalOriginals
                ? (int?)null
                : (await coordinator.CountFolderAsync(paths, folder.Id, cancellationToken).ConfigureAwait(true)).ItemsInFeed;
            var row = new LibraryFolderRowViewModel(folder, paths.Root, items);
            if (removingFolder is { } removing && removing.Id == folder.Id)
            {
                // T172: read again while it is being removed: the row keeps saying so.
                row.BeginRemoving(removing.Text, removing.Fraction);
            }

            LibraryFolders.Add(row);
        }

        RaiseLibraryHealthCards();
        // T185: each folder is looked for now, off the window's thread, while the rest is read.
        var folderLook = LookForLibraryFoldersAsync(LibraryFolders.ToList());

        // T174: the card's free space is the drive new photos go to (read off the UI thread).
        photosDriveFolder = PhotosFolderOf(folders, paths.Root);
        await RefreshPhotosDriveAsync().ConfigureAwait(true);

        ApplyImportFolder(folders);
        var defaultDestination = folders.FirstOrDefault(folder => folder.IsActive && folder.IsDefaultImportDestination);
        if (defaultDestination is not null && string.IsNullOrWhiteSpace(IPhoneDestinationFolderPath))
        {
            IPhoneDestinationFolderPath = LibraryFolderService.ImportFolderPath(paths, defaultDestination);
        }

        var status = await coordinator.GetBackupStatusAsync(paths, cancellationToken).ConfigureAwait(true);
        BackupLastBackup = status.LastBackupAtUtc is null
            ? Strings.Library_NoBackupYet
            : DesktopMetadataFormatter.FormatDayAndTime(status.LastBackupAtUtc.Value, DateTimeOffset.Now);
        // Only when there is something to do; a recent backup needs no line of its own.
        BackupRecommendation = !status.BackupRecommended ? ""
            : status.LastBackupAtUtc is null ? Strings.Library_BackupBeforeRelying
            : Strings.Library_BackupOlderThanWeek;
        BackupRecommended = status.BackupRecommended;
        BackupCount = status.BackupCount;
        SetLastCatalogBackup(status.LastBackupAtUtc);

        var backups = await coordinator.ListDatabaseBackupsAsync(paths, cancellationToken).ConfigureAwait(true);
        DatabaseBackups.Clear();
        foreach (var backup in backups)
        {
            DatabaseBackups.Add(new DatabaseBackupRowViewModel(backup));
        }

        await folderLook.ConfigureAwait(true);
    }

    private void ApplyIPhoneDetectionResult(IPhoneDetectionResult result)
    {
        IPhoneDevices.Clear();
        foreach (var device in result.Devices)
        {
            IPhoneDevices.Add(new IPhoneDeviceRowViewModel(device));
        }

        IPhoneDeviceCount = result.DeviceCount;
        IPhoneAccessibleCount = result.AccessibleCount;
        OnPropertyChanged(nameof(CanScanIPhone));
        IPhoneDetectionTime = DesktopMetadataFormatter.FormatDate(result.DetectedAtUtc);
        if (result.DeviceCount == 0)
        {
            IPhoneDetectionStatus = "No iPhone detected";
            IPhoneDetectionRecommendation = IPhoneDeviceStatusMessages.NoDeviceAction;
            IPhoneDetectionSummary = IPhoneDeviceStatusMessages.NoDeviceMessage;
            return;
        }

        IPhoneDetectionStatus = result.AccessibleCount > 0
            ? "Accessible"
            : result.Devices[0].AccessStatus.ToString();
        IPhoneDetectionRecommendation = result.Devices[0].RecommendedAction;
        IPhoneDetectionSummary =
            $"Detected {result.DeviceCount} device(s), {result.AccessibleCount} accessible. {result.Devices[0].UserMessage}";
    }

    private void ApplyIPhoneWpdDiagnosticsResult(WpdDiagnosticDumpResult result)
    {
        if (!string.IsNullOrWhiteSpace(result.WarningCode))
        {
            IPhoneBackendStatus = $"Backend: WPD diagnostics warning - {result.WarningCode}.";
            IPhoneWpdDiagnosticsSummary = result.WarningMessage
                ?? "WPD diagnostics could not enumerate iPhone devices.";
            return;
        }

        if (result.Devices.Count == 0)
        {
            IPhoneBackendStatus = "Backend: WPD did not expose an iPhone media device.";
            IPhoneWpdDiagnosticsSummary = "No iPhone WPD device was found. Connect via USB, unlock the iPhone, tap Trust This Computer, and confirm Windows can browse it under This PC.";
            return;
        }

        var first = result.Devices[0];
        var warning = string.IsNullOrWhiteSpace(first.WarningCode)
            ? ""
            : $" Warning: {first.WarningCode} - {first.WarningMessage}";
        IPhoneBackendStatus = first.MediaObjectCount > 0
            ? $"Backend: WPD exposed {first.MediaObjectCount} media object(s) on {first.DisplayName}."
            : $"Backend: WPD sees {first.DisplayName}, but no readable media objects were exposed.";
        IPhoneWpdDiagnosticsSummary =
            $"{first.DisplayName}: objects {first.ObjectCount}, root children {first.RootChildCount}, DCIM objects {first.DcimObjectCount}, media {first.MediaObjectCount}. Device hash {first.StableHashShort}.{warning}";
    }

    private async Task ApplyIPhoneScanResultAsync(IPhoneMediaScanResult result, CancellationToken cancellationToken)
    {
        if (result.Device is { AccessStatus: IPhoneDeviceAccessStatus.Locked or IPhoneDeviceAccessStatus.NotTrusted } refused
            && IPhoneDevices.Count > 0)
        {
            // The scan found the iPhone locked or not trusted: the device line says so instead of "Ready" (T58).
            IPhoneDevices[0] = new IPhoneDeviceRowViewModel(refused);
            OnPropertyChanged(nameof(IPhoneDeviceStatusText));
            OnPropertyChanged(nameof(IsIPhoneDeviceReady));
        }

        var canRetainSession = result.ScanStatus is IPhoneMediaScanStatuses.Completed or IPhoneMediaScanStatuses.Partial;
        var persisted = new Dictionary<string, ImportSessionItem>(StringComparer.Ordinal);
        if (canRetainSession && !string.IsNullOrWhiteSpace(result.ImportSessionId))
        {
            var paths = RequirePaths();
            persisted = (await coordinator.GetIPhoneScanItemsAsync(paths, result.ImportSessionId, cancellationToken).ConfigureAwait(true))
                .ToDictionary(item => item.Id, StringComparer.Ordinal);
        }

        var rows = (canRetainSession ? result.Candidates : [])
            .Select(candidate => persisted.TryGetValue(candidate.CandidateId, out var item)
                ? new IPhoneMediaCandidateRowViewModel(candidate, item.IsSelected, item.Status)
                : new IPhoneMediaCandidateRowViewModel(candidate))
            .ToArray();
        IPhoneMediaCandidates = new ObservableCollection<IPhoneMediaCandidateRowViewModel>(rows);
        PairIPhoneLivePhotos();
        ReplaceIPhoneMediaCandidates(IPhoneMediaCandidates);
        IPhoneThumbnails.Begin(canRetainSession ? result.ImportSessionId : null);

        IPhoneScanTotalFound = result.TotalFound;
        IPhoneScanNewCount = result.NewCount;
        IPhoneScanLikelyExistingCount = result.LikelyExistingCount;
        IPhoneScanUnknownCount = result.UnknownCount;
        IPhoneScanUnsupportedCount = result.UnsupportedCount;
        IPhoneScanInaccessibleCount = result.InaccessibleCount;
        IPhoneScanErrorCount = result.ErrorCount;
        IPhoneScanImportSessionId = !canRetainSession || string.IsNullOrWhiteSpace(result.ImportSessionId)
            ? ""
            : result.ImportSessionId;
        IPhoneScanResultStatus = result.ScanStatus;
        IPhoneScanTerminationReason = result.TerminationReason;
        IPhonePartialImportAcknowledged = false;
        IPhoneSelectedCount = CountSelectedIPhoneItems();
        var warningSummary = result.Warnings.Count > 0
            ? $" {result.Warnings[0].Message} {result.Warnings[0].RecommendedAction}"
            : "";
        IPhoneScanMessage = string.IsNullOrWhiteSpace(result.UserMessage)
            ? warningSummary.Trim()
            : $"{result.UserMessage}{warningSummary}";
        IPhoneScanSummary = result.TotalFound == 0
            ? "No importable iPhone media candidates were planned. No files were copied. Unlock the iPhone and tap Trust This Computer if Windows did not expose DCIM media."
            : $"Found {result.TotalFound}; new {result.NewCount}; likely existing {result.LikelyExistingCount}; unknown {result.UnknownCount}; unsupported {result.UnsupportedCount}; inaccessible {result.InaccessibleCount}. Status: {result.ScanStatus}; backend: {result.BackendName}.";
        IPhoneBackendStatus = result.TotalFound > 0
            ? $"Backend: {result.BackendName}; status {result.ScanStatus}; termination {result.TerminationReason}; fresh scan {result.IsFreshScan}; objects {result.ObjectsVisited?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}; folders {result.FoldersVisited?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}; limit {(result.TraversalLimit is null ? "none" : result.TraversalLimit.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))}. {FormatScanProvenance(result.Provenance)}"
            : result.Warnings.Any(warning => warning.Code.StartsWith("IPhoneWpd", StringComparison.Ordinal))
                ? $"Backend: {result.BackendName}; status {result.ScanStatus}; media not accessible - {result.Warnings[0].Code}."
                : $"Backend: {result.BackendName}; status {result.ScanStatus}; fresh scan {result.IsFreshScan}.";
        RaiseCommandState();
    }

    private static string FormatScanProvenance(IPhoneScanProvenance? provenance)
        => provenance is null
            ? "Provenance unavailable (legacy scan)."
            : $"Helper {System.IO.Path.GetFileName(provenance.HelperExecutablePath)} build {provenance.BuildVersion}; invocation {provenance.ParentProcessType}/{provenance.RequestSource}; enumerated {provenance.CandidatesEnumerated}; persisted {provenance.CandidatesPersisted}; DB {provenance.DbCandidateRowCount}; hydrated {provenance.CandidatesHydratedByDesktop}; visible {provenance.CandidatesVisibleInDesktop}.";

    private void InvalidateCurrentIPhoneScanState()
    {
        // Ticks not saved yet belong to the scan that is going away.
        iphoneSelectionToSave.Clear();
        IPhoneScanImportSessionId = "";
        iphoneThumbnails?.Begin(null);
        ReplaceIPhoneMediaCandidates([]);
        IPhoneSelectionPreset = IPhoneSelectionPresets.Manual;
        HasIPhoneImportCompleted = false;
        IPhoneSelectedCount = 0;
        IPhoneScanTotalFound = 0;
        IPhoneScanNewCount = 0;
        IPhoneScanUnknownCount = 0;
        IPhoneScanLikelyExistingCount = 0;
        IPhoneScanUnsupportedCount = 0;
        IPhoneScanInaccessibleCount = 0;
        IPhoneScanErrorCount = 0;
        IPhoneScanResultStatus = IPhoneMediaScanStatuses.Failed;
        IPhoneScanTerminationReason = IPhoneScanTerminationReasons.UnknownFailure;
        IPhonePartialImportAcknowledged = false;
    }

    private void ReplaceIPhoneMediaCandidates(IEnumerable<IPhoneMediaCandidateRowViewModel> rows)
    {
        IPhoneMediaCandidates = new ObservableCollection<IPhoneMediaCandidateRowViewModel>(rows);
        OnPropertyChanged(nameof(IPhoneMediaCandidates));
        OnPropertyChanged(nameof(IPhoneSelectedSizeDisplay));
        RefreshIPhoneCounts();
        RaiseIPhonePresentationState();
    }

    private async Task UpdateIPhoneScanProgressAsync(DateTimeOffset startedAtUtc, CancellationToken cancellationToken)
    {
        iphoneScanStartedAt = startedAtUtc;
        while (!cancellationToken.IsCancellationRequested)
        {
            IPhoneScanProgressText = $"Scanning iPhone read-only... elapsed {FormatElapsed(DateTimeOffset.UtcNow - startedAtUtc)}. Large libraries can take several minutes.";
            ShowIPhoneScanningTitle();
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// "Found 1,234…" while an iPhone scan runs (T64): media files found so far, as the scan reports them. Each report
    /// is also news from the scan, so it is not taken for a scan that stopped answering. Design capture calls it too.
    /// </summary>
    internal void ReportIPhoneScanFound(int found)
    {
        iphoneScanFound = Math.Max(iphoneScanFound, found);
        iphoneScanActivityAt = DateTimeOffset.UtcNow;
        ShowIPhoneScanningTitle();
    }

    private void ShowIPhoneScanningTitle()
    {
        var elapsed = FormatElapsed(DateTimeOffset.UtcNow - iphoneScanStartedAt);
        if (iphoneCheckProgress is { Phase: IPhoneRememberingScanner.PhaseReading, FoldersTotal: > 0 } reading)
        {
            // Folder by folder, newest first (T73b): "Reading your iPhone… 3 of 118 folders · Found 1,234 · 0:42".
            var found = Math.Max(iphoneScanFound, reading.FilesKnown);
            IPhoneScanningTitle = $"Reading your iPhone… {reading.FoldersRead:N0} of {reading.FoldersTotal:N0} {IPhoneFolderUnit(reading.FoldersTotal)}"
                                  + (found > 0 ? $" · Found {found:N0}" : "") + $" · {elapsed}";
            return;
        }

        IPhoneScanningTitle = iphoneScanFound > 0
            ? $"Looking at your iPhone… Found {iphoneScanFound:N0} · {elapsed}"
            : $"Looking at your iPhone… {elapsed}";
    }

    private static string FormatElapsed(TimeSpan elapsed)
        => elapsed.TotalHours >= 1
            ? elapsed.ToString(@"h\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture)
            : elapsed.ToString(@"m\:ss", System.Globalization.CultureInfo.InvariantCulture);

    private void RaiseIPhonePresentationState()
    {
        RaiseIPhoneImportState();
        RaiseIPhoneCheckState();
    }

    private static string FormatOptionalBytes(long? bytes)
        => bytes is null ? "Missing" : DesktopMetadataFormatter.FormatFileSize(bytes.Value);

    /// <summary>Like RunGuardedAsync, without the busy state: for quick interactions such as clicking a photo.</summary>
    private async Task RunQuietlyAsync(Func<Task> action, string failurePrefix)
    {
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ShowError(DescribeFailure(failurePrefix, ex), ex);
        }
    }

    private int busyDepth;

    private void EnterBusy()
    {
        busyDepth++;
        IsBusy = true;
    }

    private void LeaveBusy()
    {
        busyDepth = Math.Max(0, busyDepth - 1);
        IsBusy = busyDepth > 0;
    }

    internal async Task RunGuardedAsync(Func<Task> action, string failurePrefix)
    {
        try
        {
            DismissErrorNotice();
            EnterBusy();
            await action().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // The bar says what failed; the exception's own text goes to the diagnostics log (T51).
            ShowError(DescribeFailure(failurePrefix, ex), ex);
        }
        finally
        {
            LeaveBusy();
        }
    }

    private static void ObserveBackgroundFault(Task task)
    {
        _ = task.ContinueWith(
            completedTask =>
            {
                // T110: a background refresh that failed is not shown, but it is in the work log.
                PearlLog.Warning("background", "A background task failed.", completedTask.Exception?.GetBaseException());
            },
            TaskContinuationOptions.OnlyOnFaulted);
    }

    private LibraryPaths RequirePaths()
        => currentPaths ?? throw new InvalidOperationException("Open a local library first.");

    private void RaiseCommandState()
    {
        RaiseLibraryLifecycleCommands();
        RaiseTrashActions();
        RaiseAlbumFlowCommands();
        foreach (var command in new[]
                 {
                     OpenLibraryCommand,
                     RefreshCommand,
                     ApplyFiltersCommand,
                     ClearFiltersCommand,
                     LoadMoreAssetsCommand,
                     ChooseImportFolderCommand,
                     ChooseIPhoneDestinationFolderCommand,
                     ScanImportFolderPreviewCommand,
                     ImportFolderCommand,
                     RefreshIPhoneDevicesCommand,
                     RefreshIPhoneWpdDiagnosticsCommand,
                     ScanIPhoneCommand,
                     RecheckIPhoneFromScratchCommand,
                     CancelIPhoneScanCommand,
                     ImportIPhoneCommand,
                     ClearIPhoneSelectionCommand,
                     AcknowledgePartialIPhoneScanCommand,
                     RunJobsCommand,
                     RetryFailedJobsCommand,
                     MoveSelectedToTrashCommand,
                     ToggleSelectedFavoriteCommand,
                     OpenSelectedInExplorerCommand,
                     ExportSelectedAssetCommand,
                     AddSelectedToAlbumCommand,
                     RefreshSelectedMetadataCommand,
                     RefreshAlbumsCommand,
                     RefreshTrashCommand,
                     LoadMoreTrashCommand,
                     RestoreTrashItemCommand,
                     PermanentlyDeleteTrashItemCommand,
                     RefreshDiagnosticsCommand,
                     ExportDiagnosticsCommand,
                     BackupDatabaseCommand,
                     ExportManifestCommand,
                     OnboardingContinueCommand,
                     AddLibraryFolderCommand,
                     AddFolderInPlaceCommand,
                     RemoveLibraryFolderCommand,
                     SetDefaultLibraryFolderCommand,
                     OpenSelectedViewerCommand
                 }.OfType<AsyncRelayCommand>())
        {
            command.RaiseCanExecuteChanged();
        }

        if (SelectAssetCommand is RelayCommand selectAssetCommand)
        {
            selectAssetCommand.RaiseCanExecuteChanged();
        }

        if (OpenViewerCommand is RelayCommand openViewerCommand)
        {
            openViewerCommand.RaiseCanExecuteChanged();
        }

        if (NavigateCommand is RelayCommand navigateCommand)
        {
            navigateCommand.RaiseCanExecuteChanged();
        }

        RaiseFolderImportState();
        RaiseSettingsCommands();
        RaiseLazyCommands();

        if (SetLibraryDisplayModeCommand is RelayCommand setLibraryDisplayModeCommand)
        {
            setLibraryDisplayModeCommand.RaiseCanExecuteChanged();
        }

        if (ClearImportFolderCommand is RelayCommand clearImportFolderCommand)
        {
            clearImportFolderCommand.RaiseCanExecuteChanged();
        }

        if (ToggleAssetFavoriteCommand is RelayCommand toggleAssetFavoriteCommand)
        {
            toggleAssetFavoriteCommand.RaiseCanExecuteChanged();
        }

        if (OpenAlbumCommand is RelayCommand openAlbumCommand)
        {
            openAlbumCommand.RaiseCanExecuteChanged();
        }

        if (BackToAlbumsCommand is RelayCommand backToAlbumsCommand)
        {
            backToAlbumsCommand.RaiseCanExecuteChanged();
        }

        if (OnboardingBackCommand is RelayCommand onboardingBackCommand)
        {
            onboardingBackCommand.RaiseCanExecuteChanged();
        }

        if (CancelIPhoneScanCommand is RelayCommand cancelIPhoneScanCommand)
        {
            cancelIPhoneScanCommand.RaiseCanExecuteChanged();
        }

        RaiseIPhonePickerCommandState();

        if (ClearAssetSelectionCommand is RelayCommand clearAssetSelectionCommand)
        {
            clearAssetSelectionCommand.RaiseCanExecuteChanged();
        }

        if (SelectAllVisibleAssetsCommand is RelayCommand selectAllVisibleAssetsCommand)
        {
            selectAllVisibleAssetsCommand.RaiseCanExecuteChanged();
        }

        RaiseAlbumCommandState();
        RaiseContextCommandState();
    }

    private void RaiseContextCommandState()
    {
        foreach (var command in new[]
                 {
                     OpenContextAssetCommand,
                     ShowContextAssetInFolderCommand,
                     CopyContextAssetFileCommand,
                     CopyContextAssetPathCommand,
                     SelectContextAssetCommand
                 }.OfType<RelayCommand>())
        {
            command.RaiseCanExecuteChanged();
        }
    }
}
