using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace PearlPhotos.Desktop;

/// <summary>The virtualized photo grid: sizing, position mapping, the sliding catalog window and viewport reports.</summary>
public partial class MainWindow
{
    private PhotoRowsPanel? photoRowsPanel;
    private bool catalogWindowExtensionRunning;
    private bool catalogWindowRecheck;
    private System.Windows.Threading.DispatcherTimer? catalogWindowRetryTimer;

    /// <summary>How many screens before the end of what is loaded the next page is asked for.</summary>
    private const double CatalogLookahead = 3;

    /// <summary>The grid's items panel (created by the ItemsControl template once the grid is shown).</summary>
    internal PhotoRowsPanel? PhotoRowsPanel
    {
        get
        {
            if (photoRowsPanel is null || !photoRowsPanel.IsLoaded)
            {
                photoRowsPanel = FindVisualChildren<PhotoRowsPanel>(TimelineGroupsControl).FirstOrDefault();
            }

            return photoRowsPanel;
        }
    }

    /// <summary>
    /// The grid's width changed (the window resized, or a label beside it grew a digit while a folder is added): tiles
    /// and every row above the screen change height, so the photo at the top of the screen is put back on its pixel (T95).
    /// </summary>
    private void TimelineGroupsControl_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || DataContext is not LibraryShellViewModel viewModel)
        {
            return;
        }

        var anchor = viewModel.IsCatalogViewVisible && PhotoRowsPanel is { } panel && panel.GridTopInScroller is { } gridTop
                     && LibraryScrollViewer.VerticalOffset + GalleryTopInset > gridTop
            ? CaptureGridAnchor(viewModel, panel)
            : null;
        var offsetBefore = LibraryScrollViewer.VerticalOffset;
        viewModel.UpdatePhotoGridWidth(e.NewSize.Width);
        if (anchor is { } kept)
        {
            RestoreAnchorAfterLayout(viewModel, kept, offsetBefore);
        }
    }

    /// <summary>
    /// The rows changed (a page loaded, the window merged, the width changed): once the layout pass has placed them (still
    /// before the frame is drawn; the panel's row positions are right only then), the photo noted before goes back on its
    /// pixel, and a smooth scroll in progress goes on from there (T37, T95).
    /// </summary>
    private void RestoreAnchorAfterLayout(LibraryShellViewModel viewModel, (string AssetId, double Delta) kept, double offsetBefore)
    {
        EventHandler? restore = null;
        restore = (_, _) =>
        {
            LayoutUpdated -= restore;
            viewModel.FlushPhotoGridRows();
            var localIndex = viewModel.IndexOfLoadedAsset(kept.AssetId);
            if (localIndex >= 0 && TryScrollGridToLocalIndex(viewModel, localIndex, kept.Delta, keepMotion: true, photoRow: true) is { } offsetAfter)
            {
                LibraryScrollViewer.ShiftMotion(offsetAfter - offsetBefore);
                NoteGridTop();
            }
        };
        LayoutUpdated += restore;
        LibraryScrollViewer.InvalidateMeasure();
    }

    /// <summary>The photo was put back on its pixel with the page as it is now: what changed above it is already counted.</summary>
    private void NoteGridTop() => lastGridTopInScroller = PhotoRowsPanel?.GridTopInScroller;

    private void OnTileThumbnailNeeded(string assetId)
        => Dispatcher.BeginInvoke(() =>
        {
            (DataContext as LibraryShellViewModel)?.UnsettleThumbnail(assetId);
            ScheduleThumbnailViewportReport();
        });

    /// <summary>Catalog position of the first photo row at the top of the view (exact, from the row layout).</summary>
    private long? GetGridTopCatalogIndex(LibraryShellViewModel viewModel)
    {
        if (!viewModel.IsCatalogViewVisible || PhotoRowsPanel is not { } panel)
        {
            return null;
        }

        viewModel.FlushPhotoGridRows();
        var rowIndex = panel.GetFirstVisibleRowIndex(GalleryTopInset);
        var rows = viewModel.PhotoGridRows;
        if (rowIndex < 0 || rowIndex >= rows.Count)
        {
            return null;
        }

        return rows[rowIndex].StartIndex;
    }

    /// <summary>
    /// The catalog position (fractional) at the top of the view (T37): the grid can stop anywhere in a row, so the year
    /// scrubber's capsule moves continuously. The view's top is under the stuck gallery toolbar (T41); while the toolbar
    /// stands in the page (the hero on screen): the first loaded photo.
    /// </summary>
    /// <param name="gridTop">The grid's top in the scroller, read once per scroll tick (null: not on screen).</param>
    private double GetCurrentCatalogPosition(LibraryShellViewModel viewModel, double? gridTop)
    {
        if (gridTop is { } top && PhotoRowsPanel is { } panel)
        {
            var gridTopValue = top;
            var geometry = panel.Geometry;
            if (geometry.RowCount > 0)
            {
                var y = LibraryScrollViewer.VerticalOffset + GalleryTopInset - gridTopValue;
                return y <= 0 ? viewModel.CatalogPageOffset : geometry.PositionAt(y);
            }
        }

        return GetCurrentCatalogIndex(viewModel);
    }

    /// <summary>The scroller offset that puts catalog position <paramref name="position"/> at the top of the view (under the
    /// stuck gallery toolbar), to the pixel.</summary>
    private double? GetOffsetForCatalogPosition(double position)
    {
        if (PhotoRowsPanel is not { } panel || panel.GridTopInScroller is not { } gridTop)
        {
            return null;
        }

        var geometry = panel.Geometry;
        return geometry.RowCount == 0 ? null : Math.Max(0, gridTop + geometry.OffsetOfPosition(position) - GalleryTopInset);
    }

    /// <summary>
    /// A far jump landed at once: the grid comes in with a short fade (180 ms from 35 %), instead of rushing past thousands
    /// of rows. Nothing with Windows animations off.
    /// </summary>
    private void FadeInGrid()
    {
        if (!SmoothScrollViewer.MotionAllowed())
        {
            return;
        }

        TimelineGroupsControl.BeginAnimation(
            OpacityProperty,
            new DoubleAnimation(0.35, 1, new Duration(TimeSpan.FromMilliseconds(180))) { EasingFunction = new QuadraticEase(), FillBehavior = FillBehavior.Stop });
    }

    /// <summary>
    /// The day header that sticks to the top of the grid (T37): the day of the rows at the top of the view, once its own
    /// header has left the top; the next day's header pushes it up. Per scroll tick: one binary search; the header's
    /// content changes only when the day does.
    /// </summary>
    private void UpdateStickyDayHeader(LibraryShellViewModel viewModel, double? gridTop)
    {
        // Under the stuck gallery toolbar (T41), never over it.
        var inset = GalleryTopInset;
        var state = StickyHeaderState.None;
        if (viewModel.IsCatalogViewVisible && gridTop is { } top && PhotoRowsPanel is { } panel)
        {
            var y = LibraryScrollViewer.VerticalOffset + inset - top;
            state = panel.Geometry.StickyAt(y, StickyDayHeader.Height);
            if (state.IsVisible && IsFirstDayHeaderStillShown(panel.Geometry, state.HeaderRow, y))
            {
                state = StickyHeaderState.None;
            }
        }

        if (!state.IsVisible || state.HeaderRow >= TimelineGroupsControl.Items.Count
            || TimelineGroupsControl.Items[state.HeaderRow] is not PhotoGridDateRow day)
        {
            if (StickyDayHeader.Visibility != Visibility.Collapsed)
            {
                StickyDayHeader.Visibility = Visibility.Collapsed;
            }

            UpdateBubbleKeepOut(gridTop, stickyBottom: 0);
            return;
        }

        if (!ReferenceEquals(StickyDayHeader.DataContext, day))
        {
            StickyDayHeader.DataContext = day;
            StickyHeaderChanges++;
        }

        // On whole device pixels: the band's text moved by a fraction of a pixel draws ragged (T43).
        StickyDayHeaderOffset.Y = SnapToDevicePixels(inset + state.Push);
        if (StickyDayHeader.Visibility != Visibility.Visible)
        {
            StickyDayHeader.Visibility = Visibility.Visible;
        }

        UpdateBubbleKeepOut(gridTop, stickyBottom: StickyDayHeaderOffset.Y + StickyDayHeader.Height);
    }

    /// <summary>
    /// At the very top of the grid (All photos just opened, the capsule stuck) the first day's own header is still on
    /// screen, only its top edge under the capsule: the pill would say the same day twice (T52). It shows once at least
    /// half of that header has gone under. The handoff between days further down (T37) is unchanged.
    /// </summary>
    internal static bool IsFirstDayHeaderStillShown(PhotoGridGeometry geometry, int headerRow, double y)
    {
        if (y - geometry.TopOf(headerRow) >= FirstDayHeaderRevealDepth)
        {
            return false;
        }

        for (var row = 0; row < headerRow; row++)
        {
            if (geometry.IsHeader(row))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Half of a day header's 42 px.</summary>
    internal const double FirstDayHeaderRevealDepth = 21;

    private readonly List<(double Top, double Bottom)> bubbleKeepOut = [];

    /// <summary>
    /// The scrubber's month bubble keeps off what it would cover (T43): above the bottom of the gallery's toolbar (and the
    /// hero above it) and of the sticky day header, and off the day headers on screen (their count is at the right edge,
    /// beside the scrubber). In the scrubber's coordinates.
    /// </summary>
    private void UpdateBubbleKeepOut(double? gridTop, double stickyBottom)
    {
        var top = YearScrubber.Margin.Top;
        var limitInView = stickyBottom;
        if (GalleryToolbarHost.IsVisible)
        {
            limitInView = Math.Max(limitInView, GalleryToolbarOffset.Y + GalleryToolbar.ActualHeight);
        }

        bubbleKeepOut.Clear();
        if (gridTop is { } grid && PhotoRowsPanel is { } panel && panel.Geometry is { RowCount: > 0 } geometry)
        {
            var offset = LibraryScrollViewer.VerticalOffset;
            var viewport = LibraryScrollViewer.ViewportHeight;
            for (var row = geometry.RowAt(Math.Max(0, offset - grid)); row < geometry.RowCount; row++)
            {
                var rowTop = grid - offset + geometry.TopOf(row);
                if (rowTop > viewport)
                {
                    break;
                }

                if (geometry.IsHeader(row))
                {
                    bubbleKeepOut.Add((rowTop - top, rowTop + geometry.HeightOf(row) - top));
                }
            }
        }

        YearScrubber.BubbleKeepOut = bubbleKeepOut;
        YearScrubber.BubbleTopLimit = limitInView > 0 ? limitInView - top + StickyBubbleGap : 0;
        YearScrubber.RefreshBubble();
    }

    /// <summary>A position in this window's units on the device-pixel grid (at 125 % a whole unit is 1.25 px).</summary>
    internal double SnapToDevicePixels(double value)
    {
        var scale = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleY;
        return Math.Round(value * scale) / scale;
    }

    /// <summary>Space between the sticky header's band and the scrubber's bubble below it.</summary>
    private const double StickyBubbleGap = 4;

    /// <summary>How many times the sticky header showed another day (design capture and Diagnostics).</summary>
    internal int StickyHeaderChanges { get; private set; }

    /// <summary>
    /// Scrolls so the row with the photo at <paramref name="localIndex"/> (in the loaded window) is at the top, plus
    /// <paramref name="delta"/> pixels into it. Returns the offset it scrolled to.
    /// </summary>
    /// <param name="photoRow">The photo's own row even with no <paramref name="delta"/> (not its day's header above it).</param>
    private double? TryScrollGridToLocalIndex(LibraryShellViewModel viewModel, long localIndex, double delta = 0, bool keepMotion = false, bool photoRow = false)
    {
        if (PhotoRowsPanel is not { } panel)
        {
            return null;
        }

        viewModel.FlushPhotoGridRows();
        var rows = viewModel.PhotoGridRows;
        if (rows.Count == 0)
        {
            return null;
        }

        var rowIndex = PhotoGridRowBuilder.FindRowForTile(rows, (int)Math.Clamp(viewModel.CatalogPageOffset + localIndex, 0, int.MaxValue));
        if (delta != 0 || photoRow)
        {
            // Anchoring keeps the exact tile row in place, not its date header.
            while (rowIndex < rows.Count - 1 && rows[rowIndex] is PhotoGridDateRow)
            {
                rowIndex++;
            }
        }

        if (panel.GetScrollOffsetForRow(rowIndex) is not { } offset)
        {
            return null;
        }

        var target = Math.Max(0, offset + delta);
        if (keepMotion)
        {
            // Rows above changed: the view stays on the same pixel, a smooth scroll in progress goes on from there.
            LibraryScrollViewer.ScrollToVerticalOffset(target);
        }
        else
        {
            LibraryScrollViewer.JumpTo(target);
        }

        return target;
    }

    /// <summary>
    /// Loads the next or previous catalog page when the view comes within three screens of the loaded edge, and
    /// keeps the photo at the top of the view in the same place while rows are added above or dropped.
    /// </summary>
    private async void ExtendCatalogWindowIfNeeded(LibraryShellViewModel viewModel)
    {
        if (catalogWindowExtensionRunning || viewModel.IsCatalogWindowLoading)
        {
            // Looked at again when that load is in (the view may still be at the edge then, with nothing scrolling).
            catalogWindowRecheck = true;
            return;
        }

        if (!viewModel.IsCatalogViewVisible || PhotoRowsPanel is not { } panel || LibraryScrollViewer.ViewportHeight <= 0)
        {
            return;
        }

        // Three screens ahead: the next page is in before a quick wheel reaches the end of what is loaded (the wheel's
        // glide stops at that end and does not wait for the page).
        var viewport = LibraryScrollViewer.ViewportHeight;
        var nearEnd = viewModel.CanLoadMoreAssets
                      && LibraryScrollViewer.VerticalOffset + viewport >= LibraryScrollViewer.ExtentHeight - viewport * CatalogLookahead;
        var gridTop = panel.GetScrollOffsetForRow(0);
        var nearStart = !nearEnd && viewModel.CatalogPageOffset > 0 && gridTop is { } top
                        && LibraryScrollViewer.VerticalOffset - top < viewport * CatalogLookahead;
        if (!nearEnd && !nearStart)
        {
            return;
        }

        if (nearStart && !LibraryScrollViewer.MovedByHand
            && panel.GridTopInScroller is { } gridTopInScroller && LibraryScrollViewer.VerticalOffset + GalleryTopInset <= gridTopInScroller)
        {
            // T181: the top of the page is on screen (Home, All Photos' anchor, a jump to the start) with the loaded window
            // in the middle of the library: the library's start, in one load. Page by page (T178 keeps the view at the
            // top, so it stayed near the start of each new window) the photos under the toolbar changed every 100 ms
            // until the very start ("the strip runs up by itself"), and the loads kept the catalog busy.
            catalogWindowExtensionRunning = true;
            try
            {
                await viewModel.NavigatePhotoTimelineAsync(0).ConfigureAwait(true);
            }
            catch (Exception)
            {
                // The window stays as it was; the next scroll tries again.
            }
            finally
            {
                catalogWindowExtensionRunning = false;
            }

            ScheduleThumbnailViewportReport();
            SchedulePhotoYearTimelineRefresh();
            return;
        }

        // The anchor is noted right before the rows change (the view may scroll while the page loads), so the very pixel
        // at the top stays there; a smooth scroll in progress moves along with it.
        (string AssetId, double Delta)? anchor = null;
        var offsetBefore = 0d;
        var extended = false;
        catalogWindowExtensionRunning = true;
        catalogWindowRecheck = false;
        try
        {
            extended = await viewModel.ExtendCatalogWindowAsync(forward: nearEnd, beforeApply: () =>
            {
                // T178: not while the top of the page is on screen (as T95 keeps the grid): there the page itself grows,
                // and the view stays at the top. Keeping the photo's pixel moved a view just sent to the top (Home, a
                // jump to the start) 40,000 px down when the page above came in after it, and the capsule stuck there.
                // T181b: a view scrolled there by hand keeps its photo (T37) at the top too.
                anchor = !LibraryScrollViewer.MovedByHand && panel.GridTopInScroller is { } gridTopNow && LibraryScrollViewer.VerticalOffset + GalleryTopInset <= gridTopNow
                    ? null
                    : CaptureGridAnchor(viewModel, panel);
                offsetBefore = LibraryScrollViewer.VerticalOffset;
            }).ConfigureAwait(true);
            if (extended && anchor is { } kept)
            {
                RestoreAnchorAfterLayout(viewModel, kept, offsetBefore);
            }
        }
        catch (Exception)
        {
            // A failed page load leaves the loaded window as it was; the next scroll tries again.
        }
        finally
        {
            catalogWindowExtensionRunning = false;
        }

        ScheduleThumbnailViewportReport();
        SchedulePhotoYearTimelineRefresh();
        if (extended || catalogWindowRecheck)
        {
            // Still near the edge (a fast scroll, a wheel waiting at the end): the next page, without waiting for a scroll.
            catalogWindowRecheck = false;
            _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => ExtendCatalogWindowIfNeeded(viewModel));
        }
        else
        {
            // Not loaded now (the library was busy): try again shortly, as long as the view is near the edge.
            catalogWindowRetryTimer ??= CreateCatalogWindowRetryTimer();
            catalogWindowRetryTimer.Stop();
            catalogWindowRetryTimer.Start();
        }
    }

    private System.Windows.Threading.DispatcherTimer CreateCatalogWindowRetryTimer()
    {
        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (DataContext is LibraryShellViewModel viewModel)
            {
                ExtendCatalogWindowIfNeeded(viewModel);
            }
        };
        return timer;
    }

    /// <summary>The wheel pushed past the end of what is loaded: load more there now (the next notch goes on into it).</summary>
    private void LibraryScrollViewer_EdgeReached(object? sender, bool atEnd)
    {
        if (DataContext is LibraryShellViewModel viewModel)
        {
            ExtendCatalogWindowIfNeeded(viewModel);
        }
    }

    private double? lastGridTopInScroller;
    private double lastGalleryAnchorHeight;

    /// <summary>
    /// Something above the grid changed its height while the person looks into the grid (the hero's counts growing while a
    /// folder is added, a notice coming or going): the view moves by the same height, so the photos on screen stay where
    /// they are (T95). Not while the top of the page is on screen (the page itself grows there), and not for a scroll.
    /// T161: not for the stuck toolbar's own room either. The Filters row (or a banner, a selection bar) makes the stuck
    /// toolbar taller and its room in the page with it: the grid moving down by that height is what keeps the photos under
    /// the toolbar instead of behind it ("29 March" showed through the glass). True when it moved the view.
    /// </summary>
    private bool KeepGridInPlace(double? gridTop, ScrollChangedEventArgs e)
    {
        var before = lastGridTopInScroller;
        lastGridTopInScroller = gridTop;
        var anchorHeight = PhotoGridAnchor.ActualHeight;
        var toolbarGrew = galleryToolbarStuck ? anchorHeight - lastGalleryAnchorHeight : 0;
        lastGalleryAnchorHeight = anchorHeight;
        if (gridTop is not { } now || before is not { } was || e.VerticalChange != 0
            || LibraryScrollViewer.VerticalOffset + GalleryTopInset <= was)
        {
            return false;
        }

        var moved = now - was - toolbarGrew;
        if (Math.Abs(moved) < 0.5)
        {
            return false;
        }

        LibraryScrollViewer.ScrollToVerticalOffset(LibraryScrollViewer.VerticalOffset + moved);
        LibraryScrollViewer.ShiftMotion(moved);
        return true;
    }

    private (string AssetId, double Delta)? mergeAnchor;
    private double mergeOffsetBefore;

    /// <summary>The photos of the two top rows on screen, top left first (T95: the merge keeps the first unchanged one in place).</summary>
    private IReadOnlyList<string> GetTopRowsAssetIds(LibraryShellViewModel viewModel)
    {
        if (!viewModel.IsCatalogViewVisible || PhotoRowsPanel is not { } panel)
        {
            return [];
        }

        viewModel.FlushPhotoGridRows();
        var rows = viewModel.PhotoGridRows;
        var ids = new List<string>();
        var tileRows = 0;
        for (var rowIndex = Math.Max(0, panel.GetFirstVisibleRowIndex(GalleryTopInset)); rowIndex < rows.Count && tileRows < 2; rowIndex++)
        {
            switch (rows[rowIndex])
            {
                case PhotoGridTileRow tileRow:
                    ids.AddRange(tileRow.Tiles.Select(tile => tile.AssetId));
                    tileRows++;
                    break;
                case PhotoGridListRow listRow:
                    ids.Add(listRow.Tile.AssetId);
                    tileRows++;
                    break;
            }
        }

        return ids;
    }

    /// <summary>The window is about to be merged in place (T95): where the row of the photo that stays is, to the pixel.</summary>
    private void ViewModel_GridRowsChanging(object? sender, EventArgs e)
    {
        mergeAnchor = null;
        mergeOffsetBefore = LibraryScrollViewer.VerticalOffset;
        if (sender is not LibraryShellViewModel { IsCatalogViewVisible: true, MergeAnchorAssetId: { } assetId } viewModel || PhotoRowsPanel is not { } panel)
        {
            return;
        }

        viewModel.FlushPhotoGridRows();
        var local = viewModel.IndexOfLoadedAsset(assetId);
        if (local < 0)
        {
            return;
        }

        var rows = viewModel.PhotoGridRows;
        var rowIndex = PhotoGridRowBuilder.FindRowForTile(rows, viewModel.CatalogPageOffset + local);
        // The photo's own row, not its day's header (the way back below finds the same row).
        while (rowIndex < rows.Count - 1 && rows[rowIndex] is PhotoGridDateRow)
        {
            rowIndex++;
        }

        if (panel.GetScrollOffsetForRow(rowIndex) is { } rowOffset)
        {
            mergeAnchor = (assetId, LibraryScrollViewer.VerticalOffset - rowOffset);
        }
    }

    /// <summary>
    /// Merged: that photo goes back on the same pixel, whatever was added above or below it, or moved away by a capture
    /// date; a smooth scroll in progress goes on from there (T37). Rows that changed off screen move freely.
    /// </summary>
    private void ViewModel_GridRowsChanged(object? sender, EventArgs e)
    {
        if (sender is not LibraryShellViewModel viewModel || mergeAnchor is not { } kept)
        {
            return;
        }

        mergeAnchor = null;
        RestoreAnchorAfterLayout(viewModel, kept, mergeOffsetBefore);

        SchedulePhotoYearTimelineRefresh();
        ScheduleThumbnailViewportReport();
    }

    /// <summary>The first photo row at the top of the view and how far the view is scrolled into it.</summary>
    private (string AssetId, double Delta)? CaptureGridAnchor(LibraryShellViewModel viewModel, PhotoRowsPanel panel)
    {
        viewModel.FlushPhotoGridRows();
        var rows = viewModel.PhotoGridRows;
        var rowIndex = panel.GetFirstVisibleRowIndex(GalleryTopInset);
        if (rowIndex < 0)
        {
            return null;
        }

        while (rowIndex < rows.Count && rows[rowIndex] is PhotoGridDateRow)
        {
            rowIndex++;
        }

        var tile = rowIndex < rows.Count ? rows[rowIndex] switch
        {
            PhotoGridTileRow tileRow when tileRow.Tiles.Count > 0 => tileRow.Tiles[0],
            PhotoGridListRow listRow => listRow.Tile,
            _ => null
        } : null;
        if (tile is null || panel.GetScrollOffsetForRow(rowIndex) is not { } rowOffset)
        {
            return null;
        }

        return (tile.AssetId, LibraryScrollViewer.VerticalOffset - rowOffset);
    }

    /// <summary>The last scroll went down the grid (the rows ahead are below the screen).</summary>
    private bool scrollingDown = true;

    /// <summary>
    /// Tiles on screen, then the ones the person is scrolling towards (up to two screens ahead, nearest first), then
    /// half a screen behind (T95). Read from the realized rows only (the panel keeps at most about three screens of rows),
    /// so the cost does not depend on how many photos are loaded.
    /// </summary>
    private bool TryCollectGridViewport(List<string> visible, List<string> nearby)
    {
        if (DataContext is not LibraryShellViewModel { IsCatalogViewVisible: true } || PhotoRowsPanel is not { } panel)
        {
            return false;
        }

        var viewportHeight = LibraryScrollViewer.ViewportHeight;
        var ahead = new List<(double Distance, IReadOnlyList<LibraryAssetTileViewModel> Tiles)>();
        var behind = new List<(double Distance, IReadOnlyList<LibraryAssetTileViewModel> Tiles)>();
        foreach (var (element, item) in panel.RealizedRows)
        {
            IReadOnlyList<LibraryAssetTileViewModel> tiles = item switch
            {
                PhotoGridTileRow tileRow => tileRow.Tiles,
                PhotoGridListRow listRow => [listRow.Tile],
                _ => []
            };
            if (tiles.Count == 0)
            {
                continue;
            }

            Rect bounds;
            try
            {
                bounds = element.TransformToAncestor(LibraryScrollViewer).TransformBounds(new Rect(element.RenderSize));
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            if (bounds.Bottom >= 0 && bounds.Top <= viewportHeight)
            {
                AddNeeded(visible, tiles);
                continue;
            }

            var below = bounds.Top > viewportHeight;
            var distance = below ? bounds.Top - viewportHeight : -bounds.Bottom;
            var isAhead = below == scrollingDown;
            if (distance <= viewportHeight * (isAhead ? 2 : 0.5))
            {
                (isAhead ? ahead : behind).Add((distance, tiles));
            }
        }

        foreach (var (_, tiles) in ahead.OrderBy(row => row.Distance).Concat(behind.OrderBy(row => row.Distance)))
        {
            AddNeeded(nearby, tiles);
        }

        return true;

        static void AddNeeded(List<string> target, IReadOnlyList<LibraryAssetTileViewModel> tiles)
        {
            foreach (var tile in tiles)
            {
                if (tile.NeedsThumbnail)
                {
                    target.Add(tile.AssetId);
                }
            }
        }
    }
}
