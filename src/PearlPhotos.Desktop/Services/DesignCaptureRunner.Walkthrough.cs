using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

public static partial class DesignCaptureRunner
{
    /// <summary>
    /// T116/T117/T123, the owner's walkthrough (-Only walkthrough): the tray menu over the library, the Exit question, the
    /// warning before a library inside the program folder, Settings → General's "When the window is closed", and the
    /// first run's library step with the drive's free space (as it is here, then a pretend full drive C:). Nothing is
    /// created outside the capture's own folder: the first run never goes past its library step.
    /// </summary>
    private static async Task CaptureWalkthroughPlatformAsync(MainWindow window, LibraryShellViewModel viewModel, string? captureRoot, string outputDirectory)
    {
        // The tray menu: the same lines the icon shows, over the page (a pretend icon: nothing is added to the tray).
        var tray = new TrayController(window, viewModel, new CaptureTrayIcon());
        try
        {
            var menu = new ContextMenu { PlacementTarget = (UIElement)window.Content, Placement = PlacementMode.Relative };
            foreach (var item in tray.MenuItems())
            {
                if (item.SeparatorBefore)
                {
                    menu.Items.Add(new Separator());
                }

                menu.Items.Add(new MenuItem { Header = item.Text, IsEnabled = item.IsEnabled });
            }

            menu.HorizontalOffset = CaptureWidth - 330;
            menu.VerticalOffset = CaptureHeight - 260;
            menu.IsOpen = true;
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            await Task.Delay(300).ConfigureAwait(true);
            ParkPointerOutside(window);
            SaveLiveWindow(window, null, 1.0, Path.Combine(outputDirectory, "tray-menu.png"), menu, new Point(menu.HorizontalOffset, menu.VerticalOffset));
            Console.WriteLine($"Design capture saved: tray-menu.png  tooltip '{viewModel.TrayToolTip}'");
            menu.IsOpen = false;
        }
        finally
        {
            tray.Dispose();
        }

        SavePearlDialog(window, new PearlDialogViewModel(Strings.Tray_ExitTitle, Strings.Tray_ExitMessage, Strings.Tray_Exit, ConfirmationKind.Normal, cancelText: Strings.Tray_ExitStay),
            Path.Combine(outputDirectory, "dialog-tray-exit.png"));
        SavePearlDialog(window,
            new PearlDialogViewModel(Strings.Folders_LocationInsideProgramTitle, LibraryLocationPolicy.InsideProgramFolderMessage, Strings.Folders_LocationKeepHere,
                ConfirmationKind.Normal, cancelText: Strings.Folders_LocationChooseAnother),
            Path.Combine(outputDirectory, "dialog-library-inside-program.png"));
        Console.WriteLine("Design capture saved: dialog-tray-exit.png, dialog-library-inside-program.png");

        // Settings → General: the new row, scrolled into view.
        viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
        await viewModel.SettingsPageLoad.ConfigureAwait(true);
        viewModel.SettingsSectionCommand.Execute(LibraryShellViewModel.SettingsGeneralSection);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        (window.FindName("CloseBehaviorRow") as FrameworkElement)?.BringIntoView();
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        Save(window, Path.Combine(outputDirectory, "settings-general-close-window.png"));
        Console.WriteLine($"Design capture saved: settings-general-close-window.png  to tray {viewModel.CloseWindowToTray}");

        // The first run's library step: the suggestion on the program's drive with its free space, then a full drive.
        var work = Path.Combine(captureRoot ?? Path.GetTempPath(), "First run T117");
        Directory.CreateDirectory(work);
        var firstRun = new LibraryShellViewModel(appSettingsService: new AppSettingsService(Path.Combine(work, "settings.json")));
        var firstWindow = new MainWindow
        {
            DataContext = firstRun,
            Width = CaptureWidth,
            Height = CaptureHeight,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 0,
            Top = 0,
            ShowActivated = false
        };
        firstWindow.Show();
        var drives = LibraryLocationPolicy.Drives;
        try
        {
            await firstRun.StartAsync(null).ConfigureAwait(true);
            await ExecuteAsync(firstRun, firstRun.OnboardingContinueCommand).ConfigureAwait(true);
            await WaitForIdleAsync(firstRun).ConfigureAwait(true);
            Save(firstWindow, Path.Combine(outputDirectory, "first-run-library-free-space.png"));
            Console.WriteLine($"Design capture saved: first-run-library-free-space.png  '{firstRun.OnboardingLibraryPath}', '{firstRun.OnboardingFreeSpaceText}'");

            const long gb = 1024L * 1024 * 1024;
            LibraryLocationPolicy.Drives = () =>
            [
                new LibraryLocationPolicy.DriveSpace(@"C:\", 12 * gb, IsLocalFixed: true),
                new LibraryLocationPolicy.DriveSpace(@"D:\", 850 * gb, IsLocalFixed: true)
            ];
            firstRun.OnboardingLibraryPath = @"C:\Pearl Photos Library";
            await WaitForIdleAsync(firstRun).ConfigureAwait(true);
            Save(firstWindow, Path.Combine(outputDirectory, "first-run-library-low-space.png"));
            Console.WriteLine($"Design capture saved: first-run-library-low-space.png  low {firstRun.IsOnboardingLowSpace}, roomier {firstRun.CanPickRoomierDrive}");
        }
        finally
        {
            LibraryLocationPolicy.Drives = drives;
            firstWindow.Close();
            await firstRun.ShutdownAsync().ConfigureAwait(true);
        }
    }

    /// <summary>A tray icon that shows nothing: the capture draws the menu itself.</summary>
    private sealed class CaptureTrayIcon : ITrayIcon
    {
        public event EventHandler? OpenRequested { add { } remove { } }

        public event EventHandler<Point>? MenuRequested { add { } remove { } }

        public void Show(string toolTip)
        {
        }

        public void SetToolTip(string toolTip)
        {
        }

        public void ShowNotification(string title, string text)
        {
        }

        public void Dispose()
        {
        }
    }
}
