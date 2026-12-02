using System.Text;
using ImageMagick;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// T87: a large folder is read with the dates first, one bad file stops nothing, and a busy catalog never marks good
/// photos as damaged. The bad files here are real files on disk, written the way broken cameras and tools write them.
/// </summary>
[Trait("Category", "Slow")]
public sealed class ImportRobustnessTests
{
    [Fact]
    public async Task A_photo_dated_0001_01_01_keeps_no_date_and_the_others_still_get_theirs()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            // A camera whose clock was never set; with a positive zone the moment is before the first one .NET holds.
            WriteJpeg(Path.Combine(root, "a-clock-never-set.jpg"), "0001:01:01 00:00:00", "+03:00");
            WriteJpeg(Path.Combine(root, "b-no-zone.jpg"), "0001:01:01 00:00:00", offset: null);
            WriteJpeg(Path.Combine(root, "c-good.jpg"), "2020:06:13 21:07:38", "+02:00");
        });

        var read = await new MetadataBatchRunner(fixture.Paths, new MagickMetadataExtractor()).RunBatchAsync();

        Assert.Equal(3, read);
        Assert.Equal(0, await new MetadataBatchStore(fixture.Paths).CountPendingAsync());
        var catalog = await fixture.ListCatalogAsync();
        Assert.Equal(new DateTimeOffset(2020, 6, 13, 19, 7, 38, TimeSpan.Zero), catalog.Single(asset => asset.OriginalFilename == "c-good.jpg").TakenAtUtc);
        Assert.Null(catalog.Single(asset => asset.OriginalFilename == "a-clock-never-set.jpg").TakenAtUtc);
        Assert.Null(catalog.Single(asset => asset.OriginalFilename == "b-no-zone.jpg").TakenAtUtc);
    }

    [Fact]
    public async Task The_magick_reader_turns_an_impossible_date_into_no_date()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => WriteJpeg(Path.Combine(root, "clock.jpg"), "0001:01:01 00:00:00", "+14:00"));
        var asset = await new AssetRepository(fixture.Paths).GetByIdAsync(await fixture.AssetIdAsync("clock.jpg"));

        var result = await new MagickMetadataExtractor().ExtractAsync(fixture.Paths, asset!);

        Assert.True(result.Success);
        Assert.Null(result.Metadata!.TakenAtUtc);
        Assert.Equal(640, result.Metadata.Width);
    }

    [Fact]
    public async Task One_file_that_throws_in_the_reader_is_marked_failed_and_the_batch_is_written()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            WriteJpeg(Path.Combine(root, "a-throws.jpg"), "2019:01:01 10:00:00", "+00:00");
            WriteJpeg(Path.Combine(root, "b-good.jpg"), "2019:01:02 10:00:00", "+00:00");
        });
        var throwing = await fixture.AssetIdAsync("a-throws.jpg");

        var read = await new MetadataBatchRunner(fixture.Paths, new ThrowingFor(throwing)).RunBatchAsync();

        Assert.Equal(2, read);
        Assert.Equal(0, await new MetadataBatchStore(fixture.Paths).CountPendingAsync());
        Assert.Equal("Failed", await TextAsync(fixture.Paths, $"SELECT status FROM jobs WHERE asset_id = '{throwing}' AND job_type = 'ExtractMetadata';"));
        Assert.Contains("OverflowException", await TextAsync(fixture.Paths, $"SELECT last_error FROM jobs WHERE asset_id = '{throwing}' AND job_type = 'ExtractMetadata';"));
        Assert.NotNull((await fixture.ListCatalogAsync()).Single(asset => asset.OriginalFilename == "b-good.jpg").TakenAtUtc);
    }

    [Fact]
    public void ExifTool_values_no_type_can_hold_become_unknown()
    {
        var metadata = new ExifToolJsonParser().Parse(
            "asset",
            """[{ "DateTimeOriginal": "0001:01:01 00:00:00", "CreateDate": "0001:01:01 00:00:00+03:00", "Duration": 1e300 }]""");

        Assert.Null(metadata.TakenAtUtc);
        Assert.Null(metadata.DurationMs);
        Assert.Equal(1500, new ExifToolJsonParser().Parse("asset", """[{ "Duration": 1.5 }]""").DurationMs);
    }

    [Fact]
    public async Task A_maker_note_whose_offset_wraps_around_does_not_stop_the_Live_Photo_pass()
    {
        var id = LivePhotoFixtures.NewIdentifier();
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            // The identifier's offset and length add up past 2^31: checked in int, the sum wrapped and passed.
            WriteJpeg(Path.Combine(root, "IMG_0001.JPG"), "2021:01:09 14:03:12", "+02:00", makerNote: MakerNoteWithIdentifierAt(0x7FFFFFF8, 0x10));
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_0001.MOV"), LivePhotoFixtures.NewIdentifier());
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_0002.JPG"), id);
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_0002.MOV"), id);
        });

        var still = AppleLivePhotoMetadataReader.ReadStill(Path.Combine(fixture.SourceRoot, "IMG_0001.JPG"));
        var result = await new LivePhotoLinker().LinkAsync(fixture.Paths);

        Assert.Null(still.ContentIdentifier);
        Assert.Equal(1, result.StrongMatches);
        Assert.Contains((await fixture.ListCatalogAsync()), asset => asset.OriginalFilename == "IMG_0002.JPG" && asset.IsLivePhoto);
    }

    [Fact]
    public void A_heif_still_gives_the_identifier_of_its_Exif_item_and_nothing_else_is_searched()
    {
        var directory = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(directory);
        try
        {
            var real = LivePhotoFixtures.NewIdentifier();
            var decoy = LivePhotoFixtures.NewIdentifier();
            var path = Path.Combine(directory, "IMG_0003.HEIC");
            File.WriteAllBytes(path, MinimalHeif(exifNote: LivePhotoFixtures.AppleMakerNote(real), decoyBeforeExif: LivePhotoFixtures.AppleMakerNote(decoy)));

            var still = AppleLivePhotoMetadataReader.ReadStill(path);

            // Searching the raw bytes found the decoy first; the Exif item holds the real one.
            Assert.Equal(real, still.ContentIdentifier);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(directory);
        }
    }

    [Fact]
    public void A_jpeg_is_searched_only_up_to_its_image_data()
    {
        var directory = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "IMG_0004.JPG");
            LivePhotoFixtures.CreateStill(path, contentIdentifier: null);
            using (var stream = new FileStream(path, FileMode.Append))
            {
                // The same bytes after the end of the image are no MakerNote: before T87 the whole file was searched.
                stream.Write(LivePhotoFixtures.AppleMakerNote(LivePhotoFixtures.NewIdentifier()));
            }

            Assert.Null(AppleLivePhotoMetadataReader.ReadStill(path).ContentIdentifier);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(directory);
        }
    }

    [Fact]
    public async Task The_duplicate_check_and_the_Live_Photo_pass_wait_while_photos_still_wait_for_their_details()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            for (var index = 1; index <= 3; index++)
            {
                WriteJpeg(Path.Combine(root, $"photo-{index}.jpg"), $"2018:05:0{index} 12:00:00", "+00:00");
            }

            File.Copy(Path.Combine(root, "photo-1.jpg"), Path.Combine(root, "photo-1 copy.jpg"));
        });
        var links = new LivePhotoLinkStore(fixture.Paths);
        await links.RequestLinkAsync();
        var coordinator = new DesktopLibraryCoordinator();

        await coordinator.RunBackgroundJobsAsync(fixture.Paths, limit: 1, includeDuplicateHashing: true);

        Assert.Equal(3, await new MetadataBatchStore(fixture.Paths).CountPendingAsync());
        Assert.Equal(1, await links.CountPendingLinkRequestsAsync());
        Assert.Equal("0", await TextAsync(fixture.Paths, "SELECT COUNT(*) FROM asset_hashes;"));

        await coordinator.RunBackgroundJobsAsync(fixture.Paths, limit: 200, includeDuplicateHashing: true);

        Assert.Equal(0, await new MetadataBatchStore(fixture.Paths).CountPendingAsync());
        Assert.Equal(0, await links.CountPendingLinkRequestsAsync());
        // The copy and its original at least (photos of one size are candidates too).
        Assert.True(int.Parse(await TextAsync(fixture.Paths, "SELECT COUNT(*) FROM asset_hashes;"), System.Globalization.CultureInfo.InvariantCulture) >= 2);
    }

    [Fact]
    public async Task A_busy_catalog_never_calls_the_photo_damaged_the_thumbnail_waits_for_it()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => WriteJpeg(Path.Combine(root, "good.jpg"), "2020:01:01 10:00:00", "+00:00"));
        var id = await fixture.AssetIdAsync("good.jpg");
        await using var service = new ThumbnailService(fixture.Paths, options: new ThumbnailServiceOptions { EnableBacklog = false });
        await service.StartAsync();

        // Another writer holds the catalog 8 s, as on a slow disk: longer than the 5 s a write waited before T137. The
        // thumbnail's write now waits for it (a minute at most; after that it goes back to the queue, never "damaged").
        await using var holder = new SqliteConnection($"Data Source={fixture.Paths.DatabaseFile};Pooling=False");
        await holder.OpenAsync();
        await using (var begin = holder.CreateCommand())
        {
            begin.CommandText = "BEGIN IMMEDIATE;";
            await begin.ExecuteNonQueryAsync();
        }

        var request = service.RequestAsync(id, ThumbnailVariant.Small, ThumbnailPriority.Visible);
        await Task.Delay(TimeSpan.FromSeconds(8));
        await using (var rollback = holder.CreateCommand())
        {
            rollback.CommandText = "ROLLBACK;";
            await rollback.ExecuteNonQueryAsync();
        }

        var update = await request.WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(ThumbnailStatus.Completed, update.Status);
        Assert.Null(update.ErrorCategory);
        Assert.Equal("Completed", await TextAsync(fixture.Paths, $"SELECT small_status FROM thumbnail_status WHERE asset_id = '{id}';"));
        Assert.Equal("", await TextAsync(fixture.Paths, $"SELECT COALESCE(small_error, '') FROM thumbnail_status WHERE asset_id = '{id}';"));
    }

    [Fact]
    public async Task While_the_library_is_open_closing_a_connection_no_longer_folds_and_deletes_the_catalog_log()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var session = new LibrarySessionService().Begin(paths);
        try
        {
            session.KeepCatalogOpen(paths);

            // Before T87 the last connection to close copied the whole log into the catalog and deleted it, holding the
            // catalog meanwhile; on a hard disk that took longer than other writers wait.
            Assert.Equal("wal", await TextAsync(paths, "PRAGMA journal_mode;"));
            Assert.True(File.Exists(paths.DatabaseFile + "-wal"), "the held connection keeps the log");
            await ExecuteAsync(paths, "CREATE TABLE t87_probe (x INTEGER); INSERT INTO t87_probe VALUES (1);");
            Assert.True(new FileInfo(paths.DatabaseFile + "-wal").Length > 0);

            // When the library closes, the log is folded in once.
            session.CloseCleanly();
            Assert.False(File.Exists(paths.DatabaseFile + "-wal"));
            Assert.Equal("1", await TextAsync(paths, "SELECT x FROM t87_probe;"));
        }
        finally
        {
            session.CloseCleanly();
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Theory]
    [InlineData(typeof(SqliteException), true)]
    [InlineData(typeof(IOException), true)]
    [InlineData(typeof(OperationCanceledException), true)]
    [InlineData(typeof(InvalidOperationException), false)]
    public void Only_errors_that_say_nothing_about_the_file_are_tried_again(Type type, bool transient)
    {
        var exception = type == typeof(SqliteException)
            ? new SqliteException("database is locked", 5)
            : (Exception)Activator.CreateInstance(type)!;

        Assert.Equal(transient, ThumbnailService.IsTransient(exception));
    }

    [Fact]
    public async Task Thumbnails_marked_damaged_after_an_error_that_was_not_decoding_are_tried_again_when_the_library_opens()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            WriteJpeg(Path.Combine(root, "falsely-damaged.jpg"), "2020:01:01 10:00:00", "+00:00");
            WriteJpeg(Path.Combine(root, "really-damaged.jpg"), "2020:01:01 10:00:00", "+00:00");
        });
        var falsely = await fixture.AssetIdAsync("falsely-damaged.jpg");
        var really = await fixture.AssetIdAsync("really-damaged.jpg");
        foreach (var (id, fingerprint) in new[] { (falsely, "NULL"), (really, "'size-and-time'") })
        {
            await ExecuteAsync(fixture.Paths, $"INSERT OR IGNORE INTO thumbnail_status (asset_id, updated_at_utc) VALUES ('{id}', '2026-11-03T00:00:00Z');");
            await ExecuteAsync(fixture.Paths,
                $"UPDATE thumbnail_status SET small_status = 'Failed', small_error = 'DecodeFailed', small_attempts = 1, small_fingerprint = {fingerprint} WHERE asset_id = '{id}';");
        }

        await new ThumbnailStateStore(fixture.Paths).RecoverInterruptedAsync();

        Assert.Equal("Pending", await TextAsync(fixture.Paths, $"SELECT small_status FROM thumbnail_status WHERE asset_id = '{falsely}';"));
        Assert.Equal("Failed", await TextAsync(fixture.Paths, $"SELECT small_status FROM thumbnail_status WHERE asset_id = '{really}';"));
    }

    [Fact]
    public async Task A_thumbnail_cut_off_by_closing_Pearl_is_back_in_the_queue_once_the_service_is_closed()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => WriteJpeg(Path.Combine(root, "cut-off.jpg"), "2020:01:01 10:00:00", "+00:00"));
        var id = await fixture.AssetIdAsync("cut-off.jpg");
        var service = new ThumbnailService(fixture.Paths, options: new ThumbnailServiceOptions { EnableBacklog = false });
        await service.StartAsync();
        // As an attempt that was running when the window closed leaves it (T89: 8 photos "Running" after closing).
        await new ThumbnailStateStore(fixture.Paths).MarkProcessingAsync(id, ThumbnailVariant.Small, DateTimeOffset.UtcNow);

        await service.DisposeAsync();

        Assert.Equal("Pending", await TextAsync(fixture.Paths, $"SELECT small_status FROM thumbnail_status WHERE asset_id = '{id}';"));
    }

    private static void WriteJpeg(string path, string taken, string? offset, byte[]? makerNote = null)
    {
        using var image = new MagickImage(MagickColors.SteelBlue, 640, 480);
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.Make, makerNote is null ? "Canon" : "Apple");
        exif.SetValue(ExifTag.Model, makerNote is null ? "Canon EOS 80D" : "iPhone XS");
        exif.SetValue(ExifTag.DateTimeOriginal, taken);
        if (offset is not null)
        {
            exif.SetValue(ExifTag.OffsetTimeOriginal, offset);
        }

        if (makerNote is not null)
        {
            exif.SetValue(ExifTag.MakerNote, makerNote);
        }

        image.SetProfile(exif);
        image.Write(path, MagickFormat.Jpeg);
    }

    /// <summary>An Apple MakerNote with one ASCII entry (the content identifier) at the given offset and length.</summary>
    private static byte[] MakerNoteWithIdentifierAt(uint offset, uint count)
    {
        var note = new List<byte>(Encoding.ASCII.GetBytes("Apple iOS\0")) { 0, 1 };
        note.AddRange(Encoding.ASCII.GetBytes("MM"));
        note.AddRange([0, 1, 0x00, 0x11, 0, 2]);
        note.AddRange(BigEndian(count));
        note.AddRange(BigEndian(offset));
        note.AddRange(new byte[64]);
        return note.ToArray();
    }

    /// <summary>
    /// A HEIF file reduced to what finding EXIF needs: 'ftyp', a 'meta' box whose item tables name one 'Exif' item,
    /// and an 'mdat' holding a decoy MakerNote first and the Exif item after it.
    /// </summary>
    private static byte[] MinimalHeif(byte[] exifNote, byte[] decoyBeforeExif)
    {
        static byte[] Box(string type, params byte[][] body)
        {
            var content = body.SelectMany(part => part).ToArray();
            return [.. BigEndian((uint)(content.Length + 8)), .. Encoding.ASCII.GetBytes(type), .. content];
        }

        var ftyp = Box("ftyp", Encoding.ASCII.GetBytes("heic"), [0, 0, 0, 0], Encoding.ASCII.GetBytes("mif1heic"));
        var infe = Box("infe", [2, 0, 0, 0, 0, 1, 0, 0], Encoding.ASCII.GetBytes("Exif"), [0]);
        var iinf = Box("iinf", [0, 0, 0, 0, 0, 1], infe);
        var exifItem = Encoding.ASCII.GetBytes("\0\0\0\0Exif\0\0").Concat(exifNote).ToArray();
        byte[] Iloc(uint offset) => Box("iloc", [0, 0, 0, 0, 0x44, 0x00, 0, 1, 0, 1, 0, 0, 0, 1], BigEndian(offset), BigEndian((uint)exifItem.Length));
        var meta = Box("meta", [0, 0, 0, 0], iinf, Iloc(0));
        var exifOffset = (uint)(ftyp.Length + meta.Length + 8 + decoyBeforeExif.Length);
        meta = Box("meta", [0, 0, 0, 0], iinf, Iloc(exifOffset));
        var mdat = Box("mdat", decoyBeforeExif, exifItem);
        return [.. ftyp, .. meta, .. mdat];
    }

    private static byte[] BigEndian(uint value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static async Task<string> TextAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }

    private static async Task ExecuteAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Reads with the real reader, except for one asset whose reading throws as a broken value would.</summary>
    private sealed class ThrowingFor(string assetId) : IMetadataExtractor
    {
        private readonly MagickMetadataExtractor inner = new();

        public Task<MetadataExtractionResult> ExtractAsync(LibraryPaths paths, Asset asset, CancellationToken cancellationToken = default)
            => asset.Id == assetId ? throw new OverflowException("Arithmetic operation resulted in an overflow.") : inner.ExtractAsync(paths, asset, cancellationToken);
    }
}
