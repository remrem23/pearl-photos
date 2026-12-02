using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T106 (PM decision): a photo and a short movie of the same name in one folder are a Live Photo from the moment the folder
/// is added; the Live Photo pass, which runs once every photo's details are read, confirms the pair by the Apple identifier
/// or splits it. In T89 the owner saw two-second movies as tiles of their own for 33 minutes.
/// </summary>
public sealed class LivePhotoByNameTests
{
    [Fact]
    public async Task A_photo_and_a_short_movie_of_its_name_are_one_tile_as_soon_as_the_folder_is_added()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            var id = LivePhotoFixtures.NewIdentifier();
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_0001.HEIC"), id);
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_0001.MOV"), id);
            // A movie larger than a Live Photo's, beside a photo of its name: a video of its own.
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_0002.JPG"), null);
            using (var big = File.Create(Path.Combine(root, "IMG_0002.MOV")))
            {
                big.SetLength(LibraryRootIndexStore.ProvisionalLivePhotoMovieMaxBytes + 1);
            }

            // A movie with no photo of its name, and a photo of the same name in another folder.
            LivePhotoFixtures.CreatePlainVideo(Path.Combine(root, "IMG_0003.MOV"));
            Directory.CreateDirectory(Path.Combine(root, "Other"));
            LivePhotoFixtures.CreateStill(Path.Combine(root, "Other", "IMG_0003.JPG"), null);
        });

        var tiles = await fixture.ListCatalogAsync();

        Assert.Equal(["IMG_0001.HEIC", "IMG_0002.JPG", "IMG_0002.MOV", "IMG_0003.JPG", "IMG_0003.MOV"], tiles.Select(tile => tile.OriginalFilename).Order(StringComparer.Ordinal));
        Assert.True(tiles.Single(tile => tile.OriginalFilename == "IMG_0001.HEIC").IsLivePhoto);
        var pair = Assert.Single(await new LivePhotoRepository(fixture.Paths).ListAsync());
        Assert.Equal((LivePhotoPairingStatus.Complete, LivePhotoPairingMethod.FilenameOnly), (pair.Status, pair.PairingMethod));
        Assert.Equal(await fixture.AssetIdAsync("IMG_0001.MOV"), pair.MotionAssetId);
    }

    [Fact]
    public async Task The_Live_Photo_pass_confirms_a_pair_made_by_name_and_nothing_on_screen_changes()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            var id = LivePhotoFixtures.NewIdentifier();
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_0001.HEIC"), id);
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_0001.MOV"), id);
        });
        var before = await fixture.ListCatalogAsync();

        var result = await new LivePhotoLinker().LinkAsync(fixture.Paths);

        var pair = Assert.Single(await new LivePhotoRepository(fixture.Paths).ListAsync());
        Assert.Equal((LivePhotoPairingStatus.Complete, LivePhotoPairingMethod.ContentIdentifier), (pair.Status, pair.PairingMethod));
        Assert.Equal(0, result.PairsDemoted);
        Assert.Equal(before.Select(tile => tile.AssetId), (await fixture.ListCatalogAsync()).Select(tile => tile.AssetId));
    }

    [Theory]
    [InlineData("conflicting identifiers")]
    [InlineData("a plain video")]
    public async Task The_Live_Photo_pass_splits_a_pair_made_by_name_that_is_no_Live_Photo_and_the_movie_shows_again(string movie)
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_0001.JPG"), LivePhotoFixtures.NewIdentifier());
            if (movie == "a plain video")
            {
                LivePhotoFixtures.CreatePlainVideo(Path.Combine(root, "IMG_0001.MOV"));
            }
            else
            {
                LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_0001.MOV"), LivePhotoFixtures.NewIdentifier());
            }
        });
        Assert.Single(await fixture.ListCatalogAsync());

        var result = await new LivePhotoLinker().LinkAsync(fixture.Paths);

        Assert.Equal(1, result.PairsDemoted);
        Assert.Equal(LivePhotoPairingStatus.Rejected, Assert.Single(await new LivePhotoRepository(fixture.Paths).ListAsync()).Status);
        var tiles = await fixture.ListCatalogAsync();
        Assert.Equal(2, tiles.Count);
        Assert.All(tiles, tile => Assert.False(tile.IsLivePhoto));

        // A later walk of the folder (nothing new in it) does not pair them again.
        await fixture.ReconcileAsync();
        Assert.Equal(2, (await fixture.ListCatalogAsync()).Count);
    }
}
