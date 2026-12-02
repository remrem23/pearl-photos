using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// An open album is the library grid filtered to the album: an album of any size shows all its photos through the same
/// sliding window and paging as All Photos (it used to stop at the first 200), in catalog order, and selection and
/// Remove from Album / Undo work on photos anywhere in it.
/// </summary>
[Trait("Category", "Slow")]
public sealed class LargeAlbumGridTests
{
    [Fact]
    public async Task Album_of_1000_shows_every_photo_in_catalog_order_while_scrolling()
    {
        await using var library = await LargeAlbumLibrary.CreateAsync(assetCount: 1500, albumSize: 1000, spread: true);
        var viewModel = library.ViewModel;

        Assert.True(viewModel.IsAlbumSurfaceActive);
        Assert.True(viewModel.IsCatalogViewVisible);
        Assert.Equal(1000, viewModel.PhotoTimelineTotalCount);
        Assert.Equal(200, viewModel.CatalogLoadedCount);
        Assert.True(viewModel.CanLoadMoreAssets);
        Assert.Equal($"{PearlPhotos.Core.Localization.PearlFormat.Number(1000)} items", viewModel.SelectedAlbum!.ItemCountLabel);

        var seen = LoadedIds(viewModel);
        while (await viewModel.ExtendCatalogWindowAsync(forward: true))
        {
            Assert.Equal(library.AlbumOrder.Skip(viewModel.CatalogPageOffset).Take(viewModel.CatalogLoadedCount), LoadedIds(viewModel));
            seen = seen.Union(LoadedIds(viewModel)).ToList();
        }

        Assert.False(viewModel.CanLoadMoreAssets);
        Assert.Equal(1000, viewModel.CatalogPageOffset + viewModel.CatalogLoadedCount);
        Assert.Equal(library.AlbumOrder, seen);
    }

    [Fact]
    public async Task Selection_remove_and_undo_work_far_past_the_first_200()
    {
        await using var library = await LargeAlbumLibrary.CreateAsync(assetCount: 1200, albumSize: 1000, spread: false);
        var viewModel = library.ViewModel;
        while (viewModel.CatalogPageOffset + viewModel.CatalogLoadedCount < 700 && await viewModel.ExtendCatalogWindowAsync(forward: true))
        {
        }

        var loaded = viewModel.TimelineGroups.SelectMany(group => group.Items).ToList();
        var first = loaded[600 - viewModel.CatalogPageOffset];
        var second = loaded[602 - viewModel.CatalogPageOffset];
        await viewModel.HandleAssetClickAsync(first, controlPressed: true, shiftPressed: false);
        await viewModel.HandleAssetClickAsync(second, controlPressed: true, shiftPressed: false);
        Assert.Equal("2 selected", viewModel.AlbumSelectionSummary);
        var before = LoadedIds(viewModel);
        var rowResets = 0;
        viewModel.PhotoGridRows.CollectionChanged += (_, e) => rowResets += e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset ? 1 : 0;

        await viewModel.RemoveSelectedFromAlbumAsync();

        Assert.Equal(0, library.Confirmations.CallCount);
        Assert.Equal(998, viewModel.PhotoTimelineTotalCount);
        Assert.Equal(before.Where(id => id != first.AssetId && id != second.AssetId), LoadedIds(viewModel));
        Assert.DoesNotContain(first.AssetId, await AlbumIdsAsync(library));
        Assert.Equal(998, viewModel.Albums.Single().AssetCount);
        Assert.Equal(1200, (await new LibraryCatalogService().GetSummaryAsync(library.Paths)).TotalAssets);
        AssertRowsMatchGroups(viewModel);
        Assert.True(viewModel.CanUndoAlbumRemoval);

        await viewModel.UndoAlbumRemovalAsync();

        Assert.Equal(1000, viewModel.PhotoTimelineTotalCount);
        Assert.Equal(before, LoadedIds(viewModel));
        // The same tile objects are back in place: nothing was reloaded.
        Assert.Contains(first, viewModel.TimelineGroups.SelectMany(group => group.Items));
        Assert.Equal(library.AlbumOrder, await AlbumOrderAsync(library));
        AssertRowsMatchGroups(viewModel);
        Assert.Equal(0, rowResets);
    }

    [Fact]
    public async Task Removing_a_selection_partly_outside_the_loaded_window_keeps_the_grid_consistent()
    {
        var albumSize = LibraryShellViewModel.MaxCatalogWindowSize + 600;
        await using var library = await LargeAlbumLibrary.CreateAsync(assetCount: albumSize, albumSize: albumSize, spread: false);
        var viewModel = library.ViewModel;
        var firstTile = viewModel.TimelineGroups.First().Items.First();
        await viewModel.HandleAssetClickAsync(firstTile, controlPressed: true, shiftPressed: false);
        while (viewModel.CatalogPageOffset == 0 && await viewModel.ExtendCatalogWindowAsync(forward: true))
        {
        }

        // The first photo's page was dropped by the window, but it is still selected.
        Assert.True(viewModel.CatalogPageOffset > 0);
        Assert.DoesNotContain(firstTile.AssetId, LoadedIds(viewModel));
        var loadedTile = viewModel.TimelineGroups.Last().Items.Last();
        await viewModel.HandleAssetClickAsync(loadedTile, controlPressed: true, shiftPressed: false);
        Assert.Equal(2, viewModel.AlbumSelectionCount);

        await viewModel.RemoveSelectedFromAlbumAsync();

        Assert.Equal(albumSize - 2, viewModel.PhotoTimelineTotalCount);
        var order = await AlbumOrderAsync(library);
        Assert.Equal(albumSize - 2, order.Count);
        Assert.DoesNotContain(firstTile.AssetId, order);
        Assert.DoesNotContain(loadedTile.AssetId, order);
        Assert.Equal(order.Skip(viewModel.CatalogPageOffset).Take(viewModel.CatalogLoadedCount), LoadedIds(viewModel));
        AssertRowsMatchGroups(viewModel);

        await viewModel.UndoAlbumRemovalAsync();

        Assert.Equal(albumSize, viewModel.PhotoTimelineTotalCount);
        Assert.Equal(library.AlbumOrder.Skip(viewModel.CatalogPageOffset).Take(viewModel.CatalogLoadedCount), LoadedIds(viewModel));
    }

    [Fact]
    public async Task Leaving_an_open_album_shows_the_library_again_and_search_goes_to_All_Photos()
    {
        await using var library = await LargeAlbumLibrary.CreateAsync(assetCount: 400, albumSize: 250, spread: true);
        var viewModel = library.ViewModel;
        await viewModel.HandleAssetClickAsync(viewModel.TimelineGroups.First().Items.First(), controlPressed: true, shiftPressed: false);

        viewModel.SearchText = "IMG";
        await viewModel.ApplyFiltersAsync();

        Assert.Null(viewModel.SelectedAlbum);
        Assert.False(viewModel.IsAlbumSurfaceActive);
        Assert.Equal(LibraryShellViewModel.AllPhotosNavigation, viewModel.ActiveNavigation);
        Assert.Equal(0, viewModel.SelectedAssetCount);
        Assert.True(await WaitUntilAsync(() => viewModel.PhotoTimelineTotalCount > 250));

        viewModel.SearchText = "";
        await viewModel.OpenAlbumAsync(viewModel.Albums.Single());
        Assert.Equal(250, viewModel.PhotoTimelineTotalCount);
        viewModel.BackToAlbumsCommand.Execute(null);
        Assert.True(viewModel.IsAlbumsPage);
        Assert.Null(viewModel.SelectedAlbum);
        Assert.Empty(viewModel.AlbumAssets);
    }

    [Fact]
    public async Task The_floating_notice_can_be_dismissed_and_takes_Undo_with_it()
    {
        await using var library = await LargeAlbumLibrary.CreateAsync(assetCount: 300, albumSize: 250, spread: false);
        var viewModel = library.ViewModel;
        await viewModel.HandleAssetClickAsync(viewModel.TimelineGroups.First().Items.First(), controlPressed: false, shiftPressed: false);
        await viewModel.RemoveSelectedFromAlbumAsync();
        Assert.True(viewModel.IsAlbumNoticeBarVisible);
        Assert.True(viewModel.UndoAlbumRemovalCommand.CanExecute(null));

        viewModel.DismissAlbumNoticeCommand.Execute(null);

        Assert.False(viewModel.IsAlbumNoticeBarVisible);
        Assert.False(viewModel.CanUndoAlbumRemoval);
        Assert.Equal(249, viewModel.PhotoTimelineTotalCount);
    }

    [Fact]
    public void Performance_run_changes_albums_only_when_asked()
    {
        // Users may run --performance-run on their own library: removing from an album (and Undo) is opt-in, for the
        // synthetic libraries of qa-performance.ps1.
        Assert.False(DesktopStartupOptions.Parse(["--performance-run", "--library", "x"]).PerformanceAlbumEdits);
        Assert.True(DesktopStartupOptions.Parse(["--performance-run", "--performance-album-edits", "--library", "x"]).PerformanceAlbumEdits);
        Assert.Contains("--performance-album-edits", SourceText.Read(Path.Combine(FindRepositoryRoot(), "scripts", "qa-performance.ps1")));
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PearlPhotos.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }

    [Fact]
    public async Task A_Live_Photo_in_an_open_album_is_one_item()
    {
        var identifier = LivePhotoFixtures.NewIdentifier();
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_2807.JPG"), identifier);
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_2808.MOV"), identifier);
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_3000.JPG"), LivePhotoFixtures.NewIdentifier());
        });
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        var pair = Assert.Single(await new LivePhotoRepository(fixture.Paths).ListAsync());
        var albums = new AlbumRepository(fixture.Paths);
        var album = await albums.CreateAsync("Summer");
        await albums.AddAssetsAsync(album.AlbumId, [pair.StillAssetId!, pair.MotionAssetId!, await fixture.AssetIdAsync("IMG_3000.JPG")]);

        var viewModel = new LibraryShellViewModel();
        await viewModel.OpenLibraryAsync(fixture.Paths.Root);
        viewModel.NavigateToPage(LibraryShellViewModel.AlbumsNavigation);
        await viewModel.RefreshAlbumsAsync();
        await viewModel.OpenAlbumAsync(viewModel.Albums.Single());

        Assert.Equal(2, viewModel.PhotoTimelineTotalCount);
        Assert.Equal(2, viewModel.AlbumAssets.Count);
        Assert.Single(viewModel.AlbumAssets, tile => tile.AssetId == pair.StillAssetId);
        Assert.DoesNotContain(viewModel.AlbumAssets, tile => tile.AssetId == pair.MotionAssetId);
        Assert.Equal(2, viewModel.Albums.Single().AssetCount);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public async Task Album_page_query_stays_fast_enough_on_a_large_spread_album()
    {
        // A trip album spread over a library is the slow case for the album filter (its pages are far apart in the
        // library's order). Generous bounds: this guards against a missing index or a per-row scan, not a stopwatch race.
        await using var library = await LargeAlbumLibrary.CreateAsync(assetCount: 20_000, albumSize: 5_000, spread: true, openAlbum: false);
        var catalog = new LibraryCatalogService();
        var query = new LibraryCatalogQuery(AlbumId: library.AlbumId, Limit: 200);
        await catalog.ListAssetsAsync(library.Paths, query);

        var load = MachineLoad.Start();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var deep = await catalog.ListAssetsAsync(library.Paths, query with { Offset = 4_800 });
        var timeline = await catalog.GetDateTimelineAsync(library.Paths, query);
        stopwatch.Stop();

        Assert.Equal(200, deep.Count);
        Assert.Equal(5_000, timeline.Max(entry => entry.TotalCount));
        Assert.True(stopwatch.ElapsedMilliseconds < 2_000, $"Deep album page + album timeline took {stopwatch.ElapsedMilliseconds} ms. {load.Describe()}");
    }

    private static List<string> LoadedIds(LibraryShellViewModel viewModel)
        => viewModel.TimelineGroups.SelectMany(group => group.Items).Select(tile => tile.AssetId).ToList();

    private static async Task<List<string>> AlbumOrderAsync(LargeAlbumLibrary library)
        => (await new LibraryCatalogService().ListAssetsAsync(library.Paths, new LibraryCatalogQuery(AlbumId: library.AlbumId, Limit: 5_000)))
            .Select(asset => asset.AssetId)
            .ToList();

    private static async Task<HashSet<string>> AlbumIdsAsync(LargeAlbumLibrary library)
        => (await AlbumOrderAsync(library)).ToHashSet(StringComparer.Ordinal);

    private static void AssertRowsMatchGroups(LibraryShellViewModel viewModel)
    {
        viewModel.FlushPhotoGridRows();
        var expected = viewModel.TimelineGroups.SelectMany(group => group.Items).Select(tile => tile.AssetId);
        var shown = viewModel.PhotoGridRows.SelectMany(row => row switch
        {
            PhotoGridTileRow tileRow => tileRow.Tiles,
            PhotoGridListRow listRow => [listRow.Tile],
            _ => (IReadOnlyList<LibraryAssetTileViewModel>)[]
        }).Select(tile => tile.AssetId);
        Assert.Equal(expected, shown);
        var index = viewModel.CatalogPageOffset;
        foreach (var row in viewModel.PhotoGridRows)
        {
            Assert.Equal(index, row.StartIndex);
            index += row switch
            {
                PhotoGridTileRow tileRow => tileRow.Tiles.Count,
                PhotoGridListRow => 1,
                _ => 0
            };
        }
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 100 && !condition(); attempt++)
        {
            await Task.Delay(50);
        }

        return condition();
    }

    private sealed class LargeAlbumLibrary : IAsyncDisposable
    {
        private LargeAlbumLibrary(LibraryPaths paths, string albumId, IReadOnlyList<string> albumOrder, LibraryShellViewModel viewModel, CountingConfirmations confirmations)
        {
            Paths = paths;
            AlbumId = albumId;
            AlbumOrder = albumOrder;
            ViewModel = viewModel;
            Confirmations = confirmations;
        }

        public LibraryPaths Paths { get; }

        public string AlbumId { get; }

        /// <summary>The album's photos in catalog (display) order, read before the test changes anything.</summary>
        public IReadOnlyList<string> AlbumOrder { get; }

        public LibraryShellViewModel ViewModel { get; }

        public CountingConfirmations Confirmations { get; }

        public static async Task<LargeAlbumLibrary> CreateAsync(int assetCount, int albumSize, bool spread, bool openAlbum = true)
        {
            var root = TestLibraryFactory.CreateTempLibraryPath();
            await new SyntheticLibraryBuilder().CreateAsync(root, assetCount, options: new SyntheticLibraryOptions(AlbumSize: albumSize, AlbumSpread: spread));
            var paths = LibraryPaths.FromRoot(root);
            var albumId = Assert.Single(await new AlbumRepository(paths).ListAsync()).AlbumId;
            var order = (await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(AlbumId: albumId, Limit: 5_000)))
                .Select(asset => asset.AssetId)
                .ToList();
            Assert.Equal(albumSize, order.Count);

            var confirmations = new CountingConfirmations();
            var viewModel = new LibraryShellViewModel(confirmationService: confirmations);
            if (openAlbum)
            {
                await viewModel.OpenLibraryAsync(root);
                viewModel.UpdatePhotoGridWidth(1400);
                viewModel.NavigateToPage(LibraryShellViewModel.AlbumsNavigation);
                await viewModel.RefreshAlbumsAsync();
                await viewModel.OpenAlbumAsync(viewModel.Albums.Single());
            }

            return new LargeAlbumLibrary(paths, albumId, order, viewModel, confirmations);
        }

        public ValueTask DisposeAsync()
        {
            TestLibraryFactory.DeleteTempLibrary(Paths.Root);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class CountingConfirmations : IUserConfirmationService
    {
        public int CallCount { get; private set; }

        public List<(string Text, ConfirmationKind Kind)> Verbs { get; } = [];

        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null)
        {
            message = TestConfirmation.Text(message, lines);
            Verbs.Add((confirmText, kind));
            CallCount++;
            return true;
        }
    }
}
