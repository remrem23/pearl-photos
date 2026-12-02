using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using ImageMagick;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using Xunit.Abstractions;

namespace PearlPhotos.Tests;

/// <summary>
/// T200 (D54): the points of the map of Places. Places read from iPhone and Android videos (QuickTime ISO 6709, ©xyz,
/// 3GPP loci) and HEIC; the map's points with what is left out and bad coordinates; the photos of a place by ids or a
/// rectangle; a version that moves only when the map's data change; 100,000 points in under 300 ms.
/// </summary>
public sealed class PhotoPlacesT200Tests(ITestOutputHelper output)
{
    // Reading places --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("+48.8566+002.3522/", 48.8566, 2.3522)]
    [InlineData("-33.8688+151.2093+012.345/", -33.8688, 151.2093)]
    [InlineData("+40.7128-074.0060/", 40.7128, -74.0060)]
    [InlineData("+4851.396+00221.132/", 48.8566, 2.3522)]
    [InlineData("+485123.76+0022107.92/", 48.8566, 2.3522)]
    public void ISO_6709_in_its_three_forms(string text, double latitude, double longitude)
    {
        Assert.True(Iso6709.TryParse(text, out var lat, out var lon));
        Assert.Equal(latitude, lat, 4);
        Assert.Equal(longitude, lon, 4);
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("+95.0000+010.0000/")]
    [InlineData("+45.0000+190.0000/")]
    public void Not_a_place_is_no_place(string text) => Assert.False(Iso6709.TryParse(text, out _, out _));

    private static byte[] Atom(string type, params byte[][] body)
    {
        var length = 8 + body.Sum(part => part.Length);
        var atom = new byte[length];
        BinaryPrimitives.WriteUInt32BigEndian(atom, (uint)length);
        Encoding.Latin1.GetBytes(type, 0, 4, atom, 4);
        var position = 8;
        foreach (var part in body)
        {
            part.CopyTo(atom, position);
            position += part.Length;
        }

        return atom;
    }

    private static byte[] U32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    /// <summary>An iPhone's 'meta' (keys and ilst): com.apple.quicktime.location.ISO6709 = text.</summary>
    private static byte[] AppleLocationMeta(string iso6709)
    {
        var key = Encoding.UTF8.GetBytes("com.apple.quicktime.location.ISO6709");
        var keys = Atom("keys", U32(0), U32(1), Atom("mdta", key));
        var data = Atom("data", U32(1), U32(0), Encoding.UTF8.GetBytes(iso6709));
        var item = new byte[8 + data.Length];
        BinaryPrimitives.WriteUInt32BigEndian(item, (uint)item.Length);
        BinaryPrimitives.WriteUInt32BigEndian(item.AsSpan(4), 1);
        data.CopyTo(item, 8);
        return Atom("meta", Atom("hdlr", new byte[25]), keys, Atom("ilst", item));
    }

    [Fact]
    public void An_iPhone_video_an_Android_video_and_a_3GPP_one_say_where_they_were_taken()
    {
        var iphone = AppleLivePhotoMetadataReader.ReadMotion(AppleLocationMeta("+35.6762+139.6503+040.123/"));
        Assert.Equal((35.6762, 139.6503), (iphone.Latitude!.Value, iphone.Longitude!.Value));

        // Android: '©xyz' in the user data: a 16-bit length, a language, the text.
        var text = Encoding.ASCII.GetBytes("-22.9068-043.1729/");
        var xyz = new byte[4 + text.Length];
        BinaryPrimitives.WriteUInt16BigEndian(xyz, (ushort)text.Length);
        BinaryPrimitives.WriteUInt16BigEndian(xyz.AsSpan(2), 0x15C7);
        text.CopyTo(xyz, 4);
        var android = AppleLivePhotoMetadataReader.ReadMotion(Atom("udta", Atom("\u00A9xyz", xyz)));
        Assert.Equal((-22.9068, -43.1729), (android.Latitude!.Value, android.Longitude!.Value));

        // 3GPP 'loci': version/flags, language, name "\0", role, longitude, latitude, altitude (16.16).
        var loci = new byte[4 + 2 + 1 + 1 + 12];
        BinaryPrimitives.WriteInt32BigEndian(loci.AsSpan(8), (int)Math.Round(18.4241 * 65536));
        BinaryPrimitives.WriteInt32BigEndian(loci.AsSpan(12), (int)Math.Round(-33.9249 * 65536));
        var camera = AppleLivePhotoMetadataReader.ReadMotion(Atom("udta", Atom("loci", loci)));
        Assert.Equal(-33.9249, camera.Latitude!.Value, 4);
        Assert.Equal(18.4241, camera.Longitude!.Value, 4);

        Assert.Null(AppleLivePhotoMetadataReader.ReadMotion(Atom("udta", Atom("free", new byte[4]))).Latitude);
    }

    /// <summary>
    /// A HEIC with these EXIF tags: the fixture's own EXIF item is replaced (the new block is appended in a box of its own
    /// and iloc points to it). Neither ImageMagick here nor Windows' encoder writes a HEIC's GPS, an iPhone does.
    /// </summary>
    internal static byte[] HeicWithExif(byte[] heic, IExifProfile exif)
    {
        var tiff = exif.ToByteArray() ?? throw new InvalidOperationException("No EXIF.");
        // ImageMagick's block starts "Exif\0\0"; a HEIF Exif item starts with the offset to the TIFF header.
        var prefix = tiff.AsSpan().StartsWith("Exif\0\0"u8) ? 6u : 0u;
        var item = new byte[4 + tiff.Length];
        BinaryPrimitives.WriteUInt32BigEndian(item, prefix);
        tiff.CopyTo(item, 4);

        var file = heic.ToList();
        var payloadOffset = heic.Length + 8;
        file.AddRange(Atom("mdat", item));
        var bytes = file.ToArray();

        // meta (full box) → iinf for the Exif item's id, iloc (version 0, 4-byte offsets and lengths) for its extent.
        var meta = Find(bytes, 0, bytes.Length, "meta") ?? throw new InvalidDataException("No meta.");
        int? exifId = null;
        var iinf = Find(bytes, meta.Body + 4, meta.End, "iinf")!.Value;
        var entries = bytes[iinf.Body] == 0 ? BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(iinf.Body + 4)) : (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(iinf.Body + 4));
        var entry = iinf.Body + (bytes[iinf.Body] == 0 ? 6 : 8);
        for (var index = 0; index < entries; index++)
        {
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(entry));
            var version = bytes[entry + 8];
            var id = version == 2 ? BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(entry + 12)) : (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(entry + 12));
            var typeAt = entry + 12 + (version == 2 ? 2 : 4) + 2;
            if (Encoding.ASCII.GetString(bytes, typeAt, 4) == "Exif")
            {
                exifId = id;
            }

            entry += size;
        }

        var iloc = Find(bytes, meta.Body + 4, meta.End, "iloc")!.Value;
        if (bytes[iloc.Body] != 0 || bytes[iloc.Body + 4] != 0x44 || (bytes[iloc.Body + 5] >> 4) != 4)
        {
            throw new InvalidDataException("This iloc layout isn't the one the helper knows.");
        }

        var count = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(iloc.Body + 6));
        var at = iloc.Body + 8;
        for (var index = 0; index < count; index++)
        {
            var id = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(at));
            var extents = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(at + 8));
            if (id == exifId)
            {
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at + 4), 0);
                BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(at + 8), 1);
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at + 10), (uint)payloadOffset);
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at + 14), (uint)item.Length);
                return bytes;
            }

            at += 10 + extents * 8;
        }

        throw new InvalidDataException("No Exif item.");
    }

    private static (int Body, int End)? Find(byte[] data, int start, int end, string type)
    {
        var position = start;
        while (position + 8 <= end)
        {
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position));
            if (size < 8)
            {
                return null;
            }

            if (Encoding.ASCII.GetString(data, position + 4, 4) == type)
            {
                return (position + 8, position + size);
            }

            position += size;
        }

        return null;
    }

    private static ExifProfile GpsExif(double latitude, double longitude)
    {
        static Rational[] Dms(double value)
        {
            var v = Math.Abs(value);
            var d = Math.Floor(v);
            var m = Math.Floor((v - d) * 60);
            return [new Rational((uint)d, 1), new Rational((uint)m, 1), new Rational((uint)Math.Round(((v - d) * 60 - m) * 60 * 100), 100)];
        }

        var exif = new ExifProfile();
        exif.SetValue(ExifTag.Make, "Apple");
        exif.SetValue(ExifTag.Model, "iPhone 15 Pro");
        exif.SetValue(ExifTag.GPSLatitudeRef, latitude < 0 ? "S" : "N");
        exif.SetValue(ExifTag.GPSLatitude, Dms(latitude));
        exif.SetValue(ExifTag.GPSLongitudeRef, longitude < 0 ? "W" : "E");
        exif.SetValue(ExifTag.GPSLongitude, Dms(longitude));
        return exif;
    }

    [Fact]
    public async Task An_iPhone_HEIC_s_place_is_read_from_its_EXIF()
    {
        var fixtureFile = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Heic", "synthetic-irot-exif6.heic");
        var heic = HeicWithExif(await File.ReadAllBytesAsync(fixtureFile), GpsExif(-33.8688, 151.2093));
        await using var fixture = await IndexedRootFixture.CreateAsync(root => File.WriteAllBytes(Path.Combine(root, "IMG_0001.HEIC"), heic));
        var id = await fixture.AssetIdAsync("IMG_0001.HEIC");
        var read = await new MagickMetadataExtractor().ExtractAsync(fixture.Paths, (await new AssetRepository(fixture.Paths).GetByIdAsync(id))!);
        Assert.Equal("Apple", read.Metadata!.CameraMake);
        Assert.Equal(-33.8688, read.Metadata.GpsLat!.Value, 3);
        Assert.Equal(151.2093, read.Metadata.GpsLon!.Value, 3);
    }

    // The map's points -------------------------------------------------------------------------------------------------

    internal sealed class Catalog : IAsyncDisposable
    {
        private readonly SqliteConnection connection;

        private Catalog(LibraryPaths paths, SqliteConnection connection)
        {
            Paths = paths;
            this.connection = connection;
        }

        public LibraryPaths Paths { get; }

        public static async Task<Catalog> CreateAsync()
        {
            var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
            var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
            await connection.OpenAsync();
            return new Catalog(paths, connection);
        }

        public async Task RunAsync(string sql, params (string Name, object? Value)[] values)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            foreach (var (name, value) in values)
            {
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            }

            await command.ExecuteNonQueryAsync();
        }

        public async Task<string> AddAsync(double? latitude, double? longitude, DateTimeOffset taken, string mediaType = "Photo", string? id = null)
        {
            id ??= AssetId.New().Value;
            await RunAsync(
                """
                INSERT INTO assets (id, media_type, library_path, original_filename, library_filename, extension, file_size, taken_at_utc, imported_at_utc)
                VALUES ($id, $type, $path, $name, $name, '.jpg', 1000, $taken, $taken);
                """,
                ("$id", id), ("$type", mediaType), ("$path", $"Originals/{id}.jpg"), ("$name", $"{id}.jpg"), ("$taken", taken.UtcDateTime.ToString("O")));
            await RunAsync("INSERT INTO asset_metadata (asset_id, gps_lat, gps_lon) VALUES ($id, $lat, $lon);", ("$id", id), ("$lat", latitude), ("$lon", longitude));
            return id;
        }

        public async Task PairAsync(string still, string motion)
            => await RunAsync(
                """
                INSERT INTO live_photos (id, still_asset_id, motion_asset_id, pairing_method, pairing_confidence_score, status, created_at_utc, updated_at_utc)
                VALUES ($id, $still, $motion, 'Test', 100, 'Complete', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');
                """,
                ("$id", AssetId.New().Value), ("$still", still), ("$motion", motion));

        public async ValueTask DisposeAsync()
        {
            await connection.DisposeAsync();
            TestLibraryFactory.DeleteTempLibrary(Paths.Root);
        }
    }

    private static readonly DateTimeOffset Day = new(2024, 6, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task The_map_has_each_shown_photo_once_with_a_usable_place_and_counts_the_ones_without()
    {
        await using var catalog = await Catalog.CreateAsync();
        var paris = await catalog.AddAsync(48.8566, 2.3522, Day);
        var video = await catalog.AddAsync(-22.9068, -43.1729, Day.AddDays(1), mediaType: "Video");
        // Without a place, at 0,0 and out of range (an old catalog): on no map, counted as "without a place".
        await catalog.AddAsync(null, null, Day);
        await catalog.AddAsync(0, 0, Day);
        await catalog.AddAsync(0.0000001, -0.0000002, Day);
        await catalog.AddAsync(95, 10, Day);
        await catalog.AddAsync(45, 181, Day);
        // In Pearl's trash, missing, removed by the person, in an unreachable folder: not on the map, not counted.
        var trashed = await catalog.AddAsync(1, 1, Day);
        await catalog.RunAsync("UPDATE assets SET is_deleted = 1 WHERE id = $id;", ("$id", trashed));
        var missing = await catalog.AddAsync(2, 2, Day);
        await catalog.RunAsync("UPDATE assets SET source_state = 'Missing' WHERE id = $id;", ("$id", missing));
        var removed = await catalog.AddAsync(3, 3, Day);
        await catalog.RunAsync("UPDATE assets SET source_state = 'Missing', removed_by_person = 'Duplicates' WHERE id = $id;", ("$id", removed));
        var offline = await catalog.AddAsync(4, 4, Day);
        await catalog.RunAsync(
            "INSERT INTO library_folders (id, display_name, root_path, kind, is_active, availability, created_at_utc, updated_at_utc) VALUES ('f1', 'Flash', 'E:\\Flash', 'UserMedia', 1, 'Unavailable', '2026-01-01', '2026-01-01');");
        await catalog.RunAsync("UPDATE assets SET storage_folder_id = 'f1', source_mtime_ticks = 1 WHERE id = $id;", ("$id", offline));
        // A Live Photo: one point, the photo's place; a photo without a place takes its movie's.
        var still = await catalog.AddAsync(35.6762, 139.6503, Day.AddDays(2));
        var motion = await catalog.AddAsync(35.0, 139.0, Day.AddDays(2), mediaType: "Video");
        await catalog.PairAsync(still, motion);
        var bareStill = await catalog.AddAsync(null, null, Day.AddDays(3));
        var placedMotion = await catalog.AddAsync(-33.8688, 151.2093, Day.AddDays(3), mediaType: "Video");
        await catalog.PairAsync(bareStill, placedMotion);
        // A DVD's other part: its movie stands for it.
        var dvd = await catalog.AddAsync(41.9, 12.5, Day, mediaType: "Video");
        var part = await catalog.AddAsync(41.9, 12.5, Day, mediaType: "Video");
        await catalog.RunAsync("INSERT INTO dvd_movies (asset_id, folder_path, title_set, source, updated_at_utc) VALUES ($id, 'VIDEO_TS', 1, 'Ifo', '2026-01-01');", ("$id", dvd));
        await catalog.RunAsync("INSERT INTO dvd_movie_parts (part_asset_id, movie_asset_id, sort_order) VALUES ($part, $dvd, 2);", ("$part", part), ("$dvd", dvd));

        var set = await new PhotoPlaceStore(catalog.Paths).ListAsync();
        Assert.Equal(new[] { paris, video, still, bareStill, dvd }.Order(), set.Points.Select(point => point.AssetId).Order());
        Assert.Equal(5, set.WithoutPlace);
        Assert.True(set.Points.Single(point => point.AssetId == video).IsVideo);
        Assert.Equal((35.6762, 139.6503), set.Points.Single(point => point.AssetId == still) is var s ? (s.Latitude, s.Longitude) : default);
        Assert.Equal((-33.8688, 151.2093), set.Points.Single(point => point.AssetId == bareStill) is var b ? (b.Latitude, b.Longitude) : default);
        Assert.Equal(Day.AddDays(2), set.Points.Single(point => point.AssetId == still).Date);
        Assert.True(set.Version > 0);
        Assert.All(set.Points, point => Assert.True(PhotoPlaceRules.IsUsable(point.Latitude, point.Longitude)));

        // D56: "5 photos without a place", the list: the same five, newest first.
        var without = await new PhotoPlaceStore(catalog.Paths).ListWithoutPlaceAsync();
        Assert.Equal(set.WithoutPlace, without.Count);
        Assert.True(without.Zip(without.Skip(1)).All(pair => pair.First.Date >= pair.Second.Date));
        Assert.DoesNotContain(without, point => point.AssetId == trashed || point.AssetId == motion || point.AssetId == part);
    }

    [Fact]
    public async Task The_photos_of_a_place_by_ids_or_by_a_rectangle_newest_first_also_across_the_180th_meridian()
    {
        await using var catalog = await Catalog.CreateAsync();
        var old = await catalog.AddAsync(48.85, 2.35, Day);
        var newer = await catalog.AddAsync(48.86, 2.34, Day.AddYears(1));
        var away = await catalog.AddAsync(40.71, -74.0, Day.AddYears(2));
        var fiji = await catalog.AddAsync(-17.7, 178.0, Day);
        var samoa = await catalog.AddAsync(-13.8, -171.8, Day.AddDays(1));
        var bare = await catalog.AddAsync(null, null, Day);
        var store = new PhotoPlaceStore(catalog.Paths);

        Assert.Equal([newer, old], (await store.ListByIdsAsync([old, newer, bare])).Select(point => point.AssetId));
        Assert.Equal([newer, old], (await store.ListInBoundsAsync(new PhotoPlaceBounds(48, 2, 49, 3))).Select(point => point.AssetId));
        // West 170 to East -170: the Pacific, both sides of the 180th meridian.
        var pacific = new PhotoPlaceBounds(-20, 170, -10, -170);
        Assert.True(pacific.CrossesAntimeridian);
        Assert.Equal([samoa, fiji], (await store.ListInBoundsAsync(pacific)).Select(point => point.AssetId));
        Assert.DoesNotContain(away, (await store.ListInBoundsAsync(pacific)).Select(point => point.AssetId));
    }

    [Fact]
    public async Task The_version_moves_when_the_map_s_data_change_and_only_then()
    {
        await using var catalog = await Catalog.CreateAsync();
        var store = new PhotoPlaceStore(catalog.Paths);
        var photo = await catalog.AddAsync(48.85, 2.35, Day);
        var motion = await catalog.AddAsync(null, null, Day, mediaType: "Video");
        var version = await store.GetVersionAsync();

        async Task Moves(string why, string sql)
        {
            await catalog.RunAsync(sql, ("$id", photo), ("$motion", motion));
            var now = await store.GetVersionAsync();
            Assert.True(now > version, why);
            version = now;
        }

        async Task Stays(string why, string sql)
        {
            await catalog.RunAsync(sql, ("$id", photo), ("$motion", motion));
            Assert.True(await store.GetVersionAsync() == version, why);
        }

        await Moves("its place read again", "UPDATE asset_metadata SET gps_lat = 48.9 WHERE asset_id = $id;");
        await Stays("the same place written again", "UPDATE asset_metadata SET gps_lat = 48.9 WHERE asset_id = $id;");
        await Stays("its camera read", "UPDATE asset_metadata SET camera_make = 'Canon' WHERE asset_id = $id;");
        await Stays("made a favourite", "UPDATE assets SET is_favorite = 1 WHERE id = $id;");
        await Moves("sent to Pearl's trash", "UPDATE assets SET is_deleted = 1 WHERE id = $id;");
        await Moves("put back", "UPDATE assets SET is_deleted = 0 WHERE id = $id;");
        await Moves("its file gone", "UPDATE assets SET source_state = 'Missing' WHERE id = $id;");
        await Moves("a Live Photo paired", "INSERT INTO live_photos (id, still_asset_id, motion_asset_id, pairing_method, pairing_confidence_score, status, created_at_utc, updated_at_utc) VALUES ('lp', $id, $motion, 'Test', 100, 'Complete', '2026', '2026');");
        await Moves("a new photo", "INSERT INTO assets (id, media_type, library_path, original_filename, library_filename, extension, file_size, imported_at_utc) VALUES ('new', 'Photo', 'x', 'x', 'x', '.jpg', 1, '2026');");
        await Moves("deleted for good", "DELETE FROM assets WHERE id = 'new';");
    }

    [Fact]
    public async Task A_library_from_before_reads_its_videos_details_once_more_for_their_places()
    {
        await using var catalog = await Catalog.CreateAsync();
        var video = await catalog.AddAsync(null, null, Day, mediaType: "Video");
        await catalog.RunAsync("UPDATE assets SET extension = '.MOV' WHERE id = $id;", ("$id", video));
        var placed = await catalog.AddAsync(1, 1, Day, mediaType: "Video");
        await catalog.RunAsync("UPDATE assets SET extension = '.mp4' WHERE id = $id;", ("$id", placed));
        var photo = await catalog.AddAsync(null, null, Day);
        await catalog.RunAsync("DELETE FROM jobs;");

        await catalog.RunAsync(Migration025PlacesVersion.ReReadVideoPlaces);
        await catalog.RunAsync(Migration025PlacesVersion.ReReadVideoPlaces);

        await using var connection = new SqliteConnection($"Data Source={catalog.Paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT asset_id FROM jobs WHERE job_type = 'ExtractMetadata' AND status = 'Pending';";
        var queued = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                queued.Add(reader.GetString(0));
            }
        }

        Assert.Equal([video], queued);
        Assert.DoesNotContain(photo, queued);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public async Task A_hundred_thousand_points_in_under_300_ms_and_a_place_of_ten_thousand_fast()
    {
        await using var catalog = await Catalog.CreateAsync();
        var random = new Random(200);
        await using (var connection = new SqliteConnection($"Data Source={catalog.Paths.DatabaseFile};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var transaction = connection.BeginTransaction();
            await using var asset = connection.CreateCommand();
            asset.Transaction = transaction;
            asset.CommandText = "INSERT INTO assets (id, media_type, library_path, original_filename, library_filename, extension, file_size, taken_at_utc, imported_at_utc) VALUES ($id, $type, $id, $id, $id, '.jpg', 1000, $taken, $taken);";
            var id = asset.Parameters.Add("$id", SqliteType.Text);
            var type = asset.Parameters.Add("$type", SqliteType.Text);
            var taken = asset.Parameters.Add("$taken", SqliteType.Text);
            await using var meta = connection.CreateCommand();
            meta.Transaction = transaction;
            meta.CommandText = "INSERT INTO asset_metadata (asset_id, gps_lat, gps_lon) VALUES ($id, $lat, $lon);";
            var metaId = meta.Parameters.Add("$id", SqliteType.Text);
            var lat = meta.Parameters.Add("$lat", SqliteType.Real);
            var lon = meta.Parameters.Add("$lon", SqliteType.Real);
            for (var index = 0; index < 110_000; index++)
            {
                id.Value = metaId.Value = $"a{index:000000}";
                type.Value = index % 12 == 0 ? "Video" : "Photo";
                taken.Value = Day.AddMinutes(-index * 37).UtcDateTime.ToString("O");
                await asset.ExecuteNonQueryAsync();
                // 100,000 with a place (a tenth of them in one city), 10,000 without.
                var placed = index < 100_000;
                lat.Value = placed ? (index % 10 == 0 ? 48.85 + random.NextDouble() * 0.05 : random.NextDouble() * 140 - 70) : DBNull.Value;
                lon.Value = placed ? (index % 10 == 0 ? 2.30 + random.NextDouble() * 0.1 : random.NextDouble() * 340 - 170) : DBNull.Value;
                await meta.ExecuteNonQueryAsync();
            }

            await transaction.CommitAsync();
        }

        var store = new PhotoPlaceStore(catalog.Paths);
        await store.ListAsync();
        var times = new List<double>();
        PhotoPlaceSet? set = null;
        for (var run = 0; run < 5; run++)
        {
            var clock = Stopwatch.StartNew();
            set = await store.ListAsync();
            times.Add(clock.Elapsed.TotalMilliseconds);
        }

        var paris = new PhotoPlaceBounds(48.8, 2.25, 48.95, 2.45);
        var placeClock = Stopwatch.StartNew();
        var city = await store.ListInBoundsAsync(paris);
        var placeTime = placeClock.Elapsed.TotalMilliseconds;
        var idsClock = Stopwatch.StartNew();
        var byIds = await store.ListByIdsAsync(city.Select(point => point.AssetId).ToList());
        var idsTime = idsClock.Elapsed.TotalMilliseconds;
        var versionClock = Stopwatch.StartNew();
        await store.GetVersionAsync();
        var versionTime = versionClock.Elapsed.TotalMilliseconds;

        output.WriteLine($"110,000 photos, 100,000 with a place: map points {string.Join(", ", times.Select(time => $"{time:0}"))} ms (best {times.Min():0}, median {times.Order().ElementAt(2):0})");
        output.WriteLine($"one city's {city.Count:N0} photos by rectangle: {placeTime:0} ms; the same by ids: {idsTime:0} ms; the version: {versionTime:0.0} ms");
        Assert.Equal(100_000, set!.Points.Count);
        Assert.Equal(10_000, set.WithoutPlace);
        Assert.True(city.Count >= 10_000);
        Assert.Equal(city.Count, byIds.Count);
        Assert.True(city.Zip(city.Skip(1)).All(pair => pair.First.Date >= pair.Second.Date));
        Assert.True(times.Order().ElementAt(2) < 300, $"median {times.Order().ElementAt(2):0} ms");
    }
}
