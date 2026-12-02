using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PearlPhotos.Desktop;

/// <summary>
/// The motion of a smooth scroll (T37), free of WPF so it can be tested. The view follows a target through two lags in
/// series: a lead follows the target (time constant <see cref="LeadMs"/>), the position follows the lead
/// (<see cref="FollowMs"/>). So the speed never jumps: it rises within a frame or two of a wheel notch, and quick notches
/// add up to one target that the view glides to at an even speed (a new target keeps the position and the speed). It
/// comes to rest without overshooting and lands exactly on the target.
/// <para>The motion advances by the frames' own times (<see cref="Advance"/>, from the display's frame clock), in closed
/// form, so its speed does not depend on how many frames the display gets, and a late frame shows where the view should
/// be at that frame's time instead of where it was meant to be one frame earlier.</para>
/// <para>Targets are whole device pixels (<see cref="PixelScale"/>: 1.25 at 125 % display scaling) from the moment they
/// are set, and every frame shows the position on the device-pixel grid, never past the target
/// (<see cref="ShownOffset"/>): the last frame of a motion is the target itself, so coming to rest moves nothing.</para>
/// </summary>
public sealed class ScrollMotion
{
    public ScrollMotion(double leadMs, double followMs)
    {
        if (leadMs <= 0 || followMs <= 0 || Math.Abs(leadMs - followMs) < 0.5)
        {
            throw new ArgumentOutOfRangeException(nameof(leadMs), "Two different, positive time constants.");
        }

        LeadMs = leadMs;
        FollowMs = followMs;
    }

    public double LeadMs { get; private set; }

    public double FollowMs { get; private set; }

    /// <summary>Where the view is (fractional; the scroller shows it to the whole pixel).</summary>
    public double Position { get; private set; }

    /// <summary>Where the view is going.</summary>
    public double Target { get; private set; }

    public bool IsRunning { get; private set; }

    /// <summary>Device pixels per unit (the display's scale: 1.25 at 125 %); targets and shown offsets sit on this grid.</summary>
    public double PixelScale { get; set; } = 1;

    /// <summary><paramref name="value"/> on the device-pixel grid.</summary>
    public double Snap(double value) => Math.Round(value * PixelScale) / PixelScale;

    /// <summary>
    /// What a frame shows: the position on the device-pixel grid, never past the target in the direction of travel; the
    /// target itself once the motion is over.
    /// </summary>
    public double ShownOffset()
    {
        if (!IsRunning)
        {
            return Target;
        }

        var shown = Snap(Position);
        var travel = Math.Sign(Target - Position);
        return travel > 0 ? Math.Min(shown, Target) : travel < 0 ? Math.Max(shown, Target) : Target;
    }

    /// <summary>Speed now, in pixels per millisecond (positive: down).</summary>
    public double Velocity => (lead - Position) / FollowMs;

    private double lead;
    private bool finishing;

    /// <summary>
    /// The slowest the view moves before it lands (px/ms, about 120 px/s): a glide slows down to this and covers its last
    /// few pixels at this speed. Below it the steps would be fractions of a pixel that do not show, the tail would drag
    /// on for another ~150 ms, and WPF delays frames that show no change.
    /// </summary>
    public const double MinimumSpeed = 0.12;

    /// <summary>
    /// The slowest this motion moves before it lands (px/ms): <see cref="MinimumSpeed"/> for the wheel and the keyboard; the
    /// year scrubber's softer glide lands slower (<see cref="SmoothScrollViewer.FollowFinishSpeed"/>).
    /// </summary>
    public double FinishSpeed { get; set; } = MinimumSpeed;

    /// <summary>Still at <paramref name="position"/>.</summary>
    public void Reset(double position)
    {
        Position = lead = Target = position;
        IsRunning = false;
        finishing = false;
    }

    /// <summary>Goes to <paramref name="target"/> from where the view is now (still: from <paramref name="current"/>), at the speed it has.</summary>
    public void MoveTo(double current, double target)
    {
        if (!IsRunning)
        {
            Reset(current);
        }

        Target = Snap(target);
        finishing = false;
        IsRunning = !IsSettled;
    }

    /// <summary>
    /// Adds a step (a wheel notch: positive down) to where the view is going (still: to <paramref name="current"/>),
    /// kept within <paramref name="minimum"/> and <paramref name="maximum"/>.
    /// </summary>
    public void AddStep(double current, double step, double minimum, double maximum)
    {
        if (!IsRunning)
        {
            Reset(current);
        }

        Target = Snap(Math.Clamp(Target + step, minimum, Math.Max(minimum, maximum)));
        finishing = false;
        IsRunning = !IsSettled;
    }

    /// <summary>Switches to other time constants (a drag of the scrubber follows faster than the wheel) keeping the motion.</summary>
    public void SetTimeConstants(double leadMs, double followMs)
    {
        if (Math.Abs(leadMs - followMs) < 0.5 || leadMs <= 0 || followMs <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(leadMs));
        }

        // Keep the speed: the lead is where the speed comes from.
        var velocity = Velocity;
        LeadMs = leadMs;
        FollowMs = followMs;
        lead = Position + (velocity * followMs);
    }

    /// <summary>Moves the motion on by <paramref name="ms"/> milliseconds (exactly, whatever the step).</summary>
    public void Advance(double ms)
    {
        if (!IsRunning || ms <= 0)
        {
            return;
        }

        if (finishing)
        {
            // The last pixels at the minimum speed, then exactly on the target.
            var direction = Math.Sign(Target - Position);
            var step = FinishSpeed * ms;
            if (Math.Abs(Target - Position) <= step)
            {
                Position = lead = Target;
                IsRunning = finishing = false;
                return;
            }

            Position += direction * step;
            lead = Position + (direction * FinishSpeed * FollowMs);
            return;
        }

        var u0 = lead - Target;
        var w0 = Position - Target;
        var e1 = Math.Exp(-ms / LeadMs);
        var e2 = Math.Exp(-ms / FollowMs);
        var b = u0 * LeadMs / (LeadMs - FollowMs);
        lead = Target + (u0 * e1);
        Position = Target + (b * e1) + ((w0 - b) * e2);
        if (IsSettled)
        {
            Position = lead = Target;
            IsRunning = false;
            return;
        }

        // Slowing down (the lead pulls less than the view lags behind it) to under the minimum speed: finish at it.
        var remaining = Target - Position;
        var speed = Velocity;
        var slowingDown = Math.Abs((Target - lead) / LeadMs) < Math.Abs((lead - Position) / FollowMs);
        if (slowingDown && Math.Sign(speed) == Math.Sign(remaining) && Math.Abs(speed) < FinishSpeed)
        {
            finishing = true;
            lead = Position + (Math.Sign(remaining) * FinishSpeed * FollowMs);
        }
    }

    /// <summary>The view cannot go past <paramref name="minimum"/> or <paramref name="maximum"/> now (the end of what is loaded): it waits there.</summary>
    public void Limit(double minimum, double maximum)
    {
        if (Position > maximum)
        {
            Position = maximum;
            lead = Math.Min(lead, maximum);
        }
        else if (Position < minimum)
        {
            Position = minimum;
            lead = Math.Max(lead, minimum);
        }
    }

    /// <summary>Rows were added or dropped above the view and the view moved with them: the motion moves too.</summary>
    public void Shift(double delta)
    {
        Position += delta;
        lead += delta;
        Target += delta;
    }

    public void Stop()
    {
        lead = Target = Position;
        IsRunning = false;
        finishing = false;
    }

    /// <summary>
    /// Shown on the target's device pixel already and as good as still: the motion is over (landing changes nothing on
    /// screen).
    /// </summary>
    private bool IsSettled => Math.Abs(Target - Position) * PixelScale < 0.5 && Math.Abs(Target - lead) * PixelScale < 1;
}

/// <summary>
/// The photo grid's scroller (T37). Pixel scrolling as before, plus:
/// <list type="bullet">
/// <item>Wheel notches glide: a notch is <see cref="WheelStep"/> (Windows' "lines per notch" × 33 px, about 100 px; a
/// page with "one screen per notch"), and quick notches add up to one target that the view glides to at an even speed
/// (<see cref="ScrollMotion"/>: about 260 ms to rest after the last notch, half of a notch in the first 60).</item>
/// <item>Precision wheels and touchpads (deltas that are not whole notches) scroll pixel by pixel at once.</item>
/// <item><see cref="ScrollSmoothlyTo"/>: a shorter glide for keyboard moves and bringing a photo into view; a jump
/// further than a few screens lands at once (callers fade the grid in) instead of rushing past thousands of rows.</item>
/// <item><see cref="FollowTo"/>: the grid follows the year scrubber's drag with a soft exponential glide (95 ms, no
/// overshoot) instead of jumping from one mouse move to the next.</item>
/// <item>With Windows animations off, every move lands at once, still to the pixel.</item>
/// </list>
/// Frames come from <see cref="CompositionTarget.Rendering"/> and the motion is advanced by the frames' own times
/// (RenderingTime, on the display's refresh), so it is right for the frame it is shown in, also when WPF skips a refresh.
/// Each frame sets one offset (fractional while moving, whole pixels at rest); the grid's scroll handlers do the rest.
/// Nothing runs when nothing moves.
/// </summary>
public sealed class SmoothScrollViewer : ScrollViewer
{
    /// <summary>The wheel's glide: the lead and follow time constants.</summary>
    public const double WheelLeadMs = 12, WheelFollowMs = 70;

    /// <summary>A keyboard move or bringing a photo into view: a little quicker.</summary>
    public const double MoveLeadMs = 10, MoveFollowMs = 45;

    /// <summary>
    /// Following the year scrubber's drag (the owner's choice on the scrubber-feel mock, "very soft"): the grid catches up
    /// with the drag's target exponentially, time constant 95 ms (a lead of 2 ms only takes the edge off a jump of the
    /// target), no overshoot; about 0.3-0.5 s to rest after the mouse stops. Wheel and keyboard keep their own glides.
    /// </summary>
    public const double FollowLeadMs = 2, FollowFollowMs = 95;

    /// <summary>The scrubber's glide lands slower than the wheel's (px/ms), like the mock's exponential tail.</summary>
    public const double FollowFinishSpeed = 0.05;

    /// <summary>Moves longer than this many screens land at once.</summary>
    public const double MaximumAnimatedScreens = 2.5;

    /// <summary>Wheel delta of one notch.</summary>
    public const int NotchDelta = 120;

    private readonly ScrollMotion motion = new(WheelLeadMs, WheelFollowMs);
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    private bool renderingHooked;
    private double lastWritten = double.NaN;
    private TimeSpan lastRenderingTime = TimeSpan.MinValue;
    private bool heartbeat;
    private static readonly Brush HeartbeatA = Freeze(new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)));
    private static readonly Brush HeartbeatB = Freeze(new SolidColorBrush(Color.FromArgb(0, 255, 255, 255)));

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    private readonly double[] recentFrames = new double[32];
    private int recentFrameCount;
    private double refreshMs = 1000d / 60;

    /// <summary>The display's refresh: the shortest step between frames lately (WPF's frame times are whole refreshes).</summary>
    private void NoteRefresh(double frameMs)
    {
        recentFrames[recentFrameCount++ % recentFrames.Length] = frameMs;
        var shortest = double.MaxValue;
        for (var index = 0; index < Math.Min(recentFrameCount, recentFrames.Length); index++)
        {
            shortest = Math.Min(shortest, recentFrames[index]);
        }

        refreshMs = shortest;
    }

    /// <summary>The first frame of a motion moves by this much time (about a refresh).</summary>
    private const double FirstFrameMs = 6;


    /// <summary>Allows animations; off with Windows' "Show animations" off (then every move lands at once).</summary>
    internal static Func<bool> MotionAllowed { get; set; } = () => SystemParameters.ClientAreaAnimation;

    /// <summary>Design capture only: slows the motions down (0.2 = five times slower) so their frames can be saved evenly.</summary>
    internal static double TimeScale { get; set; } = 1d;

    /// <summary>Frames that set an offset (tests and Diagnostics: one per frame while moving, none when still).</summary>
    internal int AnimationFrames { get; private set; }

    /// <summary>The wheel pushed past the end of what is loaded (true: the bottom); the window loads more there.</summary>
    public event EventHandler<bool>? EdgeReached;

    public bool IsAnimating => motion.IsRunning;

    /// <summary>Where the view is going (the current offset when still).</summary>
    public double TargetOffset => motion.IsRunning ? motion.Target : VerticalOffset;

    /// <summary>One wheel notch, in pixels.</summary>
    public double WheelStep
    {
        get
        {
            var lines = SystemParameters.WheelScrollLines;
            return lines < 0 ? Math.Max(48, Math.Round(ViewportHeight * 0.9)) : Math.Max(1, lines) * 33d;
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        ScrollByWheel(e.Delta);
        e.Handled = true;
    }

    /// <summary>
    /// T181b: the view got where it is by the person's hand (the wheel, a drag or click on the scrubber, the keyboard)
    /// rather than sent there (Home, All Photos, a jump to the very top). Only a view sent to the top shows the library's
    /// start in one load (T181); one scrolled there keeps its place while the page above comes in (T37), so a fast scroll
    /// up from the middle, or a jump on the scrubber, never lands at the library's start.
    /// </summary>
    public bool MovedByHand { get; set; }

    /// <summary>A wheel delta (the scrubber passes on the wheel over it too).</summary>
    public void ScrollByWheel(int delta)
    {
        if (delta == 0)
        {
            return;
        }

        MovedByHand = true;

        // Whole notches glide; finer deltas (precision wheels, touchpads) go pixel by pixel at once.
        var pixels = -delta / (double)NotchDelta * WheelStep;
        if (delta % NotchDelta != 0 || !MotionAllowed())
        {
            motion.PixelScale = PixelScale;
            var from = motion.IsRunning ? motion.ShownOffset() : VerticalOffset;
            motion.Stop();
            JumpTo(Math.Clamp(motion.Snap(from + pixels), 0, ScrollableHeight));
            // Scrolled to the top by the hand, not sent there (JumpTo(0) says "sent").
            MovedByHand = true;
            ReportEdge(from + pixels);
            return;
        }

        Use(WheelLeadMs, WheelFollowMs);
        motion.PixelScale = PixelScale;
        // Within what is loaded: the glide never waits at the end for a page and goes on after it seemed to stop (a move
        // after the motion). Pushing past the end asks the window for the next page; the next notch goes on into it.
        ReportEdge((motion.IsRunning ? motion.Target : VerticalOffset) + pixels);
        motion.AddStep(VerticalOffset, pixels, 0, ScrollableHeight);
        Run();
    }

    /// <summary>
    /// Glides to <paramref name="offset"/> (keyboard moves, a photo brought into view). Returns false when it landed at once
    /// instead: a move of more than <see cref="MaximumAnimatedScreens"/> screens, or Windows animations off.
    /// </summary>
    public bool ScrollSmoothlyTo(double offset)
    {
        // The keyboard's moves come here; Home and All Photos say "sent" after it (MovedByHand = false).
        MovedByHand = true;
        motion.PixelScale = PixelScale;
        offset = motion.Snap(Math.Clamp(offset, 0, Math.Max(0, ScrollableHeight)));
        var from = motion.IsRunning ? motion.Position : VerticalOffset;
        if (!MotionAllowed() || Math.Abs(offset - from) > MaximumAnimatedScreens * Math.Max(1, ViewportHeight))
        {
            JumpTo(offset);
            return false;
        }

        Use(MoveLeadMs, MoveFollowMs);
        motion.MoveTo(VerticalOffset, offset);
        Run();
        return true;
    }

    /// <summary>
    /// Follows a moving target (the year scrubber's drag): the grid catches up with it exponentially (95 ms), from where
    /// the view is, so the grid never jumps from one mouse move to the next; at rest it is exactly on the target. A target
    /// more than <see cref="MaximumAnimatedScreens"/> screens away (a fast drag across the library) lands a screen and a
    /// half short at once and glides the rest, instead of rushing past thousands of rows. Animations off: at once.
    /// </summary>
    public void FollowTo(double offset)
    {
        MovedByHand = true;
        motion.PixelScale = PixelScale;
        offset = motion.Snap(Math.Clamp(offset, 0, Math.Max(0, ScrollableHeight)));
        var from = motion.IsRunning ? motion.Position : VerticalOffset;
        if (!MotionAllowed())
        {
            JumpTo(offset);
            MovedByHand = true;
            return;
        }

        var screen = Math.Max(1, ViewportHeight);
        var start = VerticalOffset;
        if (Math.Abs(offset - from) > MaximumAnimatedScreens * screen)
        {
            start = motion.Snap(offset - (Math.Sign(offset - from) * 1.5 * screen));
            JumpTo(start);
            MovedByHand = true;
        }

        Use(FollowLeadMs, FollowFollowMs, FollowFinishSpeed);
        motion.MoveTo(start, offset);
        Run();
    }

    /// <summary>Lands at <paramref name="offset"/> at once and stops any motion (a far jump).</summary>
    public void JumpTo(double offset)
    {
        motion.Stop();
        Write(offset);
        if (offset <= 0.5)
        {
            // Sent to the very top (a jump there, T178).
            MovedByHand = false;
        }
    }

    /// <summary>The rows above moved by <paramref name="delta"/> and the view was kept in place: a running motion moves too.</summary>
    public void ShiftMotion(double delta)
    {
        if (motion.IsRunning)
        {
            motion.Shift(delta);
            lastWritten += delta;
        }
    }

    public void StopMotion() => motion.Stop();

    private void Use(double leadMs, double followMs, double finishSpeed = ScrollMotion.MinimumSpeed)
    {
        if (motion.LeadMs != leadMs || motion.FollowMs != followMs)
        {
            motion.SetTimeConstants(leadMs, followMs);
        }

        motion.FinishSpeed = finishSpeed;
    }

    private void ReportEdge(double target)
    {
        if (target > ScrollableHeight + 0.5)
        {
            EdgeReached?.Invoke(this, true);
        }
        else if (target < -0.5)
        {
            EdgeReached?.Invoke(this, false);
        }
    }

    private void Write(double offset)
    {
        lastWritten = offset;
        ScrollToVerticalOffset(offset);
    }

    /// <summary>The display's scale (device pixels per unit): targets and shown offsets sit on its pixel grid.</summary>
    private double PixelScale => VisualTreeHelper.GetDpi(this).DpiScaleY;

    /// <summary>
    /// While a motion runs, every frame changes this 1 px, fully transparent drawing (one transparent colour for another),
    /// so every frame is presented. A frame whose step rounds to no device pixel would otherwise show no change, and WPF
    /// renders the next one only on a dispatcher timer (10-30 ms late): the last steps of a glide then came bunched up
    /// and the content landed with a jump of a few pixels after it seemed to have stopped.
    /// </summary>
    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        drawingContext.DrawRectangle(heartbeat ? HeartbeatA : HeartbeatB, null, new Rect(0, 0, 1, 1));
    }

    private void Run()
    {
        if (!motion.IsRunning)
        {
            return;
        }

        if (!renderingHooked)
        {
            renderingHooked = true;
            lastRenderingTime = TimeSpan.MinValue;
            lastWritten = VerticalOffset;
            CompositionTarget.Rendering += OnRendering;
        }
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        // The frame's own time (the display's refresh it is meant for); Rendering can be raised twice for one frame.
        var frameTime = (e as RenderingEventArgs)?.RenderingTime ?? clock.Elapsed;
        if (frameTime == lastRenderingTime)
        {
            return;
        }

        // The first frame of a motion is shown a refresh after the input: it moves by one (so it shows a step at once and
        // WPF keeps rendering on the display's beat); then by the frames' own times, up to two refreshes and a bit: a
        // frame WPF shows late (it happens as a motion starts, 16-23 ms at 179 Hz) moves the view by no more than a
        // normal frame would, instead of a jump of three or four steps at once (the motion ends that much later).
        var elapsed = lastRenderingTime == TimeSpan.MinValue
            ? FirstFrameMs
            : Math.Clamp((frameTime - lastRenderingTime).TotalMilliseconds, 0, 50);
        if (lastRenderingTime != TimeSpan.MinValue && elapsed >= 2)
        {
            NoteRefresh(elapsed);
            elapsed = Math.Min(elapsed, Math.Max(8, refreshMs * 2.2));
        }

        lastRenderingTime = frameTime;

        // Something else moved the view meanwhile (a jump, the keyboard's Home): that wins over the motion.
        if (!double.IsNaN(lastWritten) && Math.Abs(VerticalOffset - Math.Clamp(lastWritten, 0, ScrollableHeight)) > 1.5)
        {
            motion.Stop();
        }

        if (!motion.IsRunning)
        {
            Unhook();
            return;
        }

        motion.Advance(elapsed * TimeScale);
        // What is loaded may have shrunk meanwhile: the view stays within it.
        motion.Limit(0, Math.Max(0, ScrollableHeight));

        // On the device-pixel grid (what layout rounding shows anyway), never past the target; the last frame is the
        // target itself, so coming to rest moves nothing. Every frame of the motion is presented (the heartbeat).
        var value = Math.Clamp(motion.ShownOffset(), 0, Math.Max(0, ScrollableHeight));
        AnimationFrames++;
        if (value != lastWritten)
        {
            Write(value);
        }

        if (motion.IsRunning)
        {
            heartbeat = !heartbeat;
            InvalidateVisual();
        }
        else
        {
            Unhook();
        }
    }

    private void Unhook()
    {
        if (renderingHooked)
        {
            renderingHooked = false;
            CompositionTarget.Rendering -= OnRendering;
        }
    }
}
