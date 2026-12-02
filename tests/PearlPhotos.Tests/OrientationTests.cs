using ImageMagick;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// Orientation contract: every thumbnail is upright, the transform is applied exactly once, stills follow EXIF
/// Orientation 1-8, HEIF follows its container rotation, videos follow their track matrix.
/// </summary>
public sealed class OrientationTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);

    public enum Corner
    {
        TopLeft,
        TopRight,
        BottomLeft,
        BottomRight
    }

    [Theory]
    [InlineData(1, 0, false)]
    [InlineData(2, 0, true)]
    [InlineData(3, 180, false)]
    [InlineData(4, 180, true)]
    [InlineData(5, 270, true)]
    [InlineData(6, 90, false)]
    [InlineData(7, 90, true)]
    [InlineData(8, 270, false)]
    public void Exif_orientation_maps_to_one_display_transform(int exif, int rotation, bool mirror)
    {
        var orientation = DisplayOrientation.FromExif(exif);

        Assert.Equal(rotation, orientation.RotationDegrees);
        Assert.Equal(mirror, orientation.Mirror);
        Assert.Equal(orientation, DisplayOrientation.Parse(exif.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(5)]
    public void Orientation_is_read_from_the_file_itself(int exif)
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var path = Path.Combine(folder, "photo.jpg");
            WriteMarkerJpeg(path, exif);

            Assert.Equal(DisplayOrientation.FromExif(exif), ImageOrientationReader.Read(path));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    [Fact]
    public void Heif_orientation_is_left_to_the_decoder()
        => Assert.Equal(
            DisplayOrientation.Upright,
            ImageOrientationReader.Read(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Orientation", "iphone-style-irot-exif6.heic")));

    [Theory]
    [InlineData("Rotate 90 CW", 6)]
    [InlineData("Rotate 270 CW", 8)]
    [InlineData("Rotate 180", 3)]
    [InlineData("Horizontal (normal)", 1)]
    [InlineData("Mirror horizontal and rotate 270 CW", 5)]
    [InlineData("RightTop", 6)]
    [InlineData("LeftBottom", 8)]
    [InlineData(null, 1)]
    [InlineData("something else", 1)]
    public void Stored_orientation_text_is_understood(string? text, int exif)
        => Assert.Equal(DisplayOrientation.FromExif(exif), DisplayOrientation.Parse(text));

    [Theory]
    [InlineData(1, Corner.TopLeft, false)]
    [InlineData(2, Corner.TopRight, false)]
    [InlineData(3, Corner.BottomRight, false)]
    [InlineData(4, Corner.BottomLeft, false)]
    [InlineData(5, Corner.TopLeft, true)]
    [InlineData(6, Corner.TopRight, true)]
    [InlineData(7, Corner.BottomRight, true)]
    [InlineData(8, Corner.BottomLeft, true)]
    public void Jpeg_thumbnail_is_upright_for_every_exif_orientation(int exif, Corner expectedMarker, bool portrait)
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var source = Path.Combine(folder, "photo.jpg");
            WriteMarkerJpeg(source, exif);
            var output = Path.Combine(folder, "thumb.jpg");

            var result = new ThumbnailRenderer().Render(new ThumbnailRenderRequest(source, MediaType.Photo, ".jpg", ThumbnailSize.Small, output));

            Assert.Equal(ThumbnailRenderStatus.Ready, result.Status);
            AssertMarker(output, expectedMarker, portrait);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    [Fact]
    public void Heic_with_container_rotation_and_exif_orientation_is_turned_once()
    {
        // Like an iPhone HEIC: pixels stored landscape, container rotation (irot) to portrait, and EXIF Orientation 6.
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(folder);
            var source = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Orientation", "iphone-style-irot-exif6.heic");
            var output = Path.Combine(folder, "thumb.jpg");

            var result = new ThumbnailRenderer().Render(new ThumbnailRenderRequest(source, MediaType.Photo, ".heic", ThumbnailSize.Small, output));

            // Magick.NET ships its own HEIF decoder (libheif), so a missing decoder is a regression, not a skip.
            Assert.NotEqual(ThumbnailErrorCategories.DecoderUnavailable, result.ErrorCategory);
            Assert.Equal(ThumbnailRenderStatus.Ready, result.Status);
            AssertMarker(output, Corner.TopRight, portrait: true);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    [Theory]
    [InlineData(0, Corner.TopLeft, false)]
    [InlineData(90, Corner.TopRight, true)]
    [InlineData(180, Corner.BottomRight, false)]
    [InlineData(270, Corner.BottomLeft, true)]
    public void Video_frame_is_turned_clockwise_by_its_track_rotation(int rotation, Corner expectedMarker, bool portrait)
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(folder);
            var source = Path.Combine(folder, "clip.mov");
            File.WriteAllBytes(source, [0, 0, 0, 8]);
            var output = Path.Combine(folder, "thumb.jpg");
            var renderer = new ThumbnailRenderer(new MarkerFrameSource(rotation));

            var result = renderer.Render(new ThumbnailRenderRequest(source, MediaType.Video, ".mov", ThumbnailSize.Small, output));

            Assert.Equal(ThumbnailRenderStatus.Ready, result.Status);
            AssertMarker(output, expectedMarker, portrait);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    [Theory]
    [InlineData(90)]
    [InlineData(270)]
    public void Portrait_movie_rotation_is_read_from_the_track_matrix(int degrees)
    {
        var path = Path.Combine(Path.GetTempPath(), $"pearl-orientation-{Guid.NewGuid():N}.mov");
        try
        {
            File.WriteAllBytes(path, VideoRotationTests.WithRotation(File.ReadAllBytes(MarkerMovie), degrees));

            Assert.Equal(degrees, QuickTimeVideoRotation.TryReadRotationDegrees(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(90, Corner.TopRight)]
    [InlineData(270, Corner.BottomLeft)]
    public void Real_portrait_movie_thumbnail_follows_its_track_rotation(int degrees, Corner expectedMarker)
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(folder);
            var source = Path.Combine(folder, "portrait.mov");
            File.WriteAllBytes(source, VideoRotationTests.WithRotation(File.ReadAllBytes(MarkerMovie), degrees));
            var output = Path.Combine(folder, "thumb.jpg");
            var renderer = new ThumbnailRenderer();
            if (!renderer.CanRenderVideo)
            {
                // Media Foundation is only on Windows; the rotation logic is covered by the frame test above.
                return;
            }

            var result = renderer.Render(new ThumbnailRenderRequest(source, MediaType.Video, ".mov", ThumbnailSize.Small, output));

            Assert.Equal(ThumbnailRenderStatus.Ready, result.Status);
            AssertMarker(output, expectedMarker, portrait: true);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    [Fact]
    public async Task Thumbnail_from_an_older_renderer_is_not_trusted_and_is_made_again()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => WriteMarkerJpeg(Path.Combine(root, "turned.jpg"), 6));
        var assetId = await fixture.AssetIdAsync("turned.jpg");
        var store = new ThumbnailStateStore(fixture.Paths);
        await using (var service = await StartAsync(fixture.Paths))
        {
            var first = await service.RequestAsync(assetId, ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(Wait);
            Assert.Equal(ThumbnailStatus.Completed, first.Status);
        }

        // What a thumbnail made before the orientation fix looks like: completed, older version, older fingerprint.
        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = fixture.Paths.DatabaseFile, Pooling = false }.ToString()))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE thumbnail_status SET cache_version = 2, small_fingerprint = 'from-renderer-v2' WHERE asset_id = $id;";
            command.Parameters.AddWithValue("$id", assetId);
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        Assert.Contains(assetId, await store.ListBacklogAsync(100, DateTimeOffset.UtcNow, CancellationToken.None, ThumbnailRenderer.CacheVersion));
        Assert.DoesNotContain(assetId, await store.ListBacklogAsync(100, DateTimeOffset.UtcNow));

        await using (var service = await StartAsync(fixture.Paths))
        {
            var again = await service.RequestAsync(assetId, ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(Wait);
            Assert.Equal(ThumbnailStatus.Completed, again.Status);
            Assert.Equal(1, service.GetStats().Generated);
            Assert.Equal(0, service.GetStats().CacheHits);
            AssertMarker(again.AbsolutePath!, Corner.TopRight, portrait: true);
        }

        var state = await store.GetAsync(assetId, ThumbnailVariant.Small);
        Assert.Equal(ThumbnailRenderer.CacheVersion, state!.CacheVersion);
        Assert.DoesNotContain(assetId, await store.ListBacklogAsync(100, DateTimeOffset.UtcNow, CancellationToken.None, ThumbnailRenderer.CacheVersion));
    }

    [Fact]
    public void Upright_thumbnail_is_not_turned_again()
    {
        // A thumbnail is written upright and without EXIF; rendering it again must not change it (no double turn).
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var source = Path.Combine(folder, "photo.jpg");
            WriteMarkerJpeg(source, 6);
            var first = Path.Combine(folder, "first.jpg");
            var second = Path.Combine(folder, "second.jpg");
            var renderer = new ThumbnailRenderer();

            renderer.Render(new ThumbnailRenderRequest(source, MediaType.Photo, ".jpg", ThumbnailSize.Small, first));
            renderer.Render(new ThumbnailRenderRequest(first, MediaType.Photo, ".jpg", ThumbnailSize.Small, second));

            AssertMarker(first, Corner.TopRight, portrait: true);
            AssertMarker(second, Corner.TopRight, portrait: true);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    internal static string MarkerMovie => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Video", "orientation-marker.mov");

    /// <summary>A 64x32 photo, blue with a red block in its stored top-left corner, marked with EXIF Orientation.</summary>
    internal static void WriteMarkerJpeg(string path, int exifOrientation)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var image = new MagickImage(MagickColors.Blue, 64, 32);
        using (var red = new MagickImage(MagickColors.Red, 24, 12))
        {
            image.Composite(red, 0, 0, CompositeOperator.Over);
        }

        var exif = new ExifProfile();
        exif.SetValue(ExifTag.Orientation, (ushort)exifOrientation);
        image.SetProfile(exif);
        // ImageMagick writes the image's own orientation into EXIF on save.
        image.Orientation = (OrientationType)exifOrientation;
        image.Quality = 95;
        image.Write(path, MagickFormat.Jpeg);
    }

    /// <summary>Checks the red marker is in the expected corner of an upright image of the expected shape.</summary>
    internal static void AssertMarker(string path, Corner expected, bool portrait)
    {
        using var image = new MagickImage(path);
        Assert.Equal(portrait, image.Height > image.Width);
        Assert.Equal(expected, FindMarker(image));
    }

    internal static Corner FindMarker(IMagickImage<byte> image)
    {
        using var pixels = image.GetPixels();
        var inset = 3;
        var corners = new Dictionary<Corner, (int X, int Y)>
        {
            [Corner.TopLeft] = (inset, inset),
            [Corner.TopRight] = ((int)image.Width - 1 - inset, inset),
            [Corner.BottomLeft] = (inset, (int)image.Height - 1 - inset),
            [Corner.BottomRight] = ((int)image.Width - 1 - inset, (int)image.Height - 1 - inset)
        };
        var red = corners
            .Where(pair =>
            {
                var color = pixels.GetPixel(pair.Value.X, pair.Value.Y).ToColor()!;
                return color.R > 150 && color.B < 110;
            })
            .Select(pair => pair.Key)
            .ToList();
        Assert.True(red.Count == 1, $"expected one red corner, found {red.Count}");
        return red[0];
    }

    private static async Task<ThumbnailService> StartAsync(LibraryPaths paths)
    {
        var service = new ThumbnailService(paths, options: new ThumbnailServiceOptions { EnableBacklog = false });
        await service.StartAsync();
        return service;
    }

    /// <summary>A raw landscape frame with the red block in its stored top-left corner.</summary>
    private sealed class MarkerFrameSource(int rotation) : IVideoFrameSource
    {
        public bool IsAvailable => true;

        public VideoFrameResult GrabFrame(string sourcePath, int maxDimension, CancellationToken cancellationToken)
        {
            const int width = 64;
            const int height = 32;
            var pixels = new byte[width * height * 4];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var offset = ((y * width) + x) * 4;
                    var marker = x < 24 && y < 12;
                    pixels[offset] = marker ? (byte)0 : (byte)255;
                    pixels[offset + 1] = 0;
                    pixels[offset + 2] = marker ? (byte)255 : (byte)0;
                    pixels[offset + 3] = 255;
                }
            }

            return new VideoFrameResult(new DecodedFrame(pixels, width, height, 1000, rotation), null, 1000);
        }
    }
}
