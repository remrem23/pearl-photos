using System.Windows;
using System.Windows.Media;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T138, T139, T141, T142: pictures for the owner, in Russian, light and dark, only when PEARL_T138_SHOTS names a folder
/// (a normal run writes nothing): the first run (both steps), the empty Home, and the iPhone page with the card before
/// the first import, the red bar (short list, and iCloud) and the help opened.
/// </summary>
public sealed class Beta5PicturesTests
{
    [Fact]
    public void Pictures_of_the_first_run_and_the_iPhone_help()
    {
        if (Environment.GetEnvironmentVariable("PEARL_T138_SHOTS") is not { Length: > 0 } folder)
        {
            return;
        }

        WalkthroughUiTests.RunUi(async () =>
        {
            Directory.CreateDirectory(folder);
            PearlLanguage.Apply(UiLanguage.Russian);
            var themes = new ThemeManager(Application.Current.Resources, new LightSystem());
            try
            {
                foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
                {
                    themes.Apply(theme);
                    await FirstRunAsync(folder, theme);
                    await IPhonePageAsync(folder, theme);
                }
            }
            finally
            {
                themes.Apply(AppTheme.Light);
                PearlLanguage.Apply(UiLanguage.English);
            }
        });
    }

    private static async Task FirstRunAsync(string folder, AppTheme theme)
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(Path.Combine(root, "settings.json")));
        var window = Show(viewModel);
        try
        {
            await viewModel.StartAsync(null);
            await WalkthroughUiTests.SettleAsync();
            Save(window, Path.Combine(folder, $"first-run-1-welcome-{theme}.png"));
            await viewModel.ContinueOnboardingAsync();
            viewModel.OnboardingLibraryPath = Path.Combine(root, "Pearl Library");
            await WalkthroughUiTests.SettleAsync();
            Save(window, Path.Combine(folder, $"first-run-2-library-{theme}.png"));
            await viewModel.ContinueOnboardingAsync();
            await WalkthroughUiTests.SettleAsync();
            await Task.Delay(300);
            Save(window, Path.Combine(folder, $"home-empty-{theme}.png"));
        }
        finally
        {
            window.Close();
            await viewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    private static async Task IPhonePageAsync(string folder, AppTheme theme)
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var settings = new AppSettingsService(Path.Combine(root, "settings.json"));
        await settings.SaveAsync(new AppSettings { OnboardingCompleted = true });
        var phone = new IPhoneImportPageTests.FakePhone();
        var scanner = new WindowsIPhoneMediaScanner(phone, phone);
        var coordinator = new DesktopLibraryCoordinator(
            iphoneDeviceDetector: phone,
            iphoneMediaScanner: scanner,
            iphoneImportExecutor: new IPhoneImportExecutor(scanner, phone));
        var viewModel = new LibraryShellViewModel(coordinator: coordinator, appSettingsService: settings);
        var window = Show(viewModel);
        try
        {
            await viewModel.StartAsync(null);
            await viewModel.OpenLibraryAsync(Path.Combine(root, "Library"));
            viewModel.NavigateToPage(LibraryShellViewModel.ImportIPhonePage);

            // A new iPhone, before its first scan: the card.
            phone.State = IPhoneImportPageTests.FakePhone.Connection.Ready;
            await viewModel.RefreshIPhoneDevicesAsync();
            await WaitAsync(() => viewModel.IsIPhoneFirstTipsVisible);
            await WalkthroughUiTests.SettleAsync();
            Save(window, Path.Combine(folder, $"iphone-first-card-{theme}.png"));

            // Scanned; then the iPhone showed only part of its list: the red bar, and the help opened on its point.
            viewModel.IPhoneFirstTipsSkipCommand.Execute(null);
            await viewModel.ScanIPhoneAsync();
            viewModel.ShowIPhoneHiddenForCapture(["DCIM/101APPLE", "DCIM/102APPLE"], shown: 9);
            viewModel.IsIPhoneHelpOpen = false;
            await WalkthroughUiTests.SettleAsync();
            Save(window, Path.Combine(folder, $"iphone-banner-{theme}.png"));

            viewModel.IsIPhoneHelpOpen = true;
            await WalkthroughUiTests.SettleAsync();
            (Find(window, "IPhoneHelp") ?? throw new InvalidOperationException("no help")).BringIntoView();
            await WalkthroughUiTests.SettleAsync();
            Save(window, Path.Combine(folder, $"iphone-help-open-{theme}.png"));

            // Likely iCloud (T140): the bar says that instead.
            viewModel.IPhoneICloudSuspected = true;
            viewModel.IsIPhoneHelpOpen = false;
            await WalkthroughUiTests.SettleAsync();
            Save(window, Path.Combine(folder, $"iphone-banner-icloud-{theme}.png"));
            viewModel.IPhoneICloudSuspected = false;
        }
        finally
        {
            window.Close();
            await viewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var wait = 0; wait < 200 && !condition(); wait++)
        {
            await Task.Delay(25);
        }
    }

    /// <summary>A named element inside a view of its own (the window's FindName doesn't see into a UserControl).</summary>
    private static FrameworkElement? Find(DependencyObject parent, string name)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is FrameworkElement { Name: var childName } element && childName == name)
            {
                return element;
            }

            if (Find(child, name) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static MainWindow Show(LibraryShellViewModel viewModel)
    {
        var window = new MainWindow
        {
            DataContext = viewModel, Width = 1440, Height = 960, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20_000, Top = -20_000, ShowActivated = false, ShowInTaskbar = false
        };
        window.Show();
        return window;
    }

    private static void Save(Window window, string path)
    {
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private sealed class LightSystem : ISystemThemeSource
    {
        public bool AppsUseDarkTheme => false;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }
    }
}
