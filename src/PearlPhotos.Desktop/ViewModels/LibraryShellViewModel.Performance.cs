using System.Diagnostics;
using System.Globalization;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Workers;

namespace PearlPhotos.Desktop;

/// <summary>Diagnostics → Performance: live local counters (never persisted, never uploaded).</summary>
public sealed partial class LibraryShellViewModel
{
    private string performanceDiagnosticsText = Strings.Library_PerformanceOpenSection;
    private PerformanceSnapshot? lastPerformanceSnapshot;
    private DateTime lastPerformanceSampleUtc;

    public string PerformanceDiagnosticsText
    {
        get => performanceDiagnosticsText;
        private set => SetProperty(ref performanceDiagnosticsText, value);
    }

    internal ThumbnailServiceStats? GetThumbnailServiceStats() => thumbnailService?.GetStats();

    internal void UpdatePerformanceDiagnostics(GridVisualStats grid, double framesPerSecond, double inputLatencyMs)
    {
        var now = DateTime.UtcNow;
        var snapshot = PerformanceCounters.Snapshot();
        var seconds = lastPerformanceSnapshot is null ? 1 : Math.Max(0.001, (now - lastPerformanceSampleUtc).TotalSeconds);
        var delta = lastPerformanceSnapshot is null ? null : snapshot.Since(lastPerformanceSnapshot);
        lastPerformanceSnapshot = snapshot;
        lastPerformanceSampleUtc = now;
        var thumbnails = GetThumbnailServiceStats();
        using var process = Process.GetCurrentProcess();
        var lines = new[]
        {
            $"Photo grid: {CatalogLoadedCount:N0} items loaded (from #{CatalogPageOffset + 1:N0}) of {PhotoTimelineTotalCount:N0}; {PhotoGridRows.Count:N0} rows, {grid.RealizedTiles:N0} tiles realized ({grid.TilesInViewport:N0} on screen); {grid.LoadedImages:N0} images; {grid.VisualElements:N0} visual elements",
            $"Thumbnail memory cache: {ThumbnailMemoryCacheDescription()}",
            thumbnails is null
                ? "Thumbnail service: not running"
                : $"Thumbnail queue: {thumbnails.Queued:N0} queued ({thumbnails.QueuedVisible:N0} visible, {thumbnails.QueuedBacklog:N0} backlog), {thumbnails.Processing} in progress; generated {thumbnails.Generated:N0}, failed {thumbnails.Failed:N0}",
            $"Background: {BackgroundWorkDescription()}; stepped aside for input {InteractionGovernor.Deferrals:N0} times",
            PerformanceCounters.ViewerImagesShown == 0
                ? "Viewer: not opened yet"
                : $"Viewer: last photo shown in {PerformanceCounters.LastViewerImageMs:0} ms ({PerformanceCounters.ViewerImagesShown:N0} shown)",
            delta is null
                ? "Database: measuring…"
                : $"Database: {delta.DbConnectionsOpened / seconds:0.#} connections/s, {delta.CatalogQueries / seconds:0.#} catalog queries/s, last catalog query {PerformanceCounters.LastCatalogQueryMs:0} ms",
            delta is null
                ? "UI updates: measuring…"
                : $"UI updates: {delta.UiBatches / seconds:0.#} batches/s ({delta.UiBatchItems / seconds:0.#} items/s); thumbnail decodes {delta.ThumbnailDecodes / seconds:0.#}/s",
            $"This page: {framesPerSecond:0} frames/s, input latency {inputLatencyMs:0} ms",
            string.Create(CultureInfo.InvariantCulture, $"Memory: working set {process.WorkingSet64 / 1048576d:0} MB, managed heap {GC.GetTotalMemory(false) / 1048576d:0} MB; GC gen0/1/2 {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}; handles {process.HandleCount}, threads {process.Threads.Count}")
        };
        PerformanceDiagnosticsText = string.Join(Environment.NewLine, lines);
    }

    private static string ThumbnailMemoryCacheDescription()
    {
        var cache = ThumbnailImageCache.Shared;
        return $"{cache.Count:N0} decoded, {cache.SizeBytes / 1048576d:0} of {cache.BudgetBytes / 1048576d:0} MB, {cache.PendingCount:N0} waiting; {PerformanceCounters.ThumbnailMemoryHits:N0} hits, {PerformanceCounters.ThumbnailMemoryMisses:N0} misses";
    }

    private string BackgroundWorkDescription()
        => IsLibraryIndexing ? LibraryIndexingStatus : "idle or running at background priority";
}
