using System.Collections.Specialized;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace PearlPhotos.Desktop;

/// <summary>
/// Items panel of the photo grid: a vertical list of rows (date headers and rows of tiles) where only the rows on
/// screen, plus one screen above and below, exist as elements. Rows that leave that range give their elements back
/// to the generator, which reuses them for the rows that come in (recycling), so scrolling creates few elements and
/// the element count does not grow with the number of loaded photos.
/// </summary>
/// <remarks>
/// The panel sits inside the page's outer <see cref="ScrollViewer"/> (the grid scrolls together with the page
/// header), so it reads the visible range from that scroller instead of scrolling itself. Every row of one kind has
/// the same height (the tile height comes from the view model), so offsets are exact without measuring rows first.
/// </remarks>
public sealed class PhotoRowsPanel : VirtualizingPanel
{
    public static readonly DependencyProperty RowHeightProperty = DependencyProperty.Register(
        nameof(RowHeight),
        typeof(double),
        typeof(PhotoRowsPanel),
        new FrameworkPropertyMetadata(200d, FrameworkPropertyMetadataOptions.AffectsMeasure, OnHeightChanged));

    public static readonly DependencyProperty DateRowHeightProperty = DependencyProperty.Register(
        nameof(DateRowHeight),
        typeof(double),
        typeof(PhotoRowsPanel),
        new FrameworkPropertyMetadata(42d, FrameworkPropertyMetadataOptions.AffectsMeasure, OnHeightChanged));

    private ScrollViewer? scroller;
    private PhotoGridGeometry geometry = PhotoGridGeometry.Empty;
    private double[] offsets = [0d];
    private bool offsetsDirty = true;
    private int realizedFirst = -1;
    private int realizedLast = -1;
    private double lastWidth;

    public PhotoRowsPanel()
    {
        Loaded += (_, _) => AttachScroller();
        Unloaded += (_, _) => DetachScroller();
    }

    /// <summary>Height of a row of tiles (or of one list row), including the gap below it.</summary>
    public double RowHeight
    {
        get => (double)GetValue(RowHeightProperty);
        set => SetValue(RowHeightProperty, value);
    }

    /// <summary>Height of a date header row.</summary>
    public double DateRowHeight
    {
        get => (double)GetValue(DateRowHeightProperty);
        set => SetValue(DateRowHeightProperty, value);
    }

    /// <summary>Number of row elements that currently exist (for Diagnostics and tests).</summary>
    public int RealizedRowCount => InternalChildren.Count;

    /// <summary>Realized rows with their element, in order.</summary>
    public IEnumerable<(FrameworkElement Element, object Item)> RealizedRows
    {
        get
        {
            foreach (UIElement child in InternalChildren)
            {
                if (child is FrameworkElement element && ItemsControl.GetItemsOwner(this)?.ItemContainerGenerator.ItemFromContainer(element) is { } item
                    && item != DependencyProperty.UnsetValue)
                {
                    yield return (element, item);
                }
            }
        }
    }

    /// <summary>
    /// The rows as pixels (T37): row tops, pixel ↔ catalog position, the sticky day header. Rebuilt only when the rows or
    /// their heights change, never per scroll tick.
    /// </summary>
    public PhotoGridGeometry Geometry
    {
        get
        {
            EnsureOffsets();
            return geometry;
        }
    }

    /// <summary>How many times the geometry was built (tests: not per scroll frame).</summary>
    internal int GeometryBuilds { get; private set; }

    /// <summary>Where the grid's first row is in the outer scroller's content (its vertical offset that puts the grid at the top).</summary>
    public double? GridTopInScroller => scroller is not null && TryGetTopInViewport(out var top) ? scroller.VerticalOffset + top : null;

    /// <summary>Index of the row at the top of the visible area (or -1 when the panel is not on screen).</summary>
    /// <param name="topInset">How much of the view's top is covered (the stuck gallery toolbar): the row under it.</param>
    public int GetFirstVisibleRowIndex(double topInset = 0)
    {
        if (GetVisibleRange() is not { } range)
        {
            return -1;
        }

        EnsureOffsets();
        return FindRowAt(Math.Max(0, range.Top + topInset));
    }

    /// <summary>The outer scroller's vertical offset that puts the top of row <paramref name="rowIndex"/> at the top of the view.</summary>
    public double? GetScrollOffsetForRow(int rowIndex)
    {
        if (scroller is null || !TryGetTopInViewport(out var top))
        {
            return null;
        }

        EnsureOffsets();
        rowIndex = Math.Clamp(rowIndex, 0, Math.Max(0, offsets.Length - 2));
        return scroller.VerticalOffset + top + offsets[rowIndex];
    }

    /// <summary>The outer scroller's vertical offset of the bottom of row <paramref name="rowIndex"/> (top of the view).</summary>
    public double? GetScrollOffsetForRowEnd(int rowIndex)
    {
        if (scroller is null || !TryGetTopInViewport(out var top))
        {
            return null;
        }

        EnsureOffsets();
        if (offsets.Length < 2)
        {
            return null;
        }

        rowIndex = Math.Clamp(rowIndex, 0, offsets.Length - 2);
        return scroller.VerticalOffset + top + offsets[rowIndex + 1];
    }

    private bool keepsScreensAround = true;

    /// <summary>
    /// T173: whether a screen above and below the visible rows stays realized (the default). Off while the year scrubber
    /// is dragged over a large library: each window it lands in is new, and realizing three screens of rows there took
    /// about 100 ms a landing; only the visible ones are made then. Back on when the hand rests.
    /// </summary>
    public bool KeepsScreensAround
    {
        get => keepsScreensAround;
        set
        {
            if (keepsScreensAround != value)
            {
                keepsScreensAround = value;
                // While dragging, each frame's row budget starts again when the frame is drawn.
                if (value)
                {
                    CompositionTarget.Rendering -= FrameDrawn;
                }
                else
                {
                    CompositionTarget.Rendering += FrameDrawn;
                }

                frameSpent = 0;
                InvalidateMeasure();
            }
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var profiled = FrameProfiler.Now;
        try
        {
            return MeasureRows(availableSize);
        }
        finally
        {
            if (profiled != 0)
            {
                FrameProfiler.AddPanelMeasure(profiled);
            }
        }
    }

    private Size MeasureRows(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? lastWidth : availableSize.Width;
        lastWidth = width;
        _ = InternalChildren; // makes sure the generator is connected before it is used
        var itemCount = ItemsControl.GetItemsOwner(this)?.Items.Count ?? 0;
        EnsureOffsets();
        if (itemCount == 0)
        {
            realizedFirst = realizedLast = -1;
            return new Size(width, 0);
        }

        var (first, last) = GetDesiredRange(itemCount);
        var made = RealizeRange(first, last, width);
        RecycleOutside(first, last);
        realizedFirst = first;
        realizedLast = made;
        if (made < last)
        {
            // T173: the rest of the screen in the next frame (the frame shows the rows made so far).
            ContinueNextFrame();
        }

        return new Size(width, offsets[^1]);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var generator = ItemContainerGenerator;
        for (var childIndex = 0; childIndex < InternalChildren.Count; childIndex++)
        {
            var itemIndex = generator.IndexFromGeneratorPosition(new GeneratorPosition(childIndex, 0));
            if (itemIndex < 0 || itemIndex >= offsets.Length - 1)
            {
                continue;
            }

            InternalChildren[childIndex].Arrange(new Rect(0, offsets[itemIndex], finalSize.Width, offsets[itemIndex + 1] - offsets[itemIndex]));
        }

        return finalSize;
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        switch (args.Action)
        {
            case NotifyCollectionChangedAction.Remove:
            case NotifyCollectionChangedAction.Replace:
                // T173: the elements of rows that left the list are kept for the next new rows (see PhotoGridRowsControl).
                if (ItemsControl.GetItemsOwner(this) is PhotoGridRowsControl owner)
                {
                    for (var index = 0; index < args.ItemUICount && args.Position.Index + index < InternalChildren.Count; index++)
                    {
                        owner.Keep(InternalChildren[args.Position.Index + index]);
                    }
                }

                RemoveInternalChildRange(args.Position.Index, args.ItemUICount);
                break;
            case NotifyCollectionChangedAction.Move:
                RemoveInternalChildRange(args.OldPosition.Index, args.ItemUICount);
                break;
        }

        offsetsDirty = true;
        InvalidateMeasure();
        base.OnItemsChanged(sender, args);
    }

    protected override void OnClearChildren()
    {
        base.OnClearChildren();
        offsetsDirty = true;
        realizedFirst = realizedLast = -1;
    }

    private static void OnHeightChanged(DependencyObject owner, DependencyPropertyChangedEventArgs e)
        => ((PhotoRowsPanel)owner).offsetsDirty = true;

    private void AttachScroller()
    {
        DetachScroller();
        DependencyObject? current = VisualTreeHelper.GetParent(this);
        while (current is not null and not ScrollViewer)
        {
            current = VisualTreeHelper.GetParent(current);
        }

        scroller = current as ScrollViewer;
        if (scroller is not null)
        {
            scroller.ScrollChanged += Scroller_ScrollChanged;
        }

        InvalidateMeasure();
    }

    private void DetachScroller()
    {
        if (scroller is not null)
        {
            scroller.ScrollChanged -= Scroller_ScrollChanged;
            scroller = null;
        }
    }

    private void Scroller_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        var itemCount = ItemsControl.GetItemsOwner(this)?.Items.Count ?? 0;
        if (itemCount == 0)
        {
            return;
        }

        EnsureOffsets();
        if (continuePending)
        {
            // T173: the rest of the screen is made in the next frame already; not again in this one.
            return;
        }

        var (first, last) = GetDesiredRange(itemCount);
        if (first != realizedFirst || last != realizedLast)
        {
            InvalidateMeasure();
        }
    }

    private (int First, int Last) GetDesiredRange(int itemCount)
    {
        if (GetVisibleRange() is not { } visible)
        {
            // Not on screen yet (first layout): realize the first screenful so the page has its real height.
            var fallbackBottom = Math.Max(800d, scroller?.ViewportHeight ?? 0);
            return (0, Math.Min(itemCount - 1, FindRowAt(fallbackBottom)));
        }

        // One screen above and below stays realized so short scrolls reuse what exists (none while the year scrubber is
        // dragged: T173, every landing in a new place realizes only what is on screen).
        var cache = (visible.Bottom - visible.Top) * (KeepsScreensAround ? 1 : 0);
        var first = FindRowAt(Math.Max(0, visible.Top - cache));
        var last = FindRowAt(Math.Max(0, visible.Bottom + cache));
        return (Math.Clamp(first, 0, itemCount - 1), Math.Clamp(last, 0, itemCount - 1));
    }

    /// <summary>The part of the panel that is visible in the outer scroller, in panel coordinates.</summary>
    private (double Top, double Bottom)? GetVisibleRange()
    {
        if (scroller is null || scroller.ViewportHeight <= 0 || !TryGetTopInViewport(out var top))
        {
            return null;
        }

        var visibleTop = -top;
        var visibleBottom = visibleTop + scroller.ViewportHeight;
        if (visibleBottom < 0)
        {
            // The grid starts below the visible area (page header on screen): nothing but the first rows.
            visibleBottom = Math.Min(scroller.ViewportHeight, offsets[^1]);
            visibleTop = 0;
        }

        return (visibleTop, visibleBottom);
    }

    private bool TryGetTopInViewport(out double top)
    {
        top = 0;
        if (scroller is null || !IsVisible || PresentationSource.FromVisual(this) is null || !scroller.IsAncestorOf(this))
        {
            return false;
        }

        try
        {
            top = TransformToAncestor(scroller).Transform(new Point(0, 0)).Y;
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private void EnsureOffsets()
    {
        if (!offsetsDirty)
        {
            return;
        }

        var items = ItemsControl.GetItemsOwner(this)?.Items;
        var rows = new List<PhotoGridRow>(items?.Count ?? 0);
        if (items is not null)
        {
            foreach (var item in items)
            {
                if (item is PhotoGridRow row)
                {
                    rows.Add(row);
                }
            }
        }

        geometry = rows.Count == (items?.Count ?? 0)
            ? PhotoGridGeometry.Build(rows, RowHeight, DateRowHeight)
            : PhotoGridGeometry.Empty;
        offsets = geometry.TopsArray;
        GeometryBuilds++;
        offsetsDirty = false;
    }

    /// <summary>Row that contains panel coordinate <paramref name="y"/> (binary search over the row offsets).</summary>
    private int FindRowAt(double y)
    {
        int low = 0, high = offsets.Length - 2;
        if (high < 0)
        {
            return 0;
        }

        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (offsets[middle] <= y)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return low;
    }

    /// <summary>
    /// T173: while the year scrubber is dragged (<see cref="KeepsScreensAround"/> off) one frame makes rows for at most
    /// this long; the rest of the screen follows in the next frames, top to bottom. A landing in a new window made a
    /// screen of new rows in one frame (8 ms a row, 100 ms and more); now no frame of the drag waits for all of them.
    /// </summary>
    internal static readonly TimeSpan DragFrameBudget = TimeSpan.FromMilliseconds(24);

    private bool continuePending;

    /// <summary>Frames that left rows for the next one (tests).</summary>
    internal static int BudgetStops;

    /// <summary>Layout passes that made rows while dragging, and in all (tests).</summary>
    internal static int DragPasses, Passes;

    /// <summary>Time this frame already spent making rows (a frame may lay out more than once).</summary>
    private long frameSpent;

    private void FrameDrawn(object? sender, EventArgs e) => frameSpent = 0;

    private void ContinueNextFrame()
    {
        if (continuePending)
        {
            return;
        }

        continuePending = true;
        // Input runs after the frame is drawn (Render is higher): the next frame makes the next rows.
        _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
        {
            continuePending = false;
            InvalidateMeasure();
        }));
    }

    /// <summary>Realizes rows <paramref name="first"/> to <paramref name="last"/>; returns the last one made (fewer while dragging).</summary>
    private int RealizeRange(int first, int last, double width)
    {
        var budget = KeepsScreensAround ? 0 : (long)(DragFrameBudget.TotalSeconds * Stopwatch.Frequency);
        var started = Stopwatch.GetTimestamp();
        Passes++;
        DragPasses += budget > 0 ? 1 : 0;
        try
        {
            return RealizeRange(first, last, width, budget, started);
        }
        finally
        {
            frameSpent += Stopwatch.GetTimestamp() - started;
        }
    }

    private int RealizeRange(int first, int last, double width, long budget, long started)
    {
        var generator = ItemContainerGenerator;
        var start = generator.GeneratorPositionFromIndex(first);
        var childIndex = start.Offset == 0 ? start.Index : start.Index + 1;
        using (generator.StartAt(start, GeneratorDirection.Forward, allowStartAtRealizedItem: true))
        {
            for (var itemIndex = first; itemIndex <= last; itemIndex++, childIndex++)
            {
                if (budget > 0 && itemIndex > first && frameSpent + Stopwatch.GetTimestamp() - started > budget)
                {
                    BudgetStops++;
                    return itemIndex - 1;
                }

                if (generator.GenerateNext(out var newlyRealized) is not UIElement child)
                {
                    break;
                }

                var alreadyHere = childIndex < InternalChildren.Count && ReferenceEquals(InternalChildren[childIndex], child);
                if (!alreadyHere)
                {
                    // New or recycled element: insert it where the generator expects it and bind it to its row.
                    if (childIndex >= InternalChildren.Count)
                    {
                        AddInternalChild(child);
                    }
                    else
                    {
                        InsertInternalChild(childIndex, child);
                    }

                    generator.PrepareItemContainer(child);
                    FrameProfiler.RowsRealized++;
                }
                else if (newlyRealized)
                {
                    generator.PrepareItemContainer(child);
                    FrameProfiler.RowsRealized++;
                }

                child.Measure(new Size(width, offsets[itemIndex + 1] - offsets[itemIndex]));
            }
        }

        return last;
    }

    private void RecycleOutside(int first, int last)
    {
        var generator = ItemContainerGenerator;
        var recycler = generator as IRecyclingItemContainerGenerator;
        // T173: the grid's own list keeps every element let go (here and for removed rows) and hands it to the next new
        // row; the generator keeps none, so no element is ever in two hands.
        var owner = ItemsControl.GetItemsOwner(this) as PhotoGridRowsControl;
        for (var childIndex = InternalChildren.Count - 1; childIndex >= 0; childIndex--)
        {
            var position = new GeneratorPosition(childIndex, 0);
            var itemIndex = generator.IndexFromGeneratorPosition(position);
            if (itemIndex >= first && itemIndex <= last)
            {
                continue;
            }

            if (itemIndex < 0)
            {
                RemoveInternalChildRange(childIndex, 1);
                continue;
            }

            FrameProfiler.RowsRecycled++;
            if (owner is not null)
            {
                var element = InternalChildren[childIndex];
                generator.Remove(position, 1);
                RemoveInternalChildRange(childIndex, 1);
                owner.Keep(element);
                continue;
            }

            if (recycler is not null)
            {
                recycler.Recycle(position, 1);
            }
            else
            {
                generator.Remove(position, 1);
            }

            RemoveInternalChildRange(childIndex, 1);
        }
    }
}
