using ImageMagick;
using PearlPhotos.Core;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// A real (synthetic, generated) HEIC through the whole pipeline: header metadata, dimensions, orientation,
/// thumbnail and cache. See Fixtures/Heic/README.md for its provenance.
/// </summary>
public sealed class HeicFixtureTests
{
    private const string FixtureName = "synthetic-irot-exif6.heic";

    private static string FixturePath => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Heic", FixtureName);

    [Fact]
    public void Bundled_decoder_reads_heic_without_a_windows_codec()
    {
        // HEIC is decoded by the libheif/libde265 build inside Magick.NET, so this holds on any machine, including
        // Windows without the "HEVC Video Extensions". If a future Magick.NET drops it, this fails loudly.
        Assert.True(MagickFormatInfo.Create(MagickFormat.Heic)?.SupportsReading);
        Assert.Equal(DisplayOrientation.Upright, ImageOrientationReader.Read(FixturePath));
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task Indexed_heic_gets_metadata_dimensions_upright_thumbnail_and_cache()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => File.Copy(FixturePath, Path.Combine(root, FixtureName)));
        var original = Path.Combine(fixture.SourceRoot, FixtureName);
        var hashBefore = await new FileHashService().ComputeSha256Async(original);

        await new MetadataBatchRunner(fixture.Paths).RunBatchAsync();
        var asset = Assert.Single(await fixture.ListCatalogAsync());

        // Header metadata: dimensions after the container rotation, capture date with its offset, camera fields.
        Assert.Equal("HEIC", asset.Format);
        Assert.Equal((32, 64), (asset.Width, asset.Height));
        Assert.Equal(DateTimeOffset.Parse("2024-05-06T05:08:09Z"), asset.TakenAtUtc);
        Assert.Equal("Pearl Test Fixture", asset.CameraMake);
        Assert.Equal("Synthetic HEIC", asset.CameraModel);

        var drained = await ThumbnailDrain.RunAsync(fixture.Paths);
        Assert.Equal(2, drained.Generated);
        Assert.Equal(0, drained.Failed + drained.Unsupported);

        asset = Assert.Single(await fixture.ListCatalogAsync());
        Assert.Equal(ThumbnailStatus.Completed, asset.SmallThumbnailStatus);
        Assert.StartsWith($"Cache/Thumbnails/v{ThumbnailRenderer.CacheVersion}/small/", asset.SmallThumbnailPath);
        using (var thumbnail = new MagickImage(Path.Combine(fixture.Paths.Root, asset.SmallThumbnailPath!.Replace('/', Path.DirectorySeparatorChar))))
        {
            // Turned exactly once: portrait, red half on top (the irot + EXIF 6 pair is not applied twice).
            Assert.True(thumbnail.Height > thumbnail.Width);
            var top = thumbnail.GetPixels().GetPixel((int)thumbnail.Width / 2, 2).ToColor()!;
            var bottom = thumbnail.GetPixels().GetPixel((int)thumbnail.Width / 2, (int)thumbnail.Height - 3).ToColor()!;
            Assert.True(top.R > 150 && top.B < 100, $"top {top}");
            Assert.True(bottom.B > 150 && bottom.R < 100, $"bottom {bottom}");
        }

        // Persistent cache: asking again is served from the cache, nothing is decoded.
        await using (var service = new ThumbnailService(fixture.Paths, options: new ThumbnailServiceOptions { EnableBacklog = false }))
        {
            await service.StartAsync();
            var update = await service.RequestAsync(asset.AssetId, ThumbnailVariant.Small, ThumbnailPriority.Visible);
            Assert.Equal(ThumbnailStatus.Completed, update.Status);
            Assert.Equal(1, service.GetStats().CacheHits);
            Assert.Equal(0, service.GetStats().Generated);
        }

        Assert.Equal(hashBefore, await new FileHashService().ComputeSha256Async(original));
    }
}
