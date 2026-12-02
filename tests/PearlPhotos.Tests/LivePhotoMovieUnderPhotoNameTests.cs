using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// T130 (a beta tester's library: 1 912 of 20 311 previews failed): some transfer programs save a Live Photo's movie
/// under a photo name, "IMG_5055_01.HEIC" next to "IMG_5055.HEIC" (a QuickTime movie: ftyp "qt  ", the Apple content
/// identifier). Pearl types it by its content: a video, paired with its photo by the identifier, so it hides behind the
/// photo. Libraries that cataloged such movies as photos are put right by themselves. Files are only read.
/// </summary>
public sealed class LivePhotoMovieUnderPhotoNameTests
{
    [Trait("Category", "Slow")]
    [Theory]
    [InlineData("IMG_5055_01.HEIC")]
    [InlineData("IMG_5055_01.JPG")]
    public async Task A_movie_named_as_a_photo_becomes_the_video_of_its_Live_Photo(string movieName)
    {
        var identifier = LivePhotoFixtures.NewIdentifier();
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_5055.JPG"), identifier);
            LivePhotoFixtures.CreateMotion(Path.Combine(root, movieName), identifier);
            TestImageFactory.CreateJpeg(Path.Combine(root, "IMG_5056.JPG"));
        });
        var movieId = await fixture.AssetIdAsync(movieName);

        await new MetadataBatchRunner(fixture.Paths).RunBatchAsync();
        await new LivePhotoLinker().LinkAsync(fixture.Paths);

        var movie = (await new AssetRepository(fixture.Paths).GetByIdAsync(movieId))!;
        Assert.Equal(MediaType.Video, movie.MediaType);
        Assert.Equal(movieName, movie.OriginalFilename);
        Assert.InRange(movie.DurationMs!.Value, 1_000, 3_000);
        var pair = Assert.Single(await new LivePhotoRepository(fixture.Paths).ListAsync(), pair => pair.Status == LivePhotoPairingStatus.Complete);
        Assert.Equal(await fixture.AssetIdAsync("IMG_5055.JPG"), pair.StillAssetId);
        Assert.Equal(movieId, pair.MotionAssetId);

        // The movie hides behind its photo; the other photo is untouched.
        var catalog = (await fixture.ListCatalogAsync()).ToDictionary(asset => asset.OriginalFilename);
        Assert.Equal(["IMG_5055.JPG", "IMG_5056.JPG"], catalog.Keys.Order(StringComparer.Ordinal));
        Assert.True(catalog["IMG_5055.JPG"].IsLivePhoto);
        Assert.Equal(MediaType.Photo, catalog["IMG_5056.JPG"].MediaType);
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task A_library_that_cataloged_such_movies_as_photos_puts_them_right_by_itself()
    {
        var identifier = LivePhotoFixtures.NewIdentifier();
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_5055.JPG"), identifier);
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_5055_01.HEIC"), identifier);
            File.WriteAllBytes(Path.Combine(root, "IMG_7000.HEIC"), [0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'h', (byte)'e', (byte)'i', (byte)'c', 1, 2]);
        });
        var movieId = await fixture.AssetIdAsync("IMG_5055_01.HEIC");
        var damagedId = await fixture.AssetIdAsync("IMG_7000.HEIC");
        // What Beta 3 left: both read as photos, both previews failed ("not a photo Pearl shows"), details done.
        foreach (var id in new[] { movieId, damagedId })
        {
            await ExecuteAsync(
                fixture.Paths,
                """
                UPDATE assets SET media_type = 'Photo' WHERE id = $id;
                UPDATE thumbnail_status SET small_status = 'Failed', small_error = 'DecodeFailed', small_fingerprint = 'old',
                    medium_status = 'Failed', medium_error = 'DecodeFailed', medium_fingerprint = 'old' WHERE asset_id = $id;
                UPDATE jobs SET status = 'Completed' WHERE asset_id = $id;
                """,
                id);
        }

        // The whole-library pass that runs when a library is opened (after the update) and after every folder change.
        var first = await new LivePhotoLinker().LinkAsync(fixture.Paths);

        Assert.Equal(1, first.MediaTypesCorrected);
        Assert.Equal(MediaType.Video, (await new AssetRepository(fixture.Paths).GetByIdAsync(movieId))!.MediaType);
        var thumbnail = (await new ThumbnailStateStore(fixture.Paths).GetAsync(movieId, ThumbnailVariant.Small))!;
        Assert.Equal(ThumbnailStatus.Pending, thumbnail.Status);
        Assert.Equal(1, await CountAsync(fixture.Paths, "SELECT COUNT(*) FROM jobs WHERE asset_id = $id AND job_type = 'ExtractMetadata' AND status = 'Pending';", movieId));

        // Its details are read again (as a movie's), and the pass pairs it with its photo by the Apple identifier.
        await new MetadataBatchRunner(fixture.Paths).RunBatchAsync();
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        var pair = Assert.Single(await new LivePhotoRepository(fixture.Paths).ListAsync(), pair => pair.Status == LivePhotoPairingStatus.Complete);
        Assert.Equal(movieId, pair.MotionAssetId);

        // A damaged photo stays a photo with its failure: only a movie inside changes the type.
        Assert.Equal(MediaType.Photo, (await new AssetRepository(fixture.Paths).GetByIdAsync(damagedId))!.MediaType);
        Assert.Equal(ThumbnailStatus.Failed, (await new ThumbnailStateStore(fixture.Paths).GetAsync(damagedId, ThumbnailVariant.Small))!.Status);
        Assert.Equal(0, (await new LivePhotoLinker().LinkAsync(fixture.Paths)).MediaTypesCorrected);
    }

    [Fact]
    public async Task Copy_import_catalogs_a_movie_named_as_a_photo_as_a_video()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var identifier = LivePhotoFixtures.NewIdentifier();
            LivePhotoFixtures.CreateStill(Path.Combine(source, "IMG_5055.JPG"), identifier);
            LivePhotoFixtures.CreateMotion(Path.Combine(source, "IMG_5055_01.HEIC"), identifier);

            await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);

            var assets = await new AssetRepository(paths).ListAsync(10);
            Assert.Equal(MediaType.Video, Assert.Single(assets, asset => asset.OriginalFilename == "IMG_5055_01.HEIC").MediaType);
            Assert.Equal(MediaType.Photo, Assert.Single(assets, asset => asset.OriginalFilename == "IMG_5055.JPG").MediaType);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public void A_movie_named_as_a_photo_gets_a_video_thumbnail()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var source = Path.Combine(folder, "IMG_5055_01.HEIC");
            LivePhotoFixtures.CreateMotion(source, LivePhotoFixtures.NewIdentifier());
            var output = Path.Combine(folder, "thumb.jpg");
            var renderer = new ThumbnailRenderer();
            if (!renderer.CanRenderVideo)
            {
                return; // no Media Foundation on this machine
            }

            var result = renderer.Render(new ThumbnailRenderRequest(source, MediaType.Video, ".HEIC", ThumbnailSize.Small, output));

            Assert.Equal(ThumbnailRenderStatus.Ready, result.Status);
            Assert.True(File.Exists(output));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    private static async Task ExecuteAsync(LibraryPaths paths, string sql, string id)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> CountAsync(LibraryPaths paths, string sql, string id)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$id", id);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }
}
