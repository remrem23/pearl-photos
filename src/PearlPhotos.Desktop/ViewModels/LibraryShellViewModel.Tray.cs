using System.Globalization;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// T123 (the owner's walkthrough): Pearl in the tray. Closing the window hides it and background work goes on (Settings →
/// General can make closing close Pearl); the tray icon says what Pearl is doing, and its menu pauses and resumes the
/// background work. The icon and the window are the App's (TrayController); here are the words and the switches.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    public const string CloseBehaviorSetting = "CloseBehavior";

    private bool closeWindowToTray = true;
    private bool trayNoticeShown;
    private volatile bool isBackgroundWorkPaused;

    /// <summary>Settings → General: closing the window hides Pearl in the tray (on by default).</summary>
    public bool CloseWindowToTray
    {
        get => closeWindowToTray;
        set
        {
            if (SetProperty(ref closeWindowToTray, value))
            {
                OnPropertyChanged(nameof(IsCloseToTray));
                OnPropertyChanged(nameof(IsCloseExits));
                SaveUserSetting(CloseBehaviorSetting, settings => settings with { CloseWindowToTray = value });
            }
        }
    }

    public bool IsCloseToTray => CloseWindowToTray;

    public bool IsCloseExits => !CloseWindowToTray;

    public bool IsCloseBehaviorSaved => savedSettingKey == CloseBehaviorSetting;

    /// <summary>"ToTray" or "Exit", from the segmented choice.</summary>
    public ICommand SetCloseBehaviorCommand => setCloseBehaviorCommand ??= new RelayCommand(parameter =>
        CloseWindowToTray = !string.Equals(parameter?.ToString(), "Exit", StringComparison.Ordinal));

    private ICommand? setCloseBehaviorCommand;

    /// <summary>The first close to the tray says so once, in a Windows notification.</summary>
    public bool TrayNoticeShown => trayNoticeShown;

    /// <summary>Remembers that the notification was shown (saved with the settings, never again).</summary>
    public Task MarkTrayNoticeShownAsync()
    {
        if (trayNoticeShown)
        {
            return Task.CompletedTask;
        }

        trayNoticeShown = true;
        return SaveTrayNoticeAsync();
    }

    private async Task SaveTrayNoticeAsync()
    {
        await settingsSaveGate.WaitAsync().ConfigureAwait(true);
        try
        {
            var stored = await appSettingsService.LoadAsync().ConfigureAwait(true);
            await appSettingsService.SaveAsync(stored with { TrayNoticeShown = true }).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            // Not saved: the notification may come once more at the next start's first close.
        }
        finally
        {
            settingsSaveGate.Release();
        }
    }

    private void ApplyTraySettings(AppSettings settings)
    {
        if (SetProperty(ref closeWindowToTray, settings.CloseWindowToTray, nameof(CloseWindowToTray)))
        {
            OnPropertyChanged(nameof(IsCloseToTray));
            OnPropertyChanged(nameof(IsCloseExits));
        }

        trayNoticeShown |= settings.TrayNoticeShown;
    }

    /// <summary>"Pause background work" in the tray menu: thumbnails, photo details and the periodic folder check wait.</summary>
    public bool IsBackgroundWorkPaused
    {
        get => isBackgroundWorkPaused;
        set
        {
            if (isBackgroundWorkPaused == value)
            {
                return;
            }

            isBackgroundWorkPaused = value;
            UpdateBackgroundHold();

            if (!value)
            {
                // The jobs loop looks again at once instead of after its next wait.
                backgroundJobsSignal.Release();
            }

            PearlLog.Info("tray", value ? "Background work paused." : "Background work resumed.");
            OnPropertyChanged();
            OnPropertyChanged(nameof(TrayStatusText));
        }
    }

    public ICommand ToggleBackgroundWorkPauseCommand => toggleBackgroundWorkPauseCommand ??= new RelayCommand(_ => IsBackgroundWorkPaused = !IsBackgroundWorkPaused);

    private ICommand? toggleBackgroundWorkPauseCommand;

    /// <summary>
    /// What Pearl is doing, for the tray: "finishing previews: 12,400 of 62,544", "all done"… The same counts as Library
    /// health's Background work card (read again at most every 10 s).
    /// </summary>
    public string TrayStatusText
    {
        get
        {
            if (!HasLibrary)
            {
                return Strings.Tray_StatusNoLibrary;
            }

            if (IsIPhoneImportInProgress)
            {
                return Strings.Tray_StatusIPhoneImport;
            }

            if (isLibraryIndexing)
            {
                return Strings.Tray_StatusAdding;
            }

            if (IsBackgroundWorkPaused)
            {
                return Strings.Tray_StatusPaused;
            }

            // T128: the background work list says it first ("looking for duplicates: 1,200 of 5,000").
            if (backgroundActivities is not null && FirstActivity is { } activity)
            {
                var line = BackgroundActivityFeed.Line(activity);
                return line.Length == 0 ? line : char.ToLower(line[0], CultureInfo.CurrentUICulture) + line[1..];
            }

            var work = TrayWork;
            if (work.ThumbnailsWaiting > 0)
            {
                return PearlText.Format(Strings.Tray_StatusPreviews, work.ThumbnailsProcessed, work.ThumbnailsTotal);
            }

            if (work.DetailsWaiting > 0)
            {
                return PearlText.Format(Strings.Tray_StatusDetails, work.DetailsRead, work.DetailsTotal);
            }

            return Strings.Tray_StatusAllDone;
        }
    }

    /// <summary>The tray icon's tooltip: "Pearl Photos — all done" (Windows keeps 127 characters).</summary>
    public string TrayToolTip
    {
        get
        {
            var text = PearlText.Format(Strings.Tray_TooltipFormat, TrayStatusText);
            return text.Length <= 127 ? text : text[..127];
        }
    }

    /// <summary>The grey line in the tray menu: the status with a capital letter.</summary>
    public string TrayMenuStatusText
    {
        get
        {
            var status = TrayStatusText;
            return status.Length == 0 ? status : char.ToUpper(status[0], CultureInfo.CurrentUICulture) + status[1..];
        }
    }

    /// <summary>Work that Exit would stop: background work not done (not paused) or an iPhone import. Exit asks first then.</summary>
    public bool IsWorkStoppedByExit
        => HasLibrary && (IsIPhoneImportInProgress || isLibraryIndexing || (!IsBackgroundWorkPaused && TrayWork.IsWorking));

    /// <summary>Tests: the background counts as Library health would have read them.</summary>
    internal PearlPhotos.Storage.BackgroundWorkCounts? TrayWorkForTests { get; set; }

    private PearlPhotos.Storage.BackgroundWorkCounts TrayWork => TrayWorkForTests ?? Work;

    /// <summary>Exit from the tray menu: asks first when work would stop. True when Pearl may close.</summary>
    public bool ConfirmExitFromTray()
        => !IsWorkStoppedByExit
           || confirmationService.Confirm(Strings.Tray_ExitTitle, Strings.Tray_ExitMessage, Strings.Tray_Exit, Strings.Tray_ExitStay, ConfirmationKind.Normal);
}
