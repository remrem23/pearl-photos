using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T115: what the owner found walking through the beta. Every "Show in Explorer" works and is not pale; a failure goes
/// when the person moves on; removed folders leave the list; Pearl Originals says what it is, whole. Temporary
/// libraries and settings only; Explorer is a fake.
/// </summary>
[Trait("Category", "Slow")]
public sealed class WalkthroughUiTests
{
    [Fact]
    public void Every_Show_in_Explorer_in_Settings_and_Library_health_is_enabled_and_opens_an_existing_folder()
        => RunUi(async () =>
        {
            var root = TestLibraryFactory.CreateTempLibraryPath();
            var settingsFolder = TestLibraryFactory.CreateTempLibraryPath();
            var source = TestLibraryFactory.CreateTempLibraryPath();
            Directory.CreateDirectory(source);
            TestImageFactory.CreateJpeg(Path.Combine(source, "in-place.jpg"));
            var settings = new AppSettingsService(Path.Combine(settingsFolder, "settings.json"));
            await settings.SaveAsync(new AppSettings { OnboardingCompleted = true });
            var folders = new RecordingFolderActions();
            // Made before the library opens, as in the app: the commands were asked once, then never again.
            var viewModel = new LibraryShellViewModel(appSettingsService: settings, folderActionService: folders);
            var window = Show(viewModel);
            try
            {
                await viewModel.StartAsync(null);
                await viewModel.OpenLibraryAsync(root);
                viewModel.ImportSourcePath = source;
                await viewModel.AddFolderInPlaceAsync();
                viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
                await viewModel.SettingsPageLoad;
                // T150: the Backups page's Open catalog copies folder shows only once there is a copy.
                await viewModel.BackupDatabaseAsync();
                viewModel.DismissNotice();
                var expected = new List<string>();
                foreach (var section in new[] { LibraryShellViewModel.SettingsLibrarySection, LibraryShellViewModel.SettingsBackupsSection, LibraryShellViewModel.SettingsAdvancedSection })
                {
                    // Backups' folders are on its own page (D45; T186: Settings has a short section that leads there); the
                    // others are Settings' sections.
                    if (section == LibraryShellViewModel.SettingsBackupsSection)
                    {
                        viewModel.NavigateToPage(LibraryShellViewModel.BackupsPage);
                    }
                    else
                    {
                        viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
                        viewModel.SettingsSectionCommand.Execute(section);
                    }
                    await SettleAsync();
                    var buttons = ExplorerButtons(window, viewModel);
                    Assert.True(buttons.Count > 0, $"{section}: no Show in Explorer button found");
                    foreach (var button in buttons)
                    {
                        Assert.True(button.IsEnabled, $"{section}: a Show in Explorer button is pale ({button.ToolTip ?? button.Content})");
                        Invoke(button);
                    }
                }

                Assert.True(window.ShowLibraryInExplorerButton.IsEnabled);
                viewModel.NavigateToPage(LibraryShellViewModel.LibraryHealthPage);
                await SettleAsync();
                var logs = (Button)window.FindName("OpenLogsFolderButton");
                Assert.True(logs.IsEnabled, "Open logs folder is pale");
                Invoke(logs);

                Assert.False(viewModel.HasSettingsNotice, viewModel.SettingsNotice);
                Assert.False(viewModel.IsNoticeVisible, viewModel.NoticeText);
                Assert.Contains(Path.GetFullPath(root), folders.OpenedFolders.Select(Path.GetFullPath));
                Assert.Contains(Path.GetFullPath(source), folders.OpenedFolders.Select(Path.GetFullPath));
                Assert.All(folders.OpenedFolders, folder => Assert.True(Path.IsPathRooted(folder) && Directory.Exists(folder), $"not a folder on disk: {folder}"));
            }
            finally
            {
                window.Close();
                await viewModel.ShutdownAsync();
                TestLibraryFactory.DeleteTempLibrary(root);
                TestLibraryFactory.DeleteTempLibrary(settingsFolder);
                TestLibraryFactory.DeleteTempLibrary(source);
            }
        });

    [Fact]
    public async Task A_photo_shows_in_Explorer_from_its_menu_and_its_details_wherever_its_original_is()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        var copied = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(copied);
        TestImageFactory.CreateJpeg(Path.Combine(source, "in-place.jpg"));
        TestImageFactory.CreateJpeg(Path.Combine(copied, "copied.jpg"), 900, 600);
        var files = new RecordingFileActions();
        var viewModel = new LibraryShellViewModel(
            appSettingsService: new AppSettingsService(Path.Combine(root + "-settings", "settings.json")),
            assetFileActionService: files,
            confirmationService: new Yes());
        try
        {
            await viewModel.OpenLibraryAsync(root);
            viewModel.ImportSourcePath = source;
            await viewModel.AddFolderInPlaceAsync();
            viewModel.ImportSourcePath = copied;
            await viewModel.ScanImportFolderPreviewAsync();
            await viewModel.ImportFolderAsync();
            await viewModel.RefreshAllAsync();
            var tiles = viewModel.TimelineGroups.SelectMany(group => group.Items).ToList();
            Assert.Equal(2, tiles.Count);
            foreach (var tile in tiles)
            {
                viewModel.PrepareContextAsset(tile);
                Assert.True(viewModel.ShowContextAssetInFolderCommand.CanExecute(null));
                viewModel.ShowContextAssetInFolderCommand.Execute(null);
                await viewModel.SelectAssetAsync(tile);
                Assert.True(viewModel.OpenSelectedInExplorerCommand.CanExecute(null), "details: Show in Explorer is pale");
                await viewModel.OpenSelectedInExplorerAsync();
                Assert.False(viewModel.IsNoticeError, viewModel.NoticeText);
            }

            Assert.Equal(4, files.Revealed.Count);
            Assert.All(files.Revealed, path => Assert.True(File.Exists(path), path));
            Assert.Contains(files.Revealed, path => path.StartsWith(Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase));
            Assert.Contains(files.Revealed, path => path.StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            await viewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(root + "-settings");
            TestLibraryFactory.DeleteTempLibrary(source);
            TestLibraryFactory.DeleteTempLibrary(copied);
        }
    }

    [Fact]
    public async Task A_failure_goes_when_the_person_moves_on_and_the_Settings_notice_has_a_close_button()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var folders = new RecordingFolderActions { Failure = new IOException("The folder is not there.") };
        var viewModel = new LibraryShellViewModel(
            appSettingsService: new AppSettingsService(Path.Combine(root + "-settings", "settings.json")),
            folderActionService: folders);
        try
        {
            await viewModel.OpenLibraryAsync(root);

            // The window's red bar (a photo's original not found) goes on the way to another page…
            viewModel.ShowError("Can't show in Explorer: the original wasn't found.");
            Assert.True(viewModel.IsNoticeError);
            viewModel.NavigateCommand.Execute(LibraryShellViewModel.SettingsPage);
            await viewModel.SettingsPageLoad;
            Assert.False(viewModel.IsNoticeVisible);

            // …and when the next thing is done.
            viewModel.ShowError("Something failed.");
            folders.Failure = null;
            viewModel.ShowLibraryInExplorerCommand.Execute(null);
            Assert.False(viewModel.IsNoticeVisible);

            // The page's own notice: goes with another section, and with its ×.
            folders.Failure = new IOException("The folder is not there.");
            viewModel.SettingsSectionCommand.Execute(LibraryShellViewModel.SettingsLibrarySection);
            viewModel.ShowLibraryInExplorerCommand.Execute(null);
            Assert.True(viewModel.HasSettingsNotice);
            viewModel.SettingsSectionCommand.Execute(LibraryShellViewModel.SettingsAdvancedSection);
            Assert.False(viewModel.HasSettingsNotice);
            viewModel.ShowLibraryInExplorerCommand.Execute(null);
            Assert.True(viewModel.HasSettingsNotice);
            viewModel.DismissSettingsNoticeCommand.Execute(null);
            Assert.False(viewModel.HasSettingsNotice);
            // The same section again keeps it (nothing moved on).
            viewModel.ShowLibraryInExplorerCommand.Execute(null);
            viewModel.SettingsSectionCommand.Execute(LibraryShellViewModel.SettingsAdvancedSection);
            Assert.True(viewModel.HasSettingsNotice);
        }
        finally
        {
            await viewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(root + "-settings");
        }
    }

    [Fact]
    public void The_notice_on_the_Settings_page_has_its_close_button()
    {
        var xaml = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        var bar = xaml[xaml.IndexOf("x:Name=\"SettingsNoticeBar\"", StringComparison.Ordinal)..];
        bar = bar[..bar.IndexOf("</Border>", StringComparison.Ordinal)];
        Assert.Contains("Command=\"{Binding DismissSettingsNoticeCommand}\"", bar);
    }

    [Fact]
    public async Task A_removed_folder_leaves_the_list_and_Pearl_Originals_says_what_it_is()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(source);
        TestImageFactory.CreateJpeg(Path.Combine(source, "in-place.jpg"));
        var viewModel = new LibraryShellViewModel(
            appSettingsService: new AppSettingsService(Path.Combine(root + "-settings", "settings.json")),
            confirmationService: new Yes());
        try
        {
            await viewModel.OpenLibraryAsync(root);
            viewModel.ImportSourcePath = source;
            await viewModel.AddFolderInPlaceAsync();
            viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
            await viewModel.SettingsPageLoad;
            var row = viewModel.LibraryFolders.Single(candidate => candidate.AbsoluteRootPath == Path.GetFullPath(source));

            viewModel.RemoveFolderCommand.Execute(row);
            await viewModel.SettingsWork;
            viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
            await viewModel.SettingsPageLoad;

            var left = Assert.Single(viewModel.LibraryFolders);
            Assert.True(left.IsPearlOriginals);
            Assert.Equal(
                "A folder inside the library. Pearl copies photos here when importing from an iPhone, unless you chose a folder of your own. It can't be removed: it is part of the library.",
                left.LocationLabel);
            Assert.True(File.Exists(Path.Combine(source, "in-place.jpg")));
        }
        finally
        {
            await viewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(root + "-settings");
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public void Pearl_Originals_caption_is_whole_and_wrapped_in_the_window()
        => RunUi(async () =>
        {
            var root = TestLibraryFactory.CreateTempLibraryPath();
            var settingsFolder = TestLibraryFactory.CreateTempLibraryPath();
            var settings = new AppSettingsService(Path.Combine(settingsFolder, "settings.json"));
            await settings.SaveAsync(new AppSettings { OnboardingCompleted = true });
            var viewModel = new LibraryShellViewModel(appSettingsService: settings);
            var window = Show(viewModel);
            window.Width = 1120;
            try
            {
                await viewModel.StartAsync(null);
                await viewModel.OpenLibraryAsync(root);
                viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
                await viewModel.SettingsPageLoad;
                viewModel.SettingsSectionCommand.Execute(LibraryShellViewModel.SettingsLibrarySection);
                await SettleAsync();
                var caption = FindAll<TextBlock>(window).Single(block => block.Name == "LibraryFolderLocation" && block.DataContext is LibraryFolderRowViewModel { IsPearlOriginals: true });
                Assert.Equal(TextWrapping.Wrap, caption.TextWrapping);
                Assert.Equal(TextTrimming.None, caption.TextTrimming);
                Assert.True(caption.ActualHeight > caption.FontSize * 2, $"one line only ({caption.ActualHeight:0}) at 1 120 px: the sentence does not wrap");
            }
            finally
            {
                window.Close();
                await viewModel.ShutdownAsync();
                TestLibraryFactory.DeleteTempLibrary(root);
                TestLibraryFactory.DeleteTempLibrary(settingsFolder);
            }
        });

    [Fact]
    public void Pearl_has_its_icon_in_every_size_on_both_exes_and_every_window()
    {
        var root = RepositoryRoot();
        var ico = File.ReadAllBytes(Path.Combine(root, "src", "PearlPhotos.Desktop", "Assets", "Brand", "PearlPhotos.ico"));
        Assert.Equal(0, BitConverter.ToInt16(ico, 0));
        Assert.Equal(1, BitConverter.ToInt16(ico, 2));
        var sizes = Enumerable.Range(0, BitConverter.ToInt16(ico, 4)).Select(entry => ico[6 + entry * 16] == 0 ? 256 : ico[6 + entry * 16]).ToArray();
        Assert.Equal([16, 20, 24, 32, 40, 48, 64, 256], sizes);

        // The built programs carry it: what Explorer, the taskbar and Start show. T148: built where this test run built
        // them, src\<project>in or the gate's artifacts\gate-buildin\<project> (PEARL_BUILD_ROOT), whichever has them.
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        string? Built(string project, string framework, string exe)
            => new[]
                {
                    Path.Combine(root, "src", project, "bin", configuration, framework, exe),
                    Path.Combine(root, "artifacts", "gate-build", "bin", project, configuration, framework, exe)
                }
                .Where(File.Exists)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        var desktop = Built("PearlPhotos.Desktop", "net8.0-windows", "PearlPhotos.Desktop.exe");
        Assert.True(desktop is not null, "Pearl was not built");
        foreach (var exe in new[] { desktop, Built("PearlPhotos.App", "net8.0", "PearlPhotos.App.exe") }.OfType<string>())
        {
            Assert.True(ExtractIconEx(exe, -1, IntPtr.Zero, IntPtr.Zero, 0) > 0, $"{exe} has no icon");
        }

        // Every window says so itself (the taskbar and Alt+Tab take the window's icon).
        var windows = Directory.GetFiles(Path.Combine(root, "src", "PearlPhotos.Desktop"), "*.xaml")
            .Where(file => File.ReadAllText(file).TrimStart('﻿').StartsWith("<Window ", StringComparison.Ordinal)).ToList();
        Assert.True(windows.Count >= 11);
        Assert.All(windows, file => Assert.Contains("Icon=\"/PearlPhotos.Desktop;component/Assets/Brand/PearlPhotos.ico\"", File.ReadAllText(file)));
        Assert.Contains(@"SetupIconFile=..\src\PearlPhotos.Desktop\Assets\Brand\PearlPhotos.ico", File.ReadAllText(Path.Combine(root, "installer", "PearlPhotos.iss")));
    }

    [Fact]
    public void The_windows_show_the_icon()
        => RunUi(async () =>
        {
            var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json")));
            var window = Show(viewModel);
            var dialog = new PearlDialogWindow(PearlPhotos.Desktop.App.OpenPhotosQuestion());
            try
            {
                await SettleAsync();
                Assert.NotNull(window.Icon);
                Assert.NotNull(dialog.Icon);
                Assert.True(window.Icon.Width > 0);
            }
            finally
            {
                dialog.Close();
                window.Close();
                await viewModel.ShutdownAsync();
            }
        });

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, IntPtr large, IntPtr small, uint count);

    /// <summary>T121: the end of "Show in place" in the owner's words: снимки first, then photos and videos, then the files.</summary>
    [Fact]
    public void The_end_of_Show_in_place_counts_items_then_photos_and_videos_then_files()
    {
        var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json")));
        var result = new PearlPhotos.Import.LibraryRootReconcileResult("f", true, 62_608, 35_927, 62_608, 0, 0, 0, 0, 62_608, TimeSpan.Zero)
        {
            SkippedByType = new Dictionary<string, int> { [".xmp"] = 20_000, [".aae"] = 15_000, [".json"] = 927 }
        };
        var before = new LibraryCounts(10, 8, 2, 0, 1, 0, 11, 0);
        var after = new LibraryCounts(45_130, 39_843, 5_287, 0, 17_489, 339, 62_618, 40_000);
        var added = LibraryShellViewModel.CountAdded(result, before, after);
        Assert.Equal(new LibraryShellViewModel.FolderAddCounts(45_120, 39_835, 5_285, 17_488, 0), added);

        string N(int value) => PearlPhotos.Core.Localization.PearlFormat.Number(value);
        PearlPhotos.Core.Localization.PearlLanguage.Apply(PearlPhotos.Core.Localization.UiLanguage.Russian);
        try
        {
            viewModel.ShowFolderAddSummary(result, added);
            Assert.Equal($"{N(39_835)} фото · {N(5_285)} видео · из них {N(17_488)} Live Photo (фото и его видео — один снимок)", viewModel.FolderImportKindsLine);
            Assert.Equal($"Прочитано {N(62_608)} файлов · {N(35_927)} других файлов пропущено (XMP, AAE и т. п.)", viewModel.FolderImportFilesLine);
            Assert.Equal([$"XMP: {N(20_000)}", $"AAE: {N(15_000)}", $"JSON: {N(927)}"], viewModel.FolderImportSkippedDetails);
            Assert.Equal($"Добавлено {N(45_120)} снимков", PearlPhotos.Core.Localization.PearlText.Plural(PearlPhotos.Core.Localization.Strings.FolderImport_TitleItemsAdded, 45_120));
            Assert.Equal("Открыть «Все фото»", PearlPhotos.Core.Localization.Strings.FolderImport_OpenAllPhotos);

            // Items not yet known as photo or video: "… Pearl ещё разбирает N".
            viewModel.ShowFolderAddSummary(result, added with { Photos = 39_000, StillSorting = 835 });
            Assert.EndsWith($" · Pearl ещё разбирает {N(835)}", viewModel.FolderImportKindsLine, StringComparison.Ordinal);

            // The calm line of the work that goes on, on the page and in the sidebar, with the same numbers.
            viewModel.UpdatePhotoDetailsProgress(62_544, 64);
            viewModel.UpdatePhotoDetailsProgress(50_208, 12_336);
            Assert.Equal($"Pearl доделывает даты и превью: {N(12_400)} из {N(62_608)}", viewModel.FolderImportBackgroundLine);
            Assert.Equal($"Pearl доделывает даты и превью: {N(12_400)} из {N(62_608)}", viewModel.SidebarLibraryStatusText);
            viewModel.UpdatePhotoDetailsProgress(0);
            Assert.False(viewModel.HasFolderImportBackgroundLine);
        }
        finally
        {
            PearlPhotos.Core.Localization.PearlLanguage.Apply(PearlPhotos.Core.Localization.UiLanguage.English);
        }
    }

    /// <summary>
    /// The changed places, in Russian, light and dark, for a person to look at. Written only when PEARL_T115_SHOTS names a
    /// folder: a normal test run writes nothing.
    /// </summary>
    [Fact]
    public void Pictures_of_the_changed_places()
    {
        if (Environment.GetEnvironmentVariable("PEARL_T115_SHOTS") is not { Length: > 0 } folder)
        {
            return;
        }

        RunUi(async () =>
        {
            Directory.CreateDirectory(folder);
            PearlPhotos.Core.Localization.PearlLanguage.Apply(PearlPhotos.Core.Localization.UiLanguage.Russian);
            var themes = new ThemeManager(Application.Current.Resources, new LightSystem());
            var root = TestLibraryFactory.CreateTempLibraryPath();
            var settingsFolder = TestLibraryFactory.CreateTempLibraryPath();
            var source = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "Фото с телефона");
            Directory.CreateDirectory(source);
            for (var number = 1; number <= 6; number++)
            {
                TestImageFactory.CreatePng(Path.Combine(source, $"IMG_{number:0000}.png"), 640, 480);
            }

            File.WriteAllText(Path.Combine(source, "IMG_0001.xmp"), "<x/>");
            File.WriteAllText(Path.Combine(source, "IMG_0002.xmp"), "<x/>");
            File.WriteAllText(Path.Combine(source, "IMG_0003.aae"), "<x/>");
            var settings = new AppSettingsService(Path.Combine(settingsFolder, "settings.json"));
            await settings.SaveAsync(new AppSettings { OnboardingCompleted = true });
            var folders = new RecordingFolderActions();
            var viewModel = new LibraryShellViewModel(appSettingsService: settings, folderActionService: folders);
            var window = Show(viewModel);
            try
            {
                await viewModel.StartAsync(null);
                await viewModel.OpenLibraryAsync(root);
                viewModel.NavigateToPage(LibraryShellViewModel.ImportFolderPage);
                viewModel.ImportSourcePath = source;
                await viewModel.ScanImportFolderPreviewAsync();
                await viewModel.AddFolderInPlaceAsync();
                await SettleAsync();
                foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
                {
                    themes.Apply(theme);
                    // The end of "Show in place", with the work that goes on after it (here and in the sidebar).
                    viewModel.NavigateToPage(LibraryShellViewModel.ImportFolderPage);
                    viewModel.UpdatePhotoDetailsProgress(62_544, 64);
                    viewModel.UpdatePhotoDetailsProgress(50_208, 12_336);
                    await SettleAsync();
                    Save(window, Path.Combine(folder, $"import-result-{theme}.png"));
                    viewModel.UpdatePhotoDetailsProgress(0);

                    // Settings → Library: Show in Explorer (no longer pale), Pearl Originals whole, the notice with its ×.
                    viewModel.NavigateCommand.Execute(LibraryShellViewModel.SettingsPage);
                    await viewModel.SettingsPageLoad;
                    viewModel.SettingsSectionCommand.Execute(LibraryShellViewModel.SettingsLibrarySection);
                    folders.Failure = new IOException("Папка недоступна.");
                    viewModel.ShowLibraryInExplorerCommand.Execute(null);
                    folders.Failure = null;
                    await SettleAsync();
                    Save(window, Path.Combine(folder, $"settings-library-{theme}.png"));
                    viewModel.DismissSettingsNoticeCommand.Execute(null);

                    viewModel.NavigateCommand.Execute(LibraryShellViewModel.HomeNavigation);
                    await SettleAsync();
                    Save(window, Path.Combine(folder, $"home-{theme}.png"));
                }
            }
            finally
            {
                themes.Apply(AppTheme.Light);
                PearlPhotos.Core.Localization.PearlLanguage.Apply(PearlPhotos.Core.Localization.UiLanguage.English);
                window.Close();
                await viewModel.ShutdownAsync();
                TestLibraryFactory.DeleteTempLibrary(root);
                TestLibraryFactory.DeleteTempLibrary(settingsFolder);
            }
        });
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

    // Helpers ------------------------------------------------------------------------------------------------------------

    private static List<Button> ExplorerButtons(Window window, LibraryShellViewModel viewModel)
    {
        var commands = new ICommand[]
        {
            viewModel.ShowLibraryInExplorerCommand, viewModel.OpenFolderInExplorerCommand, viewModel.OpenDataLocationCommand,
            viewModel.OpenBackupsFolderCommand
        };
        return FindAll<Button>(window).Where(button => button.IsVisible && button.Command is not null && commands.Contains(button.Command)).ToList();
    }

    private static void Invoke(Button button)
    {
        var provider = (IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!;
        provider.Invoke();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
    }

    internal static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is T match)
            {
                yield return match;
            }

            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
            {
                stack.Push(VisualTreeHelper.GetChild(node, index));
            }
        }
    }

    private static MainWindow Show(LibraryShellViewModel viewModel)
    {
        var window = new MainWindow
        {
            DataContext = viewModel,
            Width = 1440,
            Height = 1000,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20_000,
            Top = -20_000,
            ShowActivated = false,
            ShowInTaskbar = false
        };
        window.Show();
        return window;
    }

    internal static async Task SettleAsync()
    {
        for (var pass = 0; pass < 3; pass++)
        {
            await Task.Delay(40);
            await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }

    internal static void RunUi(Func<Task> test, TimeSpan? limit = null)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var frame = new DispatcherFrame();
            _ = RunAsync().ContinueWith(_ => frame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext());
            Dispatcher.PushFrame(frame);
            dispatcher.InvokeShutdown();

            async Task RunAsync()
            {
                try
                {
                    ViewerLiveTests.EnsureApplicationResources();
                    var app = Application.Current!;
                    app.Resources["BoolToVisibility"] = app.TryFindResource("BoolToVisibility") ?? new BooleanToVisibilityConverter();
                    app.Resources["PageEqualsConverter"] = app.TryFindResource("PageEqualsConverter") ?? new PageEqualsConverter();
                    app.Resources["PhotoTileWidthConverter"] = app.TryFindResource("PhotoTileWidthConverter") ?? new PhotoTileWidthConverter();
                    app.Resources["FillWhenTrue"] = app.TryFindResource("FillWhenTrue") ?? new IconVariantConverter();
                    await test();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(limit ?? TimeSpan.FromMinutes(3)), "the window test did not finish");
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }

    internal static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PearlPhotos.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }

    private sealed class RecordingFolderActions : IFolderActionService
    {
        public Exception? Failure { get; set; }

        public List<string> OpenedFolders { get; } = [];

        public void OpenFolder(string absoluteFolderPath)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            OpenedFolders.Add(absoluteFolderPath);
        }

        public void OpenDocument(string absoluteFilePath)
        {
        }

        public void CopyText(string text)
        {
        }
    }

    private sealed class RecordingFileActions : IAssetFileActionService
    {
        public List<string> Revealed { get; } = [];

        public void OpenFile(string absoluteFilePath)
        {
        }

        public void RevealInExplorer(string absoluteFilePath) => Revealed.Add(absoluteFilePath);

        public void CopyFileToClipboard(string absoluteFilePath)
        {
        }

        public void CopyPathToClipboard(string absoluteFilePath)
        {
        }

        public string ExportCopy(string absoluteFilePath, string destinationFolder, string preferredFilename) => "";
    }

    private sealed class Yes : IUserConfirmationService
    {
        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null) => true;
    }
}
