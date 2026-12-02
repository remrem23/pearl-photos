namespace PearlPhotos.Core;

/// <summary>
/// Process-local counters for performance diagnostics (Diagnostics → Performance, the benchmark commands and the
/// --performance-run harness). In memory only: never persisted, never sent anywhere.
/// </summary>
public static class PerformanceCounters
{
    private static long dbConnectionsOpened;
    private static long catalogQueries;
    private static long catalogQueryTicks;
    private static long lastCatalogQueryTicks;
    private static long thumbnailDecodes;
    private static long thumbnailMemoryHits;
    private static long thumbnailMemoryMisses;
    private static long uiBatches;
    private static long uiBatchItems;
    private static long viewerImages;
    private static long lastViewerImageTicks;

    public static long DbConnectionsOpened => Interlocked.Read(ref dbConnectionsOpened);

    public static long CatalogQueries => Interlocked.Read(ref catalogQueries);

    public static double CatalogQueryTotalMs => TimeSpan.FromTicks(Interlocked.Read(ref catalogQueryTicks)).TotalMilliseconds;

    public static double LastCatalogQueryMs => TimeSpan.FromTicks(Interlocked.Read(ref lastCatalogQueryTicks)).TotalMilliseconds;

    public static long ThumbnailDecodes => Interlocked.Read(ref thumbnailDecodes);

    public static long ThumbnailMemoryHits => Interlocked.Read(ref thumbnailMemoryHits);

    public static long ThumbnailMemoryMisses => Interlocked.Read(ref thumbnailMemoryMisses);

    public static long UiBatches => Interlocked.Read(ref uiBatches);

    public static long UiBatchItems => Interlocked.Read(ref uiBatchItems);

    public static long ViewerImagesShown => Interlocked.Read(ref viewerImages);

    public static double LastViewerImageMs => TimeSpan.FromTicks(Interlocked.Read(ref lastViewerImageTicks)).TotalMilliseconds;

    /// <summary>Time from a viewer navigation to its final picture on screen.</summary>
    public static void ViewerImageShown(TimeSpan elapsed)
    {
        Interlocked.Increment(ref viewerImages);
        Interlocked.Exchange(ref lastViewerImageTicks, elapsed.Ticks);
    }

    public static void DbConnectionOpened() => Interlocked.Increment(ref dbConnectionsOpened);

    public static void CatalogQuery(TimeSpan elapsed)
    {
        Interlocked.Increment(ref catalogQueries);
        Interlocked.Add(ref catalogQueryTicks, elapsed.Ticks);
        Interlocked.Exchange(ref lastCatalogQueryTicks, elapsed.Ticks);
    }

    public static void ThumbnailDecoded() => Interlocked.Increment(ref thumbnailDecodes);

    public static void ThumbnailMemoryHit() => Interlocked.Increment(ref thumbnailMemoryHits);

    public static void ThumbnailMemoryMiss() => Interlocked.Increment(ref thumbnailMemoryMisses);

    public static void UiBatch(int items)
    {
        Interlocked.Increment(ref uiBatches);
        Interlocked.Add(ref uiBatchItems, items);
    }

    public static PerformanceSnapshot Snapshot() => new(
        DbConnectionsOpened,
        CatalogQueries,
        CatalogQueryTotalMs,
        ThumbnailDecodes,
        ThumbnailMemoryHits,
        ThumbnailMemoryMisses,
        UiBatches,
        UiBatchItems,
        GC.CollectionCount(0),
        GC.CollectionCount(1),
        GC.CollectionCount(2),
        GC.GetTotalMemory(false),
        Environment.WorkingSet);
}

public sealed record PerformanceSnapshot(
    long DbConnectionsOpened,
    long CatalogQueries,
    double CatalogQueryTotalMs,
    long ThumbnailDecodes,
    long ThumbnailMemoryHits,
    long ThumbnailMemoryMisses,
    long UiBatches,
    long UiBatchItems,
    int Gen0Collections,
    int Gen1Collections,
    int Gen2Collections,
    long ManagedHeapBytes,
    long WorkingSetBytes)
{
    public PerformanceSnapshot Since(PerformanceSnapshot earlier) => this with
    {
        DbConnectionsOpened = DbConnectionsOpened - earlier.DbConnectionsOpened,
        CatalogQueries = CatalogQueries - earlier.CatalogQueries,
        CatalogQueryTotalMs = CatalogQueryTotalMs - earlier.CatalogQueryTotalMs,
        ThumbnailDecodes = ThumbnailDecodes - earlier.ThumbnailDecodes,
        ThumbnailMemoryHits = ThumbnailMemoryHits - earlier.ThumbnailMemoryHits,
        ThumbnailMemoryMisses = ThumbnailMemoryMisses - earlier.ThumbnailMemoryMisses,
        UiBatches = UiBatches - earlier.UiBatches,
        UiBatchItems = UiBatchItems - earlier.UiBatchItems,
        Gen0Collections = Gen0Collections - earlier.Gen0Collections,
        Gen1Collections = Gen1Collections - earlier.Gen1Collections,
        Gen2Collections = Gen2Collections - earlier.Gen2Collections
    };
}
