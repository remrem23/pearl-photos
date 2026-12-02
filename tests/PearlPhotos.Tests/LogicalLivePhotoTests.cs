using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// A Live Photo is one user-visible item everywhere: lists, counts, paging, search, timeline, favorites, albums,
/// Trash and import totals. Built on the real case from the user's library: IMG_2807.JPG + IMG_2808.MOV (different
/// numbers, same Apple content identifier).
/// </summary>
public sealed class LogicalLivePhotoTests
{
    private readonly LibraryCatalogService catalog = new();

    [Fact]
    public async Task Pair_with_different_numbers_is_one_item_named_after_the_photo()
    {
        await using var fixture = await CreatePairAsync();

        var asset = Assert.Single(await ListAllAsync(fixture.Paths));
        Assert.Equal("20200613_IMG_2807.JPG", asset.OriginalFilename);
        Assert.True(asset.IsLivePhoto);
        Assert.Empty(await catalog.ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery(MediaType: MediaType.Video)));
        Assert.Single(await catalog.ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery(IsLivePhoto: true)));
    }

    [Fact]
    public async Task Counts_are_per_item_not_per_file()
    {
        await using var fixture = await CreatePairAsync(withStandaloneVideo: true);

        var summary = await catalog.GetSummaryAsync(fixture.Paths);
        Assert.Equal(2, summary.TotalAssets);
        Assert.Equal(1, summary.PhotosCount);
        Assert.Equal(1, summary.VideosCount);
        Assert.Equal(2, (await ListAllAsync(fixture.Paths)).Count);
    }

    [Fact]
    public async Task Recently_added_and_search_return_the_Live_Photo_once()
    {
        await using var fixture = await CreatePairAsync();

        var recent = await catalog.ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery(SortMode: LibraryCatalogSortMode.ImportedNewestFirst));
        Assert.Equal("20200613_IMG_2807.JPG", Assert.Single(recent).OriginalFilename);
        Assert.Single(await catalog.ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery(SearchText: "IMG_280")));
        // Searching for the movie's own name does not surface the movie as an item.
        Assert.Empty(await catalog.ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery(SearchText: "IMG_2808")));
    }

    [Fact]
    public async Task Timeline_index_and_paging_count_logical_items()
    {
        var ids = Enumerable.Range(0, 3).Select(_ => LivePhotoFixtures.NewIdentifier()).ToArray();
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            for (var index = 0; index < ids.Length; index++)
            {
                LivePhotoFixtures.CreateStill(Path.Combine(root, $"IMG_{100 + index}.JPG"), ids[index], captureTime: $"2020:06:1{index} 10:00:00");
                LivePhotoFixtures.CreateMotion(Path.Combine(root, $"IMG_{100 + index}.MOV"), ids[index]);
            }
        });
        await new LivePhotoLinker().LinkAsync(fixture.Paths);

        var timeline = await catalog.GetDateTimelineAsync(fixture.Paths, new LibraryCatalogQuery());
        Assert.Equal(3, timeline.Sum(entry => entry.ItemCount));
        Assert.All(timeline, entry => Assert.Equal(3, entry.TotalCount));
        var firstPage = await catalog.ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery(Limit: 2, Offset: 0));
        var secondPage = await catalog.ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery(Limit: 2, Offset: 2));
        Assert.Equal(2, firstPage.Count);
        var last = Assert.Single(secondPage);
        Assert.All(firstPage.Append(last), asset => Assert.True(asset.IsLivePhoto));
        Assert.Equal(3, firstPage.Append(last).Select(asset => asset.AssetId).Distinct().Count());
        var groups = await catalog.GetTimelineAsync(fixture.Paths, new LibraryCatalogQuery());
        Assert.Equal(3, groups.Sum(group => group.Items.Count));
    }

    [Fact]
    public async Task Favorite_is_set_once_on_the_Live_Photo_even_when_the_movie_is_named()
    {
        await using var fixture = await CreatePairAsync();
        var (stillId, motionId) = await PairAsync(fixture.Paths);

        await new AssetRepository(fixture.Paths).SetFavoriteAsync(motionId, true);

        Assert.True((await new AssetRepository(fixture.Paths).GetByIdAsync(stillId))!.IsFavorite);
        Assert.False((await new AssetRepository(fixture.Paths).GetByIdAsync(motionId))!.IsFavorite);
        Assert.Equal(1, await new AssetRepository(fixture.Paths).CountFavoritesAsync());
        Assert.Equal(stillId, Assert.Single(await catalog.ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery(IsFavorite: true))).AssetId);
    }

    [Fact]
    public async Task Album_holds_the_Live_Photo_once()
    {
        await using var fixture = await CreatePairAsync();
        var (stillId, motionId) = await PairAsync(fixture.Paths);
        var albums = new AlbumRepository(fixture.Paths);
        var album = await albums.CreateAsync("Summer");

        await albums.AddAssetAsync(album.AlbumId, stillId);
        await albums.AddAssetAsync(album.AlbumId, motionId);

        Assert.Equal(1, Assert.Single(await albums.ListAsync()).AssetCount);
        Assert.Equal(stillId, Assert.Single(await catalog.ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery(AlbumId: album.AlbumId))).AssetId);
    }

    [Fact]
    public async Task Trash_shows_one_Live_Photo_and_restore_brings_both_files_back()
    {
        await using var fixture = await CreatePairAsync();
        var (stillId, motionId) = await PairAsync(fixture.Paths);
        var trash = new TrashService();

        await trash.MoveToTrashAsync(fixture.Paths, stillId);

        Assert.Empty(await ListAllAsync(fixture.Paths));
        var repository = new TrashRepository(fixture.Paths);
        Assert.Equal(stillId, Assert.Single(await repository.ListAsync(fixture.Paths)).AssetId);
        Assert.Equal(1, await repository.CountAsync());
        Assert.Equal(1, (await catalog.GetSummaryAsync(fixture.Paths)).DeletedCount);
        Assert.True((await new AssetRepository(fixture.Paths).GetByIdAsync(motionId))!.IsDeleted);

        await trash.RestoreAsync(fixture.Paths, stillId);

        Assert.Equal(stillId, Assert.Single(await ListAllAsync(fixture.Paths)).AssetId);
        Assert.False((await new AssetRepository(fixture.Paths).GetByIdAsync(motionId))!.IsDeleted);
        Assert.Equal(0, await repository.CountAsync());
    }

    [Fact]
    public async Task Import_total_counts_a_Live_Photo_as_one_item()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var id = LivePhotoFixtures.NewIdentifier();
            LivePhotoFixtures.CreateStill(Path.Combine(source, "20200613_IMG_2807.JPG"), id);
            LivePhotoFixtures.CreateMotion(Path.Combine(source, "20200613_IMG_2808.MOV"), id);
            await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);
            Assert.Equal(2, Assert.Single(await catalog.ListRecentImportsAsync(paths)).ImportedCount);

            await new LivePhotoLinker().LinkAsync(paths);

            Assert.Equal(1, Assert.Single(await catalog.ListRecentImportsAsync(paths)).ImportedCount);
            Assert.Single(await catalog.ListAssetsAsync(paths, new LibraryCatalogQuery()));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Restart_and_full_reconciliation_never_bring_the_movie_tile_back()
    {
        await using var fixture = await CreatePairAsync();

        for (var pass = 0; pass < 2; pass++)
        {
            await fixture.ReconcileAsync();
            var result = await new LivePhotoLinker().LinkAsync(fixture.Paths);
            Assert.Equal(0, result.PairsCompleted);
            // A fresh service stands in for a restart: nothing is held in memory between passes.
            var visible = await new LibraryCatalogService().ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery());
            Assert.Equal("20200613_IMG_2807.JPG", Assert.Single(visible).OriginalFilename);
        }
    }

    [Fact]
    public async Task Existing_separate_photo_and_video_rows_become_one_item_keeping_user_state()
    {
        var id = LivePhotoFixtures.NewIdentifier();
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "20200613_IMG_2807.JPG"), id);
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "20200613_IMG_2808.MOV"), id);
        });
        // Before linking the catalog shows two items, and the user worked with the movie on its own.
        Assert.Equal(2, (await ListAllAsync(fixture.Paths)).Count);
        var stillId = await fixture.AssetIdAsync("20200613_IMG_2807.JPG");
        var motionId = await fixture.AssetIdAsync("20200613_IMG_2808.MOV");
        await new AssetRepository(fixture.Paths).SetFavoriteAsync(motionId, true);
        var album = await new AlbumRepository(fixture.Paths).CreateAsync("Trip");
        await new AlbumRepository(fixture.Paths).AddAssetAsync(album.AlbumId, motionId);

        await new LivePhotoLinker().LinkAsync(fixture.Paths);

        var asset = Assert.Single(await ListAllAsync(fixture.Paths));
        Assert.Equal(stillId, asset.AssetId);
        Assert.True(asset.IsFavorite);
        Assert.Equal(stillId, Assert.Single(await catalog.ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery(AlbumId: album.AlbumId))).AssetId);
        Assert.NotNull(await new AssetRepository(fixture.Paths).GetByIdAsync(motionId));
    }

    private async Task<IReadOnlyList<LibraryAssetView>> ListAllAsync(LibraryPaths paths)
        => await catalog.ListAssetsAsync(paths, new LibraryCatalogQuery(Limit: 500));

    private static async Task<IndexedRootFixture> CreatePairAsync(bool withStandaloneVideo = false)
    {
        var id = LivePhotoFixtures.NewIdentifier();
        var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "20200613_IMG_2807.JPG"), id);
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "20200613_IMG_2808.MOV"), id);
            if (withStandaloneVideo)
            {
                LivePhotoFixtures.CreatePlainVideo(Path.Combine(root, "Birthday.MOV"));
            }
        });
        var result = await new LivePhotoLinker().LinkAsync(fixture.Paths);
        Assert.Equal(1, result.PairsCompleted);
        return fixture;
    }

    private static async Task<(string StillId, string MotionId)> PairAsync(LibraryPaths paths)
    {
        var pair = Assert.Single(await new LivePhotoRepository(paths).ListAsync());
        return (pair.StillAssetId!, pair.MotionAssetId!);
    }
}
