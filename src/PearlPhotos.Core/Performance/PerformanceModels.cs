namespace PearlPhotos.Core;

public sealed record PerformanceBudget(
    string OperationName,
    int TargetMs,
    int WarningMs,
    string Notes);

public sealed record PerformanceSample(
    string OperationName,
    string? Module,
    string? OperationId,
    long DurationMs,
    DateTimeOffset CompletedAtUtc,
    bool ExceededWarning);

public sealed record PerformanceSummaryView(
    int LibraryAssetCount,
    long DatabaseSizeBytes,
    long ThumbnailCacheSizeBytes,
    int PendingJobsCount,
    int FailedJobsCount,
    int SlowOperationCount,
    long? LastCatalogQueryMs,
    long? LastSearchQueryMs,
    long? AverageThumbnailJobMs,
    long? LastImportScanMs);

public static class PerformanceBudgets
{
    public static readonly PerformanceBudget CatalogFirstPage = new(
        "CatalogQuery",
        TargetMs: 500,
        WarningMs: 1000,
        Notes: "First bounded catalog page for Library grid.");

    public static readonly PerformanceBudget SearchQuery = new(
        "SearchQuery",
        TargetMs: 500,
        WarningMs: 1000,
        Notes: "Basic filename/metadata search without OCR, faces, or semantic indexing.");

    public static readonly PerformanceBudget ThumbnailJob = new(
        "ThumbnailJob",
        TargetMs: 1500,
        WarningMs: 5000,
        Notes: "One background thumbnail job; grid must not wait for it.");

    public static readonly PerformanceBudget ImportScan = new(
        "ImportScan",
        TargetMs: 5000,
        WarningMs: 15000,
        Notes: "Folder/device scan should remain progress-friendly and not read full media contents.");

    public static readonly PerformanceBudget ViewerOpen = new(
        "ViewerOpen",
        TargetMs: 300,
        WarningMs: 1000,
        Notes: "Cached preview/open preparation for supported local media.");

    public static IReadOnlyList<PerformanceBudget> Defaults { get; } =
    [
        CatalogFirstPage,
        SearchQuery,
        ThumbnailJob,
        ImportScan,
        ViewerOpen
    ];

    public static PerformanceBudget Get(string operationName)
        => Defaults.FirstOrDefault(
                budget => string.Equals(budget.OperationName, operationName, StringComparison.OrdinalIgnoreCase))
            ?? new PerformanceBudget(operationName, TargetMs: 1000, WarningMs: 2500, Notes: "Default local operation budget.");
}

public interface IPerformanceMonitor
{
    IDisposable Measure(string operationName, string? module = null, string? operationId = null);

    IReadOnlyList<PerformanceSample> RecentSamples { get; }
}

public sealed class NullPerformanceMonitor : IPerformanceMonitor
{
    public static NullPerformanceMonitor Instance { get; } = new();

    public IReadOnlyList<PerformanceSample> RecentSamples => [];

    public IDisposable Measure(string operationName, string? module = null, string? operationId = null)
        => NullScope.Instance;

    private sealed class NullScope : IDisposable
    {
        public static NullScope Instance { get; } = new();

        public void Dispose()
        {
        }
    }
}
