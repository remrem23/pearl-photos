using PearlPhotos.Core;
using PearlPhotos.Diagnostics;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

public sealed class PerformanceHardeningTests
{
    [Trait("Category", "Slow")]
    [Fact]
    public async Task SyntheticLibraryBuilder_creates_bounded_catalog_fixture_without_media_files()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var result = await new SyntheticLibraryBuilder().CreateAsync(root, assetCount: 500);
            var paths = LibraryPaths.FromRoot(root);
            var summary = await new LibraryCatalogService().GetSummaryAsync(paths);
            var firstPage = await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(Limit: 50));
            var search = await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(SearchText: "IMG_0001", Limit: 20));

            Assert.Equal(500, result.AssetCount);
            Assert.Equal(500, summary.TotalAssets);
            Assert.Equal(50, firstPage.Count);
            Assert.NotEmpty(search);
            Assert.Empty(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Catalog_queries_use_limit_offset_for_synthetic_library()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            await new SyntheticLibraryBuilder().CreateAsync(root, assetCount: 450);
            var paths = LibraryPaths.FromRoot(root);
            var service = new LibraryCatalogService();

            var firstPage = await service.ListAssetsAsync(paths, new LibraryCatalogQuery(Limit: 200, Offset: 0));
            var secondPage = await service.ListAssetsAsync(paths, new LibraryCatalogQuery(Limit: 200, Offset: 200));

            Assert.Equal(200, firstPage.Count);
            Assert.Equal(200, secondPage.Count);
            Assert.Empty(firstPage.Select(asset => asset.AssetId).Intersect(secondPage.Select(asset => asset.AssetId)));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task PerformanceMonitor_records_slow_operation_diagnostic()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var writer = new DiagnosticEventWriter(new DiagnosticEventRepository(paths).AddAsync);
            var monitor = new PerformanceMonitor(writer);
            using (monitor.Measure("CatalogQuery", DiagnosticModules.Library, "test-slow-operation"))
            {
                await Task.Delay(1050);
            }

            var events = await new DiagnosticEventRepository(paths).ListRecentAsync(10);
            Assert.Contains(events, row => row.EventCode == DiagnosticEventCodes.CatalogQuerySlow);
            Assert.Contains(monitor.RecentSamples, row => row.OperationName == "CatalogQuery" && row.ExceededWarning);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task PerformanceSummary_reports_library_job_and_slow_counts()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            await new SyntheticLibraryBuilder().CreateAsync(root, assetCount: 25);
            var paths = LibraryPaths.FromRoot(root);
            await new DiagnosticEventRepository(paths).AddAsync(new DiagnosticEvent(
                Id: AssetId.New().Value,
                Severity: DiagnosticSeverity.Warning,
                Module: DiagnosticModules.Performance,
                EventCode: DiagnosticEventCodes.SearchQuerySlow,
                Message: "SearchQuery took 1200 ms; warning budget is 1000 ms.",
                CreatedAtUtc: DateTimeOffset.UtcNow));

            var summary = await new DiagnosticService().GetPerformanceSummaryAsync(paths);

            Assert.Equal(25, summary.LibraryAssetCount);
            Assert.True(summary.DatabaseSizeBytes > 0);
            Assert.Equal(1, summary.SlowOperationCount);
            Assert.Equal(1200, summary.LastSearchQueryMs);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task RetryFailedAsync_requeues_retryable_failed_jobs_only()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var repository = new JobRepository(paths);
            var now = DateTimeOffset.UtcNow;
            var retryable = NewFailedJob("retryable", attemptCount: 1, "temporary decode failure", now);
            var exhausted = NewFailedJob("exhausted", attemptCount: 3, "still failing", now);
            var permanent = NewFailedJob("permanent", attemptCount: 1, "Permanent failure: unsupported codec", now);
            var noHandler = NewFailedJob("nohandler", attemptCount: 1, "No job handler registered for job type 'Missing'.", now);
            await repository.AddAsync(retryable);
            await repository.AddAsync(exhausted);
            await repository.AddAsync(permanent);
            await repository.AddAsync(noHandler);

            var retried = await repository.RetryFailedAsync(limit: 10);

            Assert.Equal(1, retried);
            Assert.Equal(JobStatus.Pending, (await repository.GetByIdAsync(retryable.Id))!.Status);
            Assert.Equal(JobStatus.Failed, (await repository.GetByIdAsync(exhausted.Id))!.Status);
            Assert.Equal(JobStatus.Failed, (await repository.GetByIdAsync(permanent.Id))!.Status);
            Assert.Equal(JobStatus.Failed, (await repository.GetByIdAsync(noHandler.Id))!.Status);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    private static Job NewFailedJob(string idPrefix, int attemptCount, string lastError, DateTimeOffset now)
        => new(
            Id: $"{idPrefix}-{Guid.NewGuid():N}",
            JobType: JobTypes.ExtractMetadata,
            Status: JobStatus.Failed,
            CreatedAtUtc: now,
            UpdatedAtUtc: now,
            AssetId: null,
            Priority: 0,
            AttemptCount: attemptCount,
            LastError: lastError);
}
