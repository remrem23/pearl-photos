using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T121: after adding D:\Photo the owner saw "62,608 added", 45,120 in All photos, 39,496 photos + 5,285 videos on Home
/// and "2,336 of 62,544" in the sidebar. The 17,488 Live Photo movies inside their photos are files, not tiles; Home left
/// out the 339 RAW photos; the sidebar's round started after the first batch of 64 was read. One place now gives numbers
/// that add up.
/// </summary>
[Trait("Category", "Slow")]
public sealed class LibraryCountsTests
{
    [Fact]
    public async Task Photos_and_videos_add_up_to_the_tiles_and_Live_Photo_movies_are_files_but_not_tiles()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            var id = LivePhotoFixtures.NewIdentifier();
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_0001.HEIC"), id);
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_0001.MOV"), id);
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_0002.JPG"), null);
            LivePhotoFixtures.CreatePlainVideo(Path.Combine(root, "Holiday.MOV"));
            File.WriteAllBytes(Path.Combine(root, "DSC0001.ARW"), [0x49, 0x49, 0x2A, 0]);
            // Not photos or videos: skipped, and told by kind.
            File.WriteAllText(Path.Combine(root, "IMG_0002.XMP"), "<x:xmpmeta/>");
            File.WriteAllText(Path.Combine(root, "IMG_0001.AAE"), "<plist/>");
            File.WriteAllText(Path.Combine(root, "README"), "no extension");
            Directory.CreateDirectory(Path.Combine(root, "VIDEO_TS"));
            File.WriteAllText(Path.Combine(root, "VIDEO_TS", "VIDEO_TS.IFO"), "dvd");
            File.WriteAllText(Path.Combine(root, "VIDEO_TS", "VIDEO_TS.VOB"), "menu");
        });

        var counts = await new LibraryCountsQuery(fixture.Paths).GetAsync();

        // The Live Photo's movie is inside its photo from the walk on (T106): 5 files, 4 tiles.
        Assert.Equal(new LibraryCounts(ItemsInFeed: 4, Photos: 3, Videos: 1, Other: 0, LivePhotos: 1, Raw: 1, FilesInLibrary: 5, DetailsWaiting: 5), counts);
        Assert.Equal(counts.ItemsInFeed, counts.Photos + counts.Videos + counts.Other);
        Assert.Equal(1, counts.LivePhotoMoviesInsidePhotos);
        Assert.Equal(counts.ItemsInFeed, (await fixture.ListCatalogAsync()).Count);

        // Home's numbers come from the same rules: a RAW file is a photo there too.
        var summary = await new LibraryCatalogService().GetSummaryAsync(fixture.Paths);
        Assert.Equal((4, 3, 1, 1), (summary.TotalAssets, summary.PhotosCount, summary.VideosCount, summary.RawCount));

        var walk = fixture.LastResult;
        Assert.Equal(5, walk.Added);
        Assert.Equal(5, walk.UnsupportedFiles);
        Assert.Equal(
            new Dictionary<string, int> { [".xmp"] = 1, [".aae"] = 1, [LibraryRootReconcileResult.NoExtension] = 1, [".ifo"] = 1, [LibraryRootReconcileResult.DvdMenu] = 1 },
            walk.SkippedByType.ToDictionary(pair => pair.Key, pair => pair.Value));

        // Read: the details pass has nothing waiting any more; the counts follow.
        await new PearlPhotos.Workers.MetadataBatchRunner(fixture.Paths).RunBatchAsync();
        Assert.Equal(0, (await new LibraryCountsQuery(fixture.Paths).GetAsync()).DetailsWaiting);
    }

    [Fact]
    public void The_sidebar_counts_the_files_read_before_its_first_report_in_the_round()
    {
        var viewModel = new PearlPhotos.Desktop.LibraryShellViewModel();
        string Text(int number) => PearlPhotos.Core.Localization.PearlFormat.Number(number);

        // The first report of a folder of 62,608 comes after the first batch of 64: before, "0 of 62,544".
        viewModel.UpdatePhotoDetailsProgress(62_544, read: 64);
        Assert.Equal($"{Text(64)} of {Text(62_608)}", viewModel.SidebarLibraryStatusCount);
        viewModel.UpdatePhotoDetailsProgress(60_272, read: 2_272);
        Assert.Equal($"{Text(2_336)} of {Text(62_608)}", viewModel.SidebarLibraryStatusCount);

        // More rows come in while it reads (the walk is not done yet): the round grows by them.
        viewModel.UpdatePhotoDetailsProgress(60_308, read: 64);
        Assert.Equal($"{Text(2_400)} of {Text(62_708)}", viewModel.SidebarLibraryStatusCount);

        // Done; the next round starts from its own first report.
        viewModel.UpdatePhotoDetailsProgress(0, read: 60_308);
        Assert.Equal("", viewModel.SidebarLibraryStatusCount);
        viewModel.UpdatePhotoDetailsProgress(36, read: 64);
        Assert.Equal($"{Text(64)} of {Text(100)}", viewModel.SidebarLibraryStatusCount);
    }

    [Fact]
    public async Task Photos_in_Trash_or_hidden_are_not_counted()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_0001.JPG"), null);
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_0002.JPG"), null);
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_0003.JPG"), null);
        });
        await new TrashService().MoveToTrashAsync(fixture.Paths, await fixture.AssetIdAsync("IMG_0001.JPG"));
        await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={fixture.Paths.DatabaseFile};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var hide = connection.CreateCommand();
            hide.CommandText = $"UPDATE assets SET is_hidden = 1 WHERE id = '{await fixture.AssetIdAsync("IMG_0002.JPG")}';";
            await hide.ExecuteNonQueryAsync();
        }

        var counts = await new LibraryCountsQuery(fixture.Paths).GetAsync();

        Assert.Equal((1, 1, 1), (counts.ItemsInFeed, counts.Photos, counts.FilesInLibrary));
        Assert.Equal(counts.ItemsInFeed, (await fixture.ListCatalogAsync()).Count);
    }
}
