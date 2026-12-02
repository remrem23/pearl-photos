using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

public sealed class JobRepositoryTests
{
    [Fact]
    public async Task JobRepository_can_add_get_and_list_by_asset()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var asset = CreateAsset("asset-job-1");
            await new AssetRepository(paths).AddAsync(asset);
            var repository = new JobRepository(paths);
            var job = CreateJob("job-1", JobTypes.ExtractMetadata, asset.Id, priority: 5);

            await repository.AddAsync(job);

            var byId = await repository.GetByIdAsync(job.Id);
            var byAsset = await repository.ListByAssetIdAsync(asset.Id);

            Assert.Equal(job, byId);
            Assert.Single(byAsset);
            Assert.Equal(job.Id, byAsset[0].Id);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task ListPendingAsync_orders_by_priority_desc_then_created_asc()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var repository = new JobRepository(paths);
            var timestamp = DateTimeOffset.Parse("2026-05-21T12:00:00Z");
            var lowPriority = CreateJob("low", JobTypes.ExtractMetadata, null, priority: 1, createdAtUtc: timestamp);
            var highLater = CreateJob("high-later", JobTypes.PairLivePhoto, null, priority: 10, createdAtUtc: timestamp.AddMinutes(1));
            var highEarlier = CreateJob("high-earlier", JobTypes.ExtractMetadata, null, priority: 10, createdAtUtc: timestamp.AddMinutes(-1));
            await repository.AddAsync(lowPriority);
            await repository.AddAsync(highLater);
            await repository.AddAsync(highEarlier);

            var pending = await repository.ListPendingAsync();

            Assert.Equal(["high-earlier", "high-later", "low"], pending.Select(job => job.Id).ToArray());
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task JobRepository_can_update_status_and_count_by_status()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var repository = new JobRepository(paths);
            var job = CreateJob("job-update", JobTypes.ExtractMetadata, null);
            await repository.AddAsync(job);

            await repository.UpdateAsync(job with
            {
                Status = JobStatus.Completed,
                UpdatedAtUtc = DateTimeOffset.Parse("2026-05-21T13:00:00Z")
            });

            var updated = await repository.GetByIdAsync(job.Id);
            Assert.Equal(JobStatus.Completed, updated?.Status);
            Assert.Equal(0, await repository.CountByStatusAsync(JobStatus.Pending));
            Assert.Equal(1, await repository.CountByStatusAsync(JobStatus.Completed));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task AddAsync_prevents_duplicate_unfinished_jobs_for_same_asset_and_type()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var asset = CreateAsset("asset-job-duplicate");
            await new AssetRepository(paths).AddAsync(asset);
            var repository = new JobRepository(paths);
            var first = CreateJob("job-first", JobTypes.ExtractMetadata, asset.Id);
            var duplicate = CreateJob("job-duplicate", JobTypes.ExtractMetadata, asset.Id);
            var afterCompletion = CreateJob("job-after-completion", JobTypes.ExtractMetadata, asset.Id);

            await repository.AddAsync(first);
            await repository.AddAsync(duplicate);

            var beforeCompletion = await repository.ListByAssetIdAsync(asset.Id);
            Assert.Single(beforeCompletion);
            Assert.Equal(first.Id, beforeCompletion[0].Id);

            await repository.UpdateAsync(first with
            {
                Status = JobStatus.Completed,
                UpdatedAtUtc = DateTimeOffset.Parse("2026-05-21T13:00:00Z")
            });
            await repository.AddAsync(afterCompletion);

            var after = await repository.ListByAssetIdAsync(asset.Id);
            Assert.Equal(2, after.Count);
            Assert.Contains(after, job => job.Id == afterCompletion.Id);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    private static Job CreateJob(
        string id,
        string jobType,
        string? assetId,
        int priority = 0,
        DateTimeOffset? createdAtUtc = null)
    {
        var created = createdAtUtc ?? DateTimeOffset.Parse("2026-05-21T12:00:00Z");
        return new Job(
            Id: id,
            JobType: jobType,
            Status: JobStatus.Pending,
            CreatedAtUtc: created,
            UpdatedAtUtc: created,
            AssetId: assetId,
            Priority: priority);
    }

    private static Asset CreateAsset(string id)
        => new(
            Id: id,
            MediaType: MediaType.Photo,
            LibraryPath: $"Originals/Unknown/{id}.jpg",
            OriginalFilename: $"{id}.jpg",
            LibraryFilename: $"{id}.jpg",
            Extension: ".jpg",
            FileSize: 100,
            ImportedAtUtc: DateTimeOffset.Parse("2026-05-21T12:00:00Z"));
}
