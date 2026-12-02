using System.Diagnostics;

namespace PearlPhotos.Desktop;

/// <summary>
/// What the UI thread did between two frames, for the wheel benchmark (--wheel-benchmark): rows realized by the grid,
/// thumbnails handed to tiles, the scroll handlers. Off unless the benchmark turns it on; the counters are UI-thread
/// only and the benchmark's frame recorder reads and clears them once per frame. Nothing is written anywhere else.
/// </summary>
internal static class FrameProfiler
{
    public static bool Enabled { get; set; }

    /// <summary>Row containers prepared for another row (new or recycled) by the grid panel.</summary>
    public static int RowsRealized;

    /// <summary>Rows given back to the recycler.</summary>
    public static int RowsRecycled;

    /// <summary>Time in the grid panel's measure (realizing and measuring rows).</summary>
    public static long PanelMeasureTicks;

    /// <summary>Tiles told that their thumbnail is ready (one property change each).</summary>
    public static int ThumbnailsReady;

    /// <summary>Time telling them.</summary>
    public static long ThumbnailFlushTicks;

    /// <summary>Thumbnails handed to a tile's binding straight from memory.</summary>
    public static int ImagesAssigned;

    /// <summary>Time in the window's scroll handler (scrubber, sticky header, loading, viewport report).</summary>
    public static long ScrollHandlerTicks;

    /// <summary>T173: catalog windows loaded for the scrubber, the wait for the catalog, and the UI's part (tiles, rows).</summary>
    public static int WindowLoads;

    public static long WindowWaitTicks;

    public static long WindowUiTicks;

    /// <summary>The longest UI part of one window load.</summary>
    public static long WindowUiLongestTicks;

    public static long Now => Enabled ? Stopwatch.GetTimestamp() : 0;

    public static void AddPanelMeasure(long start) => PanelMeasureTicks += Stopwatch.GetTimestamp() - start;

    public static void AddThumbnailFlush(long start, int ready)
    {
        ThumbnailFlushTicks += Stopwatch.GetTimestamp() - start;
        ThumbnailsReady += ready;
    }

    public static void AddScrollHandler(long start) => ScrollHandlerTicks += Stopwatch.GetTimestamp() - start;

    public static double Ms(long ticks) => ticks * 1000d / Stopwatch.Frequency;

    public static void Reset()
    {
        RowsRealized = 0;
        RowsRecycled = 0;
        PanelMeasureTicks = 0;
        ThumbnailsReady = 0;
        ThumbnailFlushTicks = 0;
        ImagesAssigned = 0;
        ScrollHandlerTicks = 0;
        WindowLoads = 0;
        WindowWaitTicks = 0;
        WindowUiTicks = 0;
        WindowUiLongestTicks = 0;
    }

    public static void AddWindowLoad(long started, long waited)
    {
        if (started == 0)
        {
            return;
        }

        var now = Stopwatch.GetTimestamp();
        WindowLoads++;
        WindowWaitTicks += waited - started;
        WindowUiTicks += now - waited;
        WindowUiLongestTicks = Math.Max(WindowUiLongestTicks, now - waited);
    }
}
