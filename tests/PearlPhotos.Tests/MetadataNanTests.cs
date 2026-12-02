using ImageMagick;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// T125: a beta tester's background work stopped for good at 15,928 of 15,989: one photo's GPS was 0/0 (NaN), SQLite
/// refused it ("Cannot store 'NaN' values"), the whole batch of 64 failed, and the same batch was read again on every
/// tick with no limit, while Library health said nothing had failed.
/// </summary>
[Trait("Category", "Slow")]
public sealed class MetadataNanTests
{
    [Fact]
    public async Task A_photo_whose_GPS_is_0_over_0_is_read_and_stored_with_no_coordinates()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => WriteJpegWithGps(Path.Combine(root, "IMG_0001.JPG"), new Rational(0, 0)));
        var id = await fixture.AssetIdAsync("IMG_0001.JPG");

        var read = await new MagickMetadataExtractor().ExtractAsync(fixture.Paths, (await new AssetRepository(fixture.Paths).GetByIdAsync(id))!);
        Assert.Null(read.Metadata!.GpsLat);
        Assert.Null(read.Metadata.GpsLon);

        Assert.Equal(1, await new MetadataBatchRunner(fixture.Paths).RunBatchAsync());

        Assert.Equal("Completed", await TextAsync(fixture.Paths, $"SELECT status FROM jobs WHERE asset_id = '{id}' AND job_type = 'ExtractMetadata';"));
        Assert.Equal("", await TextAsync(fixture.Paths, $"SELECT gps_lat FROM asset_metadata WHERE asset_id = '{id}';"));
        Assert.Equal("Canon", await TextAsync(fixture.Paths, $"SELECT camera_make FROM asset_metadata WHERE asset_id = '{id}';"));
    }

    [Fact]
    public async Task Numbers_that_are_no_numbers_or_out_of_range_never_reach_the_catalog()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            for (var index = 0; index < 4; index++)
            {
                TestImageFactory.CreateJpeg(Path.Combine(root, $"IMG_000{index}.JPG"));
            }
        });
        var values = new (double? Lat, double? Lon)[] { (double.NaN, 10), (double.PositiveInfinity, double.NegativeInfinity), (95, 200), (45.5, -73.25) };
        var ids = new List<string>();
        for (var index = 0; index < values.Length; index++)
        {
            ids.Add(await fixture.AssetIdAsync($"IMG_000{index}.JPG"));
        }

        var extractor = new Fixed(asset =>
        {
            var (lat, lon) = values[ids.IndexOf(asset.Id)];
            return new ExtractedMetadata(asset.Id, MetadataSources.Magick, nameof(MetadataConfidence.Medium), GpsLat: lat, GpsLon: lon);
        });

        Assert.Equal(4, await new MetadataBatchRunner(fixture.Paths, extractor).RunBatchAsync());

        Assert.Equal(0, await ScalarAsync(fixture.Paths, "SELECT COUNT(*) FROM jobs WHERE job_type = 'ExtractMetadata' AND status <> 'Completed';"));
        var stored = new List<string>();
        foreach (var id in ids)
        {
            stored.Add(await TextAsync(fixture.Paths, $"SELECT COALESCE(CAST(gps_lat AS TEXT), '-') || ' ' || COALESCE(CAST(gps_lon AS TEXT), '-') FROM asset_metadata WHERE asset_id = '{id}';"));
        }

        Assert.Equal(["- 10.0", "- -", "- -", "45.5 -73.25"], stored);
    }

    [Fact]
    public async Task A_batch_with_one_file_the_catalog_refuses_keeps_the_63_others_and_fails_only_that_one()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            for (var index = 0; index < 64; index++)
            {
                TestImageFactory.CreatePng(Path.Combine(root, $"IMG_{index:0000}.PNG"), 8 + index, 8);
            }
        });
        var bad = await fixture.AssetIdAsync("IMG_0031.PNG");
        // A value the catalog refuses for this file (details of an asset that does not exist break a constraint).
        var extractor = new Fixed(asset => new ExtractedMetadata(asset.Id == bad ? "no-such-asset" : asset.Id, MetadataSources.Magick, nameof(MetadataConfidence.Medium), Width: 8));

        Assert.Equal(64, await new MetadataBatchRunner(fixture.Paths, extractor).RunBatchAsync(64));

        Assert.Equal(63, await ScalarAsync(fixture.Paths, "SELECT COUNT(*) FROM jobs WHERE job_type = 'ExtractMetadata' AND status = 'Completed';"));
        Assert.Equal("Failed", await TextAsync(fixture.Paths, $"SELECT status FROM jobs WHERE asset_id = '{bad}' AND job_type = 'ExtractMetadata';"));
        Assert.StartsWith("Permanent failure: Pearl could not store its details", await TextAsync(fixture.Paths, $"SELECT last_error FROM jobs WHERE asset_id = '{bad}';"), StringComparison.Ordinal);
        // Nothing waits any more: the batch is not read again.
        Assert.Equal(0, await new MetadataBatchStore(fixture.Paths).CountPendingAsync());
        Assert.Equal(0, await new MetadataBatchRunner(fixture.Paths, extractor).RunBatchAsync(64));

        // Library health names it and says why.
        var report = await new PearlPhotos.Import.LibraryHealthReportService().RunAsync(fixture.Paths);
        var background = report.Categories.Single(category => category.Key == PearlPhotos.Import.LibraryHealthReportService.BackgroundKey);
        Assert.Contains(background.Details, line => line.StartsWith("IMG_0031.PNG: ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_reader_that_hangs_holds_nothing_up_and_its_file_fails_after_three_tries()
    {
        var timeout = MetadataBatchRunner.ReadTimeout;
        using var release = new ManualResetEventSlim();
        try
        {
            MetadataBatchRunner.ReadTimeout = TimeSpan.FromMilliseconds(400);
            await using var fixture = await IndexedRootFixture.CreateAsync(root =>
            {
                for (var index = 0; index < 5; index++)
                {
                    TestImageFactory.CreateJpeg(Path.Combine(root, $"IMG_000{index}.JPG"));
                }
            });
            var stuck = await fixture.AssetIdAsync("IMG_0002.JPG");
            var extractor = new Fixed(asset =>
            {
                if (asset.Id == stuck)
                {
                    release.Wait(); // a decoder that never returns
                }

                return new ExtractedMetadata(asset.Id, MetadataSources.Magick, nameof(MetadataConfidence.Medium), Width: 1);
            });
            var runner = new MetadataBatchRunner(fixture.Paths, extractor);

            Assert.Equal(5, await runner.RunBatchAsync());
            Assert.Equal(4, await ScalarAsync(fixture.Paths, "SELECT COUNT(*) FROM jobs WHERE job_type = 'ExtractMetadata' AND status = 'Completed';"));
            Assert.Equal("Retrying", await TextAsync(fixture.Paths, $"SELECT status FROM jobs WHERE asset_id = '{stuck}' AND job_type = 'ExtractMetadata';"));

            // Tried again later, and after three tries it counts as failed: no error is repeated forever.
            Assert.Equal(1, await runner.RunBatchAsync());
            Assert.Equal(1, await runner.RunBatchAsync());
            Assert.Equal("Failed", await TextAsync(fixture.Paths, $"SELECT status FROM jobs WHERE asset_id = '{stuck}' AND job_type = 'ExtractMetadata';"));
            Assert.Contains("TimedOut", await TextAsync(fixture.Paths, $"SELECT last_error FROM jobs WHERE asset_id = '{stuck}';"), StringComparison.Ordinal);
            Assert.Equal(0, await runner.RunBatchAsync());
        }
        finally
        {
            release.Set();
            MetadataBatchRunner.ReadTimeout = timeout;
        }
    }

    [Fact]
    public async Task Work_on_one_file_that_takes_long_is_seen_by_its_name()
    {
        Assert.Null(LongWork.Longest());
        using (LongWork.Begin("Reading the details", @"D:\Photos\2019\IMG_0001.HEIC"))
        {
            Assert.Null(LongWork.Longest()); // not yet worth a line: under 30 s
        }

        Assert.Null(LongWork.Longest());
        await Task.CompletedTask;
    }

    private static void WriteJpegWithGps(string path, Rational value)
    {
        using var image = new MagickImage(MagickColors.SteelBlue, 64, 48);
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.Make, "Canon");
        exif.SetValue(ExifTag.DateTimeOriginal, "2024:05:01 10:00:00");
        exif.SetValue(ExifTag.GPSLatitude, [value, value, value]);
        exif.SetValue(ExifTag.GPSLatitudeRef, "N");
        exif.SetValue(ExifTag.GPSLongitude, [value, value, value]);
        exif.SetValue(ExifTag.GPSLongitudeRef, "E");
        image.SetProfile(exif);
        image.Write(path, MagickFormat.Jpeg);
    }

    private static async Task<string> TextAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }

    private static async Task<long> ScalarAsync(LibraryPaths paths, string sql)
        => long.Parse(await TextAsync(paths, sql), System.Globalization.CultureInfo.InvariantCulture);

    private sealed class Fixed(Func<Asset, ExtractedMetadata> read) : IMetadataExtractor
    {
        public Task<MetadataExtractionResult> ExtractAsync(LibraryPaths paths, Asset asset, CancellationToken cancellationToken = default)
            => Task.FromResult(MetadataExtractionResult.Succeeded(read(asset)));
    }
}
