using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T114 and T144: pictures for the owner (Russian and English, light and dark), only when PEARL_T114_SHOTS names a folder:
/// Settings → Backups empty and with three places in their states, the add window (another drive; the photos' drive; a
/// refusal), Library health's line, the reminder on Home, the line at the bottom left, the empty Home without the top
/// import buttons, and the screen in a narrow window.
/// </summary>
public sealed class BackupsPicturesT114Tests
{
    [Fact]
    public void Pictures_of_the_backups_screen()
    {
        if (Environment.GetEnvironmentVariable("PEARL_T114_SHOTS") is not { Length: > 0 } folder)
        {
            return;
        }

        WalkthroughUiTests.RunUi(async () =>
        {
            Directory.CreateDirectory(folder);
            var themes = new ThemeManager(Application.Current.Resources, new LightSystem());
            try
            {
                foreach (var language in new[] { UiLanguage.Russian, UiLanguage.English })
                {
                    PearlLanguage.Apply(language);
                    var tag = language == UiLanguage.Russian ? "ru" : "en";
                    foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
                    {
                        themes.Apply(theme);
                        await PicturesAsync(folder, $"{tag}-{theme.ToString().ToLowerInvariant()}", narrow: language == UiLanguage.Russian && theme == AppTheme.Light);
                    }
                }
            }
            finally
            {
                themes.Apply(AppTheme.Light);
                PearlLanguage.Apply(UiLanguage.English);
            }
        });
    }

    private static async Task PicturesAsync(string folder, string tag, bool narrow)
    {
        var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        await new AppSettingsService(settingsFile).SaveAsync(new AppSettings { OnboardingCompleted = true });
        await using var screen = await BackupsScreenT114Tests.Screen.CreateAsync(settingsFile);
        var viewModel = screen.ViewModel;
        var window = Show(viewModel, 1440, 960);
        try
        {
            await viewModel.StartAsync(null);
            await viewModel.OpenLibraryAsync(screen.Paths.Root);

            // No place yet: the empty state, and Library health's line.
            await Settle();
            await viewModel.RefreshBackupsScreenAsync();
            ShowBackups(viewModel);
            await Settle();
            Save(window, Path.Combine(folder, $"backups-empty-{tag}.png"), 960);
            viewModel.NavigateToPage(LibraryShellViewModel.LibraryHealthPage);
            await Settle();
            Save(window, Path.Combine(folder, $"health-no-copies-{tag}.png"), 960);

            // A real place copied once, a photo deleted and one changed since (a copy of a deleted original, a previous
            // version), beside a network folder copying and a drive away.
            var destination = await screen.AddAndCopyAsync();
            File.Delete(Path.Combine(screen.SourceRoot, "gone.png"));
            var kept = Path.Combine(screen.SourceRoot, "kept.png");
            TestImageFactory.CreatePng(kept, 44, 44);
            File.SetLastWriteTimeUtc(kept, DateTime.UtcNow.AddMinutes(1));
            await screen.ReconcileAsync();
            var service = new PhotoBackupService(screen.Paths);
            var real = await new PhotoBackupPass(service).RunAsync((await service.GetDestinationAsync(destination.Id))!);
            var now = DateTimeOffset.UtcNow;
            // The page reads itself as it opens: opened first, then the pictures' states over it.
            ShowBackups(viewModel);
            await Settle();
            await Task.Delay(500);
            await Settle();
            viewModel.ShowPhotoBackupStatusesForCapture(
            [
                real,
                BackupsScreenT114Tests.Status("nas", @"\\NAS\Фото", @"\\NAS\Фото", PhotoBackupState.Copying, toCopy: 48_189, done: 17_900, bytes: 443L << 30, bytesDone: 164L << 30, free: 2_800L << 30),
                BackupsScreenT114Tests.Status("seagate", @"Q:\Pearl Backup\Очень длинное имя папки для резервных копий семейного архива 2003–2026", "Seagate Expansion Desk (Q:)",
                    PhotoBackupState.Waiting, toCopy: 320, bytes: 2_100L << 20, waiting: 320, lastFull: now.AddDays(-8))
            ]);
            await viewModel.ReadBackupAmountsAsync();
            var copying = viewModel.BackupPlaces[1];
            copying.Update(copying.Status with { BytesDone = 163L << 30 }, null, now);
            copying.Update(copying.Status with { BytesDone = 164L << 30 }, null, now.AddSeconds(42));
            await Settle();
            Save(window, Path.Combine(folder, $"backups-three-places-top-{tag}.png"), 0);
            var scroller = (ScrollViewer)window.FindName("BackupsScroller");
            scroller.ScrollToVerticalOffset(scroller.ViewportHeight - 80);
            await Settle();
            Save(window, Path.Combine(folder, $"backups-three-places-middle-{tag}.png"), 0);
            scroller.ScrollToEnd();
            await Settle();
            Save(window, Path.Combine(folder, $"backups-three-places-bottom-{tag}.png"), 0);
            scroller.ScrollToHome();

            // Library health: the drive away a week, the dot on its icon.
            viewModel.NavigateToPage(LibraryShellViewModel.LibraryHealthPage);
            await Settle();
            Save(window, Path.Combine(folder, $"health-drive-away-{tag}.png"), 960);

            // The line at the bottom left while it copies (with the pace measured); the previews of the test's photos aside.
            viewModel.BackgroundActivities.Complete(BackgroundActivityFeed.Kinds.Previews);
            viewModel.BackgroundActivities.Complete(BackgroundActivityFeed.Kinds.Details);
            viewModel.BackgroundActivities.Report(BackgroundActivityFeed.Kinds.Backups, 17_000, 48_189, title: PearlText.Format(Strings.BackupsScreen_ActivityTo, "E:"));
            await Task.Delay(5_500);
            viewModel.BackgroundActivities.Complete(BackgroundActivityFeed.Kinds.Previews);
            viewModel.BackgroundActivities.Complete(BackgroundActivityFeed.Kinds.Details);
            viewModel.BackgroundActivities.Report(BackgroundActivityFeed.Kinds.Backups, 17_900, 48_189, title: PearlText.Format(Strings.BackupsScreen_ActivityTo, "E:"));
            viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
            await Settle();
            await Task.Delay(400);
            SaveBottomLeft(window, Path.Combine(folder, $"sidebar-backup-line-{tag}.png"));
            viewModel.BackgroundActivities.Complete(BackgroundActivityFeed.Kinds.Backups);

            if (narrow)
            {
                var states = viewModel.PhotoBackupStatuses;
                window.Width = 1000;
                ShowBackups(viewModel);
                await Settle();
                await Task.Delay(500);
                viewModel.ShowPhotoBackupStatusesForCapture(states);
                await viewModel.ReadBackupAmountsAsync();
                await Settle();
                Save(window, Path.Combine(folder, $"backups-narrow-window-{tag}.png"), 0);
                window.Width = 1440;
            }

            // The menu item in each state (D45): nothing (no place), a check, copying, a dot, a red dot.
            viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
            var menu = new (string Name, PhotoBackupStatus[] States)[]
            {
                ("none", []),
                ("ok", [BackupsScreenT114Tests.Status("e", @"E:\Pearl Photos Backup", "E:", PhotoBackupState.AllCopied, lastFull: now)]),
                ("copying", [BackupsScreenT114Tests.Status("e", @"E:\Pearl Photos Backup", "E:", PhotoBackupState.Copying, toCopy: 100, done: 40, bytes: 1000, bytesDone: 400)]),
                ("files-wait", [BackupsScreenT114Tests.Status("e", @"Q:\Pearl Backup", "Seagate (Q:)", PhotoBackupState.Waiting, toCopy: 320, waiting: 320, lastFull: now.AddDays(-2))]),
                ("stopped", [BackupsScreenT114Tests.Status("e", @"E:\Pearl Photos Backup", "E:", PhotoBackupState.Error, error: "Access is denied.")])
            };
            foreach (var (name, states) in menu)
            {
                viewModel.ShowPhotoBackupStatusesForCapture(states);
                await Settle();
                SaveMenu(window, Path.Combine(folder, $"menu-{name}-{tag}.png"));
            }

            // The item chosen, on its page.
            viewModel.ShowPhotoBackupStatusesForCapture(menu[1].States);
            ShowBackups(viewModel);
            await Settle();
            await Task.Delay(500);
            viewModel.ShowPhotoBackupStatusesForCapture(menu[1].States);
            await Settle();
            SaveMenu(window, Path.Combine(folder, $"menu-chosen-{tag}.png"));

            // Settings keeps one link to the page (D45).
            viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
            await Settle();
            Save(window, Path.Combine(folder, $"settings-link-{tag}.png"), 0);
        }
        finally
        {
            window.Close();
        }

        // The add window: another drive (what it copies, free space), the photos' own drive, a refusal, short of space.
        await AddWindowAsync(folder, tag, "add-other-drive", new PhotoBackupPlaceCheck(PhotoBackupPlaceKind.Empty, @"E:\Pearl Photos Backup", null, false), 1_600L << 30);
        await AddWindowAsync(folder, tag, "add-same-drive", new PhotoBackupPlaceCheck(PhotoBackupPlaceKind.Empty, @"D:\Копии фото", null, true), 900L << 30);
        await AddWindowAsync(folder, tag, "add-refused", new PhotoBackupPlaceCheck(PhotoBackupPlaceKind.NotEmpty, @"E:\Документы", Strings.Backup_PlaceNotEmpty, false), 1_600L << 30);
        await AddWindowAsync(folder, tag, "add-short-of-space", new PhotoBackupPlaceCheck(PhotoBackupPlaceKind.Empty, @"F:\Pearl Backup", null, false), 120L << 30);

        // Home: the empty library without the top import buttons (T144), then the reminder after a large folder.
        await HomeAsync(folder, tag);
    }

    private static async Task AddWindowAsync(string folder, string tag, string name, PhotoBackupPlaceCheck check, long free)
    {
        var dialog = new AddBackupPlaceViewModel(
            _ => Task.FromResult(check),
            _ => (free, 2_000L << 30),
            _ => Task.FromResult<string?>(null),
            () => null,
            new PhotoBackupAmount(48_189, 443L << 30));
        dialog.Path = check.Path;
        await dialog.Checking;
        var window = new AddBackupPlaceWindow(dialog)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -20_000, Top = -20_000, ShowActivated = false, ShowInTaskbar = false
        };
        window.Show();
        try
        {
            await Settle();
            Save(window, Path.Combine(folder, $"{name}-{tag}.png"), 0, background: true);
        }
        finally
        {
            window.Close();
        }
    }

    private static async Task HomeAsync(string folder, string tag)
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var settings = new AppSettingsService(Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json"));
        await settings.SaveAsync(new AppSettings { OnboardingCompleted = true });
        var viewModel = new LibraryShellViewModel(appSettingsService: settings);
        var window = Show(viewModel, 1440, 960);
        try
        {
            await viewModel.StartAsync(null);
            await viewModel.OpenLibraryAsync(root);
            viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
            await Settle();
            Save(window, Path.Combine(folder, $"home-empty-no-top-import-{tag}.png"), 0);

            var photos = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "Фото");
            Directory.CreateDirectory(photos);
            for (var number = 1; number <= 6; number++)
            {
                TestImageFactory.CreatePng(Path.Combine(photos, $"IMG_{number:0000}.png"), 640, 480);
            }

            viewModel.ImportSourcePath = photos;
            await viewModel.AddFolderInPlaceAsync();
            await viewModel.RefreshAllAsync();
            // The folder was small: the reminder is shown as after a large one.
            viewModel.NoteFolderAddedForBackupReminder(LibraryShellViewModel.BackupReminderMinFiles);
            await viewModel.BackupReminderCheck;
            viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
            await Settle();
            await Task.Delay(400);
            Save(window, Path.Combine(folder, $"home-reminder-{tag}.png"), 0);
        }
        finally
        {
            window.Close();
            await viewModel.ShutdownAsync();
        }
    }

    private static Task Settle() => WalkthroughUiTests.SettleAsync();

    /// <summary>The Backups page (D45).</summary>
    private static void ShowBackups(LibraryShellViewModel viewModel) => viewModel.NavigateToPage(LibraryShellViewModel.BackupsPage);

    /// <summary>The menu around the Backups item: Manage and Settings.</summary>
    private static void SaveMenu(MainWindow window, string path)
    {
        var item = (FrameworkElement)window.FindName("BackupsNavItem");
        var at = item.TranslatePoint(new Point(0, 0), window);
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var top = Math.Max(0, (int)at.Y - 200);
        Write(new System.Windows.Media.Imaging.CroppedBitmap(bitmap, new Int32Rect(0, top, 262, Math.Min(300, (int)window.ActualHeight - top))), path);
    }

    internal static MainWindow Show(LibraryShellViewModel viewModel, double width, double height)
    {
        var window = new MainWindow
        {
            DataContext = viewModel, Width = width, Height = height, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20_000, Top = -20_000, ShowActivated = false, ShowInTaskbar = false
        };
        window.Show();
        return window;
    }

    /// <param name="height">The top this high (0: the whole window).</param>
    internal static void Save(Window window, string path, double height, bool background = false)
    {
        var width = (int)window.ActualWidth;
        var full = (int)window.ActualHeight;
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, full, 96, 96, PixelFormats.Pbgra32);
        if (background)
        {
            // A dialog has a transparent frame: drawn on the page's background so it reads as it shows.
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.DrawRectangle((Brush)Application.Current.Resources["AppBackgroundBrush"], null, new Rect(0, 0, width, full));
                context.DrawRectangle(new VisualBrush(window), null, new Rect(0, 0, width, full));
            }

            bitmap.Render(visual);
        }
        else
        {
            bitmap.Render(window);
        }

        System.Windows.Media.Imaging.BitmapSource source = bitmap;
        if (height > 0 && height < full)
        {
            source = new System.Windows.Media.Imaging.CroppedBitmap(bitmap, new Int32Rect(0, 0, width, (int)height));
        }

        Write(source, path);
    }

    /// <summary>The bottom left of the window: the sidebar's library card with its line.</summary>
    private static void SaveBottomLeft(Window window, string path)
    {
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        Write(new System.Windows.Media.Imaging.CroppedBitmap(bitmap, new Int32Rect(0, (int)window.ActualHeight - 260, 520, 260)), path);
    }

    internal static void Write(System.Windows.Media.Imaging.BitmapSource bitmap, string path)
    {
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    internal sealed class LightSystem : ISystemThemeSource
    {
        public bool AppsUseDarkTheme => false;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }
    }
}
