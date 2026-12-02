using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace PearlPhotos.Desktop;

/// <summary>
/// The year scrubber at the right of the photo grid (T25, concept "Pearl Pill"). At rest: a small, quiet capsule at
/// the right edge (it never disappears, so it can be found). While the grid scrolls, or the pointer is in the 24 px at
/// the edge: the capsule turns accent with a white rim, the year labels fade in (dots instead of ticks, the active year
/// in the accent), and a glass bubble attached to the capsule says the month ("May 2024"); 1.5 s after the last activity
/// it goes back to rest. Clicking a year or the track jumps there; dragging the capsule scrolls (the bubble grows a
/// little). The window does the scrolling and loading (<see cref="NavigationRequested"/>).
/// <para>The scrubber is honest: the capsule always shows where the grid really is (<see cref="ShowPosition"/>, from the
/// grid's own scroll ticks), at every moment, also while it is dragged; it never runs ahead of the grid.</para>
/// <para>A drag is relative (T37, the owner's choice on the scrubber-feel mock, variant C): a virtual capsule place v
/// starts where the capsule is and moves by the hand's vertical movement times a gain that depends on how far the
/// pointer has gone left of the scrubber (<see cref="GainFor"/>: ×1 within 56 px, ×¼ up to 170 px, ×1/12 beyond); the
/// grid is asked for v's proportional position and glides there. While the hand stays over the scrubber the capsule
/// ends under it as before; after a fine stretch it may not, and going back to ×1 goes on from where v is, without a
/// jump. Two bands over the grid show the fine zones while dragging.</para>
/// <para>Cost per scroll tick (<see cref="ShowPosition"/>): one binary search when the position changed, a new bubble text
/// only when the month changed, the labels redrawn only when the year changed, and the capsule's transform set when it
/// moved half a pixel or more.
/// Labels and dots are one element drawn in OnRender (<see cref="PearlYearScrubberLabels"/>). Only Opacity and
/// RenderTransform animate; the grid is never touched. Not focusable: the grid keeps the keyboard.</para>
/// </summary>
[TemplatePart(Name = "PART_Labels", Type = typeof(PearlYearScrubberLabels))]
[TemplatePart(Name = "PART_Thumb", Type = typeof(FrameworkElement))]
[TemplatePart(Name = "PART_ActivePill", Type = typeof(UIElement))]
[TemplatePart(Name = "PART_Bubble", Type = typeof(FrameworkElement))]
[TemplatePart(Name = "PART_BubbleText", Type = typeof(TextBlock))]
[TemplatePart(Name = "PART_Content", Type = typeof(UIElement))]
public sealed class PearlYearScrubber : Control
{
    /// <summary>The zone at the right edge where the pointer wakes the scrubber (px).</summary>
    public const double HoverZone = 24d;

    /// <summary>Half the active capsule's height: the track keeps it inside the control.</summary>
    public const double TrackInset = 18d;

    /// <summary>How long the scrubber stays awake after the last scroll, hover or drag.</summary>
    public static readonly TimeSpan RestDelay = TimeSpan.FromSeconds(1.5);

    private static readonly Duration FadeIn = new(TimeSpan.FromMilliseconds(160));
    private static readonly Duration FadeOut = new(TimeSpan.FromMilliseconds(320));

    public static readonly DependencyProperty IsScrollableProperty = DependencyProperty.Register(
        nameof(IsScrollable), typeof(bool), typeof(PearlYearScrubber),
        new FrameworkPropertyMetadata(true, (d, _) => ((PearlYearScrubber)d).UpdateContentVisibility()));

    private readonly TranslateTransform thumbOffset = new();
    private readonly TranslateTransform bubbleShift = new();
    private readonly DispatcherTimer restTimer;
    private PhotoYearTimeline timeline = PhotoYearTimeline.Empty;
    private PearlYearScrubberLabels? labels;
    private FrameworkElement? thumb;
    private UIElement? activePill;
    private FrameworkElement? bubble;
    private TextBlock? bubbleText;
    private UIElement? content;
    private double position = -1;
    private long periodIndex = long.MinValue;
    private double queuedThumbCenter = double.NaN;
    private LibraryDateTimelineEntryKey period;
    private int? activeYear;
    private double pendingThumbY = double.NaN;
    private bool isAwake;
    private bool isHovered;
    private bool isDragging;
    private double dragPlace;
    private double dragLastY;
    private double bubbleTopLimit;
    private FrameworkElement? zones;
    private FrameworkElement? fineZone;
    private FrameworkElement? finestZone;

    /// <summary>Within this far left of the scrubber's left edge the drag goes ×1 (DIP).</summary>
    public const double FineZoneStart = 56d;

    /// <summary>From this far left of the scrubber's left edge the drag goes ×1/12 (DIP); between the two, ×¼.</summary>
    public const double FinestZoneStart = 170d;

    static PearlYearScrubber()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(PearlYearScrubber), new FrameworkPropertyMetadata(typeof(PearlYearScrubber)));
        FocusableProperty.OverrideMetadata(typeof(PearlYearScrubber), new FrameworkPropertyMetadata(false));
    }

    public PearlYearScrubber()
    {
        restTimer = new DispatcherTimer { Interval = RestDelay };
        restTimer.Tick += (_, _) =>
        {
            restTimer.Stop();
            if (!isHovered && !isDragging)
            {
                Rest();
            }
        };
        SizeChanged += (_, _) => Relayout();
        Unloaded += (_, _) =>
        {
            restTimer.Stop();
        };
    }

    /// <summary>A click or drag asks the window to show the item at this catalog index.</summary>
    public event EventHandler<YearScrubberNavigation>? NavigationRequested;

    /// <summary>False when everything fits on screen: then the scrubber shows nothing at all.</summary>
    public bool IsScrollable
    {
        get => (bool)GetValue(IsScrollableProperty);
        set => SetValue(IsScrollableProperty, value);
    }

    /// <summary>The catalog's date runs (sorted once by the view model when the catalog changes).</summary>
    public PhotoYearTimeline Timeline
    {
        get => timeline;
        set
        {
            value ??= PhotoYearTimeline.Empty;
            if (ReferenceEquals(timeline, value))
            {
                return;
            }

            timeline = value;
            position = -1;
            periodIndex = long.MinValue;
            queuedThumbCenter = double.NaN;
            period = default;
            activeYear = null;
            UpdateContentVisibility();
            Relayout();
        }
    }

    /// <summary>Awake: accent capsule, labels and bubble shown (scrolling, hovered or dragged).</summary>
    public bool IsAwake => isAwake;

    public bool IsDragging => isDragging;

    /// <summary>The bubble's text ("May 2024").</summary>
    public string BubbleText { get; private set; } = "";

    public int? ActiveYear => activeYear;

    /// <summary>The labels drawn now (tests, design capture).</summary>
    public IReadOnlyList<YearScrubberLabel> Labels { get; private set; } = [];

    /// <summary>How many times the labels were laid out (tests: never on a scroll tick within one year).</summary>
    internal int LabelLayouts { get; private set; }

    /// <summary>How many times the bubble's text changed (tests: only when the month changes).</summary>
    internal int BubbleTextChanges { get; private set; }

    /// <summary>Where the capsule's centre is for the grid's position (px from the top): the grid's real place, always.</summary>
    public double ThumbCenter => TrackInset + (timeline.RatioOf(Math.Max(0d, position)) * TrackLength);

    /// <summary>Where the capsule is drawn now (its centre, px from the top; tests compare it with the grid).</summary>
    internal double DrawnThumbCenter => thumb is null ? ThumbCenter : thumbOffset.Y + (thumb.ActualHeight / 2d);

    /// <summary>
    /// The bubble keeps below this (px from the scrubber's top): the window sets it to the bottom of what stands at the top
    /// of the photos (the gallery's toolbar with the hero above it, the sticky day header), so the month never covers them.
    /// 0: no limit.
    /// </summary>
    public double BubbleTopLimit
    {
        get => bubbleTopLimit;
        set
        {
            if (Math.Abs(value - bubbleTopLimit) < 0.25)
            {
                return;
            }

            bubbleTopLimit = value;
            QueueThumbMove(double.IsFinite(pendingThumbY) ? pendingThumbY : ThumbCenter);
        }
    }

    /// <summary>
    /// Bands of the scrubber's height (px from its top) the bubble keeps off: the day headers on screen, whose count it
    /// would cover. The window updates the list in place and calls <see cref="RefreshBubble"/>.
    /// </summary>
    public IReadOnlyList<(double Top, double Bottom)> BubbleKeepOut { get; set; } = [];

    /// <summary>The bubble's limit or keep-out bands changed: it is placed again now.</summary>
    public void RefreshBubble() => QueueThumbMove(double.IsFinite(pendingThumbY) ? pendingThumbY : ThumbCenter);

    /// <summary>The bubble has no free place beside the capsule (it is not shown; tests).</summary>
    internal bool IsBubbleHidden { get; private set; }

    /// <summary>How far the bubble is moved from its place beside the capsule now (tests).</summary>
    internal double BubbleShift => bubbleShift.Y;

    /// <summary>The bubble's top edge (px from the scrubber's top; tests).</summary>
    internal double BubbleTop => thumbOffset.Y + BubbleLayoutTop() + bubbleShift.Y;

    /// <summary>Where layout put the bubble in the capsule's box (Canvas.Top 3, rounded by layout to the device grid).</summary>
    private double BubbleLayoutTop()
    {
        if (bubble is null || thumb is null || !thumb.IsAncestorOf(bubble))
        {
            return BubbleInset;
        }

        return VisualTreeHelper.GetOffset(bubble).Y + (VisualTreeHelper.GetParent(bubble) is Visual canvas ? VisualTreeHelper.GetOffset(canvas).Y : 0);
    }

    /// <summary>The bubble sits this far into the capsule's box (Canvas.Top in the template).</summary>
    private const double BubbleInset = 3;

    private double TrackLength => Math.Max(0d, ActualHeight - (TrackInset * 2d));

    /// <summary>Allows animations; off with Windows' "Show animations" off (then states switch at once).</summary>
    internal static Func<bool> MotionAllowed { get; set; } = () => SystemParameters.ClientAreaAnimation;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        labels = GetTemplateChild("PART_Labels") as PearlYearScrubberLabels;
        thumb = GetTemplateChild("PART_Thumb") as FrameworkElement;
        activePill = GetTemplateChild("PART_ActivePill") as UIElement;
        bubble = GetTemplateChild("PART_Bubble") as FrameworkElement;
        bubbleText = GetTemplateChild("PART_BubbleText") as TextBlock;
        content = GetTemplateChild("PART_Content") as UIElement;
        zones = GetTemplateChild("PART_Zones") as FrameworkElement;
        fineZone = GetTemplateChild("PART_FineZone") as FrameworkElement;
        finestZone = GetTemplateChild("PART_FinestZone") as FrameworkElement;
        if (thumb is not null)
        {
            thumb.RenderTransform = thumbOffset;
        }

        if (bubble is not null)
        {
            // Only a move, on whole device pixels: a scaled or half-pixel bubble draws its text ragged (T43).
            bubble.RenderTransform = bubbleShift;
        }

        if (bubbleText is not null)
        {
            bubbleText.Text = BubbleText;
        }

        SetLayers(isAwake, animate: false);
        UpdateContentVisibility();
        Relayout();
    }

    /// <summary>
    /// The grid is at catalog position <paramref name="position"/> (fractional: the top of the view can be anywhere in a
    /// row, T37). <paramref name="byUser"/>: the grid scrolled, so the scrubber wakes up. This is the only thing that moves
    /// the capsule: also while it is dragged, the capsule shows where the grid is.
    /// </summary>
    public void ShowPosition(double position, bool byUser)
    {
        if (byUser)
        {
            Wake();
        }

        if (Math.Abs(position - this.position) < 0.0005 || timeline.IsEmpty)
        {
            return;
        }

        MoveTo(position);
    }

    /// <summary>The pointer is over the scrubber (design capture and tests; the mouse does the same).</summary>
    internal void SetHovered(bool hovered)
    {
        isHovered = hovered;
        if (hovered)
        {
            Wake();
        }
        else
        {
            RestartRestTimer();
        }
    }

    /// <summary>A click at <paramref name="y"/> on the labels or the track (tests and the mouse): a jump.</summary>
    internal double? ClickAt(double x, double y)
    {
        if (timeline.IsEmpty)
        {
            return null;
        }

        // A year label (only while the labels show): its start.
        if (isAwake && x < ActualWidth - 14d && Labels.FirstOrDefault(label => Math.Abs(label.Y - y) <= 10d) is { } year)
        {
            Navigate(year.StartIndex, isDrag: false);
            return year.StartIndex;
        }

        if (x < ActualWidth - HoverZone)
        {
            return null;
        }

        var target = PositionAtY(y);
        Navigate(target, isDrag: false);
        return target;
    }

    /// <summary>
    /// The drag's gain for a pointer <paramref name="leftOfScrubber"/> DIP left of the scrubber's left edge (negative: over
    /// or right of it): ×1 within <see cref="FineZoneStart"/>, ×¼ up to <see cref="FinestZoneStart"/>, ×1/12 beyond.
    /// </summary>
    public static double GainFor(double leftOfScrubber)
        => leftOfScrubber < FineZoneStart ? 1d : leftOfScrubber < FinestZoneStart ? 0.25d : 1d / 12d;

    /// <summary>Where the drag's virtual capsule is (px along the track from its start; tests).</summary>
    internal double DragPlace => dragPlace;

    /// <summary>The capsule is dragged with the hand over the scrubber to <paramref name="y"/> (design capture and tests).</summary>
    internal void DragTo(double y)
    {
        if (!isDragging)
        {
            BeginDragAt(ThumbCenter);
        }

        DragMoveTo(y, ActualWidth / 2);
    }

    /// <summary>
    /// The mouse goes down at <paramref name="y"/>: on the capsule the drag starts where the capsule is; on the track
    /// (<paramref name="onTrack"/>) where the pointer is (the click has sent the grid there).
    /// </summary>
    internal void BeginDragAt(double y, bool onTrack = false)
    {
        if (timeline.IsEmpty)
        {
            return;
        }

        dragPlace = Math.Clamp((onTrack ? y : ThumbCenter) - TrackInset, 0, TrackLength);
        dragLastY = y;
        isDragging = true;
        SetBubbleLarge(true);
        ShowZones(true);
        Wake();
    }

    /// <summary>
    /// The mouse moves to (<paramref name="x"/>, <paramref name="y"/>) (this control's coordinates; the mouse is captured,
    /// so also far left over the grid) while it drags: the virtual capsule moves by the vertical movement times the gain
    /// for how far left the pointer is, and the grid is asked for its proportional position. The capsule does not move
    /// here: it moves with the grid.
    /// </summary>
    internal void DragMoveTo(double y, double x)
    {
        if (!isDragging)
        {
            return;
        }

        dragPlace = Math.Clamp(dragPlace + ((y - dragLastY) * GainFor(-x)), 0, TrackLength);
        dragLastY = y;
        Wake();
        NavigationRequested?.Invoke(this, new YearScrubberNavigation(timeline.PositionAt(TrackLength <= 0 ? 0 : dragPlace / TrackLength), IsDrag: true));
    }

    internal void EndDrag()
    {
        if (!isDragging)
        {
            return;
        }

        // Nothing moves back: the grid finishes its glide to the last target, the capsule with it.
        isDragging = false;
        SetBubbleLarge(false);
        ShowZones(false);
        RestartRestTimer();
    }

    /// <summary>Whether the fine zones' bands show (tests).</summary>
    internal bool AreZonesShown => zones?.Visibility == Visibility.Visible;

    /// <summary>
    /// The two bands over the grid while dragging: ×¼ from 170 to 56 DIP left of the scrubber, ×1/12 from the grid's left
    /// edge to 170 DIP (the scrubber's own coordinates; the template's canvas reaches out of the narrow column).
    /// </summary>
    private void ShowZones(bool show)
    {
        if (zones is null)
        {
            return;
        }

        if (show && fineZone is not null && finestZone is not null)
        {
            var left = Parent is UIElement parent && parent.IsAncestorOf(this) ? Math.Max(0, TranslatePoint(default, parent).X) : FinestZoneStart * 3;
            Canvas.SetLeft(fineZone, -FinestZoneStart);
            fineZone.Width = FinestZoneStart - FineZoneStart;
            fineZone.Height = ActualHeight;
            Canvas.SetLeft(finestZone, -left);
            finestZone.Width = Math.Max(0, left - FinestZoneStart);
            finestZone.Height = ActualHeight;
        }

        zones.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The catalog position under the track's <paramref name="y"/>: continuous, not a whole photo or row.</summary>
    private double PositionAtY(double y) => timeline.PositionAt(TrackLength <= 0 ? 0 : (y - TrackInset) / TrackLength);

    /// <summary>A click: the grid goes there (the capsule follows the grid when it moves).</summary>
    private void Navigate(double target, bool isDrag)
        => NavigationRequested?.Invoke(this, new YearScrubberNavigation(target, isDrag));

    /// <summary>The grid is at <paramref name="target"/>: the capsule, the month and the active year follow.</summary>
    private void MoveTo(double target)
    {
        position = target;
        // The capsule moves only when it moves by half a pixel or more (the position is fractional since T37 and changes
        // on every scroll tick); the month is looked up only when the photo at the top changes.
        var center = ThumbCenter;
        if (Math.Abs(center - queuedThumbCenter) >= 0.5)
        {
            queuedThumbCenter = center;
            QueueThumbMove(center);
        }

        var index = (long)Math.Floor(target);
        if (index == periodIndex)
        {
            return;
        }

        periodIndex = index;
        var now = timeline.PeriodAt(index);
        var key = new LibraryDateTimelineEntryKey(now?.Year ?? 0, now?.Month ?? 0, now?.StartIndex ?? -1);
        if (key != period)
        {
            period = key;
            BubbleText = PhotoYearTimeline.FormatPeriod(now);
            BubbleTextChanges++;
            if (bubbleText is not null)
            {
                bubbleText.Text = BubbleText;
            }
        }

        var year = now is { Year: > 0 } ? now.Year : (int?)null;
        if (year != activeYear)
        {
            activeYear = year;
            LayoutLabels();
        }
    }

    private void Relayout()
    {
        if (timeline.IsEmpty)
        {
            Labels = [];
            labels?.SetLabels(Labels, null);
            return;
        }

        LayoutLabels();
        queuedThumbCenter = ThumbCenter;
        QueueThumbMove(queuedThumbCenter);
    }

    private void LayoutLabels()
    {
        LabelLayouts++;
        Labels = timeline.LayoutLabels(TrackInset, TrackLength, activeYear);
        labels?.SetLabels(Labels, activeYear);
    }

    /// <summary>
    /// The capsule and its bubble move now, in the same frame as the grid (the grid's scroll tick calls this during its
    /// layout, before the frame is drawn): the capsule is never a frame behind or ahead of the grid.
    /// </summary>
    private void QueueThumbMove(double center)
    {
        pendingThumbY = center;
        ApplyThumbMove();
    }

    /// <summary>Puts the capsule (and its bubble) where the grid is.</summary>
    private void ApplyThumbMove()
    {
        if (thumb is null || !double.IsFinite(pendingThumbY))
        {
            return;
        }

        // On whole device pixels (at 125 % a whole unit is 1.25 px): text moved by a fraction of a pixel draws ragged.
        var scale = PixelScale;
        double Snap(double value) => Math.Round(value * scale) / scale;
        var y = Snap(pendingThumbY - (thumb.ActualHeight / 2d));
        thumbOffset.Y = y;

        // The bubble (3 px into the capsule) keeps off what stands at the top of the photos and off the day headers: at
        // the free place nearest to beside the capsule, or not shown when there is none.
        var natural = y + BubbleLayoutTop();
        var height = bubble is { ActualHeight: > 0 } shown ? shown.ActualHeight : 30;
        var place = PlaceBubble(natural, height, bubbleTopLimit, BubbleKeepOut, ActualHeight);
        IsBubbleHidden = place is null;
        if (bubble is not null)
        {
            var visibility = IsBubbleHidden ? Visibility.Hidden : Visibility.Visible;
            if (bubble.Visibility != visibility)
            {
                bubble.Visibility = visibility;
            }
        }

        // A place moved off a band or a limit is rounded away from it, never back onto it.
        bubbleShift.Y = place is { } top
            ? (Math.Abs(top - natural) < 0.01 ? Snap(top) : top > natural ? Math.Ceiling((top * scale) - 0.001) / scale : Math.Floor((top * scale) + 0.001) / scale) - natural
            : 0;
    }

    /// <summary>The gap the bubble keeps from a band it avoids.</summary>
    internal const double BubbleGap = 4;

    /// <summary>
    /// Where the bubble goes (its top, px from the scrubber's top): beside the capsule (<paramref name="natural"/>) when that
    /// is free, otherwise the free place nearest to it (just above or below a band in its way), never above
    /// <paramref name="topLimit"/> nor past <paramref name="bottomLimit"/>; null when there is no free place.
    /// </summary>
    internal static double? PlaceBubble(double natural, double height, double topLimit, IReadOnlyList<(double Top, double Bottom)> bands, double bottomLimit)
    {
        var low = Math.Max(0, topLimit);
        bool Free(double top)
        {
            if (top < low - 0.01 || top + height > bottomLimit + 0.01)
            {
                return false;
            }

            foreach (var (bandTop, bandBottom) in bands)
            {
                if (top < bandBottom + BubbleGap && top + height > bandTop - BubbleGap)
                {
                    return false;
                }
            }

            return true;
        }

        var start = Math.Max(natural, low);
        if (Free(start))
        {
            return start;
        }

        double? best = null;
        foreach (var (bandTop, bandBottom) in bands)
        {
            foreach (var candidate in new[] { bandBottom + BubbleGap, bandTop - BubbleGap - height })
            {
                if (Free(candidate) && (best is null || Math.Abs(candidate - natural) < Math.Abs(best.Value - natural)))
                {
                    best = candidate;
                }
            }
        }

        return best;
    }

    /// <summary>The bubble is larger while the capsule is dragged: a larger size of type, not a scaled picture of it.</summary>
    private void SetBubbleLarge(bool large)
    {
        if (bubble is Border border && bubbleText is not null)
        {
            bubbleText.FontSize = TryFindResource(large ? "PearlFontSizeCardTitle" : "PearlFontSizeUi") as double? ?? (large ? 15 : 13);
            border.Height = large ? 34 : 30;
            border.Padding = new Thickness(large ? 14 : 12, 0, large ? 14 : 12, 0);
            border.CornerRadius = new CornerRadius(large ? 17 : 15);
        }
    }

    /// <summary>Device pixels per unit (1.25 at 125 %).</summary>
    private double PixelScale => VisualTreeHelper.GetDpi(this).DpiScaleY;

    /// <summary>Applies a pending capsule move now (design capture; the capsule already moves at once).</summary>
    internal void FlushThumbMove() => ApplyThumbMove();

    private void Wake()
    {
        if (!isAwake)
        {
            isAwake = true;
            SetLayers(true, MotionAllowed());
        }

        RestartRestTimer();
    }

    private void Rest()
    {
        if (isAwake)
        {
            isAwake = false;
            SetLayers(false, MotionAllowed());
        }
    }

    private void RestartRestTimer()
    {
        restTimer.Stop();
        restTimer.Start();
    }

    /// <summary>Awake or at rest: only the layers' opacity changes (animated when Windows allows it).</summary>
    private void SetLayers(bool awake, bool animate)
    {
        var target = awake ? 1d : 0d;
        foreach (var layer in new UIElement?[] { labels, activePill, bubble })
        {
            if (layer is null)
            {
                continue;
            }

            if (animate)
            {
                layer.BeginAnimation(OpacityProperty, new DoubleAnimation(target, awake ? FadeIn : FadeOut) { EasingFunction = new QuadraticEase() });
            }
            else
            {
                layer.BeginAnimation(OpacityProperty, null);
                layer.Opacity = target;
            }
        }
    }

    private void UpdateContentVisibility()
    {
        if (content is not null)
        {
            content.Visibility = IsScrollable && !timeline.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var point = e.GetPosition(this);
        if (isDragging && e.LeftButton == MouseButtonState.Pressed)
        {
            DragMoveTo(point.Y, point.X);
            return;
        }

        // The edge wakes it; once awake, the labels' column keeps it awake.
        if (point.X >= ActualWidth - HoverZone || isAwake)
        {
            SetHovered(true);
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (!isDragging)
        {
            SetHovered(false);
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (timeline.IsEmpty || !IsScrollable)
        {
            return;
        }

        var point = e.GetPosition(this);
        var onCapsule = point.X >= ActualWidth - HoverZone && Math.Abs(point.Y - ThumbCenter) <= 22d;
        if (!onCapsule)
        {
            var clicked = ClickAt(point.X, point.Y);
            if (clicked is null || point.X < ActualWidth - HoverZone)
            {
                e.Handled = clicked is not null;
                return;
            }
        }

        // On the capsule (the drag starts where the capsule is), or on the track (the grid goes there, then the drag
        // goes on from there).
        BeginDragAt(point.Y, onTrack: !onCapsule);
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (isDragging)
        {
            ReleaseMouseCapture();
            EndDrag();
            e.Handled = true;
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        EndDrag();
    }

    private readonly record struct LibraryDateTimelineEntryKey(int Year, int Month, long StartIndex);
}

/// <summary>
/// Where a click or drag on the year scrubber asks the grid to go: a catalog position (fractional, T37) and whether it
/// is a drag (the grid follows at once, to the pixel) or a click on a year or the track (a jump).
/// </summary>
public readonly record struct YearScrubberNavigation(double Position, bool IsDrag);

/// <summary>
/// The year scrubber's labels and dots, drawn in one OnRender: a 3 px dot on the capsule's track and the year to its
/// left (Caption size, Medium, muted; the active year SemiBold in the accent). Redrawn only when the labels or the
/// active year change, never per scroll tick.
/// </summary>
public sealed class PearlYearScrubberLabels : FrameworkElement
{
    public static readonly DependencyProperty LabelBrushProperty = DependencyProperty.Register(
        nameof(LabelBrush), typeof(Brush), typeof(PearlYearScrubberLabels), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ActiveBrushProperty = DependencyProperty.Register(
        nameof(ActiveBrush), typeof(Brush), typeof(PearlYearScrubberLabels), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DotBrushProperty = DependencyProperty.Register(
        nameof(DotBrush), typeof(Brush), typeof(PearlYearScrubberLabels), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(
        typeof(PearlYearScrubberLabels), new FrameworkPropertyMetadata(12d, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits));

    public static readonly DependencyProperty FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner(
        typeof(PearlYearScrubberLabels), new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits));

    /// <summary>The dot's centre, from the right edge (on the capsule's track).</summary>
    public const double DotInset = 9d;

    /// <summary>The label's right edge, from the right edge: under the bubble when the bubble is beside it.</summary>
    public const double LabelInset = 23d;

    private IReadOnlyList<YearScrubberLabel> labels = [];
    private int? activeYear;

    public Brush? LabelBrush
    {
        get => (Brush?)GetValue(LabelBrushProperty);
        set => SetValue(LabelBrushProperty, value);
    }

    public Brush? ActiveBrush
    {
        get => (Brush?)GetValue(ActiveBrushProperty);
        set => SetValue(ActiveBrushProperty, value);
    }

    public Brush? DotBrush
    {
        get => (Brush?)GetValue(DotBrushProperty);
        set => SetValue(DotBrushProperty, value);
    }

    public double FontSize
    {
        get => (double)GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public FontFamily FontFamily
    {
        get => (FontFamily)GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    /// <summary>How many times the labels were drawn (tests).</summary>
    internal int Renders { get; private set; }

    internal void SetLabels(IReadOnlyList<YearScrubberLabel> next, int? active)
    {
        labels = next;
        activeYear = active;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        Renders++;
        if (labels.Count == 0)
        {
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var regular = new Typeface(FontFamily, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
        var strong = new Typeface(FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        foreach (var label in labels)
        {
            var isActive = label.Year == activeYear;
            var brush = isActive ? ActiveBrush : LabelBrush;
            var text = new FormattedText(
                label.Year.ToString(CultureInfo.InvariantCulture),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                isActive ? strong : regular,
                FontSize,
                brush,
                dpi);
            var y = Math.Round(label.Y);
            drawingContext.DrawText(text, new Point(Math.Round(ActualWidth - LabelInset - text.Width), Math.Round(y - (text.Height / 2d))));
            drawingContext.DrawEllipse(isActive ? ActiveBrush : DotBrush, null, new Point(ActualWidth - DotInset, y), 1.5, 1.5);
        }
    }
}
