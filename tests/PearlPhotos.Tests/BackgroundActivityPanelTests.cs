using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// T128: what Pearl is doing in the background. The sidebar card says the main work and "N more"; the panel lists each
/// work (title, N of M, about how long is left, the file it is stuck on) with Pause all / Resume; nothing going on:
/// "Pearl isn't doing anything". The work comes from a feed (a fake one here). Also T129's pictures.
/// </summary>
public sealed class BackgroundActivityPanelTests
{
    private static readonly BackgroundActivity Previews = new("thumbnails", "Making previews", 12_400, 62_544, TimeSpan.FromMinutes(14), false, null);
    private static readonly BackgroundActivity Details = new("details", "Reading dates and photo details", 3_000, 62_544, TimeSpan.FromHours(1.25), false, null);
    private static readonly BackgroundActivity Hashing = new("duplicates", "Looking for exact copies", 800, 0, null, false, @"D:\Photo\2019\VID_0042.MOV");

    [Fact]
    public void The_card_says_the_main_work_and_how_many_more_and_the_panel_lists_each()
    {
        var feed = new FakeFeed([Previews, Details, Hashing]);
        var panel = new BackgroundActivityPanelViewModel(() => "38 GB free on C:", () => 0.4);
        panel.Attach(feed);

        Assert.True(panel.HasActivity);
        Assert.Equal("Making previews", panel.CardLabel);
        Assert.Equal($"{N(12_400)} of {N(62_544)}", panel.CardCount);
        Assert.Equal("2 more", panel.MoreText);
        Assert.Equal(12_400 / 62_544d, panel.CardFraction, 6);
        Assert.Equal(3, panel.Items.Count);
        Assert.Equal("about 14 min left", panel.Items[0].RemainingText);
        Assert.Equal("about 1 h 15 min left", panel.Items[1].RemainingText);
        // Total not known yet: "N so far", a moving bar; stuck on a file: it says which.
        Assert.Equal($"{N(800)} so far", panel.Items[2].CountText);
        Assert.True(panel.Items[2].IsIndeterminate);
        Assert.Equal(@"Stuck on: D:\Photo\2019\VID_0042.MOV", panel.Items[2].CurrentItemText);
        Assert.Equal("Pause all", panel.PauseResumeText);

        // Pause all: the feed is asked; then Resume.
        panel.PauseResumeCommand.Execute(null);
        Assert.Equal(1, feed.Pauses);
        Assert.True(panel.IsPaused);
        Assert.Equal("Resume", panel.PauseResumeText);
        Assert.Equal("paused", panel.Items[0].RemainingText);
        panel.PauseResumeCommand.Execute(null);
        Assert.Equal(1, feed.Resumes);
        Assert.False(panel.IsPaused);

        // One work: no "more".
        feed.Set([Details]);
        Assert.Equal("Reading dates and photo details", panel.CardLabel);
        Assert.False(panel.HasMore);
        Assert.Single(panel.Items);

        // Nothing: the card says the storage line, the panel "Pearl isn't doing anything".
        feed.Set([]);
        Assert.True(panel.IsEmpty);
        Assert.Equal("38 GB free on C:", panel.CardLabel);
        Assert.Equal("", panel.CardCount);
        Assert.Equal(0.4, panel.CardFraction);
        Assert.Equal("Pearl isn't doing anything.", panel.NothingText);
        Assert.False(panel.PauseResumeCommand.CanExecute(null));
    }

    [Fact]
    public void A_change_from_another_thread_reaches_the_panel_on_its_own_thread()
        => WalkthroughUiTests.RunUi(async () =>
        {
            var feed = new FakeFeed([]);
            var panel = new BackgroundActivityPanelViewModel(() => "", () => 0);
            panel.Attach(feed);
            var uiThread = Environment.CurrentManagedThreadId;
            var changedOn = 0;
            panel.Items.CollectionChanged += (_, _) => changedOn = Environment.CurrentManagedThreadId;
            await Task.Run(() => feed.Set([Previews]));
            for (var wait = 0; wait < 100 && panel.Items.Count == 0; wait++)
            {
                await Task.Delay(10);
            }

            Assert.Single(panel.Items);
            Assert.Equal(uiThread, changedOn);
        });

    [Fact]
    public void The_shells_own_feed_tells_the_photo_details_round_and_pauses_with_the_trays_switch()
    {
        var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json")));
        var feed = new ShellBackgroundActivityFeed(viewModel);
        Assert.Empty(feed.Snapshot());

        viewModel.TrayWorkForTests = new BackgroundWorkCounts(100, 50, 0, 0, 0, 0);
        viewModel.UpdatePhotoDetailsProgress(900, 100);
        // Without a library nothing is said; the counts are read only with one.
        Assert.Empty(feed.Snapshot());
        feed.PauseAll();
        Assert.True(viewModel.IsBackgroundWorkPaused);
        feed.ResumeAll();
        Assert.False(viewModel.IsBackgroundWorkPaused);
    }

    [Trait("Category", "Slow")]
    [Fact]
    public void The_panel_opens_over_the_sidebar_card_in_the_window()
        => WalkthroughUiTests.RunUi(async () =>
        {
            var viewModel = new LibraryShellViewModel(appSettingsService: await TempSettingsAsync());
            var window = Show(viewModel);
            try
            {
                await viewModel.StartAsync(null);
                await viewModel.OpenLibraryAsync(TestLibraryFactory.CreateTempLibraryPath());
                viewModel.UseBackgroundActivityFeed(new FakeFeed([Previews, Details, Hashing]));
                await WalkthroughUiTests.SettleAsync();
                var card = (FrameworkElement)window.FindName("SidebarActivityButton");
                Assert.True(card.IsVisible);
                Assert.Equal("Making previews", ((TextBlock)window.FindName("SidebarLibraryStatusLabel")).Text);
                Assert.Equal("2 more", ((TextBlock)window.FindName("SidebarActivityMore")).Text);

                ((Button)card).Command.Execute(null);
                await WalkthroughUiTests.SettleAsync();
                var popup = (System.Windows.Controls.Primitives.Popup)window.FindName("ActivityPanelPopup");
                Assert.True(popup.IsOpen);
                var list = (ItemsControl)window.FindName("ActivityList");
                Assert.Equal(3, list.Items.Count);
            }
            finally
            {
                viewModel.Activity.IsOpen = false;
                window.Close();
                await viewModel.ShutdownAsync();
            }
        });

    /// <summary>
    /// Pictures for the owner (Russian, light and dark), only when PEARL_T129_SHOTS names a folder: a duplicate group with
    /// the suggestion and its reason, and the panel with three works and empty.
    /// </summary>
    [Fact]
    public void Pictures_of_the_duplicates_and_the_panel()
    {
        if (Environment.GetEnvironmentVariable("PEARL_T129_SHOTS") is not { Length: > 0 } folder)
        {
            return;
        }

        WalkthroughUiTests.RunUi(async () =>
        {
            Directory.CreateDirectory(folder);
            PearlLanguage.Apply(UiLanguage.Russian);
            var themes = new ThemeManager(Application.Current.Resources, new LightSystem());
            var source = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "Фото");
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "IMG_1234.png"), 1600, 1200);
            var viewModel = new LibraryShellViewModel(appSettingsService: await TempSettingsAsync());
            var window = Show(viewModel);
            try
            {
                await viewModel.StartAsync(null);
                var root = TestLibraryFactory.CreateTempLibraryPath();
                await viewModel.OpenLibraryAsync(root);
                viewModel.ImportSourcePath = source;
                await viewModel.AddFolderInPlaceAsync();
                await viewModel.RefreshAllAsync();
                var tile = viewModel.TimelineGroups.SelectMany(group => group.Items).Single();
                await viewModel.ShowDuplicateGroupsSampleAsync([SampleGroup(tile.AssetId, source)]);
                foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
                {
                    themes.Apply(theme);
                    viewModel.NavigateToPage(LibraryShellViewModel.DuplicatesPage);
                    // The page's own load first (it finds nothing), then the sample over it.
                    for (var wait = 0; wait < 200 && (viewModel.IsBusy || viewModel.IsDuplicateChecking); wait++)
                    {
                        await Task.Delay(25);
                    }

                    await WalkthroughUiTests.SettleAsync();
                    await viewModel.ShowDuplicateGroupsSampleAsync([SampleGroup(tile.AssetId, source)]);
                    await WalkthroughUiTests.SettleAsync();
                    await Task.Delay(300);
                    Save(window, Path.Combine(folder, $"duplicates-{theme}.png"));

                    viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
                    viewModel.UseBackgroundActivityFeed(new FakeFeed(
                    [
                        Previews with { Title = "Делаю превью" },
                        Details with { Title = "Читаю даты и сведения о снимках" },
                        Hashing with { Title = "Ищу точные копии" }
                    ]));
                    viewModel.Activity.IsOpen = true;
                    await WalkthroughUiTests.SettleAsync();
                    SavePanel(window, Path.Combine(folder, $"activity-three-{theme}.png"));
                    viewModel.Activity.IsOpen = false;

                    viewModel.UseBackgroundActivityFeed(new FakeFeed([]));
                    viewModel.Activity.IsOpen = true;
                    await WalkthroughUiTests.SettleAsync();
                    SavePanel(window, Path.Combine(folder, $"activity-empty-{theme}.png"));
                    viewModel.Activity.IsOpen = false;
                }
            }
            finally
            {
                themes.Apply(AppTheme.Light);
                PearlLanguage.Apply(UiLanguage.English);
                window.Close();
                await viewModel.ShutdownAsync();
            }
        });
    }

    /// <summary>The real photo as two copies: in the main photo folder and in an album, and in Downloads under a copy's name.</summary>
    private static DuplicateGroupView SampleGroup(string assetId, string source)
    {
        var day = new DateTimeOffset(2024, 9, 14, 10, 15, 0, TimeSpan.Zero);
        DuplicateCopyView Copy(string id, string name, DuplicatePlaceKind place, bool inAlbum)
            => new DuplicateCopyView(id, DuplicateCopyLocation.LibraryFolder, "f", "Фото", source, name, name, 3_215_000, day.UtcTicks, day, day, false,
                inAlbum ? 1 : 0, null, null, null, IsRootAvailable: true)
            {
                FileExists = true,
                IsCloudOnly = false,
                PlaceKind = place,
                AlbumNames = inAlbum ? ["Море"] : [],
                Width = 4032,
                Height = 3024,
                CameraMake = "Apple",
                CameraModel = "iPhone 15 Pro",
                FileCreatedUtc = inAlbum ? day : day.AddDays(40),
                FileModifiedUtc = inAlbum ? day : day.AddDays(40),
                IsInImportFolder = inAlbum
            };

        var copies = new List<DuplicateCopyView>
        {
            Copy(assetId, "IMG_1234.png", DuplicatePlaceKind.PhotoFolder, inAlbum: true),
            Copy(assetId + "-2", "IMG_1234 (1).png", DuplicatePlaceKind.Downloads, inAlbum: false)
        };
        var (keeper, reasons) = DuplicateKeepRules.Choose(copies, filesChecked: true);
        return new DuplicateGroupView("sample", 3_215_000, day, false, copies) { SuggestedKeeperId = keeper.AssetId, SuggestionReasons = reasons };
    }

    private static async Task<AppSettingsService> TempSettingsAsync()
    {
        var settings = new AppSettingsService(Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json"));
        await settings.SaveAsync(new AppSettings { OnboardingCompleted = true });
        return settings;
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
        Write(bitmap, path);
    }

    /// <summary>The window with the panel drawn where the popup shows it (a popup is a window of its own).</summary>
    private static void SavePanel(Window window, string path)
    {
        var popup = (System.Windows.Controls.Primitives.Popup)window.FindName("ActivityPanelPopup");
        var card = (FrameworkElement)window.FindName("SidebarActivityButton");
        var panel = (FrameworkElement)popup.Child;
        panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        panel.Arrange(new Rect(panel.DesiredSize));
        panel.UpdateLayout();
        var size = panel.DesiredSize;
        var at = card.TranslatePoint(new Point(0, 0), window);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(new VisualBrush(window), null, new Rect(0, 0, window.ActualWidth, window.ActualHeight));
            context.DrawRectangle(new VisualBrush(panel) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(size) }, null, new Rect(at.X, at.Y - size.Height + 4, size.Width, size.Height));
        }

        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        Write(bitmap, path);
    }

    private static void Write(System.Windows.Media.Imaging.BitmapSource bitmap, string path)
    {
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static string N(long value) => PearlPhotos.Core.Localization.PearlFormat.Number(value);

    private sealed class FakeFeed(IReadOnlyList<BackgroundActivity> start) : IBackgroundActivityFeed
    {
        private IReadOnlyList<BackgroundActivity> now = start;

        public int Pauses { get; private set; }

        public int Resumes { get; private set; }

        public event EventHandler? Changed;

        public IReadOnlyList<BackgroundActivity> Snapshot() => now;

        public void Set(IReadOnlyList<BackgroundActivity> next)
        {
            now = next;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void PauseAll()
        {
            Pauses++;
            now = now.Select(activity => activity with { IsPaused = true }).ToList();
        }

        public void ResumeAll()
        {
            Resumes++;
            now = now.Select(activity => activity with { IsPaused = false }).ToList();
        }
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
