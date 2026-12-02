using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using ImageMagick;
using PearlPhotos.Core;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// T88: the T85 review's findings on reading media. Each test failed on the code before T88: an SVG named ".jpg" got a
/// thumbnail and details from ImageMagick's SVG decoder, a document coder ran when asked for by name, an image wider than
/// any photo was decoded whole, and a movie header nested a hundred thousand levels deep ended the process.
/// </summary>
public sealed class MediaHardeningTests
{
    private static readonly byte[] Svg = Encoding.ASCII.GetBytes(
        "<svg xmlns='http://www.w3.org/2000/svg' width='64' height='48'><rect width='64' height='48' fill='red'/></svg>");

    [Fact]
    public void Svg_saved_as_jpg_gets_no_thumbnail_from_another_decoder()
    {
        using var folder = new TempFolder();
        var source = Path.Combine(folder.Path, "photo.jpg");
        File.WriteAllBytes(source, Svg);
        var renderer = new ThumbnailRenderer();

        var byPath = renderer.Render(new ThumbnailRenderRequest(source, MediaType.Photo, ".jpg", ThumbnailSize.Small, Path.Combine(folder.Path, "a.jpg")));
        var fromBytes = renderer.Render(new ThumbnailRenderRequest(source, MediaType.Photo, ".jpg", ThumbnailSize.Small, Path.Combine(folder.Path, "b.jpg")), Svg);

        // Before T88 ImageMagick drew the SVG and the "photo" got a red thumbnail; now it is a photo that cannot be decoded.
        Assert.Equal((ThumbnailRenderStatus.Failed, ThumbnailErrorCategories.DecodeFailed), (byPath.Status, byPath.ErrorCategory));
        Assert.Equal((ThumbnailRenderStatus.Failed, ThumbnailErrorCategories.DecodeFailed), (fromBytes.Status, fromBytes.ErrorCategory));
        Assert.False(File.Exists(Path.Combine(folder.Path, "a.jpg")));
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task Svg_saved_as_jpg_keeps_only_the_details_its_name_gives()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => File.WriteAllBytes(Path.Combine(root, "photo.jpg"), Svg));

        await new MetadataBatchRunner(fixture.Paths).RunBatchAsync();

        var asset = Assert.Single(await fixture.ListCatalogAsync());
        Assert.Null(asset.Width);
        Assert.Null(asset.Height);
    }

    [Fact]
    public void Document_vector_and_text_coders_are_refused_even_when_asked_for_by_name()
    {
        Assert.True(MagickGuard.PolicyActive);
        Assert.Throws<MagickPolicyErrorException>(() => new MagickImage(Svg, new MagickReadSettings { Format = MagickFormat.Svg }));
        Assert.Throws<MagickPolicyErrorException>(() => new MagickImage(Svg, new MagickReadSettings { Format = MagickFormat.Msvg }));
        Assert.Throws<MagickPolicyErrorException>(() => new MagickImage(Encoding.ASCII.GetBytes("hello"), new MagickReadSettings { Format = MagickFormat.Text }));
        Assert.Throws<MagickPolicyErrorException>(() => new MagickImage(Encoding.ASCII.GetBytes("%!PS\n"), new MagickReadSettings { Format = MagickFormat.Ps }));
        // The photo coders still work.
        using var photo = new MagickImage(MagickColors.SteelBlue, 8, 8);
        using var again = new MagickImage(photo.ToByteArray(MagickFormat.Jpeg), new MagickReadSettings { Format = MagickFormat.Jpeg });
        Assert.Equal(8u, again.Width);
    }

    [Fact]
    public void An_image_wider_than_any_photo_fails_as_too_large_without_being_decoded()
    {
        using var folder = new TempFolder();
        var source = Path.Combine(folder.Path, "wide.png");
        // 31,000 × 1,000 pixels in a 4 KB file: wider than the limit, so it is refused when its header is read.
        File.WriteAllBytes(source, BlackPng(31_000, 1_000));
        var renderer = new ThumbnailRenderer();
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var result = renderer.Render(new ThumbnailRenderRequest(source, MediaType.Photo, ".png", ThumbnailSize.Small, Path.Combine(folder.Path, "t.jpg")));

        Assert.Equal((ThumbnailRenderStatus.Failed, ThumbnailErrorCategories.TooLarge), (result.Status, result.ErrorCategory));
        Assert.Equal("The image is too large to preview.", ThumbnailErrorCategories.Describe(result.ErrorCategory));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"took {clock.Elapsed.TotalMilliseconds:0} ms");
    }

    [Fact]
    public void A_movie_header_nested_a_hundred_thousand_levels_deep_is_read_without_crashing()
    {
        using var folder = new TempFolder();
        var source = Path.Combine(folder.Path, "deep.mov");
        File.WriteAllBytes(source, DeeplyNestedMovie(100_000));
        var clock = System.Diagnostics.Stopwatch.StartNew();

        // Before T88 this overflowed the stack, which ends the process (no exception to catch).
        var evidence = AppleLivePhotoMetadataReader.ReadMotion(source);

        Assert.Null(evidence.ContentIdentifier);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"took {clock.Elapsed.TotalMilliseconds:0} ms");
    }

    [Fact]
    public async Task A_deeply_nested_movie_gets_its_details_and_the_next_files_too()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            File.WriteAllBytes(Path.Combine(root, "deep.mov"), DeeplyNestedMovie(100_000));
            LivePhotoFixtures.CreateStill(Path.Combine(root, "next.jpg"), null);
        });

        await new MetadataBatchRunner(fixture.Paths).RunBatchAsync();

        Assert.Equal(0, await new MetadataBatchStore(fixture.Paths).CountPendingAsync());
        var next = (await fixture.ListCatalogAsync()).Single(asset => asset.OriginalFilename == "next.jpg");
        Assert.Equal((640, 480), (next.Width, next.Height));
    }

    /// <summary>ftyp, then a moov whose only content is "trak" atoms nested <paramref name="depth"/> levels deep.</summary>
    private static byte[] DeeplyNestedMovie(int depth)
    {
        var ftyp = new byte[20];
        BinaryPrimitives.WriteUInt32BigEndian(ftyp, 20);
        Encoding.ASCII.GetBytes("ftypqt  ").CopyTo(ftyp, 4);
        Encoding.ASCII.GetBytes("qt  ").CopyTo(ftyp, 16);
        var moov = new byte[8 + (8 * depth)];
        BinaryPrimitives.WriteUInt32BigEndian(moov, (uint)moov.Length);
        Encoding.ASCII.GetBytes("moov").CopyTo(moov, 4);
        for (var level = 0; level < depth; level++)
        {
            var offset = 8 + (8 * level);
            BinaryPrimitives.WriteUInt32BigEndian(moov.AsSpan(offset), (uint)(moov.Length - offset));
            Encoding.ASCII.GetBytes("trak").CopyTo(moov, offset + 4);
        }

        return [.. ftyp, .. moov];
    }

    /// <summary>A black 1-bit grayscale PNG, written by hand (ImageMagick itself refuses to create one this wide).</summary>
    private static byte[] BlackPng(int width, int height)
    {
        var row = 1 + ((width + 7) / 8);
        byte[] compressed;
        using (var buffer = new MemoryStream())
        {
            using (var zlib = new ZLibStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true))
            {
                var zeros = new byte[row];
                for (var y = 0; y < height; y++)
                {
                    zlib.Write(zeros);
                }
            }

            compressed = buffer.ToArray();
        }

        var header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)height);
        header[8] = 1;
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        WriteChunk(png, "IHDR", header);
        WriteChunk(png, "IDAT", compressed);
        WriteChunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void WriteChunk(Stream png, string type, byte[] data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
        png.Write(length);
        var typed = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
        png.Write(typed);
        Span<byte> crc = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32(typed));
        png.Write(crc);
    }

    private static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }

    private sealed class TempFolder : IDisposable
    {
        public TempFolder()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pearl-hardening-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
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
