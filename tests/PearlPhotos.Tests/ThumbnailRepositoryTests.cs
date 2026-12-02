using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

public sealed class ThumbnailRepositoryTests
{
    [Fact]
    public async Task ThumbnailRepository_upserts_updates_and_lists_missing_rows()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var asset = CreateAsset(AssetId.New().Value);
            await new AssetRepository(paths).AddAsync(asset);
            var repository = new ThumbnailRepository(paths);

            await repository.UpsertPendingAsync(asset.Id);
            await repository.UpsertPendingAsync(asset.Id);
            var pending = await repository.GetAsync(asset.Id);

            Assert.NotNull(pending);
            Assert.Equal(ThumbnailStatus.Pending, pending.SmallStatus);
            Assert.Equal(ThumbnailStatus.Pending, pending.MediumStatus);

            await repository.UpdateSmallAsync(asset.Id, ThumbnailStatus.Completed.ToString(), "Cache/Thumbnails/small/a.jpg");
            await repository.UpdateMediumAsync(asset.Id, ThumbnailStatus.Completed.ToString(), "Cache/Thumbnails/medium/a.jpg");

            var completed = await repository.GetAsync(asset.Id);
            var missing = await repository.ListMissingAsync();
            var allRows = await repository.ListAllAsync();

            Assert.Equal(ThumbnailStatus.Completed, completed?.SmallStatus);
            Assert.Equal("Cache/Thumbnails/small/a.jpg", completed?.SmallPath);
            Assert.Equal(ThumbnailStatus.Completed, completed?.MediumStatus);
            Assert.Equal("Cache/Thumbnails/medium/a.jpg", completed?.MediumPath);
            Assert.Empty(missing);
            Assert.Single(allRows);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task ListMissingAsync_returns_pending_rows()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var asset = CreateAsset(AssetId.New().Value);
            await new AssetRepository(paths).AddAsync(asset);
            var repository = new ThumbnailRepository(paths);
            await repository.UpsertPendingAsync(asset.Id);

            var missing = await repository.ListMissingAsync();

            Assert.Single(missing);
            Assert.Equal(asset.Id, missing[0].AssetId);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    private static Asset CreateAsset(string assetId)
        => new(
            Id: assetId,
            MediaType: MediaType.Photo,
            LibraryPath: $"Originals/Unknown/{assetId}.jpg",
            OriginalFilename: $"{assetId}.jpg",
            LibraryFilename: $"{assetId}.jpg",
            Extension: ".jpg",
            FileSize: 100,
            ImportedAtUtc: DateTimeOffset.Parse("2026-05-21T12:00:00Z"));
}
