using System.IO;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Desktop.Places;
using PearlPhotos.Desktop.Views;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T201 (D56, mock T193): "Places" as a page of the menu. The map's numbers and years, the remembered Map / Globe, a
/// place's photos in the panel and in Pearl's grid, the photos without a place, the viewer's "Show on the map", and the
/// map following new and removed photos by the places' version (T200) without reloading the page.
/// </summary>
[Collection("Pearl language")]
public sealed class PlacesPageT201Tests
{
    private static readonly DateTimeOffset Day = new(2019, 5, 12, 12, 0, 0, TimeSpan.Zero);

    private sealed class RecordingViewers : IViewerWindowService
    {
        public List<ViewerViewModel> Shown { get; } = [];

        public void ShowViewer(ViewerViewModel viewModel) => Shown.Add(viewModel);
    }

    /// <summary>A library: Prague in 2019 (3 photos and a video), Tbilisi in 2021 (2), Lisbon in 2024 (1), 2 without a place.</summary>
    private static async Task<(PhotoPlacesT200Tests.Catalog Catalog, Dictionary<string, string> Ids)> LibraryAsync()
    {
        var catalog = await PhotoPlacesT200Tests.Catalog.CreateAsync();
        var ids = new Dictionary<string, string>
        {
            ["prague1"] = await catalog.AddAsync(50.0874, 14.4213, Day),
            ["prague2"] = await catalog.AddAsync(50.0880, 14.4200, Day.AddHours(1)),
            ["prague3"] = await catalog.AddAsync(50.0860, 14.4220, Day.AddMonths(2)),
            ["pragueVideo"] = await catalog.AddAsync(50.0870, 14.4210, Day.AddDays(3), mediaType: "Video"),
            ["tbilisi1"] = await catalog.AddAsync(41.7151, 44.8271, Day.AddYears(2)),
            ["tbilisi2"] = await catalog.AddAsync(41.7160, 44.8280, Day.AddYears(2).AddDays(1)),
            ["lisbon"] = await catalog.AddAsync(38.7223, -9.1393, Day.AddYears(5)),
            ["nowhere1"] = await catalog.AddAsync(null, null, Day.AddYears(1)),
            ["nowhere2"] = await catalog.AddAsync(0, 0, Day.AddYears(3))
        };
        return (catalog, ids);
    }

    private static async Task<string> SettingsAsync()
    {
        var file = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        await new AppSettingsService(file).SaveAsync(new AppSettings { OnboardingCompleted = true, UpdateCheckConsent = false });
        return file;
    }

    private static async Task<LibraryShellViewModel> ShellAsync(LibraryPaths paths, string settings, IViewerWindowService? viewers = null)
    {
        var shell = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settings), viewerWindowService: viewers);
        await shell.StartAsync(null);
        await shell.OpenLibraryAsync(paths.Root);
        return shell;
    }

    private static async Task OpenPlacesAsync(LibraryShellViewModel shell)
    {
        shell.NavigateCommand.Execute(LibraryShellViewModel.PlacesPage);
        await shell.PlacesPageLoad;
    }

    private static void RunUi(Func<Task> test) => WalkthroughUiTests.RunUi(async () =>
    {
        try
        {
            PearlLanguage.Apply(UiLanguage.Russian);
            await test();
        }
        finally
        {
            PearlLanguage.Apply(UiLanguage.English);
            SqliteConnection.ClearAllPools();
        }
    }, TimeSpan.FromMinutes(2));

    [Fact]
    public void Places_is_a_page_of_the_menu_with_its_numbers_and_the_new_tag_goes_once_it_was_opened()
        => RunUi(async () =>
        {
            var (catalog, _) = await LibraryAsync();
            await using var _1 = catalog;
            var settings = await SettingsAsync();
            var shell = await ShellAsync(catalog.Paths, settings);
            try
            {
                // The menu item is a real one now: enabled, no "Later", and the "new" tag until the first visit.
                var window = File.ReadAllText(Path.Combine(WalkthroughUiTests.RepositoryRoot(), "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
                Assert.Contains("CommandParameter=\"{x:Static desktop:LibraryShellViewModel.PlacesPage}\"", window, StringComparison.Ordinal);
                Assert.DoesNotContain("PlacesLater", window, StringComparison.Ordinal);
                Assert.True(shell.IsPlacesNew);

                await OpenPlacesAsync(shell);
                Assert.True(shell.IsPlacesPage);
                Assert.True(shell.IsPlacesNavigation);
                Assert.False(shell.IsPlacesNew);
                Assert.True((await new AppSettingsService(settings).LoadAsync()).PlacesOpened);

                // The numbers above the map: 6 photos and a video on the map, 2019–2024, 2 without a place.
                var places = shell.Places;
                Assert.True(places.IsLoaded);
                Assert.True(places.IsMapShown);
                Assert.Equal(6, places.PhotosOnMap);
                Assert.Equal(1, places.VideosOnMap);
                Assert.Equal("2019–2024", places.YearsNumber);
                Assert.Equal("годы", places.YearsLabel);
                Assert.Equal(2, places.WithoutPlace);
                // T204: the subtitle says what the page is; the numbers are in the strip only.
                Assert.Equal("Где сняты ваши фото и видео. Щёлкните кружок, чтобы увидеть его снимки.", places.SubtitleText);
                Assert.Equal("фото", places.PhotosLabel);
                Assert.Equal("2 снимка без места", places.ChipText);
                // The years under the map: every year from the first to the last, the empty ones too (no bar).
                Assert.Equal([2019, 2020, 2021, 2022, 2023, 2024], places.Years.Select(year => year.Year));
                Assert.Equal(0, places.Years.Single(year => year.Year == 2020).BarHeight);
                Assert.Equal("2019: 4 снимка", places.Years[0].Tip);

                // The map reads exactly these points.
                var points = await ((IPlacesPointSource)places).GetPointsAsync(CancellationToken.None);
                Assert.Equal(7, points.Count);
            }
            finally
            {
                await shell.ShutdownAsync();
                File.Delete(settings);
            }
        });

    [Fact]
    public void Map_or_globe_is_flat_the_first_time_and_then_as_it_was_left()
        => RunUi(async () =>
        {
            var (catalog, _) = await LibraryAsync();
            await using var _1 = catalog;
            var settings = await SettingsAsync();
            var shell = await ShellAsync(catalog.Paths, settings);
            await OpenPlacesAsync(shell);
            Assert.True(shell.Places.IsFlat);
            var told = 0;
            shell.Places.ProjectionChanged += (_, _) => told++;
            shell.Places.ShowGlobeCommand.Execute(null);
            Assert.True(shell.Places.IsGlobe);
            Assert.Equal(1, told);
            await shell.ShutdownAsync();
            await Task.Delay(300);
            Assert.True((await new AppSettingsService(settings).LoadAsync()).PlacesGlobe);

            // Pearl started again: the globe.
            var again = await ShellAsync(catalog.Paths, settings);
            await OpenPlacesAsync(again);
            Assert.True(again.Places.IsGlobe);
            again.Places.ShowFlatCommand.Execute(null);
            await again.ShutdownAsync();
            await Task.Delay(300);
            Assert.False((await new AppSettingsService(settings).LoadAsync()).PlacesGlobe);
            File.Delete(settings);
        });

    [Fact]
    public void The_years_leave_only_their_photos_on_the_map_and_in_the_numbers()
        => RunUi(async () =>
        {
            var (catalog, ids) = await LibraryAsync();
            await using var _1 = catalog;
            var settings = await SettingsAsync();
            var shell = await ShellAsync(catalog.Paths, settings);
            try
            {
                await OpenPlacesAsync(shell);
                var places = shell.Places;
                var redrawn = 0;
                places.PointsChanged += (_, _) => redrawn++;

                // 2021: Tbilisi only.
                places.ChooseYear(2021, extend: false);
                Assert.Equal(1, redrawn);
                Assert.Equal(new[] { ids["tbilisi1"], ids["tbilisi2"] }.Order(), (await ((IPlacesPointSource)places).GetPointsAsync(CancellationToken.None)).Select(point => point.Id).Order());
                Assert.Equal(2, places.PhotosOnMap);
                Assert.Equal(0, places.VideosOnMap);
                Assert.Equal("2021", places.YearsNumber);
                Assert.Equal("год", places.YearsLabel);
                Assert.True(places.HasYearFilter);
                Assert.False(places.Years.Single(year => year.Year == 2019).IsInRange);
                Assert.True(places.Years.Single(year => year.Year == 2021).IsInRange);

                // Shift + 2024: the span 2021–2024 (Tbilisi and Lisbon).
                places.ChooseYear(2024, extend: true);
                Assert.Equal(3, places.PhotosOnMap);
                Assert.Equal("2021–2024", places.YearsNumber);
                Assert.All(places.Years.Where(year => year.Year >= 2021), year => Assert.True(year.IsInRange));

                // All years again.
                places.AllYearsCommand.Execute(null);
                Assert.False(places.HasYearFilter);
                Assert.Equal(6, places.PhotosOnMap);
                Assert.Equal(1, places.VideosOnMap);

                // The same year twice: all years.
                places.ChooseYear(2019, extend: false);
                Assert.Equal(3, places.PhotosOnMap);
                places.ChooseYear(2019, extend: false);
                Assert.False(places.HasYearFilter);
            }
            finally
            {
                await shell.ShutdownAsync();
                File.Delete(settings);
            }
        });

    [Fact]
    public void A_place_shows_its_photos_by_month_and_open_all_is_the_usual_grid_with_a_way_back()
        => RunUi(async () =>
        {
            var (catalog, ids) = await LibraryAsync();
            await using var _1 = catalog;
            var settings = await SettingsAsync();
            var viewers = new RecordingViewers();
            var shell = await ShellAsync(catalog.Paths, settings, viewers);
            try
            {
                await OpenPlacesAsync(shell);
                var places = shell.Places;
                string[] prague = [ids["prague1"], ids["prague2"], ids["prague3"], ids["pragueVideo"]];
                await places.ChooseAsync(prague);
                Assert.True(places.IsPanelOpen);
                Assert.Equal("4 снимка", places.PanelTitle);
                Assert.Equal("здесь · май 2019 — июль 2019", places.PanelSubtitle);
                // By month, newest first: July (1), May (3: the video of the 15th first).
                Assert.Equal(["Июль 2019", "Май 2019"], places.PanelMonths.Select(month => month.Title));
                Assert.Equal([1, 3], places.PanelMonths.Select(month => month.Count));
                Assert.Equal(ids["pragueVideo"], places.PanelMonths[1].Tiles[0].AssetId);
                Assert.True(places.PanelMonths[1].Tiles[0].IsVideo);
                Assert.Equal("Открыть все 4", places.OpenAllText);
                Assert.False(places.HasPanelMore);

                // A photo of the panel: the usual viewer, walking the place's photos.
                places.OpenTileCommand.Execute(places.PanelMonths[1].Tiles[1]);
                await WalkthroughUiTests.SettleAsync();
                for (var wait = 0; wait < 50 && viewers.Shown.Count == 0; wait++)
                {
                    await Task.Delay(50);
                }

                var viewer = Assert.Single(viewers.Shown);
                Assert.Equal(ids["prague2"], viewer.CurrentAssetId);

                // "Open all 4": the library's grid with exactly these, its own title, the menu's Places lit, a way back.
                places.OpenAllCommand.Execute(null);
                await shell.PageLoad;
                Assert.True(shell.IsLibraryPage);
                Assert.True(shell.IsPlacesPhotosActive);
                Assert.True(shell.IsPlacesNavigation);
                Assert.Equal("Снимки этого места", shell.LibraryGridTitle);
                Assert.Equal(prague.Order(), shell.TimelineGroups.SelectMany(group => group.Items).Select(tile => tile.AssetId).Order());
                shell.BackToPlacesCommand.Execute(null);
                await shell.PlacesPageLoad;
                Assert.True(shell.IsPlacesPage);
                Assert.False(shell.IsPlacesPhotosActive);

                // All photos afterwards is all photos again.
                shell.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
                await shell.PageLoad;
                Assert.Equal(9, shell.TimelineGroups.SelectMany(group => group.Items).Count());
            }
            finally
            {
                await shell.ShutdownAsync();
                File.Delete(settings);
            }
        });

    [Fact]
    public void The_photos_without_a_place_say_why_and_open_in_the_grid()
        => RunUi(async () =>
        {
            var (catalog, ids) = await LibraryAsync();
            await using var _1 = catalog;
            var settings = await SettingsAsync();
            var shell = await ShellAsync(catalog.Paths, settings);
            try
            {
                await OpenPlacesAsync(shell);
                var places = shell.Places;
                places.ShowWithoutCommand.Execute(null);
                Assert.True(places.IsWithoutShown);
                Assert.False(places.IsMapShown);
                Assert.Equal("2 снимка без места", places.WithoutTitle);
                // The page says why (the mock's four reasons) and offers the photos.
                var view = File.ReadAllText(Path.Combine(WalkthroughUiTests.RepositoryRoot(), "src", "PearlPhotos.Desktop", "Views", "PlacesMapView.xaml"));
                foreach (var reason in new[] { "Places_WithoutReasonCamera", "Places_WithoutReasonScans", "Places_WithoutReasonMessengers", "Places_WithoutReasonLocationOff" })
                {
                    Assert.Contains(reason, view, StringComparison.Ordinal);
                }

                Assert.Contains("мессенджеров", Strings.Places_WithoutReasonMessengers, StringComparison.Ordinal);
                places.ShowWithoutPhotosCommand.Execute(null);
                for (var wait = 0; wait < 50 && !shell.IsPlacesPhotosActive; wait++)
                {
                    await Task.Delay(50);
                }

                await shell.PageLoad;
                Assert.Equal("Снимки без места", shell.LibraryGridTitle);
                Assert.Equal(new[] { ids["nowhere1"], ids["nowhere2"] }.Order(), shell.TimelineGroups.SelectMany(group => group.Items).Select(tile => tile.AssetId).Order());

                // Back on the map: the map again.
                shell.BackToPlacesCommand.Execute(null);
                await shell.PlacesPageLoad;
                places.BackToMapCommand.Execute(null);
                Assert.True(places.IsMapShown);
            }
            finally
            {
                await shell.ShutdownAsync();
                File.Delete(settings);
            }
        });

    [Fact]
    public void A_library_without_any_place_explains_instead_of_an_empty_map()
        => RunUi(async () =>
        {
            await using var catalog = await PhotoPlacesT200Tests.Catalog.CreateAsync();
            await catalog.AddAsync(null, null, Day);
            var settings = await SettingsAsync();
            var shell = await ShellAsync(catalog.Paths, settings);
            try
            {
                await OpenPlacesAsync(shell);
                Assert.True(shell.Places.IsEmpty);
                Assert.False(shell.Places.IsMapShown);
                Assert.Equal(1, shell.Places.WithoutPlace);
                Assert.Contains("Службы геолокации", Strings.Places_EmptyIPhone, StringComparison.Ordinal);
            }
            finally
            {
                await shell.ShutdownAsync();
                File.Delete(settings);
            }
        });

    [Fact]
    public void The_viewers_show_on_the_map_opens_places_at_the_photo_and_only_when_it_has_a_place()
        => RunUi(async () =>
        {
            var (catalog, ids) = await LibraryAsync();
            await using var _1 = catalog;
            var settings = await SettingsAsync();
            var viewers = new RecordingViewers();
            var shell = await ShellAsync(catalog.Paths, settings, viewers);
            try
            {
                await OpenPlacesAsync(shell);
                shell.Places.ChooseYear(2024, extend: false);
                shell.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
                await shell.PageLoad;
                var tiles = shell.TimelineGroups.SelectMany(group => group.Items).ToList();

                // A photo without a place: no place, no link.
                await shell.OpenViewerAsync(tiles.Single(tile => tile.AssetId == ids["nowhere1"]));
                var plain = viewers.Shown.Last();
                Assert.False(plain.HasPlace);
                Assert.Equal("", plain.PlaceText);

                // Prague: its place in words, and the way to the map. The 2024 choice that hides it is let go.
                await shell.OpenViewerAsync(tiles.Single(tile => tile.AssetId == ids["prague1"]));
                var viewer = viewers.Shown.Last();
                Assert.True(viewer.HasPlace);
                Assert.Equal("50,0874° с. ш., 14,4213° в. д.", viewer.PlaceText);
                PlacesFocus? flew = null;
                shell.Places.FocusRequested += (_, focus) => flew = focus;
                viewer.ShowOnMapCommand.Execute(null);
                await shell.PlacesPageLoad;
                Assert.True(shell.IsPlacesPage);
                Assert.False(shell.Places.HasYearFilter);
                Assert.NotNull(flew);
                Assert.Equal(ids["prague1"], flew!.AssetId);
                Assert.Equal(50.0874, flew.Latitude, 4);
                Assert.Equal(14.4213, flew.Longitude, 4);
                // The map flies there as soon as it is open (it may still be opening).
                Assert.Equal(flew, shell.Places.PendingFocus);
            }
            finally
            {
                await shell.ShutdownAsync();
                File.Delete(settings);
            }
        });

    [Fact]
    public void New_and_removed_photos_reach_the_map_by_the_version_without_reloading_the_page()
        => RunUi(async () =>
        {
            var (catalog, ids) = await LibraryAsync();
            await using var _1 = catalog;
            var settings = await SettingsAsync();
            var shell = await ShellAsync(catalog.Paths, settings);
            try
            {
                await OpenPlacesAsync(shell);
                var places = shell.Places;
                var redrawn = 0;
                places.PointsChanged += (_, _) => redrawn++;

                // Nothing changed: nothing is read again.
                await places.CheckForChangesAsync();
                Assert.Equal(0, redrawn);

                // A new photo in Rome, and Lisbon to Trash: the version moves, the map follows.
                await catalog.AddAsync(41.9028, 12.4964, Day.AddYears(6));
                await new DesktopLibraryCoordinator().MoveToTrashAsync(catalog.Paths, ids["lisbon"], reason: "test");
                await places.CheckForChangesAsync();
                Assert.True(redrawn >= 1);
                Assert.Equal(6, places.PhotosOnMap);
                Assert.DoesNotContain(places.ShownPoints, point => point.AssetId == ids["lisbon"]);
                Assert.Equal("2019–2025", places.YearsNumber);
            }
            finally
            {
                await shell.ShutdownAsync();
                File.Delete(settings);
            }
        });

    [Fact]
    public void A_place_in_words_and_the_circles_numbers_follow_pearls_language()
    {
        try
        {
            PearlLanguage.Apply(UiLanguage.English);
            Assert.Equal("33.8688° S, 151.2093° E", PlacesPageViewModel.Coordinates(-33.8688, 151.2093));
            Assert.Equal("{0}K", Strings.Places_Thousands);
            PearlLanguage.Apply(UiLanguage.Russian);
            Assert.Equal("40,7128° с. ш., 74,0060° з. д.", PlacesPageViewModel.Coordinates(40.7128, -74.006));
            Assert.Equal("{0} тыс.", Strings.Places_Thousands);
        }
        finally
        {
            PearlLanguage.Apply(UiLanguage.English);
        }

        // The map page writes the circles' numbers by Pearl's words and language (not MapLibre's "18k"), in Pearl's violet.
        var page = File.ReadAllText(Path.Combine(WalkthroughUiTests.RepositoryRoot(), "src", "PearlPhotos.Desktop", "Places", "Web", "index.html"));
        Assert.DoesNotContain("point_count_abbreviated", page, StringComparison.Ordinal);
        Assert.Contains("'number-format'", page, StringComparison.Ordinal);
        Assert.Contains("'#7359D9'", page, StringComparison.Ordinal);
        Assert.DoesNotContain("#e4572e", page, StringComparison.OrdinalIgnoreCase);
        // The page no longer has its own Globe button: Pearl's switch tells it.
        Assert.DoesNotContain("id=\"proj\"", page, StringComparison.Ordinal);
        Assert.Contains("m.kind === 'projection'", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Detailed_maps_opens_the_country_maps_window_of_the_open_library()
        => RunUi(async () =>
        {
            var (catalog, _) = await LibraryAsync();
            await using var _1 = catalog;
            var settings = await SettingsAsync();
            var shell = await ShellAsync(catalog.Paths, settings);
            try
            {
                // The merge of T201 and T203: the page's button opens T203's window, and the map draws the countries of
                // the library open (the page model hands them to the map).
                var shown = 0;
                shell.ShowCountryMaps = _ => shown++;
                shell.Places.OpenDetailedMapsCommand.Execute(null);
                Assert.Equal(1, shown);
                Assert.NotNull(shell.Places.CountryMaps);
                Assert.Same(shell.CountryMaps, shell.Places.CountryMaps);
            }
            finally
            {
                await shell.ShutdownAsync();
                File.Delete(settings);
            }
        });

    [Fact]
    public void The_map_says_honestly_how_it_is_drawn()
    {
        try
        {
            PearlLanguage.Apply(UiLanguage.Russian);
            Assert.Contains("WebView2", Strings.Places_AboutMapText, StringComparison.Ordinal);
            Assert.Contains("серверами Microsoft", Strings.Places_AboutMapText, StringComparison.Ordinal);
            Assert.Contains("ничего не отправляет", Strings.Places_AboutMapText, StringComparison.Ordinal);
            PearlLanguage.Apply(UiLanguage.English);
            Assert.Contains("sends nothing", Strings.Places_AboutMapText, StringComparison.Ordinal);
        }
        finally
        {
            PearlLanguage.Apply(UiLanguage.English);
        }

        var view = File.ReadAllText(Path.Combine(WalkthroughUiTests.RepositoryRoot(), "src", "PearlPhotos.Desktop", "Views", "PlacesMapView.xaml"));
        Assert.Contains("Strings.Places_AboutMapText", view, StringComparison.Ordinal);
    }
}
