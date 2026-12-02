using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// Files whose extension contradicts their content: a JPEG or HEIC image saved as ".MOV" (some exports do this,
/// often as a copy of the photo next to it) is a photo in Pearl; a real movie stays a video. Files are only read.
/// </summary>
public sealed class ContentSniffedMediaTypeTests
{
    [Fact]
    public async Task Library_folder_types_a_mov_by_its_content_in_the_details_pass()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreateJpeg(Path.Combine(root, "IMG_0927.JPG"));
            File.Copy(Path.Combine(root, "IMG_0927.JPG"), Path.Combine(root, "IMG_0927.MOV"));
            File.Copy(HeicFixture, Path.Combine(root, "lp_image.MOV"));
            LivePhotoFixtures.CreatePlainVideo(Path.Combine(root, "Holiday.MOV"));
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_9930.MOV"), null);
            File.WriteAllText(Path.Combine(root, "Broken.MOV"), "neither an image nor a movie");
        });

        // T94: the walk opens no file, so every ".MOV" is a video until the details pass reads it. T106: IMG_0927.MOV,
        // beside a photo of its name, is taken for that photo's Live Photo movie until then (hidden).
        var walked = (await fixture.ListCatalogAsync()).ToDictionary(asset => asset.OriginalFilename, asset => asset.MediaType);
        Assert.False(walked.ContainsKey("IMG_0927.MOV"));
        Assert.Equal(MediaType.Video, (await new AssetRepository(fixture.Paths).GetByIdAsync(await fixture.AssetIdAsync("IMG_0927.MOV")))!.MediaType);
        Assert.Equal(MediaType.Video, walked["lp_image.MOV"]);

        Assert.Equal(6, await new MetadataBatchRunner(fixture.Paths).RunBatchAsync());

        var types = (await fixture.ListCatalogAsync()).ToDictionary(asset => asset.OriginalFilename, asset => asset.MediaType);
        Assert.Equal(MediaType.Photo, types["IMG_0927.JPG"]);
        Assert.Equal(MediaType.Photo, types["IMG_0927.MOV"]);
        Assert.Equal(MediaType.Photo, types["lp_image.MOV"]);
        Assert.Equal(MediaType.Video, types["Holiday.MOV"]);
        Assert.Equal(MediaType.Video, types["IMG_9930.MOV"]);
        Assert.Equal(MediaType.Video, types["Broken.MOV"]);

        // Read as photos in that same pass: no second job, and their thumbnails are made as photos.
        foreach (var (name, format) in new[] { ("IMG_0927.MOV", "JPEG"), ("lp_image.MOV", "HEIC") })
        {
            var id = await fixture.AssetIdAsync(name);
            Assert.Equal(format, (await new AssetMetadataRepository(fixture.Paths).GetByAssetIdAsync(id))!.Format);
            Assert.Equal(ThumbnailStatus.Pending, (await new ThumbnailStateStore(fixture.Paths).GetAsync(id, ThumbnailVariant.Small))!.Status);
        }

        Assert.Equal(0, await new MetadataBatchStore(fixture.Paths).CountPendingAsync());
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task Copy_import_catalogs_a_mov_by_its_content()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            TestImageFactory.CreateJpeg(Path.Combine(source, "IMG_0934.MOV"));
            LivePhotoFixtures.CreatePlainVideo(Path.Combine(source, "Holiday.MOV"));

            await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);

            var assets = await new AssetRepository(paths).ListAsync(10);
            Assert.Equal(MediaType.Photo, Assert.Single(assets, asset => asset.OriginalFilename == "IMG_0934.MOV").MediaType);
            Assert.Equal(MediaType.Video, Assert.Single(assets, asset => asset.OriginalFilename == "Holiday.MOV").MediaType);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Image_named_mov_gets_a_photo_thumbnail_metadata_and_viewer()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_2831.JPG"), null);
            File.Move(Path.Combine(root, "IMG_2831.JPG"), Path.Combine(root, "IMG_2831.MOV"));
            File.Copy(HeicFixture, Path.Combine(root, "lp_image.MOV"));
        });
        var jpegId = await fixture.AssetIdAsync("IMG_2831.MOV");
        var heicId = await fixture.AssetIdAsync("lp_image.MOV");
        await new MetadataBatchRunner(fixture.Paths).RunBatchAsync();
        var renderer = new ThumbnailRenderer();

        foreach (var (id, name, format) in new[] { (jpegId, "IMG_2831.MOV", "JPEG"), (heicId, "lp_image.MOV", "HEIC") })
        {
            var asset = (await new AssetRepository(fixture.Paths).GetByIdAsync(id))!;
            var source = Path.Combine(fixture.SourceRoot, name);
            var output = Path.Combine(fixture.Paths.Root, $"{id}.jpg");

            var thumbnail = renderer.Render(new ThumbnailRenderRequest(source, asset.MediaType, asset.Extension, ThumbnailSize.Small, output));
            Assert.Equal(ThumbnailRenderStatus.Ready, thumbnail.Status);
            Assert.True(File.Exists(output));

            var metadata = await new MagickMetadataExtractor().ExtractAsync(fixture.Paths, asset);
            Assert.True(metadata.Success);
            Assert.Equal(format, metadata.Metadata!.Format);
            Assert.Null(metadata.Metadata.DurationMs);
            Assert.True(metadata.Metadata.Width > 0);

            var viewer = await new LibraryCatalogService().GetViewerAssetAsync(fixture.Paths, id);
            Assert.Equal(ViewerMode.Photo, viewer!.ViewerMode);
            Assert.Equal(name, viewer.OriginalFilename);
        }
    }

    [Fact]
    public async Task Video_asset_that_is_an_image_is_reclassified_by_the_next_pass()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreateJpeg(Path.Combine(root, "IMG_0927.JPG"));
            File.Copy(Path.Combine(root, "IMG_0927.JPG"), Path.Combine(root, "IMG_0927.MOV"));
            LivePhotoFixtures.CreatePlainVideo(Path.Combine(root, "Holiday.MOV"));
            File.WriteAllText(Path.Combine(root, "Broken.MOV"), "neither an image nor a movie");
        });
        var imageId = await fixture.AssetIdAsync("IMG_0927.MOV");
        var brokenId = await fixture.AssetIdAsync("Broken.MOV");
        // What an earlier build left in the catalog: a video whose preview failed for this exact file.
        foreach (var id in new[] { imageId, brokenId })
        {
            await ExecuteAsync(
                fixture.Paths,
                """
                UPDATE assets SET media_type = 'Video' WHERE id = $id;
                UPDATE thumbnail_status SET small_status = 'Unsupported', small_error = 'DecoderUnavailable', small_fingerprint = 'old',
                    medium_status = 'Unsupported', medium_error = 'DecoderUnavailable', medium_fingerprint = 'old' WHERE asset_id = $id;
                UPDATE jobs SET status = 'Completed' WHERE asset_id = $id;
                """,
                id);
        }

        // The whole-library pass that runs when a library is opened and after every folder change.
        await new LivePhotoLinker().LinkAsync(fixture.Paths);

        var image = (await new AssetRepository(fixture.Paths).GetByIdAsync(imageId))!;
        Assert.Equal(MediaType.Photo, image.MediaType);
        Assert.Equal("IMG_0927.MOV", image.OriginalFilename);
        var thumbnail = (await new ThumbnailStateStore(fixture.Paths).GetAsync(imageId, ThumbnailVariant.Small))!;
        Assert.Equal(ThumbnailStatus.Pending, thumbnail.Status);
        Assert.Null(thumbnail.Fingerprint);
        Assert.Equal(1, await CountAsync(fixture.Paths, "SELECT COUNT(*) FROM jobs WHERE asset_id = $id AND job_type = 'ExtractMetadata' AND status = 'Pending';", imageId));

        // Unknown content keeps its video tile and its fallback.
        Assert.Equal(MediaType.Video, (await new AssetRepository(fixture.Paths).GetByIdAsync(brokenId))!.MediaType);
        Assert.Equal(ThumbnailStatus.Unsupported, (await new ThumbnailStateStore(fixture.Paths).GetAsync(brokenId, ThumbnailVariant.Small))!.Status);
        Assert.Equal(MediaType.Video, (await new AssetRepository(fixture.Paths).GetByIdAsync(await fixture.AssetIdAsync("Holiday.MOV")))!.MediaType);
    }

    [Fact]
    public async Task Image_named_mov_never_takes_part_in_Live_Photo_pairing()
    {
        var pairId = LivePhotoFixtures.NewIdentifier();
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            // A real Live Photo.
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_1000.JPG"), pairId);
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_1000.MOV"), pairId);
            // A photo whose ".MOV" is a byte copy of it, Apple identifier included.
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_0927.JPG"), LivePhotoFixtures.NewIdentifier());
            File.Copy(Path.Combine(root, "IMG_0927.JPG"), Path.Combine(root, "IMG_0927.MOV"));
            // The same copy under another name, carrying the real pair's identifier.
            File.Copy(Path.Combine(root, "IMG_1000.JPG"), Path.Combine(root, "IMG_1000 (1).MOV"));
        });

        var result = await new LivePhotoLinker().LinkAsync(fixture.Paths);

        Assert.Equal(1, result.PairsCompleted);
        // T106: IMG_0927.MOV was paired with IMG_0927.JPG by name in the walk; that pair is split (kept as Rejected).
        var pair = Assert.Single(await new LivePhotoRepository(fixture.Paths).ListAsync(), pair => pair.Status == LivePhotoPairingStatus.Complete);
        Assert.Equal(await fixture.AssetIdAsync("IMG_1000.JPG"), pair.StillAssetId);
        // The paired movie is hidden from the catalog lists; look it up among all asset rows.
        var assets = await new AssetRepository(fixture.Paths).ListAsync(100);
        Assert.Equal(Assert.Single(assets, asset => asset.OriginalFilename == "IMG_1000.MOV").Id, pair.MotionAssetId);
        var catalog = (await fixture.ListCatalogAsync()).ToDictionary(asset => asset.OriginalFilename);
        Assert.Equal(4, catalog.Count);
        Assert.True(catalog["IMG_1000.JPG"].IsLivePhoto);
        foreach (var name in new[] { "IMG_0927.JPG", "IMG_0927.MOV", "IMG_1000 (1).MOV" })
        {
            Assert.False(catalog[name].IsLivePhoto);
        }

        Assert.Equal(MediaType.Photo, catalog["IMG_0927.MOV"].MediaType);
        Assert.Equal(MediaType.Photo, catalog["IMG_1000 (1).MOV"].MediaType);
    }

    [Fact]
    public void Signatures_are_recognized_from_the_first_bytes()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(root);
            string Write(string name, byte[] bytes)
            {
                var path = Path.Combine(root, name);
                File.WriteAllBytes(path, bytes);
                return path;
            }

            TestImageFactory.CreateJpeg(Path.Combine(root, "jpeg.mov"));
            TestImageFactory.CreatePng(Path.Combine(root, "png.mov"), 8, 8);
            File.Copy(HeicFixture, Path.Combine(root, "heic.mov"));
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "quicktime.mov"), null);
            LivePhotoFixtures.CreatePlainVideo(Path.Combine(root, "mp4.mov"));

            Assert.Equal(SniffedContent.Jpeg, MediaContentSniffer.SniffFile(Path.Combine(root, "jpeg.mov")));
            Assert.Equal(SniffedContent.Png, MediaContentSniffer.SniffFile(Path.Combine(root, "png.mov")));
            Assert.Equal(SniffedContent.Heif, MediaContentSniffer.SniffFile(Path.Combine(root, "heic.mov")));
            Assert.Equal(SniffedContent.Movie, MediaContentSniffer.SniffFile(Path.Combine(root, "quicktime.mov")));
            Assert.Equal(SniffedContent.Movie, MediaContentSniffer.SniffFile(Path.Combine(root, "mp4.mov")));
            Assert.Equal(SniffedContent.Tiff, MediaContentSniffer.SniffFile(Write("tiff.mov", [(byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0])));
            Assert.Equal(SniffedContent.Tiff, MediaContentSniffer.SniffFile(Write("tiff-mm.mov", [(byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8])));
            Assert.Equal(SniffedContent.Webp, MediaContentSniffer.SniffFile(Write("webp.mov", "RIFF\u0010\0\0\0WEBPVP8 "u8.ToArray())));
            Assert.Equal(SniffedContent.Movie, MediaContentSniffer.SniffFile(Write("moov-first.mov", [0, 0, 0, 8, (byte)'m', (byte)'o', (byte)'o', (byte)'v'])));
            Assert.Equal(SniffedContent.Unknown, MediaContentSniffer.SniffFile(Write("garbage.mov", "neither an image nor a movie"u8.ToArray())));
            Assert.Equal(SniffedContent.Unknown, MediaContentSniffer.SniffFile(Write("empty.mov", [])));
            Assert.Equal(SniffedContent.Unknown, MediaContentSniffer.SniffFile(Path.Combine(root, "missing.mov")));

            var policy = new SupportedMediaTypePolicy();
            Assert.Equal(MediaType.Photo, policy.GetMediaType(Path.Combine(root, "jpeg.mov"), "IMG_0927.MOV"));
            Assert.Equal(MediaType.Photo, policy.GetMediaType(Path.Combine(root, "heic.mov"), "lp_image.MOV"));
            Assert.Equal(MediaType.Video, policy.GetMediaType(Path.Combine(root, "quicktime.mov"), "IMG_9930.MOV"));
            Assert.Equal(MediaType.Video, policy.GetMediaType(Path.Combine(root, "garbage.mov"), "Broken.MOV"));
            // T130: a QuickTime movie under a photo name is a video (a Live Photo's movie, "IMG_5055_01.HEIC"); an image stays a photo.
            Assert.Equal(MediaType.Video, policy.GetMediaType(Path.Combine(root, "quicktime.mov"), "IMG_0001.JPG"));
            Assert.Equal(MediaType.Video, policy.GetMediaType(Path.Combine(root, "quicktime.mov"), "IMG_5055_01.HEIC"));
            Assert.Equal(MediaType.Photo, policy.GetMediaType(Path.Combine(root, "jpeg.mov"), "IMG_0001.JPG"));
            Assert.Equal(MediaType.Photo, policy.GetMediaType(Path.Combine(root, "garbage.mov"), "IMG_0002.HEIC"));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public void Heic_named_mov_is_turned_like_the_same_file_named_heic()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(root);
            var heic = Path.Combine(root, "photo.heic");
            var mov = Path.Combine(root, "photo.MOV");
            File.Copy(HeicFixture, heic);
            File.Copy(HeicFixture, mov);
            var renderer = new ThumbnailRenderer();

            var expected = renderer.Render(new ThumbnailRenderRequest(heic, MediaType.Photo, ".heic", ThumbnailSize.Medium, Path.Combine(root, "a.jpg")));
            var actual = renderer.Render(new ThumbnailRenderRequest(mov, MediaType.Photo, ".MOV", ThumbnailSize.Medium, Path.Combine(root, "b.jpg")));

            Assert.Equal(ThumbnailRenderStatus.Ready, actual.Status);
            Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    private static string HeicFixture => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Heic", "synthetic-irot-exif6.heic");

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
