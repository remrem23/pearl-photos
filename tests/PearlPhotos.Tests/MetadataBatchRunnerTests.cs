using ImageMagick;
using PearlPhotos.Core;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>The fast photo-details pass for folders indexed in place.</summary>
public sealed class MetadataBatchRunnerTests
{
    [Fact]
    public async Task Indexed_photos_and_movies_get_capture_date_camera_and_orientation_in_batches()
    {
        var id = LivePhotoFixtures.NewIdentifier();
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            for (var index = 0; index < 12; index++)
            {
                LivePhotoFixtures.CreateStill(Path.Combine(root, $"IMG_{1000 + index}.JPG"), null, captureTime: $"2020:06:{10 + index:00} 09:30:00", orientation: 6);
            }

            LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_2808.MOV"), id);
        });
        var store = new MetadataBatchStore(fixture.Paths);
        Assert.Equal(13, await store.CountPendingAsync());
        var runner = new MetadataBatchRunner(fixture.Paths);

        var first = await runner.RunBatchAsync(8);
        var second = await runner.RunBatchAsync(8);
        var third = await runner.RunBatchAsync(8);

        Assert.Equal((8, 5, 0), (first, second, third));
        Assert.Equal(0, await store.CountPendingAsync());
        var assets = await new LibraryCatalogService().ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery(Limit: 100));
        var photo = assets.Single(asset => asset.OriginalFilename == "IMG_1000.JPG");
        Assert.Equal(new DateTime(2020, 6, 10), photo.DisplayDateUtc.Date);
        Assert.Equal("Apple", photo.CameraMake);
        Assert.Equal("iPhone XS", photo.CameraModel);
        Assert.Equal(DisplayOrientation.FromExif(6), DisplayOrientation.Parse(photo.Orientation));
        Assert.Equal((640, 480), (photo.Width, photo.Height));
        var movie = assets.Single(asset => asset.OriginalFilename == "IMG_2808.MOV");
        Assert.NotNull(movie.TakenAtUtc);
        Assert.InRange(movie.DurationMs ?? 0, 1500, 2500);
        Assert.All(await new JobRepository(fixture.Paths).ListRecentAsync(100), job =>
        {
            if (job.JobType == JobTypes.ExtractMetadata)
            {
                Assert.Equal(JobStatus.Completed, job.Status);
            }
        });
    }

    [Trait("Category", "Slow")]
    [Theory]
    [InlineData("+02:00", "2024-05-06T05:08:09Z")]
    [InlineData("-05:00", "2024-05-06T12:08:09Z")]
    [InlineData("+05:30", "2024-05-06T01:38:09Z")]
    public async Task Capture_time_offset_is_applied_in_both_directions(string offset, string expectedUtc)
    {
        // A positive offset ("+02:00") used to be dropped, so the photo got the computer's own time zone instead.
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            using var image = new MagickImage(MagickColors.SteelBlue, 16, 16);
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.DateTimeOriginal, "2024:05:06 07:08:09");
            exif.SetValue(ExifTag.OffsetTimeOriginal, offset);
            image.SetProfile(exif);
            image.Write(Path.Combine(root, "offset.jpg"), MagickFormat.Jpeg);
        });

        await new MetadataBatchRunner(fixture.Paths).RunBatchAsync();

        var photo = Assert.Single(await fixture.ListCatalogAsync());
        Assert.Equal(DateTimeOffset.Parse(expectedUtc), photo.TakenAtUtc);
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task Unreadable_file_fails_its_job_without_stopping_the_batch()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "good.jpg"), null);
            File.WriteAllBytes(Path.Combine(root, "broken.jpg"), [0xFF, 0xD8, 0x00, 0x01]);
        });

        var handled = await new MetadataBatchRunner(fixture.Paths).RunBatchAsync();

        Assert.Equal(2, handled);
        Assert.Equal(0, await new MetadataBatchStore(fixture.Paths).CountPendingAsync());
        var good = (await new LibraryCatalogService().ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery())).Single(asset => asset.OriginalFilename == "good.jpg");
        Assert.Equal("Apple", good.CameraMake);
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task Photo_details_are_read_from_the_header_without_decoding_pixels()
    {
        // A large photo: reading its details must not cost a full decode.
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            using var image = new MagickImage(MagickColors.SteelBlue, 6000, 4000);
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.DateTimeOriginal, "2019:08:01 12:00:00");
            exif.SetValue(ExifTag.Make, "Apple");
            image.SetProfile(exif);
            image.Write(Path.Combine(root, "large.jpg"), MagickFormat.Jpeg);
        });
        var clock = System.Diagnostics.Stopwatch.StartNew();

        await new MetadataBatchRunner(fixture.Paths).RunBatchAsync();

        clock.Stop();
        var asset = Assert.Single(await new LibraryCatalogService().ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery()));
        Assert.Equal((6000, 4000), (asset.Width, asset.Height));
        Assert.Equal(2019, asset.TakenAtUtc?.Year);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"took {clock.Elapsed.TotalMilliseconds:0} ms");
    }
}
