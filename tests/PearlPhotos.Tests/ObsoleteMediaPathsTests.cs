using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// Regression coverage for the paths retired before the recovery work: per-asset thumbnail jobs (thumbnails come
/// only from the thumbnail service) and the unused Cache/VideoStills folder.
/// </summary>
public sealed class ObsoleteMediaPathsTests
{
    [Trait("Category", "Slow")]
    [Fact]
    public async Task Managed_import_queues_no_thumbnail_jobs_and_thumbnails_still_generate()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "one.png"));
            TestImageFactory.CreateJpeg(Path.Combine(source, "two.jpg"));
            var sourceBefore = LibraryRootIndexingTests.SnapshotFiles(source);

            var result = await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);

            Assert.Equal(2, result.ImportedCount);
            var jobs = await new JobRepository(paths).ListRecentAsync();
            Assert.DoesNotContain(jobs, job => JobTypes.IsRetired(job.JobType));
            Assert.Equal(2, jobs.Count(job => job.JobType == JobTypes.ExtractMetadata));
            Assert.Equal(2, (await new DiagnosticService().GetSummaryAsync(paths)).PendingThumbnailCount);

            // The current pipeline picks the pending thumbnail_status rows up.
            var drained = await ThumbnailDrain.RunAsync(paths);

            Assert.Equal(4, drained.Generated);
            foreach (var assetId in result.ImportedAssetIds)
            {
                var row = await new ThumbnailRepository(paths).GetAsync(assetId);
                Assert.Equal(ThumbnailStatus.Completed, row?.SmallStatus);
                Assert.Equal(ThumbnailStatus.Completed, row?.MediumStatus);
                Assert.StartsWith($"Cache/Thumbnails/v{ThumbnailRenderer.CacheVersion}/", row?.SmallPath);
            }

            var summary = await new DiagnosticService().GetSummaryAsync(paths);
            Assert.Equal(0, summary.PendingThumbnailCount);
            Assert.Equal(3, summary.PendingJobsCount); // two metadata jobs and one Live Photo pass
            Assert.Equal(sourceBefore, LibraryRootIndexingTests.SnapshotFiles(source));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Migration_011_retires_dead_thumbnail_jobs_and_keeps_real_work()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            await new LibraryManifestService().CreateManifestAsync(paths);
            await CreateV10Async(paths);

            var withRow = await AddOriginalAsync(paths, "with-row.jpg");
            var withoutRow = await AddOriginalAsync(paths, "without-row.jpg");
            await new ThumbnailRepository(paths).UpsertPendingAsync(withRow.Id);
            var originalsBefore = LibraryRootIndexingTests.SnapshotFiles(paths.Originals);

            await InsertJobAsync(paths, "small-pending", JobTypes.GenerateSmallThumbnail, withRow.Id, "Pending", null);
            await InsertJobAsync(paths, "medium-running", JobTypes.GenerateMediumThumbnail, withRow.Id, "Running", null);
            await InsertJobAsync(paths, "small-retrying", JobTypes.GenerateSmallThumbnail, withoutRow.Id, "Retrying", "timeout");
            await InsertJobAsync(paths, "medium-failed", JobTypes.GenerateMediumThumbnail, withoutRow.Id, "Failed", "decode");
            await InsertJobAsync(paths, "small-superseded", JobTypes.GenerateSmallThumbnail, withRow.Id, "Completed", "Superseded by the thumbnail service.");
            await InsertJobAsync(paths, "small-really-ran", JobTypes.GenerateSmallThumbnail, withRow.Id, "Completed", null);
            await InsertJobAsync(paths, "orphan-pending", JobTypes.GenerateSmallThumbnail, "asset-that-is-gone", "Pending", null);
            await InsertJobAsync(paths, "metadata-pending", JobTypes.ExtractMetadata, withRow.Id, "Pending", null);
            await InsertJobAsync(paths, "pair-failed", JobTypes.PairLivePhoto, null, "Failed", "boom");
            // The count the diagnostics summary shows, read straight from the old schema: the summary itself is made for
            // the current schema (T100 stage C: it leaves DVD parts out of its counts, a table of migration 22).
            await using (var connection = new SqliteConnectionFactory().CreateConnection(paths))
            {
                await connection.OpenAsync();
                await using var pending = connection.CreateCommand();
                pending.CommandText = "SELECT COUNT(*) FROM jobs WHERE status IN ('Pending', 'Retrying');";
                Assert.Equal(4L, Convert.ToInt64(await pending.ExecuteScalarAsync()));
            }

            await new LibraryDatabaseService().InitializeAsync(paths);

            var repository = new JobRepository(paths);
            foreach (var id in new[] { "small-pending", "medium-running", "small-retrying", "medium-failed", "small-superseded", "orphan-pending" })
            {
                var job = await repository.GetByIdAsync(id);
                Assert.Equal(JobStatus.Cancelled, job?.Status);
                Assert.Equal(Migration011RetireThumbnailJobs.RetiredReason, job?.LastError);
            }

            Assert.Equal(JobStatus.Completed, (await repository.GetByIdAsync("small-really-ran"))?.Status);
            Assert.Null((await repository.GetByIdAsync("small-really-ran"))?.LastError);
            Assert.Equal(JobStatus.Pending, (await repository.GetByIdAsync("metadata-pending"))?.Status);
            Assert.Equal(JobStatus.Failed, (await repository.GetByIdAsync("pair-failed"))?.Status);

            // No thumbnail is lost: the asset that only had a job now has thumbnail state for the service.
            Assert.Equal(ThumbnailStatus.Pending, (await new ThumbnailRepository(paths).GetAsync(withoutRow.Id))?.SmallStatus);

            var summary = await new DiagnosticService().GetSummaryAsync(paths);
            Assert.Equal(1, summary.PendingJobsCount);
            Assert.Equal(1, summary.FailedJobsCount);
            Assert.Equal(2, summary.PendingThumbnailCount);

            Assert.Equal(originalsBefore, LibraryRootIndexingTests.SnapshotFiles(paths.Originals));
            Assert.NotEmpty(Directory.EnumerateFiles(paths.DatabaseBackups, $"pre_migration_v10_to_v{LibraryDatabaseService.CurrentMigrations[^1].Version}_*.sqlite"));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task New_library_does_not_create_or_require_Cache_VideoStills()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            Assert.False(Directory.Exists(Path.Combine(paths.Cache, "VideoStills")));
            Assert.DoesNotContain(LibraryInfo.RequiredFolders, folder => folder.Contains("VideoStills", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(
                typeof(LibraryPaths).GetProperties(),
                property => property.Name.Contains("VideoStill", StringComparison.OrdinalIgnoreCase));
            Assert.True(new LibraryLayoutService().ValidateLayout(paths.Root).IsValid);

            // An older library that still has the folder stays valid and keeps it; nothing deletes it.
            var legacy = Directory.CreateDirectory(Path.Combine(paths.Cache, "VideoStills"));
            await new LibraryLayoutService().CreateLayoutAsync(paths.Root);
            Assert.True(legacy.Exists);
            Assert.True(new LibraryLayoutService().ValidateLayout(paths.Root).IsValid);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task Permanent_delete_wording_rule_matches_what_is_deleted_on_disk()
    {
        // Indexed library folder: the item leaves Pearl, the file stays on disk.
        await using (var fixture = await IndexedRootFixture.CreateAsync(root => TestImageFactory.CreateJpeg(Path.Combine(root, "kept.jpg"))))
        {
            var assetId = await fixture.AssetIdAsync("kept.jpg");
            var trash = new TrashService();
            await trash.MoveToTrashAsync(fixture.Paths, assetId);
            var item = Assert.Single(await trash.ListTrashAsync(fixture.Paths));
            Assert.True(item.OriginalStaysOnDiskAfterPermanentDelete);

            await trash.PermanentlyDeleteAsync(fixture.Paths, assetId, confirmPermanentDelete: true);

            Assert.True(File.Exists(Path.Combine(fixture.SourceRoot, "kept.jpg")));
            Assert.Empty(await trash.ListTrashAsync(fixture.Paths));
        }

        // Copy import into Pearl's Originals: the copy is deleted; the import source is untouched.
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreateJpeg(Path.Combine(source, "copied.jpg"));
            var result = await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);
            var assetId = Assert.Single(result.ImportedAssetIds);
            var trash = new TrashService();
            await trash.MoveToTrashAsync(paths, assetId);
            var item = Assert.Single(await trash.ListTrashAsync(paths));
            Assert.False(item.OriginalStaysOnDiskAfterPermanentDelete);
            var copy = Assert.Single(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));

            await trash.PermanentlyDeleteAsync(paths, assetId, confirmPermanentDelete: true);

            Assert.False(File.Exists(copy));
            Assert.True(File.Exists(Path.Combine(source, "copied.jpg")));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    private static async Task CreateV10Async(LibraryPaths paths)
    {
        var v10 = new LibraryDatabaseService(
            new SqliteConnectionFactory(),
            new DatabaseMigrationRunner([
                new Migration001InitialSchema(), new Migration002AllowDuplicateAssetHashes(), new Migration003LivePhotos(), new Migration004PerformanceIndexes(),
                new Migration005LibraryFolders(), new Migration006IPhoneSelectionAndScanState(), new Migration007IPhoneScanProvenance(),
                new Migration008AlbumsAndPhotoMetadata(), new Migration009LibraryRootsAndThumbnailState(), new Migration010LivePhotoEvidence()]));
        await v10.InitializeAsync(paths);
    }

    private static async Task<Asset> AddOriginalAsync(LibraryPaths paths, string name)
    {
        var relative = $"Originals/Unknown/{name}";
        var absolute = Path.Combine(paths.Root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(absolute)!);
        TestImageFactory.CreateJpeg(absolute);
        var asset = new Asset(AssetId.New().Value, MediaType.Photo, relative, name, name, ".jpg", new FileInfo(absolute).Length, DateTimeOffset.UtcNow);
        await new AssetRepository(paths).AddAsync(asset);
        return asset;
    }

    /// <summary>Writes a job row directly, the way older builds did (the repository now refuses retired types).</summary>
    private static async Task InsertJobAsync(LibraryPaths paths, string id, string jobType, string? assetId, string status, string? lastError)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            PRAGMA foreign_keys = OFF;
            INSERT INTO jobs (id, job_type, asset_id, status, priority, attempt_count, last_error, created_at_utc, updated_at_utc)
            VALUES ($id, $type, $asset, $status, 0, 0, $error, '2026-09-01T00:00:00.000Z', '2026-09-01T00:00:00.000Z');
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$type", jobType);
        command.Parameters.AddWithValue("$asset", (object?)assetId ?? DBNull.Value);
        command.Parameters.AddWithValue("$status", status);
        command.Parameters.AddWithValue("$error", (object?)lastError ?? DBNull.Value);
        await command.ExecuteNonQueryAsync();
    }
}
