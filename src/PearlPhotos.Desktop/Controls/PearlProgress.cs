using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PearlPhotos.Desktop;

/// <summary>
/// Pearl's progress bar for long work (imports). A known amount (<see cref="Value"/>, 0 to 1) fills the track with a
/// short eased glide to each new value; an unknown amount (<see cref="IsIndeterminate"/>) fills nothing (never a bar that
/// looks done, T55 I7) and a segment travels along the empty track instead. A soft
/// pearl shimmer travels along the filled part while the bar is on screen. Only render transforms are animated (no
/// layout, no effects), the shimmer at 30 frames a second: it sweeps across the filled part, rests a moment, and sweeps
/// again (each sweep measures the fill anew, so a growing bar never makes it jump). With Windows animations turned off
/// (reduced motion) there is no shimmer and new values are shown at once. Its look is the PearlProgress style in Themes/PearlComponents.xaml.
/// </summary>
[TemplatePart(Name = "PART_Root", Type = typeof(FrameworkElement))]
[TemplatePart(Name = "PART_Fill", Type = typeof(FrameworkElement))]
[TemplatePart(Name = "PART_ShimmerHost", Type = typeof(FrameworkElement))]
[TemplatePart(Name = "PART_Shimmer", Type = typeof(FrameworkElement))]
public sealed class PearlProgress : Control
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(PearlProgress),
        new FrameworkPropertyMetadata(0d, (d, _) => ((PearlProgress)d).UpdateFill(), CoerceValue));

    public static readonly DependencyProperty IsIndeterminateProperty = DependencyProperty.Register(
        nameof(IsIndeterminate), typeof(bool), typeof(PearlProgress),
        new FrameworkPropertyMetadata(false, (d, _) =>
        {
            var progress = (PearlProgress)d;
            progress.UpdateGeometry();
            progress.UpdateFill();
        }));

    public static readonly DependencyProperty IsHeldProperty = DependencyProperty.Register(
        nameof(IsHeld), typeof(bool), typeof(PearlProgress),
        new FrameworkPropertyMetadata(false, (d, _) => ((PearlProgress)d).UpdateShimmer()));

    private static readonly Duration GlideDuration = new(TimeSpan.FromMilliseconds(350));
    private static readonly TimeSpan ShimmerPause = TimeSpan.FromMilliseconds(350);
    private const double ShimmerSpeed = 520; // pixels a second

    private readonly ScaleTransform fillScale = new(0, 1);
    private readonly TranslateTransform shimmerOffset = new();
    private FrameworkElement? root;
    private FrameworkElement? fill;
    private FrameworkElement? shimmerHost;
    private FrameworkElement? shimmer;
    private int shimmerGeneration;

    static PearlProgress()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(PearlProgress), new FrameworkPropertyMetadata(typeof(PearlProgress)));
        FocusableProperty.OverrideMetadata(typeof(PearlProgress), new FrameworkPropertyMetadata(false));
    }

    public PearlProgress()
    {
        SizeChanged += (_, _) => UpdateGeometry();
        IsVisibleChanged += (_, _) => UpdateShimmer();
        Unloaded += (_, _) => UpdateShimmer();
        Loaded += (_, _) => UpdateShimmer();
    }

    /// <summary>Whether animations may run: Windows' "Animation effects" setting (tests may replace it).</summary>
    internal static Func<bool> MotionAllowed { get; set; } = () => SystemParameters.ClientAreaAnimation;

    /// <summary>How much is done, from 0 to 1.</summary>
    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>The amount of work is not known yet (a folder being counted).</summary>
    public bool IsIndeterminate
    {
        get => (bool)GetValue(IsIndeterminateProperty);
        set => SetValue(IsIndeterminateProperty, value);
    }

    /// <summary>The work waits for something (T73d): the bar stays where it is, in the warning colour, and nothing moves on it.</summary>
    public bool IsHeld
    {
        get => (bool)GetValue(IsHeldProperty);
        set => SetValue(IsHeldProperty, value);
    }

    /// <summary>True while the shimmer runs (on screen, motion allowed).</summary>
    public bool IsShimmering { get; private set; }

    /// <summary>The width of the fill as a share of the track, as shown now (0 to 1).</summary>
    public double ShownFill => fillScale.ScaleX;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        root = GetTemplateChild("PART_Root") as FrameworkElement;
        fill = GetTemplateChild("PART_Fill") as FrameworkElement;
        shimmerHost = GetTemplateChild("PART_ShimmerHost") as FrameworkElement;
        shimmer = GetTemplateChild("PART_Shimmer") as FrameworkElement;
        if (fill is not null)
        {
            fill.RenderTransformOrigin = new Point(0, 0.5);
            fill.RenderTransform = fillScale;
        }

        if (shimmer is not null)
        {
            shimmer.RenderTransform = shimmerOffset;
        }

        UpdateGeometry();
        UpdateFill(animate: false);
    }

    /// <summary>Design capture only: a picture of the window can't show a moving segment, so it stands at this share of the track.</summary>
    internal void StopSegmentForCapture(double share)
    {
        shimmerGeneration++;
        shimmerOffset.BeginAnimation(TranslateTransform.XProperty, null);
        shimmerOffset.X = ActualWidth * share;
    }

    private static object CoerceValue(DependencyObject d, object value)
        => value is double number && !double.IsNaN(number) ? Math.Clamp(number, 0, 1) : 0d;

    private void UpdateFill() => UpdateFill(animate: true);

    private void UpdateFill(bool animate)
    {
        var target = IsIndeterminate ? 0 : Value;
        if (animate && IsLoaded && MotionAllowed())
        {
            fillScale.BeginAnimation(
                ScaleTransform.ScaleXProperty,
                new DoubleAnimation(target, GlideDuration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
        else
        {
            fillScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            fillScale.ScaleX = target;
        }

        UpdateShimmer();
    }

    private void UpdateGeometry()
    {
        var size = new Rect(0, 0, ActualWidth, ActualHeight);
        if (root is not null)
        {
            // The track's rounded ends clip the fill and the shimmer.
            var radius = ActualHeight / 2;
            root.Clip = new RectangleGeometry(size, radius, radius);
        }

        if (shimmerHost is not null)
        {
            // The shimmer shows over the filled part only: its clip scales with the fill. An unknown amount has no fill:
            // its segment travels along the whole track.
            shimmerHost.Clip = IsIndeterminate ? new RectangleGeometry(size) : new RectangleGeometry(size) { Transform = fillScale };
        }

        UpdateShimmer(restart: true);
    }

    private void UpdateShimmer(bool restart = false)
    {
        var run = shimmer is not null && IsLoaded && IsVisible && ActualWidth > 0 && MotionAllowed() && !IsHeld
            && (IsIndeterminate || Value is > 0 and < 1);
        if (shimmer is not null)
        {
            shimmer.Visibility = run ? Visibility.Visible : Visibility.Collapsed;
        }

        if (run == IsShimmering && !(run && restart))
        {
            return;
        }

        IsShimmering = run;
        if (!run)
        {
            shimmerGeneration++;
            shimmerOffset.BeginAnimation(TranslateTransform.XProperty, null);
            return;
        }

        StartShimmerSweep(++shimmerGeneration);
    }

    /// <summary>One sweep over the filled part (after a short rest); the next starts when it ends.</summary>
    private void StartShimmerSweep(int generation)
    {
        if (!IsShimmering || shimmer is null || generation != shimmerGeneration)
        {
            return;
        }

        var width = shimmer.Width is > 0 and var w ? w : 120;
        var filled = Math.Max(width, ActualWidth * (IsIndeterminate ? 1 : Value));
        var sweep = new DoubleAnimation(-width, filled, TimeSpan.FromSeconds(Math.Clamp(filled / ShimmerSpeed, 0.9, 2.2)))
        {
            BeginTime = ShimmerPause,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        Timeline.SetDesiredFrameRate(sweep, 30);
        sweep.Completed += (_, _) => StartShimmerSweep(generation);
        shimmerOffset.BeginAnimation(TranslateTransform.XProperty, sweep);
    }
}
