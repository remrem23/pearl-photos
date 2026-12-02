using System.Diagnostics;
using System.Windows.Controls;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T185 (from T184's pictures): a folder taken away reads "Not available now" on Import from a folder and in Settings →
/// Library at once (looked for off the window's thread; a drive that does not answer keeps the catalog's word); Library
/// health counts items in such a folder apart from damaged files; Recently added has the days of import as headers;
/// Favorites and an open album are one grid without headers (T190).
/// </summary>
[Collection("Pearl language")]
public sealed class HonestScreensT185Tests
{
    /// <summary>Six photos over three months (their file dates are their dates, UTC).</summary>
    private static readonly (string Name, DateTime Utc)[] Photos =
    [
        ("mar-02.jpg", new DateTime(2025, 3, 2, 12, 0, 0, DateTimeKind.Utc)),
        ("mar-20.jpg", new DateTime(2025, 3, 20, 12, 0, 0, DateTimeKind.Utc)),
        ("mar-28.jpg", new DateTime(2025, 3, 28, 12, 0, 0, DateTimeKind.Utc)),
        ("jul-10.jpg", new DateTime(2024, 7, 10, 12, 0, 0, DateTimeKind.Utc)),
        ("jul-11.jpg", new DateTime(2024, 7, 11, 12, 0, 0, DateTimeKind.Utc)),
        ("jan-05.jpg", new DateTime(2023, 1, 5, 12, 0, 0, DateTimeKind.Utc))
    ];

    [Fact]
    public async Task The_catalog_gives_one_group_without_a_header_when_asked_and_the_days_of_import_when_sorted_by_it()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(Populate);
        var catalog = new LibraryCatalogService();

        // By day (All photos): a header per day.
        var days = await catalog.GetTimelineAsync(fixture.Paths, new LibraryCatalogQuery(TimeZone: TimeZoneInfo.Utc));
        Assert.Equal(6, days.Count);
        Assert.All(days, group => Assert.False(group.IsHeaderless));

        // Without headers (Favorites, an album; T190): one group, in the chosen order.
        var one = Assert.Single(await catalog.GetTimelineAsync(fixture.Paths, new LibraryCatalogQuery(TimeZone: TimeZoneInfo.Utc, Grouping: LibraryTimelineGrouping.None)));
        Assert.True(one.IsHeaderless);
        Assert.Equal(["mar-28.jpg", "mar-20.jpg", "mar-02.jpg", "jul-11.jpg", "jul-10.jpg", "jan-05.jpg"], one.Items.Select(item => item.OriginalFilename));
        var oldest = Assert.Single(await catalog.GetTimelineAsync(fixture.Paths, new LibraryCatalogQuery(SortMode: LibraryCatalogSortMode.OldestFirst, TimeZone: TimeZoneInfo.Utc, Grouping: LibraryTimelineGrouping.None)));
        Assert.Equal("jan-05.jpg", oldest.Items[0].OriginalFilename);
        // A page of it joins the same group (the grid appends pages to the group of the same key).
        var second = Assert.Single(await catalog.GetTimelineAsync(fixture.Paths, new LibraryCatalogQuery(TimeZone: TimeZoneInfo.Utc, Grouping: LibraryTimelineGrouping.None, Limit: 3, Offset: 3)));
        Assert.Equal(one.DateKey, second.DateKey);
        Assert.Equal(["jul-11.jpg", "jul-10.jpg", "jan-05.jpg"], second.Items.Select(item => item.OriginalFilename));

        // Sorted by import date: with days, the days of import; without headers, still one group, in import order.
        await SetImportedAsync(fixture.Paths, ("mar-02.jpg", Utc(2026, 11, 18, 9)), ("jan-05.jpg", Utc(2026, 11, 18, 8)), ("jul-10.jpg", Utc(2026, 11, 17, 20)),
            ("mar-20.jpg", Utc(2026, 11, 17, 7)), ("jul-11.jpg", Utc(2026, 11, 12, 10)), ("mar-28.jpg", Utc(2026, 11, 12, 9)));
        var imported = await catalog.GetTimelineAsync(fixture.Paths, new LibraryCatalogQuery(SortMode: LibraryCatalogSortMode.ImportedNewestFirst, TimeZone: TimeZoneInfo.Utc));
        Assert.Equal(["2026-11-18", "2026-11-17", "2026-11-12"], imported.Select(group => group.DateKey));
        Assert.Equal(["mar-02.jpg", "jan-05.jpg"], imported[0].Items.Select(item => item.OriginalFilename));
        Assert.Equal(["jul-10.jpg", "mar-20.jpg"], imported[1].Items.Select(item => item.OriginalFilename));
        Assert.Equal((2026, 11, 12), (imported[2].Year, imported[2].Month, imported[2].Day));
        var importedOne = Assert.Single(await catalog.GetTimelineAsync(fixture.Paths, new LibraryCatalogQuery(SortMode: LibraryCatalogSortMode.ImportedNewestFirst, TimeZone: TimeZoneInfo.Utc, Grouping: LibraryTimelineGrouping.None)));
        Assert.Equal(["mar-02.jpg", "jan-05.jpg", "jul-10.jpg", "mar-20.jpg", "jul-11.jpg", "mar-28.jpg"], importedOne.Items.Select(item => item.OriginalFilename));

        // No header words, in either language.
        Assert.Equal("", new LibraryTimelineGroupViewModel(one, fixture.Paths).DisplayLabel);
        Assert.True(new LibraryTimelineGroupViewModel(one, fixture.Paths).IsHeaderless);
    }

    [Fact]
    public async Task Favorites_and_an_open_album_are_one_grid_without_headers_and_Recently_added_has_the_days_of_import()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(Populate);
        await ExecuteAsync(fixture.Paths, "UPDATE assets SET is_favorite = 1;");
        var albums = new AlbumRepository(fixture.Paths);
        var album = await albums.CreateAsync("Trips");
        foreach (var name in new[] { "mar-02.jpg", "mar-20.jpg", "jul-10.jpg", "jan-05.jpg" })
        {
            await albums.AddAssetAsync(album.AlbumId, await fixture.AssetIdAsync(name));
        }

        var today = new DateTimeOffset(DateTime.Today.AddHours(12));
        await SetImportedAsync(fixture.Paths, ("mar-02.jpg", today), ("jan-05.jpg", today.AddMinutes(-5)), ("jul-10.jpg", today.AddDays(-1)),
            ("mar-20.jpg", today.AddDays(-1).AddMinutes(-5)), ("jul-11.jpg", today.AddDays(-6)), ("mar-28.jpg", today.AddDays(-6).AddMinutes(-5)));

        var viewModel = new LibraryShellViewModel();
        try
        {
            await viewModel.OpenLibraryAsync(fixture.Paths.Root);

            // Favorites: the six in one grid, newest first, and no header row among the grid's rows.
            viewModel.NavigateToPage(LibraryShellViewModel.FavoritesNavigation);
            await viewModel.PageLoad;
            var favorites = Assert.Single(viewModel.TimelineGroups);
            Assert.True(favorites.IsHeaderless);
            Assert.Equal(6, favorites.Count);
            Assert.Equal("mar-28.jpg", favorites.Items[0].OriginalFilename);
            Assert.DoesNotContain(PhotoGridRowBuilder.Build(viewModel.TimelineGroups, 4, listMode: false, null, null, []), row => row is PhotoGridDateRow);
            Assert.Equal(6, viewModel.FavoriteCount);

            // All photos keeps a header per day.
            viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
            await viewModel.PageLoad;
            Assert.Equal(6, viewModel.TimelineGroups.Count);
            Assert.Contains("2 March 2025", Headers(viewModel));
            Assert.Contains(PhotoGridRowBuilder.Build(viewModel.TimelineGroups, 4, listMode: false, null, null, []), row => row is PhotoGridDateRow);

            // An open album: one grid too.
            viewModel.NavigateToPage(LibraryShellViewModel.AlbumsNavigation);
            await viewModel.PageLoad;
            await viewModel.OpenAlbumAsync(Assert.Single(viewModel.Albums));
            Assert.Equal(4, Assert.Single(viewModel.TimelineGroups).Count);
            Assert.Equal([""], Headers(viewModel));

            // Recently added: the days of import, in their order.
            viewModel.NavigateToPage(LibraryShellViewModel.RecentlyAddedNavigation);
            await viewModel.PageLoad;
            Assert.Equal(["Today", "Yesterday", PearlText.Date(today.AddDays(-6).LocalDateTime.Date, "d MMMM yyyy")], Headers(viewModel));
            Assert.Equal(["mar-02.jpg", "jan-05.jpg"], viewModel.TimelineGroups[0].Items.Select(tile => tile.Asset.OriginalFilename));
        }
        finally
        {
            await viewModel.ShutdownAsync();
        }
    }
    [Fact]
    public void A_folder_taken_away_reads_not_available_on_Import_from_a_folder_and_in_Settings_at_once()
    {
        WalkthroughUiTests.RunUi(async () =>
        {
            await using var fixture = await IndexedRootFixture.CreateAsync(Populate);
            var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
            await new AppSettingsService(settingsFile).SaveAsync(new AppSettings { OnboardingCompleted = true, UpdateCheckConsent = false });
            var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settingsFile));
            var window = BackupsPicturesT114Tests.Show(viewModel, 1440, 960);
            try
            {
                await viewModel.StartAsync(null);
                await viewModel.OpenLibraryAsync(fixture.Paths.Root);
                viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
                await viewModel.SettingsPageLoad;
                Assert.False(Assert.Single(viewModel.LibraryFolders, row => !row.IsPearlOriginals).IsUnavailable);
                Assert.Equal("1 folder found", viewModel.HealthFoldersTitle);

                // The drive is taken away while Pearl runs; the catalog still says the folder is there.
                Directory.Move(fixture.SourceRoot, fixture.SourceRoot + "-offline");

                // Import from a folder looks for it as it opens.
                viewModel.NavigateToPage(LibraryShellViewModel.ImportFolderPage);
                await viewModel.FolderLookLoad;
                var listed = Assert.Single(viewModel.ImportPageLibraryFolders);
                Assert.True(listed.IsUnavailable);
                await WalkthroughUiTests.SettleAsync();
                var rows = (FrameworkElementOf(window, "FolderImportLibraryFolders"));
                var words = WalkthroughUiTests.FindAll<TextBlock>(rows).Where(text => text.IsVisible).Select(text => text.Text).ToList();
                Assert.Contains(Strings.MainFolderImport_NotAvailable, words);
                Assert.DoesNotContain(Strings.MainFolderImport_Available, words);

                // Settings → Library and Library health's card say the same, before any check.
                viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
                await viewModel.SettingsPageLoad;
                var row = Assert.Single(viewModel.LibraryFolders, folder => !folder.IsPearlOriginals);
                Assert.True(row.IsUnavailable);
                Assert.Equal(Strings.Folders_StatusUnavailable, row.StatusLabel);
                Assert.True(viewModel.HasUnavailableFolders);
                Assert.StartsWith("1 unavailable:", viewModel.HealthFoldersTitle, StringComparison.Ordinal);

                // Back again: "Available".
                Directory.Move(fixture.SourceRoot + "-offline", fixture.SourceRoot);
                viewModel.NavigateToPage(LibraryShellViewModel.ImportFolderPage);
                await viewModel.FolderLookLoad;
                Assert.False(Assert.Single(viewModel.ImportPageLibraryFolders).IsUnavailable);
            }
            finally
            {
                window.Close();
                await viewModel.ShutdownAsync();
            }
        });
    }

    [Fact]
    public async Task A_drive_that_does_not_answer_does_not_hold_the_page_and_keeps_the_catalogs_word()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(Populate);
        var viewModel = new LibraryShellViewModel();
        try
        {
            await viewModel.OpenLibraryAsync(fixture.Paths.Root);
            var asked = new ManualResetEventSlim();
            viewModel.FolderLookTimeout = TimeSpan.FromMilliseconds(300);
            viewModel.FolderExists = _ =>
            {
                asked.Set();
                Thread.Sleep(TimeSpan.FromSeconds(8));
                return false;
            };

            var clock = Stopwatch.StartNew();
            viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
            await viewModel.SettingsPageLoad;
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(4), $"Settings took {clock.Elapsed.TotalSeconds:0.0} s");
            Assert.True(asked.IsSet);
            // No answer is no answer: the folder keeps what the catalog knows.
            Assert.False(Assert.Single(viewModel.LibraryFolders, row => !row.IsPearlOriginals).IsUnavailable);
        }
        finally
        {
            await viewModel.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Items_left_out_in_a_folder_that_is_not_there_are_counted_apart_from_damaged_files()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(Populate);
        foreach (var name in new[] { "mar-02.jpg", "jul-10.jpg" })
        {
            await ExecuteAsync(
                fixture.Paths,
                $"""
                INSERT INTO thumbnail_status (asset_id, small_status, medium_status, large_status, updated_at_utc)
                VALUES ('{await fixture.AssetIdAsync(name)}', 'Failed', 'Pending', 'Pending', '{DateTimeOffset.UtcNow.UtcDateTime:O}')
                ON CONFLICT(asset_id) DO UPDATE SET small_status = 'Failed';
                """);
        }

        var queries = new CatalogHealthQueries(fixture.Paths);
        var there = await queries.CountBackgroundWorkAsync();
        Assert.Equal(2, there.ThumbnailsFailed);
        Assert.Equal(0, there.InUnavailableFolders);

        // The drive is taken away and its walk finds it gone: the two are no longer "damaged".
        Directory.Move(fixture.SourceRoot, fixture.SourceRoot + "-offline");
        Assert.False((await fixture.ReconcileAsync()).IsAvailable);
        var away = await queries.CountBackgroundWorkAsync();
        Assert.Equal(0, away.ThumbnailsFailed);
        Assert.Equal(0, away.Failed);
        Assert.Equal(2, away.InUnavailableFolders);

        // Background work says so in its own words, and is not amber for it (Library folders is).
        var status = LibraryHealthStatusBuilder.Build(null, isChecking: false, away, DateTimeOffset.UtcNow);
        var background = status.Area(LibraryHealthReportService.BackgroundKey)!;
        Assert.Contains("2 items are in a folder that isn't available right now.", background.Sentence, StringComparison.Ordinal);
        Assert.DoesNotContain("could not be processed", background.Sentence, StringComparison.Ordinal);
        Assert.NotEqual(HealthAreaState.NeedsAttention, background.State);
        PearlLanguage.Apply(UiLanguage.Russian);
        try
        {
            Assert.Contains("2 снимка в недоступной папке.", LibraryHealthStatusBuilder.Build(null, isChecking: false, away, DateTimeOffset.UtcNow)
                .Area(LibraryHealthReportService.BackgroundKey)!.Sentence, StringComparison.Ordinal);
        }
        finally
        {
            PearlLanguage.Apply(UiLanguage.English);
        }

        // The card: no "could not be processed", the line of its own.
        var viewModel = new LibraryShellViewModel();
        try
        {
            await viewModel.OpenLibraryAsync(fixture.Paths.Root);
            viewModel.ShowLibraryHealthSample(LibraryHealthStatusBuilder.Build(null, isChecking: false, away, DateTimeOffset.UtcNow));
            Assert.False(viewModel.HasBackgroundFailures);
            Assert.True(viewModel.HasItemsInUnavailableFolders);
            Assert.Equal("2 items in a folder that isn't available right now", viewModel.HealthUnavailableItemsText);
        }
        finally
        {
            await viewModel.ShutdownAsync();
        }
    }

    private static System.Windows.FrameworkElement FrameworkElementOf(System.Windows.Window window, string name)
        => WalkthroughUiTests.FindAll<System.Windows.FrameworkElement>(window).First(element => element.Name == name);

    private static List<string> Headers(LibraryShellViewModel viewModel) => viewModel.TimelineGroups.Select(group => group.DisplayLabel).ToList();

    private static DateTimeOffset Utc(int year, int month, int day, int hour) => new(year, month, day, hour, 0, 0, TimeSpan.Zero);

    private static void Populate(string root)
    {
        foreach (var (name, utc) in Photos)
        {
            var path = Path.Combine(root, name);
            File.WriteAllText(path, name);
            File.SetLastWriteTimeUtc(path, utc);
        }
    }

    private static async Task SetImportedAsync(LibraryPaths paths, params (string Name, DateTimeOffset At)[] imports)
    {
        foreach (var (name, at) in imports)
        {
            await ExecuteAsync(paths, $"UPDATE assets SET imported_at_utc = '{at.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture)}' WHERE original_filename = '{name}';");
        }
    }

    private static async Task ExecuteAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}
