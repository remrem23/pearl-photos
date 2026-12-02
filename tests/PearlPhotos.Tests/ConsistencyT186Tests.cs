using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T186 (from T184's pictures): one look across the pages and a steadier viewer. Trash reads itself as it opens (no
/// Refresh) and has the grid's "Choose a photo" card; the strip's badge says "Video" as the tiles do; an open album has
/// Filters that narrow it; Settings has Backups as a section of its own and one "Support the author"; the viewer's strip
/// is whole thumbnails up to the details panel, and its top bar keeps one width for a photo and a video.
/// </summary>
[Collection("Pearl language")]
public sealed class ConsistencyT186Tests
{
    [Fact]
    public void Trash_reads_itself_as_it_opens_and_shows_the_grids_choose_a_photo_card()
    {
        WalkthroughUiTests.RunUi(async () =>
        {
            await using var fixture = await IndexedRootFixture.CreateAsync(root => Photos(root, 4));
            var (viewModel, window) = await OpenAsync(fixture, 1440, 960);
            try
            {
                viewModel.NavigateToPage(LibraryShellViewModel.TrashPage);
                await viewModel.TrashPageLoad;
                Assert.Equal(0, viewModel.TrashCount);

                // A photo goes to Trash from elsewhere (the viewer, another page): Trash shows it when it opens again.
                viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
                await new DesktopLibraryCoordinator().MoveToTrashAsync(fixture.Paths, await fixture.AssetIdAsync("photo-1.png"), reason: "test");
                viewModel.NavigateToPage(LibraryShellViewModel.TrashPage);
                await viewModel.TrashPageLoad;
                await WalkthroughUiTests.SettleAsync();
                Assert.Equal(1, viewModel.TrashCount);

                // No Refresh button on the page; nothing chosen: the grid's card.
                Assert.DoesNotContain(WalkthroughUiTests.FindAll<Button>(window), button => button.IsVisible && Equals(button.Content, Strings.MainTrash_Refresh));
                var empty = Named(window, "TrashDetailsEmpty");
                Assert.True(empty.IsVisible);
                var words = WalkthroughUiTests.FindAll<TextBlock>(empty).Select(text => text.Text).ToList();
                Assert.Contains(Strings.MainDetails_EmptyTitle, words);
                Assert.Contains(Strings.MainDetails_EmptyText, words);
                Assert.Contains(Strings.MainTrash_SelectItem, words);
            }
            finally
            {
                window.Close();
                await viewModel.ShutdownAsync();
            }
        });
    }

    [Fact]
    public void The_strips_badge_says_Video_as_the_tiles_do()
    {
        foreach (var language in new[] { UiLanguage.English, UiLanguage.Russian })
        {
            PearlLanguage.Apply(language);
            try
            {
                var video = new ViewerFilmstripItemViewModel("a", "clip.mp4", null, "VIDEO", false);
                Assert.Equal(LibraryAssetTileViewModel.KindText(MediaType.Video), video.BadgeText);
                Assert.Equal(language == UiLanguage.Russian ? "Видео" : "Video", video.BadgeText);
                Assert.Equal(LibraryAssetTileViewModel.KindText(MediaType.Raw), new ViewerFilmstripItemViewModel("b", "a.dng", null, "RAW", false).BadgeText);
            }
            finally
            {
                PearlLanguage.Apply(UiLanguage.English);
            }
        }
    }

    [Fact]
    public void An_open_album_has_Filters_that_narrow_it_and_they_stay_with_the_album()
    {
        WalkthroughUiTests.RunUi(async () =>
        {
            await using var fixture = await IndexedRootFixture.CreateAsync(root => Photos(root, 5));
            var albums = new AlbumRepository(fixture.Paths);
            var album = await albums.CreateAsync("Trip");
            foreach (var index in new[] { 0, 1, 2, 3 })
            {
                await albums.AddAssetAsync(album.AlbumId, await fixture.AssetIdAsync($"photo-{index}.png"));
            }

            await ExecuteAsync(fixture.Paths, $"UPDATE assets SET is_favorite = 1 WHERE original_filename IN ('photo-1.png', 'photo-4.png');");
            var (viewModel, window) = await OpenAsync(fixture, 1440, 960);
            try
            {
                // A filter chosen in All photos does not carry into the album.
                viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
                await viewModel.PageLoad;
                viewModel.HasGpsOnly = true;
                await viewModel.WaitForFiltersAppliedAsync();
                viewModel.NavigateToPage(LibraryShellViewModel.AlbumsNavigation);
                await viewModel.PageLoad;
                await viewModel.OpenAlbumAsync(Assert.Single(viewModel.Albums));
                Assert.False(viewModel.HasActiveFilterChoices);
                Assert.Equal(4, viewModel.TimelineGroups.Sum(group => group.Count));

                // The album's Filters button, beside its order; the row opens under the album's header.
                await WalkthroughUiTests.SettleAsync();
                var filters = Named<ToggleButton>(window, "AlbumFiltersButton");
                Assert.True(filters.IsVisible);
                filters.IsChecked = true;
                await WalkthroughUiTests.SettleAsync();
                Assert.True(Named(window, "GalleryFilterRow").IsVisible);

                // Favorites in the album: the album's one favorite (not the library's other one).
                viewModel.FavoriteOnly = true;
                await viewModel.WaitForFiltersAppliedAsync();
                Assert.Equal(["photo-1.png"], viewModel.TimelineGroups.SelectMany(group => group.Items).Select(tile => tile.OriginalFilename));
                Assert.Equal(1, viewModel.ActiveFilterCount);

                // Left, the album keeps its filters to itself.
                viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
                await viewModel.PageLoad;
                Assert.False(viewModel.HasActiveFilterChoices);
                Assert.Equal(5, viewModel.TimelineGroups.Sum(group => group.Count));
            }
            finally
            {
                window.Close();
                await viewModel.ShutdownAsync();
            }
        });
    }

    [Fact]
    public void No_odd_one_out_link_or_note_and_an_even_stage_for_similar_shots()
    {
        var desktop = Path.Combine(WalkthroughUiTests.RepositoryRoot(), "src", "PearlPhotos.Desktop");
        var main = File.ReadAllText(Path.Combine(desktop, "MainWindow.xaml"));
        // "Details" on Library health's Background work card: no underline, as the other links; the note under a video's
        // details without camera data: upright, as the other notes.
        Assert.Contains("<TextBlock Text=\"{Binding BackgroundDetailsToggleText}\" />", main, StringComparison.Ordinal);
        Assert.DoesNotContain("FontStyle=\"Italic\"", main, StringComparison.Ordinal);
        // Similar photos: one even colour around a shot that does not fill the stage (not the placeholder's gradient).
        var similar = File.ReadAllText(Path.Combine(desktop, "Views", "SimilarPhotosView.xaml"));
        Assert.Matches("x:Name=\"SimilarStage\"[^>]*Background=\"\\{DynamicResource PanelBrush\\}\"", similar);
        foreach (var theme in new[] { "PearlGlassBrushes.xaml", "PearlDarkBrushes.xaml" })
        {
            Assert.Matches("<SolidColorBrush x:Key=\"PanelBrush\"", File.ReadAllText(Path.Combine(desktop, "Themes", theme)));
        }
    }

    [Fact]
    public void The_albums_header_ends_where_the_row_of_cards_ends()
    {
        var converter = new TileRowWidthConverter();
        Assert.Equal(1234.0, converter.Convert(1250.0, typeof(double), "250,16", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(734.0, converter.Convert(999.0, typeof(double), "250,16", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(200.0, converter.Convert(200.0, typeof(double), "250,16", System.Globalization.CultureInfo.InvariantCulture));
        var main = File.ReadAllText(Path.Combine(WalkthroughUiTests.RepositoryRoot(), "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        Assert.Contains("Width=\"{Binding ActualWidth, ElementName=AlbumCardsList, Converter={StaticResource TileRowWidth}, ConverterParameter='250,16'}\"", main, StringComparison.Ordinal);
        Assert.Contains("<WrapPanel ItemWidth=\"250\" ItemHeight=\"262\" />", main, StringComparison.Ordinal);
    }

    [Fact]
    public void Settings_has_Backups_as_a_section_of_its_own_and_one_Support_the_author()
    {
        WalkthroughUiTests.RunUi(async () =>
        {
            await using var fixture = await IndexedRootFixture.CreateAsync(root => Photos(root, 2));
            var (viewModel, window) = await OpenAsync(fixture, 1440, 960);
            try
            {
                viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
                await viewModel.SettingsPageLoad;
                viewModel.SettingsSectionCommand.Execute(LibraryShellViewModel.SettingsBackupsSection);
                await viewModel.SettingsBackupsLoad;
                await WalkthroughUiTests.SettleAsync();

                // Still in Settings, its menu on screen, Backups chosen in it.
                Assert.Equal(LibraryShellViewModel.SettingsPage, viewModel.CurrentPage);
                Assert.True(viewModel.IsSettingsBackupsSection);
                Assert.True(Named(window, "SettingsSectionList").IsVisible);
                Assert.True(Named<RadioButton>(window, "SettingsBackupsItem").IsChecked);
                var section = Named(window, "SettingsBackups");
                Assert.True(section.IsVisible);
                // No place yet: the Backups page's empty words, and the way there.
                var words = WalkthroughUiTests.FindAll<TextBlock>(section).Where(text => text.IsVisible).Select(text => text.Text).ToList();
                Assert.Contains(Strings.BackupsScreen_EmptyTitle, words);
                var open = Named<Button>(window, "SettingsOpenBackupsButton");
                Assert.Equal(Strings.Settings_OpenBackups, open.Content);

                // One "Support the author" on the page: the sidebar's line.
                var support = WalkthroughUiTests.FindAll<Button>(window).Where(button => button.IsVisible && ReferenceEquals(button.Command, viewModel.SupportAuthorCommand)).ToList();
                Assert.Equal("SidebarSupportButton", Assert.Single(support).Name);

                // The button opens the page; from elsewhere the section's name still opens the page (a dialog's "Backups").
                open.Command.Execute(open.CommandParameter);
                Assert.Equal(LibraryShellViewModel.BackupsPage, viewModel.CurrentPage);
                viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
                viewModel.SettingsSectionCommand.Execute(LibraryShellViewModel.SettingsBackupsSection);
                Assert.Equal(LibraryShellViewModel.BackupsPage, viewModel.CurrentPage);
            }
            finally
            {
                window.Close();
                await viewModel.ShutdownAsync();
            }
        });
    }

    [Fact]
    public void The_viewers_strip_is_whole_thumbnails_and_its_bar_keeps_one_width_for_a_photo_and_a_video()
    {
        WalkthroughUiTests.RunUi(async () =>
        {
            await using var fixture = await IndexedRootFixture.CreateAsync(root =>
            {
                Photos(root, 24);
                File.WriteAllBytes(Path.Combine(root, "clip.mp4"), new byte[2048]);
            });
            var viewers = new OffscreenViewers(1920, 1080);
            var (viewModel, window) = await OpenAsync(fixture, 1440, 960, viewers);
            try
            {
                viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
                await viewModel.PageLoad;
                var tiles = viewModel.TimelineGroups.SelectMany(group => group.Items).ToList();
                var photo = tiles.Where(tile => !tile.IsVideo).ElementAt(12);
                await viewModel.OpenViewerAsync(photo);
                var viewer = viewers.Last!;
                await Settle(800);

                // As many whole thumbnails as fit up to the details panel: less than one thumbnail of room is left over.
                var strip = (FrameworkElement)viewer.FindName("Filmstrip");
                var list = (ItemsControl)viewer.FindName("FilmstripList");
                Assert.True(strip.ActualWidth - list.ActualWidth < ViewerWindow.FilmstripPitch, $"strip {strip.ActualWidth:0}, list {list.ActualWidth:0}");
                Assert.True(viewer.FilmstripVisibleCount >= 6, $"{viewer.FilmstripVisibleCount} thumbnails");
                var scroller = WalkthroughUiTests.FindAll<ScrollViewer>(list).First();
                AssertNoThumbnailIsCut(list, scroller);

                // Step through a few: still none cut at an edge.
                for (var step = 0; step < 3; step++)
                {
                    ((ViewerViewModel)viewer.DataContext).NextCommand.Execute(null);
                    await Settle(400);
                    AssertNoThumbnailIsCut(list, scroller);
                }

                // The top bar: the same width on a photo and on a video; zoom and turn rest on the video.
                var tools = (FrameworkElement)viewer.FindName("PhotoTools");
                var bar = (FrameworkElement)((FrameworkElement)tools.Parent).Parent;
                var photoWidth = bar.ActualWidth;
                Assert.True(tools.IsEnabled);
                var video = tiles.Single(tile => tile.IsVideo);
                ((ViewerViewModel)viewer.DataContext).NavigateToAssetCommand.Execute(video.AssetId);
                await Settle(800);
                Assert.True(tools.IsVisible);
                Assert.False(tools.IsEnabled);
                Assert.Equal(photoWidth, bar.ActualWidth, 1.0);
            }
            finally
            {
                foreach (var open in viewers.All)
                {
                    open.Close();
                }

                window.Close();
                await viewModel.ShutdownAsync();
            }
        });
    }

    /// <summary>Every thumbnail the strip shows is whole: none starts before its left edge or ends past its right one.</summary>
    private static void AssertNoThumbnailIsCut(ItemsControl list, ScrollViewer scroller)
    {
        // The part of the strip that shows (and clips) its thumbnails.
        var view = WalkthroughUiTests.FindAll<ScrollContentPresenter>(scroller).First();
        for (var index = 0; index < list.Items.Count; index++)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement container || !container.IsVisible)
            {
                continue;
            }

            var thumbnail = WalkthroughUiTests.FindAll<Button>(container).FirstOrDefault() ?? container;
            var left = thumbnail.TransformToVisual(view).Transform(new Point(0, 0)).X;
            var right = left + thumbnail.ActualWidth;
            var inView = right > 0.5 && left < view.ActualWidth - 0.5;
            if (inView)
            {
                Assert.True(left >= -0.5 && right <= view.ActualWidth + 0.5, $"thumbnail {index} is cut: {left:0.0}..{right:0.0} of {view.ActualWidth:0.0} (offset {scroller.HorizontalOffset:0.0}, extent {scroller.ExtentWidth:0.0}, viewport {scroller.ViewportWidth:0.0}, in panel {container.TransformToVisual(WalkthroughUiTests.FindAll<VirtualizingStackPanel>(list).First()).Transform(new Point(0, 0)).X:0.0}, container {container.ActualWidth:0.0})");
            }
        }
    }

    private static async Task<(LibraryShellViewModel ViewModel, MainWindow Window)> OpenAsync(IndexedRootFixture fixture, int width, int height, IViewerWindowService? viewers = null)
    {
        var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        await new AppSettingsService(settingsFile).SaveAsync(new AppSettings { OnboardingCompleted = true, UpdateCheckConsent = false });
        var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settingsFile), viewerWindowService: viewers);
        var window = BackupsPicturesT114Tests.Show(viewModel, width, height);
        await viewModel.StartAsync(null);
        await viewModel.OpenLibraryAsync(fixture.Paths.Root);
        await WalkthroughUiTests.SettleAsync();
        return (viewModel, window);
    }

    private static void Photos(string root, int count)
    {
        for (var index = 0; index < count; index++)
        {
            var path = Path.Combine(root, $"photo-{index}.png");
            TestImageFactory.CreatePng(path, 64 + index, 48);
            File.SetLastWriteTimeUtc(path, new DateTime(2025, 3, 1, 12, 0, 0, DateTimeKind.Utc).AddHours(index));
        }
    }

    private static async Task Settle(int milliseconds)
    {
        await WalkthroughUiTests.SettleAsync();
        await Task.Delay(milliseconds);
        await WalkthroughUiTests.SettleAsync();
    }

    private static FrameworkElement Named(Window window, string name) => Named<FrameworkElement>(window, name);

    private static T Named<T>(Window window, string name) where T : FrameworkElement
        => WalkthroughUiTests.FindAll<T>(window).First(element => element.Name == name);

    private static async Task ExecuteAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>The viewer opens off the screen, at a given size.</summary>
    private sealed class OffscreenViewers(int width, int height) : IViewerWindowService
    {
        public List<ViewerWindow> All { get; } = [];

        public ViewerWindow? Last => All.LastOrDefault(window => window.IsLoaded);

        public void ShowViewer(ViewerViewModel viewModel)
        {
            var window = new ViewerWindow
            {
                DataContext = viewModel, Width = width, Height = height, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20_000, Top = -20_000, ShowActivated = false, ShowInTaskbar = false
            };
            viewModel.CloseRequested += (_, _) => window.Close();
            window.Closed += (_, _) => viewModel.NotifyClosed();
            window.Show();
            window.WindowState = WindowState.Normal;
            window.Left = -20_000;
            window.Top = -20_000;
            window.Width = width;
            window.Height = height;
            All.Add(window);
        }
    }
}
