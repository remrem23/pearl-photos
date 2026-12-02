using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

public sealed record LibraryHealthRowViewModel(string Title, string Status, string Summary, IReadOnlyList<string> Details, bool OffersMissingReview = false)
{
    public bool NeedsAttention => Status is "Needs attention" or "Problem";

    public string DetailsText => Details.Count == 0 ? "" : string.Join(Environment.NewLine, Details);

    /// <summary>Only a row with details opens (and shows a chevron); the others are a line (T53).</summary>
    public bool HasDetails => Details.Count > 0;

    /// <summary>A sentence of the page always ends like one (the checks' own words sometimes do not).</summary>
    internal static string AsSentence(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length == 0 || ".!?…:".Contains(trimmed[^1]) ? trimmed : trimmed + ".";
    }
}

/// <summary>
/// Library Health (its own page since T27), and the "Library needs attention" recovery state. Every check runs through
/// the library's <see cref="LibraryHealthMonitor"/> (one at a time, the result kept in the catalog); a quick check also
/// runs by itself when the last one is older than a day, after the library has opened and when the page opens. Nothing
/// is ever repaired without the user's confirmation.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    public static string CatalogBackupNote => Strings.Backup_CatalogNote;

    /// <summary>How long the automatic check waits for the grid's own thumbnails before it starts anyway.</summary>
    private static readonly TimeSpan HealthAutoCheckMaxWait = TimeSpan.FromSeconds(30);

    private readonly object healthApplyGate = new();
    private LibraryHealthMonitor? healthMonitor;
    private LibraryHealthSnapshot libraryHealth = LibraryHealthSnapshot.NotChecked;
    private string libraryHealthOverall = Strings.Health_OverallNotChecked;
    private string libraryHealthLastChecked = Strings.Health_NeverChecked;
    private string libraryHealthRepairPlan = "";
    private bool libraryHealthDetailsVisible;
    private long lastViewportReportTicks;
    private int healthBackgroundRefreshScheduled;
    private long healthBackgroundRefreshedAt;

    private static readonly TimeSpan HealthBackgroundRefreshInterval = TimeSpan.FromSeconds(10);
    private bool isRecoveryVisible;
    private string recoveryReason = "";
    private string recoveryDetails = "";
    private string recoveryResult = "";
    private bool recoveryDetailsVisible;
    private LibraryPaths? recoveryPaths;
    private string? recoveryFolderPath;
    private ICommand? runLibraryHealthCheckCommand;
    private ICommand? runDeepLibraryHealthCheckCommand;
    private ICommand? repairSafeIssuesCommand;
    private ICommand? toggleLibraryHealthDetailsCommand;
    private ICommand? tryLatestBackupCommand;
    private ICommand? openRecoveryFolderCommand;
    private ICommand? chooseAnotherLibraryCommand;
    private ICommand? toggleRecoveryDetailsCommand;

    /// <summary>
    /// Runs the quick check by itself (after the library opens, and when the Library Health page opens) when the last
    /// one is older than a day. The desktop app turns this on; view model tests turn it on only where they test it.
    /// </summary>
    public bool EnableHealthAutoCheck { get; set; }

    /// <summary>How long after the library has opened the automatic check waits before it looks at the grid.</summary>
    internal TimeSpan HealthAutoCheckDelay { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>The automatic check scheduled when the library opened (null when none was scheduled).</summary>
    internal Task? LibraryHealthAutoCheck { get; private set; }

    /// <summary>The check started by opening the Library Health page (null when none was started).</summary>
    internal Task? LibraryHealthPageCheck { get; private set; }

    internal LibraryHealthMonitor? LibraryHealthMonitor => healthMonitor;

    /// <summary>
    /// The status model for the Library Health page and the background-work card (T27): the overall state, when it was
    /// last checked, the safe fixes, one row per area with a plain sentence, and the background work right now.
    /// </summary>
    public LibraryHealthSnapshot LibraryHealth
    {
        get => libraryHealth;
        private set
        {
            if (SetProperty(ref libraryHealth, value))
            {
                OnPropertyChanged(nameof(LibraryHealthHeadline));
                OnPropertyChanged(nameof(IsLibraryHealthChecking));
                OnPropertyChanged(nameof(CanFixLibraryHealthSafely));
                OnPropertyChanged(nameof(HasMissingItems));
                OnPropertyChanged(nameof(CanRestoreLatestBackup));
                OnPropertyChanged(nameof(HealthBackupsSentence));
            }
        }
    }

    public string LibraryHealthHeadline => LibraryHealth.Headline;

    public bool IsLibraryHealthChecking => LibraryHealth.IsChecking;

    public bool CanFixLibraryHealthSafely => LibraryHealth.CanFixSafely;

    public ObservableCollection<LibraryHealthRowViewModel> LibraryHealthRows { get; } = [];

    public ObservableCollection<LibraryHealthRowViewModel> LibraryHealthAllCategories { get; } = [];

    public string LibraryHealthOverall
    {
        get => libraryHealthOverall;
        private set => SetProperty(ref libraryHealthOverall, value);
    }

    /// <summary>"Checked today 14:02" (local time), or "Never checked".</summary>
    public string LibraryHealthLastChecked
    {
        get => libraryHealthLastChecked;
        private set => SetProperty(ref libraryHealthLastChecked, value);
    }

    /// <summary>What "Repair safe issues" will do; shown before anything runs.</summary>
    public string LibraryHealthRepairPlan
    {
        get => libraryHealthRepairPlan;
        private set => SetProperty(ref libraryHealthRepairPlan, value);
    }

    public bool LibraryHealthDetailsVisible
    {
        get => libraryHealthDetailsVisible;
        private set => SetProperty(ref libraryHealthDetailsVisible, value);
    }

    public string CatalogBackupDescription => CatalogBackupNote;

    /// <summary>Check now: off while a check runs (the one already running gives the answer).</summary>
    public ICommand RunLibraryHealthCheckCommand
        => runLibraryHealthCheckCommand ??= new AsyncRelayCommand(() => RunLibraryHealthCheckAsync(HealthCheckDepth.Quick), CanStartHealthCheck);

    /// <summary>For support: integrity and every thumbnail (takes longer).</summary>
    public ICommand RunDeepLibraryHealthCheckCommand
        => runDeepLibraryHealthCheckCommand ??= new AsyncRelayCommand(() => RunLibraryHealthCheckAsync(HealthCheckDepth.Deep), CanStartHealthCheck);

    public ICommand RepairSafeIssuesCommand
        => repairSafeIssuesCommand ??= new AsyncRelayCommand(RepairSafeIssuesAsync, CanStartHealthCheck);

    private bool CanStartHealthCheck() => HasLibrary && !IsBusy && !LibraryHealth.IsChecking;

    private void RaiseHealthCommands()
    {
        (runLibraryHealthCheckCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (runDeepLibraryHealthCheckCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (repairSafeIssuesCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    public ICommand ToggleLibraryHealthDetailsCommand
        => toggleLibraryHealthDetailsCommand ??= new RelayCommand(_ => LibraryHealthDetailsVisible = !LibraryHealthDetailsVisible);

    // Recovery state -----------------------------------------------------------------------------------------------

    public bool IsRecoveryVisible
    {
        get => isRecoveryVisible;
        private set
        {
            if (SetProperty(ref isRecoveryVisible, value))
            {
                // The recovery screen takes the place of the library page (which would be drawn over it).
                RaiseSetupMode();
                OnPropertyChanged(nameof(IsLibraryPage));
                OnPropertyChanged(nameof(IsHomePage));
                OnPropertyChanged(nameof(IsCatalogViewVisible));
                OnPropertyChanged(nameof(IsLibraryHeroVisible));
                OnPropertyChanged(nameof(HasPhotoYearTimeline));
                OnPropertyChanged(nameof(IsLibraryAnchorPage));
                OnPropertyChanged(nameof(WindowTitle));
            }
        }
    }

    /// <summary>Not "needs attention" (that is the yellow state): Pearl cannot open the catalog at all.</summary>
    public string RecoveryTitle => Strings.Health_RecoveryTitle;

    public string RecoveryReason
    {
        get => recoveryReason;
        private set => SetProperty(ref recoveryReason, value);
    }

    public string RecoveryDetails
    {
        get => recoveryDetails;
        private set => SetProperty(ref recoveryDetails, value);
    }

    public string RecoveryResult
    {
        get => recoveryResult;
        private set => SetProperty(ref recoveryResult, value);
    }

    public bool RecoveryDetailsVisible
    {
        get => recoveryDetailsVisible;
        private set => SetProperty(ref recoveryDetailsVisible, value);
    }

    public ICommand TryLatestBackupCommand
        => tryLatestBackupCommand ??= new AsyncRelayCommand(TryLatestBackupAsync, () => recoveryPaths is not null && !IsBusy);

    public ICommand OpenRecoveryFolderCommand
        => openRecoveryFolderCommand ??= new RelayCommand(_ => OpenRecoveryFolder());

    public ICommand ChooseAnotherLibraryCommand
        => chooseAnotherLibraryCommand ??= new RelayCommand(_ => ChooseAnotherLibrary());

    public ICommand ToggleRecoveryDetailsCommand
        => toggleRecoveryDetailsCommand ??= new RelayCommand(_ => RecoveryDetailsVisible = !RecoveryDetailsVisible);

    public Task RunLibraryHealthCheckAsync(HealthCheckDepth depth)
        => RunGuardedAsync(async () =>
        {
            var monitor = RequireHealthMonitor();
            var report = await monitor.CheckAsync(depth).ConfigureAwait(true);
            var snapshot = monitor.Current;
            ApplyLibraryHealth(snapshot);
            StatusMessage = report is null
                ? PearlText.Format(Strings.Health_CheckDidNotFinish, snapshot.LastError).TrimEnd()
                : PearlText.Format(Strings.Health_StatusLine, snapshot.Headline);
        }, Strings.Health_CheckFailed);

    private async Task RepairSafeIssuesAsync()
    {
        if (LibraryHealth.Report is null)
        {
            await RunLibraryHealthCheckAsync(HealthCheckDepth.Quick).ConfigureAwait(true);
        }

        var plan = LibraryHealth.SafeFixes;
        if (plan.Count == 0)
        {
            ShowResult(Strings.Health_NothingToRepair);
            return;
        }

        var confirmed = confirmationService.Confirm(
            $"{FixIssuesLabel}?",
            Strings.Health_RepairConfirmMessage,
            FixIssuesLabel,
            ConfirmationKind.Normal,
            PearlIconKind.Gauge,
            plan.Select(action => new ConfirmationLine(PearlIconKind.Check, action.Description)).ToList());
        if (!confirmed)
        {
            StatusMessage = Strings.Health_RepairCancelled;
            return;
        }

        await RunGuardedAsync(async () =>
        {
            var paths = RequirePaths();
            var result = await coordinator.ApplySafeRepairsAsync(paths, plan.Select(action => action.Kind).ToList()).ConfigureAwait(true);
            var failed = result.Outcomes.Where(outcome => !outcome.Succeeded).ToList();
            if (failed.Count == 0)
            {
                ShowResult(PearlText.Format(Strings.Health_RepairsDone, string.Join(" ", result.Outcomes.Select(outcome => outcome.Summary))));
            }
            else
            {
                ShowError(PearlText.Format(Strings.Health_RepairsNotFinished, string.Join(" ", failed.Select(outcome => $"{outcome.Kind}: {outcome.Error}"))));
            }
            var monitor = RequireHealthMonitor();
            await monitor.CheckAsync(HealthCheckDepth.Quick).ConfigureAwait(true);
            ApplyLibraryHealth(monitor.Current);
        }, Strings.Health_RepairFailed).ConfigureAwait(true);
    }

    private LibraryHealthMonitor RequireHealthMonitor()
        => healthMonitor ?? throw new InvalidOperationException("Open a library before checking its health.");

    /// <summary>
    /// Starts the library's health monitor (part of opening a library). The stored result and the background counts
    /// are read in the background, so opening the catalog never waits for them; they show as soon as they are read.
    /// </summary>
    private void StartLibraryHealth(LibraryPaths paths)
    {
        var monitor = coordinator.CreateLibraryHealthMonitor(paths);
        monitor.SetAutomaticBackups(SettingsAutomaticCatalogBackup);
        monitor.Changed += OnLibraryHealthChanged;
        healthMonitor = monitor;
        LibraryHealthLoad = Task.Run(async () =>
        {
            try
            {
                await monitor.LoadAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                // The library closed first.
            }
        });
    }

    /// <summary>Reading the stored result when the library opened (the automatic checks wait for it).</summary>
    internal Task LibraryHealthLoad { get; private set; } = Task.CompletedTask;

    /// <summary>Stops a running check with the library (closing, another library).</summary>
    private async Task StopLibraryHealthAsync()
    {
        LibraryHealthAutoCheck = null;
        LibraryHealthPageCheck = null;
        if (healthMonitor is not { } monitor)
        {
            return;
        }

        healthMonitor = null;
        monitor.Changed -= OnLibraryHealthChanged;
        await LibraryHealthLoad.ConfigureAwait(true);
        await monitor.DisposeAsync().ConfigureAwait(true);
        ApplyLibraryHealth(LibraryHealthSnapshot.NotChecked);
    }

    /// <summary>
    /// After the library has opened: once the catalog is shown and the grid's first thumbnails are done (and the user is
    /// not scrolling), a quick check runs in the background when the last one is older than a day. Low priority; it
    /// never repairs anything.
    /// </summary>
    private void ScheduleHealthAutoCheck()
    {
        if (!EnableHealthAutoCheck || healthMonitor is not { } monitor || libraryServicesCancellation is not { } cancellation)
        {
            return;
        }

        var token = cancellation.Token;
        var delay = HealthAutoCheckDelay;
        var loaded = LibraryHealthLoad;
        LibraryHealthAutoCheck = Task.Run(async () =>
        {
            try
            {
                await loaded.ConfigureAwait(false);
                await Task.Delay(delay, token).ConfigureAwait(false);
                var giveUpAt = DateTime.UtcNow + HealthAutoCheckMaxWait;
                while (DateTime.UtcNow < giveUpAt && IsGridBusy())
                {
                    await Task.Delay(250, token).ConfigureAwait(false);
                }

                // T128: "Pause" stops all background work, the automatic check too (it waits for Resume).
                while (IsBackgroundHeld)
                {
                    await Task.Delay(1000, token).ConfigureAwait(false);
                }

                await monitor.CheckIfDueAsync(token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                // The library closed first.
            }
        }, CancellationToken.None);
    }

    /// <summary>Opening the Library Health page: a quick check when the last one is older than a day.</summary>
    private void CheckLibraryHealthOnPageOpen()
    {
        if (!EnableHealthAutoCheck || healthMonitor is not { } monitor)
        {
            return;
        }

        var loaded = LibraryHealthLoad;
        LibraryHealthPageCheck = Task.Run(async () =>
        {
            try
            {
                // Due or not is known once the stored result has been read.
                await loaded.ConfigureAwait(false);
                await monitor.CheckIfDueAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // The library closed first.
            }
        });
    }

    /// <summary>The grid is still making its visible thumbnails, or the user scrolled in the last second.</summary>
    private bool IsGridBusy()
    {
        var scrolledRecently = DateTime.UtcNow.Ticks - Interlocked.Read(ref lastViewportReportTicks) < TimeSpan.TicksPerSecond;
        return scrolledRecently || (thumbnailService?.GetStats() is { } stats && stats.Queued - stats.QueuedBacklog > 0);
    }

    private void NoteViewportReport() => Interlocked.Exchange(ref lastViewportReportTicks, DateTime.UtcNow.Ticks);

    /// <summary>Background work moved (thumbnails, photo details): the status reads its counts again, at most every 2 s.</summary>
    private void RequestHealthBackgroundRefresh()
    {
        if (!EnableBackgroundWork || healthMonitor is not { } monitor || Interlocked.Exchange(ref healthBackgroundRefreshScheduled, 1) != 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                // T94: at most one count every 10 s. Every thumbnail flush and details batch asks for one, and on a
                // library of 100,000 a count takes most of a second of the catalog.
                var sinceLast = TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref healthBackgroundRefreshedAt));
                var wait = HealthBackgroundRefreshInterval - sinceLast;
                await Task.Delay(wait > TimeSpan.FromSeconds(2) ? wait : TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                Interlocked.Exchange(ref healthBackgroundRefreshedAt, Environment.TickCount64);
                await monitor.RefreshBackgroundAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Closed or busy: the next change reads again.
            }
            finally
            {
                Interlocked.Exchange(ref healthBackgroundRefreshScheduled, 0);
            }
        });
    }

    private void OnLibraryHealthChanged(object? sender, LibraryHealthSnapshot snapshot)
    {
        if (!ReferenceEquals(sender, healthMonitor))
        {
            return;
        }

        PostToUi(() =>
        {
            if (ReferenceEquals(sender, healthMonitor))
            {
                ApplyLibraryHealth(snapshot);
            }
        });
    }

    private void ApplyLibraryHealth(LibraryHealthSnapshot snapshot)
    {
        lock (healthApplyGate)
        {
            LibraryHealth = snapshot;
            ReportHealthActivities(snapshot);
            LibraryHealthOverall = snapshot.State switch
            {
                LibraryHealthState.NotChecked => Strings.Health_OverallNotChecked,
                LibraryHealthState.Checking => Strings.Health_OverallChecking,
                LibraryHealthState.Healthy => Strings.Health_StateHealthy,
                LibraryHealthState.NeedsAttention => Strings.Health_StateNeedsAttention,
                _ => Strings.Health_StateProblem
            };
            LibraryHealthLastChecked = snapshot.LastCheckedText(DateTimeOffset.UtcNow);
            // Background work changes the status every few seconds while the user scrolls: only rows whose text
            // changed are replaced, so an unchanged page costs the UI thread nothing.
            SyncRows(LibraryHealthRows, snapshot.Areas.Select(ToRow).ToList());
            SyncRows(LibraryHealthAllCategories, snapshot.Areas.Concat(snapshot.OtherChecks).Select(ToRow).ToList());

            LibraryHealthRepairPlan = snapshot.Report is null ? ""
                : snapshot.SafeFixes.Count == 0 ? Strings.Health_NoSafeRepairsNeeded
                : PearlText.Format(Strings.Health_RepairPlan, FixIssuesLabel, string.Join(" ", snapshot.SafeFixes.Select(action => action.Description)));
        }

        RaiseLibraryHealthPage();
        RaiseHealthCommands();
    }

    private static void SyncRows(ObservableCollection<LibraryHealthRowViewModel> target, IReadOnlyList<LibraryHealthRowViewModel> rows)
    {
        static bool Same(LibraryHealthRowViewModel a, LibraryHealthRowViewModel b)
            => a.Title == b.Title && a.Status == b.Status && a.Summary == b.Summary && a.DetailsText == b.DetailsText
               && a.OffersMissingReview == b.OffersMissingReview;

        for (var index = 0; index < rows.Count; index++)
        {
            if (index >= target.Count)
            {
                target.Add(rows[index]);
            }
            else if (!Same(target[index], rows[index]))
            {
                target[index] = rows[index];
            }
        }

        while (target.Count > rows.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
    }

    private static LibraryHealthRowViewModel ToRow(LibraryHealthArea area)
        => new(LibraryHealthStatusBuilder.TitleFor(area.Key) ?? area.Title, area.State switch
        {
            HealthAreaState.NotChecked => "Not checked",
            HealthAreaState.Healthy => "Healthy",
            HealthAreaState.Working => "Working",
            HealthAreaState.NeedsAttention => "Needs attention",
            _ => "Problem"
        }, LibraryHealthRowViewModel.AsSentence(area.Sentence), area.Details.Select(LibraryHealthRowViewModel.AsSentence).ToList(), area.OffersMissingReview);

    // Recovery -----------------------------------------------------------------------------------------------------

    /// <summary>The recovery screen as the design capture shows it, in a window without a library (nothing is opened or changed).</summary>
    internal void ShowRecoveryPreview(string details)
    {
        IsOnboardingVisible = false;
        RecoveryReason = Strings.Health_RecoveryReason;
        RecoveryDetails = details;
        RecoveryResult = "";
        RecoveryDetailsVisible = true;
        IsRecoveryVisible = true;
        // As the person sees it: the main button ready (a path nobody opens; the preview is never acted on).
        recoveryPaths = LibraryPaths.FromRoot(Path.Combine(Path.GetTempPath(), "pearl-recovery-preview"));
        (TryLatestBackupCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }


    private void ShowRecovery(LibraryNeedsRecoveryException exception)
    {
        recoveryPaths = exception.Paths;
        recoveryFolderPath = null;
        RecoveryReason = Strings.Health_RecoveryReason;
        RecoveryDetails = $"{exception.Assessment.Reason}{Environment.NewLine}{string.Join(Environment.NewLine, exception.Assessment.Database.Details)}";
        RecoveryResult = "";
        RecoveryDetailsVisible = false;
        IsOnboardingVisible = false;
        IsRecoveryVisible = true;
        StatusMessage = Strings.Health_RecoveryStatus;
        (TryLatestBackupCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private async Task TryLatestBackupAsync()
    {
        if (recoveryPaths is not { } paths)
        {
            return;
        }

        CatalogRecoveryResult? result = null;
        await RunGuardedAsync(async () =>
        {
            result = await coordinator.RestoreLatestCatalogBackupAsync(paths).ConfigureAwait(true);
        }, Strings.Health_RecoveryFailed).ConfigureAwait(true);
        if (result is null)
        {
            RecoveryResult = StatusMessage;
            return;
        }

        recoveryFolderPath = result.RecoveryFolder;
        var recoveredText = PearlText.Format(Strings.Health_RecoveredFromBackup, DesktopMetadataFormatter.FormatDayAndTime(result.BackupCreatedAtUtc, DateTimeOffset.Now))
            + Environment.NewLine
            + PearlText.Format(Strings.Health_DamagedCatalogKept, result.PreservedCatalogPath ?? result.RecoveryFolder);
        RecoveryResult = recoveredText;
        IsRecoveryVisible = false;
        await RunGuardedAsync(
                () => OpenLibraryCoreAsync(paths.Root, saveLastLibrary: true, CancellationToken.None),
                Strings.Health_OpenLibraryFailed)
            .ConfigureAwait(true);
        StatusMessage = recoveredText.Replace(Environment.NewLine, " ");
    }

    private void OpenRecoveryFolder()
    {
        var paths = recoveryPaths ?? currentPaths;
        if (paths is null)
        {
            return;
        }

        var target = recoveryFolderPath ?? (Directory.Exists(CatalogRecoveryService.GetRecoveryRoot(paths)) ? CatalogRecoveryService.GetRecoveryRoot(paths) : paths.Database);
        try
        {
            // Every place it can be is a folder, and Explorer's "select this file" only takes files (T91: the button never
            // worked). A folder opens; a file would be selected in its folder.
            if (Directory.Exists(target))
            {
                folderActionService.OpenFolder(target);
            }
            else
            {
                assetFileActionService.RevealInExplorer(target);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ShowError(PearlText.Format(Strings.Health_CouldNotOpenFolder, ex.Message), ex);
        }
    }

    private void ChooseAnotherLibrary()
    {
        IsRecoveryVisible = false;
        recoveryPaths = null;
        coordinator.CloseLibrarySession();
        ShowOnboarding();
    }
}
