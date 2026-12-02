using System.Buffers.Binary;
using System.Text;
using ImageMagick;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Media;

namespace PearlPhotos.Tests;

/// <summary>T99 (D26): Sony RAW, GIF and older video. No real camera file is in the repository: the RAW is synthetic.</summary>
public sealed class NewFormatsTests
{
    [Fact]
    public void A_sony_raw_is_never_read_as_a_plain_tiff()
    {
        Assert.Equal(MagickFormat.Arw, MagickGuard.FormatFor("II*\0"u8, ".arw"));
        Assert.Equal(MagickFormat.Arw, MagickGuard.FormatFor("II*\0"u8, "ARW"));
        Assert.Equal(MagickFormat.Tiff, MagickGuard.FormatFor("II*\0"u8, ".tif"));
    }

    [Fact]
    public void A_raw_preview_with_the_photos_proportions_gives_the_thumbnail_and_the_exif_gives_date_camera_and_turn()
    {
        using var folder = new TempFolder();
        var raw = SyntheticArw(previewWidth: 600, previewHeight: 400, imageWidth: 6000, imageHeight: 4000, orientation: 6);
        var preview = TiffRaw.FindPreview(raw);
        var exif = TiffRaw.ReadExif(raw);

        var result = new ThumbnailRenderer().Render(new ThumbnailRenderRequest(Path.Combine(folder.Path, "DSC0001.ARW"), MediaType.Raw, ".arw", ThumbnailSize.Small, Path.Combine(folder.Path, "t.jpg")), raw);

        Assert.Equal((600, 400, 6000, 4000), (preview!.Width, preview.Height, preview.ImageWidth, preview.ImageHeight));
        Assert.Equal("2019:05:01 12:34:56", exif!.GetValue(ExifTag.DateTimeOriginal)?.Value);
        Assert.Equal("SONY", exif.GetValue(ExifTag.Make)?.Value);
        Assert.Equal(ThumbnailRenderStatus.Ready, result.Status);
        // Orientation 6 turns the landscape preview upright: a portrait thumbnail.
        Assert.Equal((171, 256), (result.Width, result.Height));
    }

    [Fact]
    public void A_raw_preview_cut_to_other_proportions_is_not_taken_for_the_photo()
    {
        // Some cameras store a 16:9 cut of a 3:2 photo as the preview: it shows another picture than the photo. The sensor
        // data is decoded instead (here a synthetic file without sensor data, so the photo cannot be decoded).
        using var folder = new TempFolder();
        var raw = SyntheticArw(previewWidth: 640, previewHeight: 360, imageWidth: 6000, imageHeight: 4000, orientation: 1);

        var result = new ThumbnailRenderer().Render(new ThumbnailRenderRequest(Path.Combine(folder.Path, "DSC0002.ARW"), MediaType.Raw, ".arw", ThumbnailSize.Small, Path.Combine(folder.Path, "t.jpg")), raw);

        Assert.NotEqual(ThumbnailRenderStatus.Ready, result.Status);
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task At_most_two_raw_photos_have_their_sensor_data_decoded_at_once()
    {
        // T106: one 24 MP ARW holds about 450 MB while its sensor data is decoded; T89 reached 6 GB with every thumbnail
        // slot on one. Here both RAW slots are taken: a third RAW waits until one is free.
        using var folder = new TempFolder();
        var raw = SyntheticArw(previewWidth: 640, previewHeight: 360, imageWidth: 6000, imageHeight: 4000, orientation: 1);
        var first = ThumbnailRenderer.RawSensorSlot.Enter(CancellationToken.None);
        var second = ThumbnailRenderer.RawSensorSlot.Enter(CancellationToken.None);
        try
        {
            var third = Task.Run(() => new ThumbnailRenderer().Render(
                new ThumbnailRenderRequest(Path.Combine(folder.Path, "DSC0003.ARW"), MediaType.Raw, ".arw", ThumbnailSize.Small, Path.Combine(folder.Path, "t.jpg")), raw));
            await Task.Delay(500);
            Assert.False(third.IsCompleted, "a third RAW was decoded while two were");

            first.Dispose();
            first = null;
            var result = await third.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.NotEqual(ThumbnailRenderStatus.Ready, result.Status); // synthetic: no sensor data to decode
        }
        finally
        {
            first?.Dispose();
            second.Dispose();
        }
    }

    [Fact]
    public void A_gif_thumbnail_is_its_first_frame_that_shows_something()
    {
        using var folder = new TempFolder();
        var path = Path.Combine(folder.Path, "hello.gif");
        using (var frames = new MagickImageCollection())
        {
            frames.Add(new MagickImage(MagickColors.Transparent, 40, 30));
            frames.Add(new MagickImage(MagickColors.Red, 40, 30));
            frames.Write(path, MagickFormat.Gif);
        }

        var result = new ThumbnailRenderer().Render(new ThumbnailRenderRequest(path, MediaType.Photo, ".gif", ThumbnailSize.Small, Path.Combine(folder.Path, "t.jpg")));

        Assert.Equal(ThumbnailRenderStatus.Ready, result.Status);
        using var tile = new MagickImage(Path.Combine(folder.Path, "t.jpg"));
        var red = tile.Statistics().GetChannel(PixelChannel.Red)!.Mean;
        var green = tile.Statistics().GetChannel(PixelChannel.Green)!.Mean;
        Assert.True(red > 200 && green < 60, $"the tile must be the red frame, not the empty first one (r {red:0}, g {green:0})");
    }

    [Fact]
    public void A_camcorder_avi_gives_the_date_its_idit_chunk_holds_and_its_length()
    {
        // hdrl LIST with avih (40 ms per frame, 250 frames) and the IDIT chunk DV camcorders write.
        var avih = new byte[56];
        BinaryPrimitives.WriteUInt32LittleEndian(avih, 40_000);
        BinaryPrimitives.WriteUInt32LittleEndian(avih.AsSpan(16), 250);
        var hdrl = List("hdrl", [.. Chunk("avih", avih), .. Chunk("IDIT", Encoding.ASCII.GetBytes("Thu Jul 15 10:20:30 2004\n\0"))]);
        var avi = Riff("AVI ", [.. hdrl, .. List("movi", [])]);

        var facts = VideoContainerDates.Read(avi, ".avi");

        Assert.Equal(10_000, facts.DurationMs);
        Assert.Equal(new DateTime(2004, 7, 15, 10, 20, 30), facts.CapturedUtc!.Value.ToLocalTime().DateTime);
    }

    [Fact]
    public void An_avi_without_a_date_gets_none_and_mpeg_streams_never_have_one()
    {
        var avi = Riff("AVI ", List("hdrl", Chunk("avih", new byte[56])));

        Assert.Null(VideoContainerDates.Read(avi, ".avi").CapturedUtc);
        Assert.Null(VideoContainerDates.Read([0, 0, 1, 0xBA, 0x44, 0, 4, 0, 4, 1], ".vob").CapturedUtc);
    }

    [Fact]
    public void A_wmv_gives_the_creation_date_and_length_of_its_file_properties()
    {
        var created = new DateTimeOffset(2006, 3, 4, 5, 6, 7, TimeSpan.Zero);
        var properties = new byte[104 - 24];
        BinaryPrimitives.WriteInt64LittleEndian(properties.AsSpan(24), created.ToFileTime());
        BinaryPrimitives.WriteUInt64LittleEndian(properties.AsSpan(40), 12_000 * 10_000UL + 3_000 * 10_000UL); // 12 s + 3 s preroll
        BinaryPrimitives.WriteUInt64LittleEndian(properties.AsSpan(56), 3_000);
        var fileProperties = AsfObject(new Guid("8CABDCA1-A947-11CF-8EE4-00C00C205365"), properties);
        var header = AsfObject(new Guid("75B22630-668E-11CF-A6D9-00AA0062CE6C"), [.. BitConverter.GetBytes(1u), 1, 2, .. fileProperties]);

        var facts = VideoContainerDates.Read(header, ".wmv");

        Assert.Equal(created, facts.CapturedUtc);
        Assert.Equal(12_000, facts.DurationMs);
    }

    [Fact]
    public void A_matroska_file_gives_its_date_utc_and_duration()
    {
        var date = new DateTimeOffset(2012, 8, 9, 10, 11, 12, TimeSpan.Zero);
        var nanoseconds = (date - new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero)).Ticks * 100;
        var info = Ebml(0x1549A966, [
            .. Ebml(0x2AD7B1, [0x0F, 0x42, 0x40]), // 1,000,000 ns per tick
            .. Ebml(0x4489, BitConverter.GetBytes(BinaryPrimitives.ReverseEndianness(BitConverter.DoubleToInt64Bits(7_500d)))),
            .. Ebml(0x4461, BitConverter.GetBytes(BinaryPrimitives.ReverseEndianness(nanoseconds))),
        ]);
        var file = (byte[])[.. Ebml(0x1A45DFA3, Ebml(0x4282, "webm"u8.ToArray())), .. Ebml(0x18538067, info)];

        var facts = VideoContainerDates.Read(file, ".webm");

        Assert.Equal(date, facts.CapturedUtc);
        Assert.Equal(7_500, facts.DurationMs);
    }

    [Fact]
    public void A_video_windows_cannot_play_is_named_and_nothing_is_suggested_to_install()
    {
        Assert.Equal("WEBM", VideoFormats.Name("holiday.webm"));
        var message = VideoFormats.FailureMessage("tape1.VOB");
        Assert.Contains("VOB", message);
        Assert.Contains("another program", message);
        Assert.DoesNotContain("Store", message);
        Assert.DoesNotContain("Install", message);
    }

    [Fact]
    public void Three_gp_movies_take_the_header_and_key_frame_path()
    {
        Assert.True(QuickTimeKeyFrames.AppliesTo(".3gp"));
        Assert.False(QuickTimeKeyFrames.AppliesTo(".avi"));
        Assert.False(QuickTimeKeyFrames.AppliesTo("vob"));
    }

    /// <summary>A little-endian TIFF like a Sony ARW: IFD0 with a JPEG preview, Make, Orientation and EXIF; a SubIFD for the sensor image.</summary>
    private static byte[] SyntheticArw(int previewWidth, int previewHeight, int imageWidth, int imageHeight, ushort orientation)
    {
        byte[] jpeg;
        using (var picture = new MagickImage(MagickColors.SteelBlue, (uint)previewWidth, (uint)previewHeight))
        {
            jpeg = picture.ToByteArray(MagickFormat.Jpeg);
        }

        const int ifd0 = 8, sub = 100, exif = 160, make = 220, date = 240, preview = 300;
        var data = new byte[preview + jpeg.Length];
        "II*\0"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), ifd0);
        void Entry(int at, ushort tag, ushort type, uint count, uint value)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at), tag);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at + 2), type);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at + 4), count);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at + 8), value);
        }

        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(ifd0), 6);
        Entry(ifd0 + 2, 0x10F, 2, 5, make);
        Entry(ifd0 + 14, 0x112, 3, 1, orientation);
        Entry(ifd0 + 26, 0x14A, 4, 1, sub);
        Entry(ifd0 + 38, 0x201, 4, 1, preview);
        Entry(ifd0 + 50, 0x202, 4, 1, (uint)jpeg.Length);
        Entry(ifd0 + 62, 0x8769, 4, 1, exif);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(sub), 3);
        Entry(sub + 2, 0x100, 4, 1, (uint)imageWidth);
        Entry(sub + 14, 0x101, 4, 1, (uint)imageHeight);
        Entry(sub + 26, 0x103, 3, 1, 32767);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(exif), 1);
        Entry(exif + 2, 0x9003, 2, 20, date);
        "SONY\0"u8.CopyTo(data.AsSpan(make));
        "2019:05:01 12:34:56\0"u8.CopyTo(data.AsSpan(date));
        jpeg.CopyTo(data, preview);
        return data;
    }

    private static byte[] Chunk(string id, byte[] body)
    {
        var size = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)body.Length);
        return [.. Encoding.ASCII.GetBytes(id), .. size, .. body, .. (body.Length % 2 == 1 ? new byte[1] : [])];
    }

    private static byte[] List(string type, byte[] body) => Chunk("LIST", [.. Encoding.ASCII.GetBytes(type), .. body]);

    private static byte[] Riff(string type, byte[] body) => Chunk("RIFF", [.. Encoding.ASCII.GetBytes(type), .. body]);

    private static byte[] AsfObject(Guid id, byte[] body)
    {
        var size = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(size, (ulong)(24 + body.Length));
        return [.. id.ToByteArray(), .. size, .. body];
    }

    private static byte[] Ebml(uint id, byte[] body)
    {
        var idBytes = BitConverter.GetBytes(BinaryPrimitives.ReverseEndianness(id)).SkipWhile(b => b == 0).ToArray();
        var size = BitConverter.GetBytes(BinaryPrimitives.ReverseEndianness((ulong)body.Length | 0x0100_0000_0000_0000UL));
        return [.. idBytes, .. size, .. body];
    }

    private sealed class TempFolder : IDisposable
    {
        public TempFolder()
        {
            Path = Directory.CreateTempSubdirectory("pearl-t99-").FullName;
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
