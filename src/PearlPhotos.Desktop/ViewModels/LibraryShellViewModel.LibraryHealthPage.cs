using System.Globalization;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// The Library Health page (T27, formerly Diagnostics): one question, "Is my library OK?". The status of the latest check
/// (<see cref="LibraryHealth"/>), three cards (library folders, catalog backups, background work — which replaces the
/// Jobs page), the storage line, every check as a row, and "For support" (the report, the deep check, the manifest, the
/// event log, performance counters) folded away. The page reads itself again whenever it opens and follows the model.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    private DateTimeOffset? lastCatalogBackupAtUtc;
    private bool isBackgroundDetailsVisible;
    private ICommand? exportDiagnosticReportCommand;
    private ICommand? openDiagnosticReportFolderCommand;
    private ICommand? openLogsFolderCommand;
    private IProblemReportService? problemReports;
    private ICommand? toggleBackgroundDetailsCommand;
    private ICommand? manageLibraryFoldersFromHealthCommand;

    /// <summary>The page's refresh when it opened (folders, backups, storage, the event log): awaited by tests.</summary>
    public Task LibraryHealthPageLoad { get; private set; } = Task.CompletedTask;

    // Status ----------------------------------------------------------------------------------------------------

    public bool IsHealthNotChecked => LibraryHealth.State == LibraryHealthState.NotChecked;

    public bool IsHealthChecking => LibraryHealth.State == LibraryHealthState.Checking;

    public bool IsHealthHealthy => LibraryHealth.State == LibraryHealthState.Healthy;

    public bool IsHealthNeedsAttention => LibraryHealth.State == LibraryHealthState.NeedsAttention;

    public bool IsHealthProblem => LibraryHealth.State == LibraryHealthState.Problem;

    /// <summary>The sidebar's dot: only when something needs the person (Needs attention, Problem).</summary>
    public bool IsLibraryHealthAlert => IsHealthNeedsAttention || IsHealthProblem || HasBackupPlaceLongAway;

    /// <summary>The status's first line: the state in a word or two; while a check runs, the only line (T53).</summary>
    public string HealthStatusTitle => LibraryHealth.State switch
    {
        LibraryHealthState.NotChecked => Strings.Health_OverallNotChecked,
        LibraryHealthState.Checking => Strings.Health_Checking,
        LibraryHealthState.Healthy => Strings.Health_StateHealthy,
        LibraryHealthState.NeedsAttention => Strings.Health_StateNeedsAttention,
        _ => Strings.Health_StateProblem
    };

    /// <summary>The status's second line: what it means, and for a problem what to do.</summary>
    public string HealthStatusSentence => LibraryHealth.State switch
    {
        LibraryHealthState.NotChecked => Strings.Health_NotCheckedSentence,
        LibraryHealthState.Checking => LibraryHealth.Headline,
        LibraryHealthState.Healthy => Strings.Health_HealthySentence,
        LibraryHealthState.NeedsAttention => LibraryHealth.Headline,
        _ => FirstAreaSentence(HealthAreaState.Problem) ?? LibraryHealth.Headline
    };

    /// <summary>"Checked today 14:02", "Never checked".</summary>
    public string HealthStatusWhen => LibraryHealth.LastCheckedText(DateTimeOffset.UtcNow);

    /// <summary>The status's sentence and time: hidden while a check runs (one line then, "Checking your library…").</summary>
    public bool IsHealthStatusDetailVisible => !IsHealthChecking;

    /// <summary>"Fix 2 issues": the number of amber rows the safe fixes repair, as in the status sentence (T53).</summary>
    public string FixIssuesLabel => PearlText.Plural(Strings.Health_FixIssues, LibraryHealth.FixableIssueCount);

    // The cards and the rows come from one status (T53): a card is amber when its row is, and says what its row says.

    private static bool NeedsLook(LibraryHealthArea? area) => area?.State is HealthAreaState.NeedsAttention or HealthAreaState.Problem;

    private LibraryHealthArea? HealthArea(string key) => LibraryHealth.Area(key);

    private HealthCategoryResult? HealthCategory(string key) => LibraryHealth.Report?.Category(key);

    // Library folders card ---------------------------------------------------------------------------------------

    private IReadOnlyList<LibraryFolderRowViewModel> UserFolders
        => LibraryFolders.Where(folder => folder.IsActive && !folder.IsPearlOriginals).ToList();

    public string HealthFoldersTitle
    {
        get
        {
            var folders = UserFolders;
            var unavailable = folders.Where(folder => folder.IsUnavailable).ToList();
            if (unavailable.Count > 0)
            {
                return PearlText.Format(Strings.Health_FoldersCardUnavailable, unavailable.Count, string.Join(", ", unavailable.Select(folder => folder.SettingsName)));
            }

            if (NeedsLook(HealthArea(LibraryHealthReportService.FoldersKey)) && HealthCategory(LibraryHealthReportService.FoldersKey) is { } category)
            {
                var away = category.Count(HealthFacts.Unavailable);
                var missing = category.Count(HealthFacts.Missing);
                var back = category.Count(HealthFacts.ReachableAgain);
                return away > 0 ? PearlText.Format(Strings.Health_FoldersCardUnavailable, away, string.Join(", ", category.Names))
                    : missing > 0 ? PearlText.Plural(Strings.Health_FoldersCardFilesMissing, missing)
                    : back > 0 ? PearlText.Plural(Strings.Health_FoldersCardBack, back)
                    : Strings.Health_FoldersCardNeedsLook;
            }

            if (folders.Count == 0)
            {
                return Strings.Health_FoldersCardNone;
            }

            return folders.Count == 1 ? Strings.Health_FoldersCardOneFound : PearlText.Format(Strings.Health_FoldersCardAllFound, folders.Count);
        }
    }

    public string HealthFoldersSentence
    {
        get
        {
            var folders = UserFolders;
            if (folders.Any(folder => folder.IsUnavailable))
            {
                return Strings.Health_FoldersCardUnavailableSentence;
            }

            if (HealthArea(LibraryHealthReportService.FoldersKey) is { } area && NeedsLook(area))
            {
                return HealthCategory(LibraryHealthReportService.FoldersKey)?.Count(HealthFacts.Missing) > 0
                    ? Strings.Health_FoldersCardMissingSentence
                    : area.Sentence;
            }

            return folders.Count == 0
                ? Strings.Health_FoldersCardNoneSentence
                : Strings.Health_FoldersCardOkSentence;
        }
    }

    public bool HasUnavailableFolders => UserFolders.Any(folder => folder.IsUnavailable);

    /// <summary>The card is amber when a folder can't be reached now, or when its row (Library folders) is amber.</summary>
    public bool IsHealthFoldersAttention => HasUnavailableFolders || NeedsLook(HealthArea(LibraryHealthReportService.FoldersKey));

    /// <summary>Manage folders: Settings → Library.</summary>
    public ICommand ManageLibraryFoldersFromHealthCommand
        => manageLibraryFoldersFromHealthCommand ??= new RelayCommand(_ =>
        {
            NavigateToPage(SettingsPage);
            SettingsSection = SettingsLibrarySection;
        });

    // Catalog backups card ---------------------------------------------------------------------------------------

    public bool HasCatalogBackup => lastCatalogBackupAtUtc is not null;

    public bool HasNoCatalogBackup => !HasCatalogBackup;

    public string HealthBackupsTitle => lastCatalogBackupAtUtc is { } at
        ? PearlText.Format(Strings.Health_BackupLast, LibraryHealthText.When(at, DateTimeOffset.UtcNow))
        : Strings.Health_BackupsCardNone;

    public string HealthBackupsSentence
    {
        get
        {
            var parts = new List<string>();
            if (LastAutomaticBackupFailed)
            {
                parts.Add(Strings.Health_BackupsCardAutomaticFailed);
            }

            if (lastCatalogBackupAtUtc is null)
            {
                if (IsBackupsRowCalm)
                {
                    parts.Add(Strings.Health_BackupsCardFirstToCome);
                }

                parts.Add(Strings.Health_BackupsCardWhatItKeeps);
                return string.Join(" ", parts);
            }

            // What the Catalog backups row found, while no newer backup has been made since.
            if (IsBackupsRowCurrent && HealthCategory(LibraryHealthReportService.BackupsKey) is { } category)
            {
                if (category.Count(HealthFacts.Invalid) > 0)
                {
                    parts.Add(Strings.Health_BackupsCardNotVerified);
                }
                else if (category.Count(HealthFacts.Stale) > 0)
                {
                    parts.Add(Strings.Health_BackupTimeForNew);
                }

                var temps = category.Count(HealthFacts.TemporaryFiles);
                if (temps > 0)
                {
                    parts.Add(PearlText.Plural(Strings.Health_UnfinishedBackupFilesRemovable, temps));
                }
            }

            parts.Add(PearlText.Plural(Strings.Health_BackupsCardKept, BackupCount));
            return string.Join(" ", parts);
        }
    }

    /// <summary>The latest check knows the backups as they are: no backup was made after it.</summary>
    private bool IsBackupsRowCurrent
        => LibraryHealth.Report is { } report && !(lastCatalogBackupAtUtc is { } at && at > report.CheckedAtUtc);

    /// <summary>Amber with no backup, or when the Catalog backups row is amber and still current.</summary>
    public bool IsHealthBackupsAttention
        => (HasNoCatalogBackup && !IsBackupsRowCalm) || (IsBackupsRowCurrent && NeedsLook(HealthArea(LibraryHealthReportService.BackupsKey)));

    /// <summary>The status found nothing to do about backups: with none yet, the first is still to come (the status decides, T82).</summary>
    private bool IsBackupsRowCalm => HealthArea(LibraryHealthReportService.BackupsKey)?.State == HealthAreaState.Healthy;

    /// <summary>The latest check found an automatic backup (when Pearl closed) that did not finish, and none since.</summary>
    private bool LastAutomaticBackupFailed
        => LibraryHealth.Report?.Category(LibraryHealthReportService.BackupsKey)?.Count(HealthFacts.AutomaticFailed) > 0;

    // Background work card (the Jobs page's place) -------------------------------------------------------------

    private BackgroundWorkCounts Work => LibraryHealth.Background;

    public bool IsBackgroundWorking => Work.IsWorking;

    public bool HasBackgroundFailures => Work.Failed > 0;

    /// <summary>The Thumbnails row found thumbnails to make again (the card must not say "All done" beside it).</summary>
    private bool HasThumbnailsToRemake
        => NeedsLook(HealthArea(LibraryHealthReportService.CacheKey)) && HealthCategory(LibraryHealthReportService.CacheKey)?.Count(HealthFacts.Remake) > 0;

    /// <summary>The Background work row is amber for something other than items left out (tasks to restart, details to read).</summary>
    private bool HasBackgroundToLookAt => NeedsLook(HealthArea(LibraryHealthReportService.BackgroundKey)) && Work.Failed == 0 && !HasThumbnailsToRemake;

    /// <summary>
    /// Amber exactly when its own row (Background work) is: one model for the card and the row (T56). Thumbnails the
    /// Thumbnails row found missing are named on the card (never "All done" beside them), without its colour.
    /// </summary>
    public bool IsHealthBackgroundAttention => Work.Failed > 0 || NeedsLook(HealthArea(LibraryHealthReportService.BackgroundKey));

    /// <summary>"1 240 of 1 300": only while the work runs (done, the counts would read as unfinished beside "make again").</summary>
    public bool ShowHealthThumbnailsCount => Work.IsWorking && HasThumbnailsInLibrary;

    public bool ShowHealthDetailsCount => Work.IsWorking && HasPhotoDetailsInLibrary;

    public bool IsBackgroundAllDone => !Work.IsWorking && !IsHealthBackgroundAttention;

    public bool HasThumbnailsInLibrary => Work.ThumbnailsTotal > 0;

    public bool HasPhotoDetailsInLibrary => Work.DetailsTotal > 0;

    /// <summary>Thumbnails no longer waiting, of all: the same count as the Background work row (T53).</summary>
    public string HealthThumbnailsText => PearlText.Format(Strings.Health_CountOf, Work.ThumbnailsProcessed, Work.ThumbnailsTotal);

    public string HealthDetailsText => PearlText.Format(Strings.Health_CountOf, Work.DetailsRead, Work.DetailsTotal);

    public string HealthFailuresText => PearlText.Plural(Strings.Health_FailuresCard, Work.Failed);

    /// <summary>T185: items left out only because their folder can't be reached now, said apart from damaged files.</summary>
    public bool HasItemsInUnavailableFolders => Work.InUnavailableFolders > 0;

    public string HealthUnavailableItemsText => PearlText.Plural(Strings.Health_UnavailableItemsCard, Work.InUnavailableFolders);

    public string HealthBackgroundTitle => Work.IsWorking ? Strings.Health_BackgroundCardWorking
        : Work.Failed > 0 ? Strings.Health_BackgroundCardLeftOut
        : HasThumbnailsToRemake ? Strings.Health_BackgroundCardThumbnails
        : HasBackgroundToLookAt ? Strings.Health_BackgroundCardToFinish
        : Strings.Health_BackgroundCardAllDone;

    /// <summary>Why the card is amber when nothing was left out: what its row says, in a line.</summary>
    public string HealthBackgroundSentence => Work.IsWorking || Work.Failed > 0 ? ""
        : HasThumbnailsToRemake ? PearlText.Format(Strings.Health_FixMakesThemAgain, FixIssuesLabel)
        : HasBackgroundToLookAt ? HealthArea(LibraryHealthReportService.BackgroundKey)!.Sentence
        : "";

    public bool HasHealthBackgroundSentence => HealthBackgroundSentence.Length > 0;

    /// <summary>Thumbnails and photo details no longer waiting, of all there are to do (0..1).</summary>
    public double HealthBackgroundProgress
    {
        get
        {
            var total = Work.ThumbnailsTotal + Work.DetailsTotal;
            return total == 0 ? 1 : Math.Clamp((Work.ThumbnailsProcessed + Work.DetailsRead) / (double)total, 0, 1);
        }
    }

    /// <summary>Why items could not be processed (the counts are on the card already, so they are not repeated here).</summary>
    public string HealthBackgroundDetails
    {
        get
        {
            var lines = new List<string>(LibraryHealth.Area(LibraryHealthReportService.BackgroundKey)?.Details ?? []);
            if (Work.JobsFailed > 0)
            {
                lines.Add(PearlText.Plural(Strings.Health_BackgroundTasksFailed, Work.JobsFailed));
            }

            if (lines.Count == 0)
            {
                lines.Add(Strings.Health_FailuresExample);
            }

            return string.Join(Environment.NewLine, lines.Distinct());
        }
    }

    public bool IsBackgroundDetailsVisible
    {
        get => isBackgroundDetailsVisible;
        private set
        {
            if (SetProperty(ref isBackgroundDetailsVisible, value))
            {
                OnPropertyChanged(nameof(BackgroundDetailsToggleText));
            }
        }
    }

    public string BackgroundDetailsToggleText => IsBackgroundDetailsVisible ? Strings.Health_HideDetails : Strings.Health_Details;

    public ICommand ToggleBackgroundDetailsCommand
        => toggleBackgroundDetailsCommand ??= new RelayCommand(_ => IsBackgroundDetailsVisible = !IsBackgroundDetailsVisible);

    // Storage ---------------------------------------------------------------------------------------------------

    public string HealthStorageLine
        => PearlText.Format(Strings.Health_StorageLine, StorageCatalogText, StorageThumbnailsText, StorageFreeSpaceText, StorageFreeSpaceDetail).TrimEnd();

    // For support -----------------------------------------------------------------------------------------------

    public bool HasDiagnosticReport => !string.IsNullOrWhiteSpace(DiagnosticExportPath);

    public string DiagnosticReportSaved => HasDiagnosticReport ? PearlText.Format(Strings.Diagnostics_ReportSavedShort, System.IO.Path.GetFileName(DiagnosticExportPath)) : "";

    /// <summary>Export diagnostic report…: shows what goes in first (folder paths only when ticked), then saves.</summary>
    public ICommand ExportDiagnosticReportCommand
        => exportDiagnosticReportCommand ??= new AsyncRelayCommand(ExportDiagnosticReportAsync, () => HasLibrary && !IsBusy);

    public ICommand OpenDiagnosticReportFolderCommand
        => openDiagnosticReportFolderCommand ??= new RelayCommand(_ =>
        {
            if (HasDiagnosticReport)
            {
                OpenFolderSafely(System.IO.Path.GetDirectoryName(DiagnosticExportPath));
            }
        }, () => HasLibrary);

    /// <summary>Open logs folder (T110): where the work log is now (the library's Logs, or LOCALAPPDATA without one).</summary>
    public ICommand OpenLogsFolderCommand
        => openLogsFolderCommand ??= new RelayCommand(_ =>
        {
            PearlLog.Flush();
            var folder = PearlLog.Folder;
            try
            {
                System.IO.Directory.CreateDirectory(folder);
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                // Opening says why if it is not there.
            }

            OpenFolderSafely(folder);
        });

    /// <summary>
    /// Report a problem (T110 for T112): the note goes to the work log; BuildReportAsync gathers one zip and returns its
    /// path. The diagnostic report inside is the one Export diagnostic report… makes, after the same preview.
    /// </summary>
    public IProblemReportService ProblemReports
    {
        get => problemReports ??= new ProblemReportService(() => currentPaths, PrepareDiagnosticReportForProblemAsync);
        set => problemReports = value;
    }

    /// <summary>The usual preview of a diagnostic report; saved when the person agrees, otherwise none (null).</summary>
    private async Task<string?> PrepareDiagnosticReportForProblemAsync(CancellationToken cancellationToken)
    {
        if (currentPaths is not { } paths)
        {
            return null;
        }

        var dialog = new DiagnosticExportDialogViewModel();
        if (!diagnosticExportDialogService.Confirm(dialog))
        {
            return null;
        }

        return await coordinator.ExportDiagnosticsAsync(paths, dialog.IncludeFolderPaths).ConfigureAwait(true);
    }

    public Task ExportDiagnosticReportAsync()
    {
        var dialog = new DiagnosticExportDialogViewModel();
        if (!diagnosticExportDialogService.Confirm(dialog))
        {
            StatusMessage = Strings.Diagnostics_ReportNotExported;
            return Task.CompletedTask;
        }

        return RunGuardedAsync(async () =>
        {
            var paths = RequirePaths();
            DiagnosticExportPath = await coordinator.ExportDiagnosticsAsync(paths, dialog.IncludeFolderPaths).ConfigureAwait(true);
            OnPropertyChanged(nameof(HasDiagnosticReport));
            OnPropertyChanged(nameof(DiagnosticReportSaved));
            ShowResult(PearlText.Format(Strings.Diagnostics_ReportSaved, DiagnosticExportPath));
            await RefreshDiagnosticsCoreAsync(CancellationToken.None).ConfigureAwait(true);
        }, Strings.Diagnostics_ExportFailed);
    }

    // Refresh -----------------------------------------------------------------------------------------------------

    /// <summary>Opening the page: folders, backups, storage and the event log are read again (no Refresh button).</summary>
    private void RefreshLibraryHealthPageOnOpen()
    {
        CheckLibraryHealthOnPageOpen();
        LibraryHealthPageLoad = RunQuietlyAsync(async () =>
        {
            await RefreshSettingsCoreAsync(CancellationToken.None).ConfigureAwait(true);
            await RefreshDiagnosticsCoreAsync(CancellationToken.None).ConfigureAwait(true);
        }, Strings.Health_PageFailed);
    }

    /// <summary>The status model or the page's data changed: the page's words follow.</summary>
    private void RaiseLibraryHealthPage()
    {
        foreach (var name in new[]
                 {
                     nameof(IsHealthNotChecked), nameof(IsHealthChecking), nameof(IsHealthHealthy), nameof(IsHealthNeedsAttention),
                     nameof(IsHealthProblem), nameof(IsLibraryHealthAlert), nameof(HealthStatusTitle), nameof(HealthStatusSentence),
                     nameof(HealthStatusWhen), nameof(IsBackgroundWorking), nameof(IsBackgroundAllDone), nameof(HasBackgroundFailures),
                     nameof(HasThumbnailsInLibrary), nameof(HasPhotoDetailsInLibrary), nameof(HealthThumbnailsText),
                     nameof(HealthDetailsText), nameof(HealthFailuresText), nameof(HealthBackgroundTitle),
                     nameof(HealthBackgroundProgress), nameof(HealthBackgroundDetails), nameof(IsHealthStatusDetailVisible),
                     nameof(FixIssuesLabel), nameof(IsHealthBackgroundAttention), nameof(HealthBackgroundSentence),
                     nameof(HasHealthBackgroundSentence), nameof(ShowHealthThumbnailsCount), nameof(ShowHealthDetailsCount),
                     nameof(HasItemsInUnavailableFolders), nameof(HealthUnavailableItemsText)
                 })
        {
            OnPropertyChanged(name);
        }

        // The cards follow the rows of the same status.
        RaiseLibraryHealthCards();
    }

    private void RaiseLibraryHealthCards()
    {
        foreach (var name in new[]
                 {
                     nameof(HealthFoldersTitle), nameof(HealthFoldersSentence), nameof(HasUnavailableFolders), nameof(IsHealthFoldersAttention),
                     nameof(HasCatalogBackup), nameof(HasNoCatalogBackup), nameof(HealthBackupsTitle), nameof(HealthBackupsSentence),
                     nameof(IsHealthBackupsAttention), nameof(HealthStorageLine)
                 })
        {
            OnPropertyChanged(name);
        }
    }

    private void SetLastCatalogBackup(DateTimeOffset? at)
    {
        lastCatalogBackupAtUtc = at;
        RaiseLibraryHealthCards();
    }

    private string? FirstAreaSentence(HealthAreaState state)
        => LibraryHealth.Areas.Concat(LibraryHealth.OtherChecks).FirstOrDefault(area => area.State == state)?.Sentence;

    // Samples (design capture, tests) -------------------------------------------------------------------------------

    internal void ShowLibraryHealthSample(LibraryHealthSnapshot snapshot) => ApplyLibraryHealth(snapshot);

    internal void ShowLibraryFoldersSample(IEnumerable<LibraryFolder> folders)
    {
        LibraryFolders.Clear();
        foreach (var folder in folders)
        {
            LibraryFolders.Add(new LibraryFolderRowViewModel(folder));
        }

        RaiseLibraryHealthCards();
    }

    internal void ShowCatalogBackupSample(DateTimeOffset? lastBackupAtUtc, int count)
    {
        BackupCount = count;
        SetLastCatalogBackup(lastBackupAtUtc);
    }
}

/// <summary>What a diagnostic report holds, shown before it is saved; folder paths only when the box is ticked.</summary>
public sealed class DiagnosticExportDialogViewModel : ObservableObject
{
    private bool includeFolderPaths;

    public string Title => Strings.Diagnostics_ExportTitle;

    public IReadOnlyList<string> Included { get; } =
    [
        Strings.Diagnostics_IncludedVersion,
        Strings.Diagnostics_IncludedCounts,
        Strings.Diagnostics_IncludedEvents,
        Strings.Diagnostics_IncludedFailedTasks
    ];

    public string NotIncluded => Strings.Diagnostics_NotIncluded;

    public string Destination => Strings.Diagnostics_Destination;

    /// <summary>Folder paths (the library's, and any inside event messages). Off by default: they are written as [path].</summary>
    public bool IncludeFolderPaths
    {
        get => includeFolderPaths;
        set => SetProperty(ref includeFolderPaths, value);
    }
}
