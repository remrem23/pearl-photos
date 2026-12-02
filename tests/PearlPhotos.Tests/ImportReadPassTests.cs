using ImageMagick;
using PearlPhotos.Core;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>T88: the import pass reads each new file once, for its details and its small thumbnail.</summary>
public sealed class ImportReadPassTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);

    [Fact]
    public void Without_disk_positions_files_are_read_by_folder_and_name_not_in_catalog_order()
    {
        // Files indexed together share one timestamp, so the catalog lists them by random id: the slowest order for a
        // hard disk. Where positions are not used (this SSD, a network share, a USB disk, a refused call), folder and name.
        var root = Path.Combine(Path.GetTempPath(), "pearl-order-" + Guid.NewGuid().ToString("N"));
        string[] paths =
        [
            Path.Combine(root, "2021", "b.jpg"),
            Path.Combine(root, "2020", "z.jpg"),
            Path.Combine(root, "2021", "A.jpg"),
            Path.Combine(root, "2020", "a.jpg"),
        ];

        var ordered = DiskReadOrder.Order(paths, path => path);

        Assert.Equal([paths[3], paths[1], paths[2], paths[0]], ordered);
    }

    [Fact]
    public async Task The_small_thumbnail_is_made_from_the_bytes_read_for_the_details_without_opening_the_file_again()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            for (var index = 0; index < 3; index++)
            {
                LivePhotoFixtures.CreateStill(Path.Combine(root, $"IMG_{index}.JPG"), null, captureTime: $"2022:03:0{index + 1} 10:00:00");
            }
        });
        // Enough slots for every file at once: with all of them busy a thumbnail would be queued and made by path later.
        await using var service = new ThumbnailService(
            fixture.Paths,
            options: new ThumbnailServiceOptions { EnableBacklog = false, ImportPassFeedsThumbnails = true, SourceRenderSlots = 8 });
        await service.StartAsync();
        var offered = new List<(string AssetId, byte[]? Bytes)>();
        var locks = new List<FileStream>();
        try
        {
            var runner = new MetadataBatchRunner(fixture.Paths, thumbnailSink: async (assetId, bytes, token) =>
            {
                // From here on nobody else may open the original: a second read by path would fail as locked.
                var asset = (await new AssetRepository(fixture.Paths).GetByIdAsync(assetId, token))!;
                var path = AssetOriginalPathResolver.ResolveAbsolutePath(fixture.Paths, asset);
                lock (locks)
                {
                    offered.Add((assetId, bytes));
                    locks.Add(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None));
                }

                await service.OfferSourceAsync(assetId, bytes, token);
            });

            Assert.Equal(3, await runner.RunBatchAsync());
            var updates = await Task.WhenAll(offered.Select(item => service.RequestAsync(item.AssetId, ThumbnailVariant.Small, ThumbnailPriority.Visible))).WaitAsync(Wait);

            Assert.All(offered, item => Assert.NotNull(item.Bytes));
            Assert.All(updates, update => Assert.Equal(ThumbnailStatus.Completed, update.Status));
            Assert.All(updates, update => Assert.True(File.Exists(update.AbsolutePath)));
            Assert.Equal(3, service.GetStats().Generated);
            var photo = (await fixture.ListCatalogAsync()).Single(asset => asset.OriginalFilename == "IMG_0.JPG");
            Assert.Equal(new DateTime(2022, 3, 1), photo.TakenAtUtc!.Value.Date);
        }
        finally
        {
            foreach (var stream in locks)
            {
                stream.Dispose();
            }
        }
    }

    [Fact]
    public async Task The_backlog_leaves_photos_waiting_for_details_to_the_import_pass()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_1.JPG"), null));
        var store = new ThumbnailStateStore(fixture.Paths);
        var retryBefore = DateTimeOffset.UtcNow.AddMinutes(1);

        Assert.Single(await store.ListBacklogAsync(10, retryBefore));
        Assert.Empty(await store.ListBacklogAsync(10, retryBefore, skipPendingDetails: true));

        await new MetadataBatchRunner(fixture.Paths).RunBatchAsync();

        Assert.Single(await store.ListBacklogAsync(10, retryBefore, skipPendingDetails: true));
    }

    [Fact]
    public async Task A_heic_preview_smaller_than_the_tile_is_never_used()
    {
        // The test HEIC's preview is 32 × 64, far below the 256 px tile: the tile comes from the full photo and is final.
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Heic", "synthetic-irot-exif6.heic"), Path.Combine(root, "IMG_7.HEIC")));
        await using var service = new ThumbnailService(fixture.Paths, options: new ThumbnailServiceOptions { EnableBacklog = false, ImportPassFeedsThumbnails = true });
        await service.StartAsync();
        var assetId = await fixture.AssetIdAsync("IMG_7.HEIC");
        var asset = (await new AssetRepository(fixture.Paths).GetByIdAsync(assetId))!;

        await service.OfferSourceAsync(assetId, await File.ReadAllBytesAsync(AssetOriginalPathResolver.ResolveAbsolutePath(fixture.Paths, asset)));
        var update = await service.RequestAsync(assetId, ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(Wait);

        Assert.Equal(ThumbnailStatus.Completed, update.Status);
        var state = await new ThumbnailStateStore(fixture.Paths).GetAsync(assetId, ThumbnailVariant.Small);
        Assert.False(state!.Fingerprint!.StartsWith(ThumbnailStateStore.ProvisionalFingerprintPrefix, StringComparison.Ordinal));
        Assert.Empty(await new ThumbnailStateStore(fixture.Paths).ListProvisionalAsync(10));
        using var tile = new MagickImage(update.AbsolutePath!);
        Assert.Equal((32u, 64u), (tile.Width, tile.Height));
    }
}
