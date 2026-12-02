using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// T206 (D60, mock T194 §9): Settings → People. Turning it on, the first look waiting on a laptop's battery, the way to
/// rebuilding, and "Turn off and erase face data". The engine has no "off but keep" (T205): turning off erases, and the
/// question says so, and says honestly that library backups made earlier still keep people's names.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    public const string SettingsPeopleSection = "People";

    public const string PeoplePauseOnBatterySetting = "PeoplePauseOnBattery";

    private PeopleStatus? settingsPeopleStatus;
    private bool settingsPeoplePauseOnBattery = true;
    private string settingsPeopleNotice = "";

    public bool IsSettingsPeopleSection => SettingsSection == SettingsPeopleSection;

    /// <summary>The section's own load (tests wait for it).</summary>
    public Task SettingsPeopleLoad { get; private set; } = Task.CompletedTask;

    public ICommand EnablePeopleFromSettingsCommand { get; private set; } = null!;

    public ICommand OpenPeopleRebuildCommand { get; private set; } = null!;

    public ICommand ErasePeopleCommand { get; private set; } = null!;

    public bool IsSettingsPeopleOn => settingsPeopleStatus is { IsEnabled: true };

    public bool IsSettingsPeopleOff => settingsPeopleStatus is not { IsEnabled: true };

    /// <summary>"On: 23 people, 1,204 faces · checked 9,812 of 12,400" or "Off".</summary>
    public string SettingsPeopleStatusText => settingsPeopleStatus switch
    {
        { IsEnabled: true } s => PearlText.Format(
            Strings.PeopleSettings_On,
            PearlText.Plural(Strings.PeopleSettings_People, s.People),
            PearlText.Plural(Strings.People_FacesMoved, s.Faces),
            PearlText.Format(Strings.People_Checked, s.PhotosChecked, s.PhotosTotal)),
        _ => Strings.PeopleSettings_Off
    };

    /// <summary>T208: the face search held by the tray's "Pause background work": said here too, with where it resumes.</summary>
    public bool IsSettingsPeopleBackgroundPaused => settingsPeopleStatus is { IsEnabled: true, State: PeopleScanState.BackgroundPaused };

    /// <summary>What the last action in the section did (erased: how much), or empty.</summary>
    public string SettingsPeopleNotice
    {
        get => settingsPeopleNotice;
        private set
        {
            if (SetProperty(ref settingsPeopleNotice, value))
            {
                OnPropertyChanged(nameof(HasSettingsPeopleNotice));
            }
        }
    }

    public bool HasSettingsPeopleNotice => settingsPeopleNotice.Length > 0;

    /// <summary>D60: on a laptop's battery the face search waits until it is plugged in (on by default).</summary>
    public bool SettingsPeoplePauseOnBattery
    {
        get => settingsPeoplePauseOnBattery;
        set
        {
            if (SetProperty(ref settingsPeoplePauseOnBattery, value))
            {
                if (!isApplyingAppSettings)
                {
                    coordinator.SetPeoplePauseOnBattery(value);
                    if (value == false && currentPaths is { } paths)
                    {
                        // Plugged off but allowed now: the search goes on.
                        _ = coordinator.StartPeopleSearchAsync(paths);
                    }
                }

                SaveUserSetting(PeoplePauseOnBatterySetting, settings => settings with { PeoplePauseOnBattery = value });
            }
        }
    }

    public bool IsPeoplePauseOnBatterySaved => savedSettingKey == PeoplePauseOnBatterySetting;

    private void InitializePeopleSettingsCommands()
    {
        EnablePeopleFromSettingsCommand = new AsyncRelayCommand(
            () => RunGuardedAsync(EnablePeopleFromSettingsAsync, Strings.People_LoadFailed),
            () => HasLibrary && IsSettingsPeopleOff);
        OpenPeopleRebuildCommand = new RelayCommand(OpenPeopleRebuild, () => HasLibrary && IsSettingsPeopleOn);
        ErasePeopleCommand = new AsyncRelayCommand(
            () => RunGuardedAsync(ErasePeopleAsync, Strings.People_LoadFailed),
            () => HasLibrary && IsSettingsPeopleOn);
    }

    private void ApplyPeopleSettings(AppSettings settings)
    {
        SettingsPeoplePauseOnBattery = settings.PeoplePauseOnBattery;
    }

    private void OnSettingsPeopleSectionShown()
    {
        SettingsPeopleNotice = "";
        SettingsPeopleLoad = RunQuietlyAsync(RefreshSettingsPeopleAsync, Strings.Shell_FailSettings);
    }

    private void RefreshSettingsPeopleIfShown()
    {
        if (CurrentPage == SettingsPage && IsSettingsPeopleSection && currentPaths is not null)
        {
            SettingsPeopleLoad = RunQuietlyAsync(RefreshSettingsPeopleAsync, Strings.Shell_FailSettings);
        }
    }

    private async Task RefreshSettingsPeopleAsync()
    {
        settingsPeopleStatus = currentPaths is { } paths
            ? await coordinator.GetPeopleStatusAsync(paths).ConfigureAwait(true)
            : null;
        RaiseSettingsPeople();
    }

    private void RaiseSettingsPeople()
    {
        OnPropertyChanged(nameof(IsSettingsPeopleOn));
        OnPropertyChanged(nameof(IsSettingsPeopleOff));
        OnPropertyChanged(nameof(SettingsPeopleStatusText));
        OnPropertyChanged(nameof(IsSettingsPeopleBackgroundPaused));
        (EnablePeopleFromSettingsCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (OpenPeopleRebuildCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (ErasePeopleCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private async Task EnablePeopleFromSettingsAsync()
    {
        var paths = RequirePaths();
        SettingsPeopleNotice = "";
        await coordinator.EnablePeopleAsync(paths).ConfigureAwait(true);
        _ = coordinator.StartPeopleSearchAsync(paths);
        people?.Reset();
        await RefreshSettingsPeopleAsync().ConfigureAwait(true);
        await RefreshPeopleNamesAsync().ConfigureAwait(true);
    }

    /// <summary>"Rebuild…": the People page with its rebuild panel open.</summary>
    private void OpenPeopleRebuild()
    {
        NavigateToPage(PeoplePage);
        PeoplePageLoad = OpenRebuildAfterAsync(PeoplePageLoad);
    }

    private async Task OpenRebuildAfterAsync(Task load)
    {
        await load.ConfigureAwait(true);
        if (People.OpenRebuildCommand.CanExecute(null))
        {
            People.OpenRebuildCommand.Execute(null);
        }
    }

    private async Task ErasePeopleAsync()
    {
        var paths = RequirePaths();
        var status = settingsPeopleStatus ?? await coordinator.GetPeopleStatusAsync(paths).ConfigureAwait(true);
        var confirmed = confirmationService.Confirm(
            Strings.PeopleSettings_EraseQuestion,
            Strings.PeopleSettings_EraseMessage,
            Strings.PeopleSettings_EraseConfirm,
            ConfirmationKind.Destructive,
            PearlIconKind.People,
            [
                new ConfirmationLine(PearlIconKind.People, PearlText.Format(
                    Strings.PeopleSettings_EraseWhat,
                    PearlText.Plural(Strings.People_FacesMoved, status.Faces),
                    PearlText.Plural(Strings.PeopleSettings_People, status.People))),
                new ConfirmationLine(PearlIconKind.Photos, Strings.PeopleSettings_ErasePhotosStay),
                new ConfirmationLine(PearlIconKind.Backup, Strings.PeopleSettings_EraseBackupsKeepNames)
            ]);
        if (!confirmed)
        {
            return;
        }

        var erased = await coordinator.DisableAndErasePeopleAsync(paths).ConfigureAwait(true);
        ResetPeople();
        await RefreshSettingsPeopleAsync().ConfigureAwait(true);
        await RefreshPeopleNamesAsync().ConfigureAwait(true);
        SettingsPeopleNotice = PearlText.Format(
            Strings.PeopleSettings_Erased,
            PearlText.Plural(Strings.People_FacesMoved, erased.Faces),
            PearlText.Plural(Strings.PeopleSettings_People, erased.People),
            PearlText.Plural(Strings.PeopleSettings_Answers, erased.Answers));
    }
}
