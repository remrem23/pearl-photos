using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Desktop.Places.CountryMaps;
using PearlPhotos.Desktop.Views;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T204 (before Beta 13): Places polished. "Detailed maps" hidden (D58) by one switch, and with it hidden Pearl downloads
/// nothing and makes no Maps folder; the subtitle no longer contradicts the numbers under it; "N photos without a place"
/// shows the newest of them (a click opens the viewer); the honest line about WebView2 (D57) in Settings → Privacy and
/// in the release notes.
/// </summary>
[Collection("Pearl language")]
public sealed class PlacesPolishT204Tests
{
    private static readonly DateTimeOffset Day = new(2021, 3, 10, 12, 0, 0, TimeSpan.Zero);

    private sealed class RecordingViewers : IViewerWindowService
    {
        public List<ViewerViewModel> Shown { get; } = [];

        public void ShowViewer(ViewerViewModel viewModel) => Shown.Add(viewModel);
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

    private static void RunUi(UiLanguage language, Func<Task> test) => WalkthroughUiTests.RunUi(async () =>
    {
        try
        {
            PearlLanguage.Apply(language);
            await test();
        }
        finally
        {
            PearlLanguage.Apply(UiLanguage.English);
            SqliteConnection.ClearAllPools();
        }
    }, TimeSpan.FromMinutes(2));

    [Fact]
    public void Detailed_maps_is_hidden_by_one_switch_and_without_it_nothing_is_downloaded_or_made()
        => RunUi(UiLanguage.Russian, async () =>
        {
            await using var catalog = await PhotoPlacesT200Tests.Catalog.CreateAsync();
            await catalog.AddAsync(50.0874, 14.4213, Day);
            var settings = await SettingsAsync();
            var runtime = PlacesMapView.FindRuntime;
            PlacesMapView.FindRuntime = () => null;
            var shell = await ShellAsync(catalog.Paths, settings);
            var window = BackupsPicturesT114Tests.Show(shell, 1280, 720);
            try
            {
                // D58: the switch is off; the page's button is not there and its command does nothing.
                Assert.False(PlacesPageViewModel.ShowDetailedMaps);
                shell.NavigateToPage(LibraryShellViewModel.PlacesPage);
                await shell.PlacesPageLoad;
                await WalkthroughUiTests.SettleAsync();
                var button = WalkthroughUiTests.FindAll<Button>(window).Single(element => element.Name == "PlacesDetailedMapsButton");
                Assert.False(button.IsVisible);
                Assert.False(shell.Places.IsDetailedMapsShown);
                Assert.False(shell.Places.OpenDetailedMapsCommand.CanExecute(null));

                // The map reads the library's country maps (as it does when it opens), the library's work goes on: nothing
                // is asked for, so nothing downloads and there is no Maps folder.
                var maps = shell.CountryMaps!;
                Assert.Empty(maps.Installed());
                Assert.All(maps.Statuses(), status => Assert.Equal(CountryMapState.NotDownloaded, status.State));
                maps.ResumeAsked();
                await Task.Delay(300);
                Assert.False(Directory.Exists(Path.Combine(catalog.Paths.Root, CountryMapDownloads.FolderName)));

                // Bringing it back is that one switch.
                PlacesPageViewModel.ShowDetailedMaps = true;
                Assert.True(shell.Places.IsDetailedMapsShown);
                Assert.True(shell.Places.OpenDetailedMapsCommand.CanExecute(null));
            }
            finally
            {
                PlacesPageViewModel.ShowDetailedMaps = false;
                PlacesMapView.FindRuntime = runtime;
                window.Close();
                await shell.ShutdownAsync();
                File.Delete(settings);
            }
        });

    [Theory]
    [InlineData(UiLanguage.Russian)]
    [InlineData(UiLanguage.English)]
    public void The_subtitle_says_what_the_page_is_and_leaves_the_numbers_to_the_strip(UiLanguage language)
        => RunUi(language, async () =>
        {
            await using var catalog = await PhotoPlacesT200Tests.Catalog.CreateAsync();
            await catalog.AddAsync(50.0874, 14.4213, Day);
            await catalog.AddAsync(50.0880, 14.4200, Day.AddDays(1));
            await catalog.AddAsync(50.0870, 14.4210, Day.AddDays(2), mediaType: "Video");
            var settings = await SettingsAsync();
            var shell = await ShellAsync(catalog.Paths, settings);
            try
            {
                shell.NavigateToPage(LibraryShellViewModel.PlacesPage);
                await shell.PlacesPageLoad;
                var places = shell.Places;
                // "3 photos on the map" above "2 photos on the map" read as two answers to one question: the subtitle
                // carries no number now, the strip has photos and videos apart.
                Assert.Equal(Strings.Places_Subtitle, places.SubtitleText);
                Assert.DoesNotContain(places.SubtitleText, char.IsDigit);
                Assert.Equal("2", places.PhotosNumber);
                Assert.Equal("1", places.VideosNumber);
            }
            finally
            {
                await shell.ShutdownAsync();
                File.Delete(settings);
            }
        });

    [Fact]
    public void The_photos_without_a_place_show_the_newest_of_them_and_a_click_opens_the_viewer()
        => RunUi(UiLanguage.Russian, async () =>
        {
            await using var catalog = await PhotoPlacesT200Tests.Catalog.CreateAsync();
            await catalog.AddAsync(50.0874, 14.4213, Day);
            var without = new List<string>();
            for (var index = 0; index < 30; index++)
            {
                without.Add(await catalog.AddAsync(null, null, Day.AddDays(index)));
            }

            var settings = await SettingsAsync();
            var viewers = new RecordingViewers();
            var shell = await ShellAsync(catalog.Paths, settings, viewers);
            try
            {
                shell.NavigateToPage(LibraryShellViewModel.PlacesPage);
                await shell.PlacesPageLoad;
                var places = shell.Places;
                places.ShowWithoutCommand.Execute(null);
                await places.WithoutLoad;

                // The newest 24 of the 30, newest first; "Show these photos" still opens all of them.
                Assert.True(places.HasWithoutTiles);
                Assert.Equal(PlacesPageViewModel.WithoutTileLimit, places.WithoutTiles.Count);
                Assert.Equal(Enumerable.Reverse(without).Take(24), places.WithoutTiles.Select(tile => tile.AssetId));
                Assert.True(places.ShowWithoutPhotosCommand.CanExecute(null));

                // A click: the usual viewer, walking the photos without a place.
                places.OpenWithoutTileCommand.Execute(places.WithoutTiles[2]);
                for (var wait = 0; wait < 50 && viewers.Shown.Count == 0; wait++)
                {
                    await Task.Delay(50);
                }

                var viewer = Assert.Single(viewers.Shown);
                Assert.Equal(places.WithoutTiles[2].AssetId, viewer.CurrentAssetId);

                // The view: the explanation, "Show these photos" (in sight on a 1280 × 720 window too), then the newest.
                var view = File.ReadAllText(Path.Combine(WalkthroughUiTests.RepositoryRoot(), "src", "PearlPhotos.Desktop", "Views", "PlacesMapView.xaml"));
                Assert.True(view.IndexOf("Places_WithoutReasonLocationOff", StringComparison.Ordinal) < view.IndexOf("x:Name=\"PlacesWithoutShowPhotos\"", StringComparison.Ordinal));
                Assert.True(view.IndexOf("x:Name=\"PlacesWithoutShowPhotos\"", StringComparison.Ordinal) < view.IndexOf("x:Name=\"PlacesWithoutThumbnails\"", StringComparison.Ordinal));
            }
            finally
            {
                await shell.ShutdownAsync();
                File.Delete(settings);
            }
        });

    [Fact]
    public void Settings_privacy_and_the_release_notes_say_how_the_map_is_drawn()
    {
        try
        {
            PearlLanguage.Apply(UiLanguage.Russian);
            Assert.Contains("WebView2", Strings.Privacy_PlacesMap, StringComparison.Ordinal);
            Assert.Contains("серверами Microsoft", Strings.Privacy_PlacesMap, StringComparison.Ordinal);
            Assert.Contains("ничего не отправляет", Strings.Privacy_PlacesMap, StringComparison.Ordinal);
            PearlLanguage.Apply(UiLanguage.English);
            Assert.Contains("Pearl sends nothing through it", Strings.Privacy_PlacesMap, StringComparison.Ordinal);
        }
        finally
        {
            PearlLanguage.Apply(UiLanguage.English);
        }

        var root = WalkthroughUiTests.RepositoryRoot();
        var window = File.ReadAllText(Path.Combine(root, "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        var privacy = window[window.IndexOf("x:Name=\"SettingsPrivacy\"", StringComparison.Ordinal)..];
        privacy = privacy[..privacy.IndexOf("MainSettings_PrivacyDiagnostics", StringComparison.Ordinal)];
        Assert.Contains("Strings.Privacy_PlacesMap}", privacy, StringComparison.Ordinal);

        var notes = File.ReadAllText(Path.Combine(root, "docs", "BETA_RELEASE_NOTES.md"));
        Assert.Contains("Карту «Мест» рисует движок Microsoft Edge WebView2 из Windows", notes, StringComparison.Ordinal);
        Assert.Contains("The Places map is drawn by Microsoft Edge WebView2", notes, StringComparison.Ordinal);
        // D58: no detailed maps in this beta, and the notes no longer say there are no maps at all.
        Assert.DoesNotContain("Лиц, карт,", notes, StringComparison.Ordinal);
        Assert.DoesNotContain("No faces, maps,", notes, StringComparison.Ordinal);
        Assert.Contains("Подробных карт стран в «Местах» пока нет", notes, StringComparison.Ordinal);
    }
}
