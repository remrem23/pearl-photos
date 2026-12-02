using System.Globalization;
using System.Net.Http;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// T119 (D42): Pearl checks for a new version once a day, only if the person said yes, and sends nothing about them.
/// The question comes once, as a quiet card at the top of the window (after the first run; people who had Pearl before
/// get it at their next start); unanswered, Pearl never checks. Settings → General → Updates (T153; it was in Privacy,
/// which keeps a link to it) has the switch, the installed version, when it last checked and "Check now" (which works
/// with the switch off: the person asked). A newer version shows as a strip at the top of
/// the window and a line in the tray: Install (an installed Pearl downloads the installer, checks its SHA-256, asks,
/// closes and starts it; the zip opens the release page), What's new, Skip this version.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    public const string UpdateCheckSetting = "UpdateCheck";

    /// <summary>The automatic check: shortly after the start, then whenever a day has passed (looked at hourly).</summary>
    internal static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromDays(1);

    internal static TimeSpan UpdateFirstCheckDelay { get; set; } = TimeSpan.FromSeconds(30);

    internal static TimeSpan UpdateLookInterval { get; set; } = TimeSpan.FromHours(1);

    private ICommand? acceptUpdateChecksCommand;
    private ICommand? declineUpdateChecksCommand;
    private ICommand? checkForUpdatesNowCommand;
    private ICommand? installUpdateCommand;
    private ICommand? openUpdatePageCommand;
    private ICommand? skipUpdateCommand;
    private ICommand? openUpdateSettingsCommand;
    private bool settingsCheckForUpdates;
    private string updateCheckNowResult = "";
    private string updateNotice = "";
    private string updateDownloadText = "";
    private bool isUpdateBusy;
    private CancellationTokenSource? updateLoopStop;
    private Task updateLoop = Task.CompletedTask;

    /// <summary>The app turns the daily check on (view-model tests run it themselves).</summary>
    public bool EnableUpdateChecks { get; set; }

    /// <summary>Tests give their own handler: no request ever leaves a test.</summary>
    public HttpMessageHandler? UpdateHttpHandler { get; set; }

    /// <summary>Whether this Pearl was installed (false: the zip, which opens the release page instead).</summary>
    public Func<bool> IsInstalledCopy { get; set; } = () => UpdateInstaller.IsInstalledCopy();

    /// <summary>
    /// The App closes Pearl as Exit in the tray does (background work, the tray, the library's session), then starts the
    /// installer it is given. Tests record it.
    /// </summary>
    public Action<string> CloseAndRunInstaller { get; set; } = _ => { };

    /// <summary>Where the downloaded installer goes (beside the settings file).</summary>
    internal string UpdatesFolder => UpdateInstaller.FolderBeside(
        (appSettingsService as PearlPhotos.Storage.AppSettingsService ?? new PearlPhotos.Storage.AppSettingsService()).SettingsFilePath);

    /// <summary>The last check started by the loop or "Check now" (awaited by tests).</summary>
    internal Task UpdateCheck { get; private set; } = Task.CompletedTask;

    /// <summary>The last "Install" (awaited by tests).</summary>
    internal Task UpdateInstall { get; private set; } = Task.CompletedTask;

    // ---- The question, once ---------------------------------------------------------------------------------------------

    /// <summary>The card: a library is open (the first run is over) and the person has not answered yet.</summary>
    public bool IsUpdateConsentCardVisible => HasLibrary && !IsSetupMode && appSettings.UpdateCheckConsent is null;

    public static string UpdateConsentTitle => Strings.Update_ConsentTitle;

    public static string UpdateConsentMessage => Strings.Update_ConsentMessage;

    /// <summary>The card's "Yes, check".</summary>
    public ICommand AcceptUpdateChecksCommand
        => acceptUpdateChecksCommand ??= new AsyncRelayCommand(() => AnswerUpdateConsentAsync(true));

    /// <summary>The card's "No".</summary>
    public ICommand DeclineUpdateChecksCommand
        => declineUpdateChecksCommand ??= new AsyncRelayCommand(() => AnswerUpdateConsentAsync(false));

    public async Task AnswerUpdateConsentAsync(bool yes)
    {
        PearlLog.Info("update", yes ? "Checking for new versions: the person said yes." : "Checking for new versions: the person said no.");
        await SaveUpdateSettingsAsync(settings => settings with { UpdateCheckConsent = yes }).ConfigureAwait(true);
        if (yes)
        {
            StartUpdateChecks();
        }
    }

    // ---- Settings → Privacy ----------------------------------------------------------------------------------------------

    /// <summary>"Check for updates once a day": the same answer as the card's (on is yes).</summary>
    public bool SettingsCheckForUpdates
    {
        get => settingsCheckForUpdates;
        set
        {
            if (SetProperty(ref settingsCheckForUpdates, value))
            {
                SaveUserSetting(UpdateCheckSetting, settings => settings with { UpdateCheckConsent = value });
                if (value && !isApplyingAppSettings)
                {
                    StartUpdateChecks();
                }
            }
        }
    }

    public bool IsUpdateCheckSaved => savedSettingKey == UpdateCheckSetting;

    public string UpdateLastCheckedText => appSettings.UpdateLastCheckedUtc is { } at
        ? PearlText.Format(Strings.Update_LastChecked, PearlFormat.DateAndTime(at.ToLocalTime().DateTime))
        : Strings.Update_NeverChecked;

    /// <summary>What "Check now" found, under the button.</summary>
    public string UpdateCheckNowResult
    {
        get => updateCheckNowResult;
        private set
        {
            if (SetProperty(ref updateCheckNowResult, value))
            {
                OnPropertyChanged(nameof(HasUpdateCheckNowResult));
            }
        }
    }

    public bool HasUpdateCheckNowResult => !string.IsNullOrEmpty(UpdateCheckNowResult);

    /// <summary>T153: "Installed: Pearl Photos 0.9.0 Beta 6" in Settings → General → Updates.</summary>
    public string UpdateInstalledVersionText => PearlText.Format(Strings.Update_InstalledVersion, PearlRelease.DisplayVersion);

    /// <summary>T153: Privacy's "Update settings" opens Settings → General; the window then scrolls to Updates.</summary>
    public event EventHandler? UpdateSettingsFocusRequested;

    public ICommand OpenUpdateSettingsCommand
        => openUpdateSettingsCommand ??= new RelayCommand(_ => OpenUpdateSettings());

    public void OpenUpdateSettings()
    {
        if (!IsSettingsPage)
        {
            NavigateToPage(SettingsPage);
        }

        SettingsSectionCommand.Execute(SettingsGeneralSection);
        UpdateSettingsFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    public ICommand CheckForUpdatesNowCommand
        => checkForUpdatesNowCommand ??= new AsyncRelayCommand(CheckForUpdatesNowAsync, () => !isUpdateBusy);

    public Task CheckForUpdatesNowAsync()
    {
        UpdateCheckNowResult = Strings.Update_Checking;
        return UpdateCheck = CheckForUpdatesCoreAsync(asked: true, CancellationToken.None);
    }

    // ---- A newer version -------------------------------------------------------------------------------------------------

    private UpdateOffer? ShownOffer
        => appSettings.UpdateAvailable is { } offer
           && PearlVersion.TryParse(offer.Version, out var offered)
           && PearlVersion.TryParse(PearlRelease.Version, out var current)
           && offered.IsNewerThan(current)
           && !string.Equals(offer.Version, appSettings.UpdateSkippedVersion, StringComparison.OrdinalIgnoreCase)
            ? offer
            : null;

    /// <summary>The strip at the top of the window (and the tray's line).</summary>
    public bool IsUpdateAvailable => ShownOffer is not null;

    public bool IsUpdateStripVisible => IsUpdateAvailable && HasLibrary && !IsSetupMode;

    /// <summary>"Pearl Photos 0.9.0 Beta 6 is out".</summary>
    public string UpdateAvailableText => ShownOffer is { } offer ? PearlText.Format(Strings.Update_Available, PearlRelease.Display(offer.Version)) : "";

    /// <summary>The installed Pearl installs; the zip downloads (opens the page).</summary>
    public string UpdateInstallText => IsInstalledCopy() ? Strings.Update_Install : Strings.Update_Download;

    /// <summary>The download's progress, or what went wrong, on the strip.</summary>
    public string UpdateDownloadText
    {
        get => updateDownloadText;
        private set
        {
            if (SetProperty(ref updateDownloadText, value))
            {
                OnPropertyChanged(nameof(HasUpdateDownloadText));
            }
        }
    }

    public bool HasUpdateDownloadText => UpdateDownloadText.Length > 0;

    public string UpdateNotice
    {
        get => updateNotice;
        private set
        {
            if (SetProperty(ref updateNotice, value))
            {
                OnPropertyChanged(nameof(HasUpdateNotice));
            }
        }
    }

    public bool HasUpdateNotice => UpdateNotice.Length > 0;

    /// <summary>The tray's line while a newer version waits (empty otherwise).</summary>
    public string UpdateTrayText => IsUpdateAvailable ? UpdateAvailableText : "";

    public ICommand InstallUpdateCommand
        => installUpdateCommand ??= new AsyncRelayCommand(() => UpdateInstall = InstallUpdateAsync(), () => !isUpdateBusy && IsUpdateAvailable);

    public ICommand OpenUpdatePageCommand
        => openUpdatePageCommand ??= new RelayCommand(_ => OpenUpdatePage());

    public ICommand SkipUpdateCommand
        => skipUpdateCommand ??= new AsyncRelayCommand(SkipUpdateAsync, () => !isUpdateBusy);

    public void OpenUpdatePage()
    {
        if (ShownOffer is { } offer && UpdateChecker.IsGitHub(offer.PageUrl))
        {
            OpenLink(offer.PageUrl);
        }
    }

    public async Task SkipUpdateAsync()
    {
        if (ShownOffer is not { } offer)
        {
            return;
        }

        PearlLog.Info("update", $"Pearl {offer.Version} skipped by the person.");
        await SaveUpdateSettingsAsync(settings => settings with { UpdateSkippedVersion = offer.Version }).ConfigureAwait(true);
    }

    /// <summary>
    /// Install: the zip opens the release page. An installed Pearl downloads the installer (with its progress), checks its
    /// SHA-256 (no match: deleted, never started, and said so), asks, then closes and starts it.
    /// </summary>
    public async Task InstallUpdateAsync()
    {
        if (ShownOffer is not { } offer)
        {
            return;
        }

        if (!IsInstalledCopy())
        {
            PearlLog.Info("update", $"Pearl {offer.Version}: the portable Pearl opens the release page.");
            OpenUpdatePage();
            return;
        }

        SetUpdateBusy(true);
        UpdateNotice = "";
        var stop = new CancellationTokenSource();
        updateDownloadStop = stop;
        try
        {
            // T171: how far, how fast, how long is left; Cancel stops it, and what came stays for the next Install.
            var progress = StartUpdateDownloadProgress();
            IsUpdateDownloading = true;
            var installer = new UpdateInstaller(UpdatesFolder, UpdateHttpHandler);
            UpdateDownloadResult result;
            try
            {
                result = await Task.Run(() => installer.DownloadAsync(offer, progress, stop.Token)).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                PearlLog.Info("update", $"Pearl {offer.Version}: the download was stopped; what came is kept for the next Install.");
                UpdateNotice = Strings.Update_DownloadCanceled;
                return;
            }
            finally
            {
                IsUpdateDownloading = false;
                IsUpdateDownloadSlow = false;
            }

            UpdateDownloadText = "";
            switch (result.Outcome)
            {
                case UpdateDownloadOutcome.HashMismatch:
                    PearlLog.Warning("update", $"Pearl {offer.Version}: the downloaded installer was not started: {result.Detail}.");
                    UpdateNotice = Strings.Update_HashMismatch;
                    return;
                case UpdateDownloadOutcome.Failed:
                    PearlLog.Info("update", $"Pearl {offer.Version}: the installer was not downloaded: {result.Detail}.");
                    UpdateNotice = Strings.Update_DownloadInterrupted;
                    return;
            }

            PearlLog.Info("update", $"Pearl {offer.Version}: installer downloaded and its SHA-256 matches ({result.InstallerPath}).");
            var display = PearlRelease.Display(offer.Version);
            if (!confirmationService.Confirm(
                    PearlText.Format(Strings.Update_ConfirmTitle, display),
                    Strings.Update_ConfirmMessage,
                    Strings.Update_ConfirmButton,
                    ConfirmationKind.Normal,
                    PearlIconKind.Download))
            {
                PearlLog.Info("update", $"Pearl {offer.Version}: the person did not install it now.");
                return;
            }

            PearlLog.Info("update", $"Pearl {offer.Version}: Pearl closes and starts its installer.");
            CloseAndRunInstaller(result.InstallerPath!);
        }
        finally
        {
            if (ReferenceEquals(updateDownloadStop, stop))
            {
                updateDownloadStop = null;
            }

            stop.Dispose();
            UpdateDownloadText = "";
            SetUpdateBusy(false);
        }
    }

    // ---- The check -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// The daily check, while Pearl runs (in the tray too): shortly after the start, then each time a day has passed
    /// since the last one. Only with the person's yes; started again when they say yes later.
    /// </summary>
    internal void StartUpdateChecks()
    {
        if (!EnableUpdateChecks || appSettings.UpdateCheckConsent != true || !updateLoop.IsCompleted)
        {
            return;
        }

        updateLoopStop?.Dispose();
        updateLoopStop = new CancellationTokenSource();
        var token = updateLoopStop.Token;
        updateLoop = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(UpdateFirstCheckDelay, token).ConfigureAwait(false);
                while (!token.IsCancellationRequested && appSettings.UpdateCheckConsent == true)
                {
                    if (IsUpdateCheckDue(appSettings, DateTimeOffset.UtcNow))
                    {
                        var check = new TaskCompletionSource();
                        PostToUi(async () =>
                        {
                            try
                            {
                                await (UpdateCheck = CheckForUpdatesCoreAsync(asked: false, token)).ConfigureAwait(true);
                            }
                            finally
                            {
                                check.TrySetResult();
                            }
                        });
                        await check.Task.ConfigureAwait(false);
                    }

                    await Task.Delay(UpdateLookInterval, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, CancellationToken.None);
    }

    internal void StopUpdateChecks()
    {
        updateLoopStop?.Cancel();
    }

    /// <summary>Due when the person said yes and a day has passed since the last check (or there was none).</summary>
    internal static bool IsUpdateCheckDue(AppSettings settings, DateTimeOffset now)
        => settings.UpdateCheckConsent == true
           && (settings.UpdateLastCheckedUtc is not { } last || now - last >= UpdateCheckInterval || last > now + TimeSpan.FromMinutes(5));

    /// <param name="asked">"Check now": runs with the switch off too, and says what it found.</param>
    internal async Task CheckForUpdatesCoreAsync(bool asked, CancellationToken cancellationToken)
    {
        if (!asked && appSettings.UpdateCheckConsent != true)
        {
            return;
        }

        SetUpdateBusy(true);
        try
        {
            var checker = new UpdateChecker(UpdateHttpHandler);
            var result = await Task.Run(() => checker.CheckAsync(PearlRelease.Version, cancellationToken), cancellationToken).ConfigureAwait(true);
            var now = DateTimeOffset.UtcNow;
            switch (result.Outcome)
            {
                case UpdateCheckOutcome.Newer:
                    PearlLog.Info("update", $"Pearl {result.Offer!.Version} is out ({result.Detail}).");
                    await SaveUpdateSettingsAsync(settings => settings with { UpdateLastCheckedUtc = now, UpdateAvailable = result.Offer }).ConfigureAwait(true);
                    UpdateCheckNowResult = asked ? UpdateAvailableText : "";
                    if (asked && !IsUpdateAvailable)
                    {
                        // Skipped earlier: "Check now" still says it is there.
                        UpdateCheckNowResult = PearlText.Format(Strings.Update_Available, PearlRelease.Display(result.Offer.Version));
                    }

                    break;
                case UpdateCheckOutcome.UpToDate:
                    PearlLog.Info("update", $"No newer Pearl ({result.Detail}).");
                    await SaveUpdateSettingsAsync(settings => settings with { UpdateLastCheckedUtc = now, UpdateAvailable = null }).ConfigureAwait(true);
                    UpdateCheckNowResult = asked ? PearlText.Format(Strings.Update_UpToDate, PearlRelease.DisplayVersion) : "";
                    break;
                case UpdateCheckOutcome.UnreadableTag:
                    PearlLog.Warning("update", $"No newer Pearl assumed: {result.Detail}.");
                    await SaveUpdateSettingsAsync(settings => settings with { UpdateLastCheckedUtc = now }).ConfigureAwait(true);
                    UpdateCheckNowResult = asked ? PearlText.Format(Strings.Update_UpToDate, PearlRelease.DisplayVersion) : "";
                    break;
                default:
                    // No network or GitHub's error: quiet, one line in the work log (and a word under "Check now").
                    PearlLog.Info("update", $"The check for a new version did not get an answer: {result.Detail}.");
                    await SaveUpdateSettingsAsync(settings => settings with { UpdateLastCheckedUtc = now }).ConfigureAwait(true);
                    UpdateCheckNowResult = asked ? Strings.Update_CheckFailed : "";
                    break;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            SetUpdateBusy(false);
        }
    }

    /// <summary>Update settings written without the "Saved" mark (they are not a change on the Settings page).</summary>
    internal async Task SaveUpdateSettingsAsync(Func<AppSettings, AppSettings> change)
    {
        await settingsSaveGate.WaitAsync().ConfigureAwait(true);
        try
        {
            var stored = await appSettingsService.LoadAsync().ConfigureAwait(true);
            await appSettingsService.SaveAsync(change(stored)).ConfigureAwait(true);
            ApplyAppSettings(await appSettingsService.LoadAsync().ConfigureAwait(true));
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            PearlLog.Warning("update", "The update settings could not be saved.", ex);
        }
        finally
        {
            settingsSaveGate.Release();
        }
    }

    private void SetUpdateBusy(bool busy)
    {
        isUpdateBusy = busy;
        (checkForUpdatesNowCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (installUpdateCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (skipUpdateCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    /// <summary>From the stored settings: the switch, the card, the strip, the tray's line.</summary>
    private void ApplyUpdateSettings(AppSettings settings)
    {
        SettingsCheckForUpdates = settings.UpdateCheckConsent == true;
        RaiseUpdateState();
    }

    private void RaiseUpdateState()
    {
        foreach (var name in new[]
                 {
                     nameof(IsUpdateConsentCardVisible), nameof(UpdateLastCheckedText), nameof(IsUpdateAvailable), nameof(IsUpdateStripVisible),
                     nameof(UpdateAvailableText), nameof(UpdateTrayText), nameof(UpdateInstallText)
                 })
        {
            OnPropertyChanged(name);
        }

        (installUpdateCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }
}
