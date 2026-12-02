using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PearlPhotos.Desktop;

/// <summary>What the photo grid has realized right now (measured from the visual tree).</summary>
public sealed record GridVisualStats(
    int RealizedTiles,
    int TilesInViewport,
    int ViewportTilesWithImage,
    int ViewportTilesWaiting,
    int LoadedImages,
    int VisualElements)
{
    /// <summary>Every tile on screen shows its preview (or a final "no preview" state).</summary>
    public bool ViewportReady => TilesInViewport > 0 && ViewportTilesWaiting == 0;
}

/// <summary>Measurement hooks for Diagnostics → Performance and the --performance-run harness.</summary>
public partial class MainWindow
{
    private System.Windows.Threading.DispatcherTimer? performanceDiagnosticsTimer;
    private PerformanceMonitor? performanceDiagnosticsMonitor;

    internal ScrollViewer PerformanceScroller => LibraryScrollViewer;

    /// <summary>The last scroll changes (performance run, T108: what goes round when the window never rests).</summary>
    internal static readonly Queue<string> RecentScrollChanges = new();

    private void NoteScrollChange(ScrollChangedEventArgs e)
    {
        lock (RecentScrollChanges)
        {
            RecentScrollChanges.Enqueue(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"[extent {e.ExtentHeight:0.##} ({e.ExtentHeightChange:+0.##;-0.##;0}), viewport {e.ViewportHeight:0.##} ({e.ViewportHeightChange:+0.##;-0.##;0}), offset {e.VerticalOffset:0.##} ({e.VerticalChange:+0.##;-0.##;0}), filler {GalleryBottomFiller.Height:0.##}/{GalleryBottomFiller.ActualHeight:0.##}, anchor {PhotoGridAnchor.ActualHeight:0.##}, toolbar {GalleryToolbarHost.ActualHeight:0.##} stuck {galleryToolbarStuck}]"));
            while (RecentScrollChanges.Count > 8)
            {
                RecentScrollChanges.Dequeue();
            }
        }
    }

    /// <summary>The catalog position at the top of the grid now (fractional; benchmarks: it does not jump when pages load above).</summary>
    internal double PerformanceCatalogPosition
        => DataContext is LibraryShellViewModel viewModel
            ? GetCurrentCatalogPosition(viewModel, viewModel.IsCatalogViewVisible ? PhotoRowsPanel?.GridTopInScroller : null)
            : 0;

    /// <summary>
    /// The first photo of the grid's top row and where that row's top is on screen (T95: the performance run checks that it
    /// stays put by itself while a folder is added). Null when the grid is not on screen.
    /// </summary>
    internal (string AssetId, double Top)? PerformanceFirstVisible
        => DataContext is LibraryShellViewModel { IsCatalogViewVisible: true } viewModel && PhotoRowsPanel is { } panel
           && CaptureGridAnchor(viewModel, panel) is { } anchor
            ? (anchor.AssetId, -anchor.Delta)
            : null;

    /// <summary>Where the top of the row with this loaded photo is on screen (tests: it stays put while the window is merged).</summary>
    internal double? PerformanceTopOf(string assetId)
    {
        if (DataContext is not LibraryShellViewModel viewModel || PhotoRowsPanel is not { } panel || viewModel.IndexOfLoadedAsset(assetId) is var local && local < 0)
        {
            return null;
        }

        viewModel.FlushPhotoGridRows();
        var rows = viewModel.PhotoGridRows;
        var rowIndex = PhotoGridRowBuilder.FindRowForTile(rows, viewModel.CatalogPageOffset + local);
        while (rowIndex < rows.Count - 1 && rows[rowIndex] is PhotoGridDateRow)
        {
            rowIndex++;
        }

        return panel.GetScrollOffsetForRow(rowIndex) is { } offset ? offset - LibraryScrollViewer.VerticalOffset : null;
    }

    /// <summary>Updates Diagnostics → Performance once a second, only while the Diagnostics page is open.</summary>
    private void StartPerformanceDiagnostics()
    {
        if (performanceDiagnosticsTimer is not null)
        {
            return;
        }

        performanceDiagnosticsTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        performanceDiagnosticsTimer.Tick += (_, _) =>
        {
            if (DataContext is not LibraryShellViewModel { IsLibraryHealthPage: true } viewModel)
            {
                // The frame monitor keeps WPF rendering every frame, so it runs only while it is being looked at.
                performanceDiagnosticsMonitor?.Dispose();
                performanceDiagnosticsMonitor = null;
                return;
            }

            if (performanceDiagnosticsMonitor is null)
            {
                performanceDiagnosticsMonitor = new PerformanceMonitor(Dispatcher);
                performanceDiagnosticsMonitor.Start();
            }

            viewModel.UpdatePerformanceDiagnostics(
                GetGridVisualStats(),
                performanceDiagnosticsMonitor.RecentFramesPerSecond,
                performanceDiagnosticsMonitor.LastInputLatencyMs);
        };
        performanceDiagnosticsTimer.Start();
        Closed += (_, _) =>
        {
            performanceDiagnosticsTimer.Stop();
            performanceDiagnosticsMonitor?.Dispose();
        };
    }

    /// <summary>Walks the realized visual tree of the photo grid. Cost is proportional to what is realized.</summary>
    internal GridVisualStats GetGridVisualStats()
    {
        var scroller = LibraryScrollViewer;
        if (scroller is null || !scroller.IsVisible)
        {
            return new GridVisualStats(0, 0, 0, 0, 0, 0);
        }

        var viewportHeight = scroller.ViewportHeight;
        int realized = 0, inViewport = 0, withImage = 0, waiting = 0, images = 0, visuals = 0;
        var pending = new Stack<DependencyObject>();
        pending.Push(scroller);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            visuals++;
            if (current is Image { Source: not null } or Border { Background: ImageBrush { ImageSource: not null } })
            {
                images++;
            }

            if (current is FrameworkElement { Tag: "AssetTile", DataContext: LibraryAssetTileViewModel tile } element)
            {
                realized++;
                if (element.IsVisible && IsInViewport(element, scroller, viewportHeight))
                {
                    inViewport++;
                    if (HasLoadedImage(element))
                    {
                        withImage++;
                    }
                    else if (tile.NeedsThumbnail || tile.HasThumbnail)
                    {
                        waiting++;
                    }
                }
            }

            var count = VisualTreeHelper.GetChildrenCount(current);
            for (var index = 0; index < count; index++)
            {
                pending.Push(VisualTreeHelper.GetChild(current, index));
            }
        }

        return new GridVisualStats(realized, inViewport, withImage, waiting, images, visuals);
    }

    /// <summary>
    /// A timeline navigation is waiting for its 140 ms pause or is loading the window: the grid hasn't landed yet
    /// (the performance run waits for this after a jump).
    /// </summary>
    internal bool IsTimelineNavigationPending => pendingTimelineNavigationIndex is not null || timelineNavigationTimer.IsEnabled || timelineNavigationRunning;

    /// <summary>Moves the grid to an absolute catalog position the way a click on the year scrubber does.</summary>
    internal void PerformanceJumpToIndex(long index)
    {
        if (DataContext is LibraryShellViewModel viewModel)
        {
            RequestTimelineNavigation(viewModel, Math.Clamp(index, 0, Math.Max(0, viewModel.PhotoTimelineTotalCount - 1)), continuous: true);
        }
    }

    /// <summary>Tiles currently on screen, top to bottom.</summary>
    internal IReadOnlyList<LibraryAssetTileViewModel> GetViewportTiles()
    {
        var result = new List<(double Top, double Left, LibraryAssetTileViewModel Tile)>();
        var scroller = LibraryScrollViewer;
        var pending = new Stack<DependencyObject>();
        pending.Push(scroller);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current is FrameworkElement { Tag: "AssetTile", DataContext: LibraryAssetTileViewModel tile } element)
            {
                if (element.IsVisible && IsInViewport(element, scroller, scroller.ViewportHeight))
                {
                    var bounds = element.TransformToAncestor(scroller).TransformBounds(new Rect(element.RenderSize));
                    result.Add((bounds.Top, bounds.Left, tile));
                }

                continue;
            }

            var count = VisualTreeHelper.GetChildrenCount(current);
            for (var index = 0; index < count; index++)
            {
                pending.Push(VisualTreeHelper.GetChild(current, index));
            }
        }

        return result.OrderBy(item => item.Top).ThenBy(item => item.Left).Select(item => item.Tile).ToList();
    }

    private static bool IsInViewport(FrameworkElement element, ScrollViewer scroller, double viewportHeight)
    {
        try
        {
            var bounds = element.TransformToAncestor(scroller).TransformBounds(new Rect(element.RenderSize));
            return bounds.Bottom > 0 && bounds.Top < viewportHeight;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static bool HasLoadedImage(DependencyObject root)
    {
        var pending = new Stack<DependencyObject>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current is Image { Source: not null, IsVisible: true })
            {
                return true;
            }

            if (current is Border { Background: ImageBrush { ImageSource: not null } })
            {
                return true;
            }

            var count = VisualTreeHelper.GetChildrenCount(current);
            for (var index = 0; index < count; index++)
            {
                pending.Push(VisualTreeHelper.GetChild(current, index));
            }
        }

        return false;
    }
}
