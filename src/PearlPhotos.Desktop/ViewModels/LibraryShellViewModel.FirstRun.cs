using System.IO;
using System.Windows.Input;
using PearlPhotos.Core.Localization;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

/// <summary>
/// The first start and the screens without a library (T53): while no library is open (the first-run steps, the screen
/// that asks for a library, the recovery screen), the window shows only that card, centred, with no menu, search or
/// Import. The library step checks the chosen folder with <see cref="LibraryLocationPolicy"/>, as Create new library does.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    /// <summary>D41 (T138): the welcome and the library's place; Start then opens Home.</summary>
    public const int OnboardingStepCount = 2;

    private bool isStartupSettled;
    private ICommand? chooseLibraryFolderCommand;
    private ICommand? openChosenLibraryCommand;

    /// <summary>
    /// No library to work in: the first-run steps, the screen asking for a library, or the recovery screen. The menu,
    /// search and Import are hidden then (they would lead nowhere) and the card stands alone in the window.
    /// </summary>
    public bool IsSetupMode => IsOnboardingVisible || IsRecoveryVisible || WelcomeVisible;

    /// <summary>The menu, the search box and Import: only with a library.</summary>
    public bool IsAppChromeVisible => !IsSetupMode;

    /// <summary>"Step 1 of 4", beside the dots.</summary>
    public string OnboardingStepText => PearlText.Format(Strings.Onboarding_StepOf, OnboardingStepIndex + 1, OnboardingStepCount);

    /// <summary>The first step has nowhere to go back to.</summary>
    public bool IsOnboardingBackVisible => OnboardingStepIndex > 0;

    public bool HasOnboardingMessage => !string.IsNullOrWhiteSpace(OnboardingMessage);

    /// <summary>What the typed or chosen folder is, by the same rules as Create new library (nothing is written).</summary>
    private LibraryLocationCheck? OnboardingLocation
        => string.IsNullOrWhiteSpace(OnboardingLibraryPath) ? null : LibraryLocationPolicy.Check(OnboardingLibraryPath);

    /// <summary>Under the folder: what Pearl will do there, or why it can't.</summary>
    public string OnboardingLocationHint => OnboardingLocation switch
    {
        null => Strings.Onboarding_LocationChoose,
        { IsRefused: true } check => check.Problem!,
        { Kind: LibraryLocationKind.ExistingLibrary } => Strings.Onboarding_LocationExisting,
        { Kind: LibraryLocationKind.EmptyFolder } => Strings.Onboarding_LocationEmpty,
        _ => Strings.Onboarding_LocationNew
    };

    /// <summary>The folder can't hold a library: the hint turns amber and Continue (or Open) waits.</summary>
    public bool IsOnboardingLocationRefused => OnboardingLocation is { IsRefused: true };

    /// <summary>Choose folder…: Windows' folder picker, then the same check as Create new library.</summary>
    public ICommand ChooseLibraryFolderCommand
        => chooseLibraryFolderCommand ??= new RelayCommand(_ => ChooseLibraryFolder(), () => !IsBusy);

    /// <summary>Open, on the screen that asks for a library (no first-run steps): opens or makes the chosen library.</summary>
    public ICommand OpenChosenLibraryCommand
        => openChosenLibraryCommand ??= new AsyncRelayCommand(
            () => RunGuardedAsync(() => OpenOnboardingLibraryAsync(CancellationToken.None), Strings.Shell_FailOpenLibrary),
            () => !IsBusy && !string.IsNullOrWhiteSpace(OnboardingLibraryPath) && !IsOnboardingLocationRefused);

    internal void ChooseLibraryFolder()
    {
        var start = string.IsNullOrWhiteSpace(OnboardingLibraryPath) ? null : ExistingFolderNear(OnboardingLibraryPath);
        var selected = folderPickerService.PickFolder(start, Strings.Onboarding_PickFolderTitle);
        if (!string.IsNullOrWhiteSpace(selected))
        {
            OnboardingLibraryPath = selected;
        }
    }

    /// <summary>The picker opens at the typed folder, or the nearest folder above it that exists.</summary>
    private static string? ExistingFolderNear(string path)
    {
        try
        {
            for (var folder = Path.GetFullPath(path); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
            {
                if (Directory.Exists(folder))
                {
                    return folder;
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // Not a path yet: the picker opens where Windows chooses.
        }

        return null;
    }

    /// <summary>"120 GB free on drive D:" under the folder (T117).</summary>
    public string OnboardingFreeSpaceText
        => LibraryLocationPolicy.DriveOf(OnboardingLibraryPath) is { } drive
            ? PearlText.Format(Strings.Onboarding_FreeSpace, DesktopMetadataFormatter.FormatFileSize(drive.FreeBytes), drive.Root.TrimEnd('\\', '/'))
            : "";

    public bool HasOnboardingFreeSpace => OnboardingFreeSpaceText.Length > 0;

    /// <summary>Less than 20 GB free on the library's drive: said, with a way to a roomier drive.</summary>
    public bool IsOnboardingLowSpace => LibraryLocationPolicy.DriveOf(OnboardingLibraryPath) is { } drive && drive.FreeBytes < LibraryLocationPolicy.LowSpaceBytes;

    /// <summary>A local fixed drive with more room than the chosen one exists.</summary>
    public bool CanPickRoomierDrive
        => IsOnboardingLowSpace
           && LibraryLocationPolicy.RoomiestDrive() is { } roomiest
           && LibraryLocationPolicy.DriveOf(OnboardingLibraryPath) is { } current
           && roomiest.FreeBytes > current.FreeBytes;

    /// <summary>Choose a drive with more space: the same library folder name on the roomiest local drive.</summary>
    public ICommand PickRoomierDriveCommand
        => pickRoomierDriveCommand ??= new RelayCommand(_ =>
        {
            if (LibraryLocationPolicy.RoomiestDrive() is { } roomiest && LibraryLocationPolicy.SuggestedOnDrive(roomiest.Root) is { } path)
            {
                OnboardingLibraryPath = path;
            }
        }, () => CanPickRoomierDrive);

    private ICommand? pickRoomierDriveCommand;

    /// <summary>
    /// T117: a library inside the program folder is allowed after a warning (Keep it here / Choose another). True when
    /// it may be used.
    /// </summary>
    internal bool ConfirmLibraryLocation(LibraryLocationCheck check)
        => !check.IsInsideProgramFolder
           || confirmationService.Confirm(
               Strings.Folders_LocationInsideProgramTitle,
               LibraryLocationPolicy.InsideProgramFolderMessage,
               Strings.Folders_LocationKeepHere,
               Strings.Folders_LocationChooseAnother,
               ConfirmationKind.Normal);

    /// <summary>The typed folder changed: its hint, its drive's space, and whether Continue and Open can go on.</summary>
    private void RaiseOnboardingLocation()
    {
        OnPropertyChanged(nameof(OnboardingLocationHint));
        OnPropertyChanged(nameof(IsOnboardingLocationRefused));
        OnPropertyChanged(nameof(OnboardingFreeSpaceText));
        OnPropertyChanged(nameof(HasOnboardingFreeSpace));
        OnPropertyChanged(nameof(IsOnboardingLowSpace));
        OnPropertyChanged(nameof(CanPickRoomierDrive));
        (pickRoomierDriveCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (OnboardingContinueCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (openChosenLibraryCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private void RaiseSetupMode()
    {
        foreach (var name in new[]
                 {
                     nameof(WelcomeVisible), nameof(IsSetupMode), nameof(IsAppChromeVisible), nameof(IsLibraryPage), nameof(IsHomePage),
                     nameof(IsCatalogViewVisible), nameof(IsLibraryHeroVisible), nameof(IsLibraryAnchorPage), nameof(WindowTitle)
                 })
        {
            OnPropertyChanged(name);
        }

        // T119: the question card and the new-version strip come with an open library, never on the first-run screens.
        RaiseUpdateState();
    }

    /// <summary>
    /// Start-up has decided what to show (a library, the first-run steps, or the screen asking for a library). Until
    /// then the window keeps its usual frame, so opening the last library does not flash the setup screen.
    /// </summary>
    private void SettleStartup()
    {
        isStartupSettled = true;
        RaiseSetupMode();
    }
}
