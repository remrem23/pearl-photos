using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;

namespace PearlPhotos.Tests;

[Trait("Category", "Slow")]
public sealed class LivePhotoDesktopTests
{
    [Fact]
    public async Task Live_Photo_tile_shows_the_LIVE_badge_and_the_photo_thumbnail()
    {
        var id = LivePhotoFixtures.NewIdentifier();
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_9930.JPG"), id);
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_9930.MOV"), id);
        });
        await new LivePhotoLinker().LinkAsync(fixture.Paths);

        var viewModel = new LibraryShellViewModel(confirmationService: new AlwaysConfirm());
        await viewModel.OpenLibraryAsync(fixture.Paths.Root);

        var tile = Assert.Single(viewModel.TimelineGroups.SelectMany(group => group.Items));
        Assert.Equal("IMG_9930.JPG", tile.OriginalFilename);
        Assert.True(tile.ShowMediaBadge);
        Assert.Equal("LIVE", tile.MediaTypeLabel);
        Assert.False(tile.IsVideo);
        Assert.Equal(1, viewModel.AssetCount);
        Assert.Equal(0, viewModel.VideoCount);

        await viewModel.SelectAssetAsync(tile);
        Assert.True(viewModel.AssetDetails.IsLivePhoto);
        Assert.Equal("Live Photo", viewModel.AssetDetails.MediaType);
        Assert.Matches(@"^Live Photo · [\d.,]+ s of motion$", viewModel.AssetDetails.LivePhotoSummary);
        await viewModel.ShutdownAsync();
    }

    [Fact]
    public async Task Pairing_while_the_grid_is_open_removes_the_movie_tile_in_place()
    {
        var id = LivePhotoFixtures.NewIdentifier();
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "20200613_IMG_2807.JPG"), id);
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "20200613_IMG_2808.MOV"), id);
        });
        var viewModel = new LibraryShellViewModel(confirmationService: new AlwaysConfirm());
        await viewModel.OpenLibraryAsync(fixture.Paths.Root);
        // Opening the library pairs them. Undo the pair and reload, so the grid holds what it showed before a pass.
        await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                         new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = fixture.Paths.DatabaseFile, Pooling = false }.ToString()))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE live_photos SET status = 'IncompleteStillOnly';";
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        await viewModel.RefreshCatalogAsync();
        // Loaded before the Live Photo pass: two tiles, and the user has the movie selected.
        var tiles = viewModel.TimelineGroups.SelectMany(group => group.Items).ToList();
        Assert.Equal(2, tiles.Count);
        await viewModel.SelectAssetAsync(tiles.Single(tile => tile.OriginalFilename == "20200613_IMG_2808.MOV"));

        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        await viewModel.SyncLivePhotoTilesAsync(CancellationToken.None);

        var tile = Assert.Single(viewModel.TimelineGroups.SelectMany(group => group.Items));
        Assert.Equal("20200613_IMG_2807.JPG", tile.OriginalFilename);
        Assert.Equal("LIVE", tile.MediaTypeLabel);
        Assert.Same(tile, viewModel.SelectedAsset);
        Assert.Equal("Live Photo", viewModel.AssetDetails.MediaType);
        Assert.Equal(1, viewModel.CatalogLoadedCount);
        Assert.Equal(1, viewModel.AssetCount);
        Assert.Equal(0, viewModel.VideoCount);
        await viewModel.ShutdownAsync();
    }

    [Fact]
    public async Task Export_of_a_Live_Photo_saves_the_photo_and_its_movie()
    {
        var id = LivePhotoFixtures.NewIdentifier();
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "20200613_IMG_2807.JPG"), id);
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "20200613_IMG_2808.MOV"), id);
        });
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        var destination = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(destination);
        try
        {
            var viewModel = new LibraryShellViewModel(confirmationService: new AlwaysConfirm(), folderPickerService: new FixedFolderPicker(destination));
            await viewModel.OpenLibraryAsync(fixture.Paths.Root);
            await viewModel.SelectAssetAsync(Assert.Single(viewModel.TimelineGroups.SelectMany(group => group.Items)));

            await viewModel.ExportSelectedAssetAsync();

            var exported = Directory.GetFiles(destination).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(["20200613_IMG_2807.JPG", "20200613_IMG_2808.MOV"], exported);
            await viewModel.ShutdownAsync();
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(destination);
        }
    }

    [Fact]
    public async Task Background_work_reads_capture_date_camera_and_orientation_of_indexed_photos()
    {
        var id = LivePhotoFixtures.NewIdentifier();
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "20200613_IMG_2807.JPG"), id, captureTime: "2020:06:13 21:07:38", orientation: 6);
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "20200613_IMG_2808.MOV"), id);
        });
        await new PearlPhotos.Storage.LivePhotoLinkStore(fixture.Paths).RequestLinkAsync();

        var processed = await new DesktopLibraryCoordinator().RunBackgroundJobsAsync(fixture.Paths);

        Assert.True(processed >= 2, $"processed {processed}");
        var asset = Assert.Single(await new PearlPhotos.Storage.LibraryCatalogService().ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery()));
        Assert.True(asset.IsLivePhoto);
        Assert.Equal(new DateTime(2020, 6, 13), asset.DisplayDateUtc.Date);
        Assert.Equal("Apple", asset.CameraMake);
        Assert.Equal(DisplayOrientation.FromExif(6), DisplayOrientation.Parse(asset.Orientation));
    }

    private sealed class FixedFolderPicker(string path) : IFolderPickerService
    {
        public string? PickFolder(string? initialPath = null, string? title = null) => path;
    }

    private sealed class AlwaysConfirm : IUserConfirmationService
    {
        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null) => true;
    }
}
