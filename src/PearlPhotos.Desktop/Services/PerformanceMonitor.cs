using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Threading;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

/// <summary>Frame pacing and UI-thread responsiveness of one measured interval.</summary>
public sealed record PerformanceSegment(
    string Name,
    double ElapsedMs,
    int Frames,
    double FrameP50Ms,
    double FrameP95Ms,
    double FrameP99Ms,
    double FrameMaxMs,
    int FramesOver33Ms,
    int FramesOver50Ms,
    double InputLatencyP95Ms,
    double InputLatencyMaxMs,
    int UiStallsOver50Ms,
    PerformanceSnapshot Counters,
    string? Note = null);

/// <summary>
/// Local, in-process measurement of UI smoothness for Diagnostics → Performance and the --performance-run harness:
/// frame intervals from <see cref="CompositionTarget.Rendering"/> and input-priority dispatcher latency from a probe
/// thread (how long the UI thread takes to react to an input-priority callback; above 50 ms it is a visible stall).
/// Nothing is written to disk or sent anywhere.
/// </summary>
public sealed class PerformanceMonitor : IDisposable
{
    private readonly Dispatcher dispatcher;
    private readonly object sync = new();
    private readonly List<double> frameIntervals = [];
    private readonly List<double> inputLatencies = [];
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly CancellationTokenSource stop = new();
    private Thread? probeThread;
    private double lastFrameMs = -1;
    private double segmentStartMs;
    private PerformanceSnapshot segmentCounters = PerformanceCounters.Snapshot();
    private bool started;
    private bool profileOperations;
    private readonly Dictionary<DispatcherOperation, double> runningOperations = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, (int Count, double MaxMs, double TotalMs)> slowOperations = new(StringComparer.Ordinal);
    private static readonly System.Reflection.FieldInfo? OperationMethodField =
        typeof(DispatcherOperation).GetField("_method", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    public PerformanceMonitor(Dispatcher dispatcher)
    {
        this.dispatcher = dispatcher;
    }

    /// <summary>Latest input latency seen by the probe (for the live Diagnostics view).</summary>
    public double LastInputLatencyMs { get; private set; }

    /// <summary>Frames rendered per second over the last second (for the live Diagnostics view).</summary>
    public double RecentFramesPerSecond
    {
        get
        {
            lock (sync)
            {
                var total = 0d;
                var count = 0;
                for (var index = frameIntervals.Count - 1; index >= 0 && total < 1000; index--)
                {
                    total += frameIntervals[index];
                    count++;
                }

                return total <= 0 ? 0 : count * 1000d / total;
            }
        }
    }

    /// <summary>
    /// Also records every UI-thread operation longer than 50 ms by name (developer harness only: it hooks every
    /// dispatcher operation, so the live Diagnostics view does not use it).
    /// </summary>
    public void ProfileSlowOperations()
    {
        if (profileOperations)
        {
            return;
        }

        profileOperations = true;
        dispatcher.Hooks.OperationStarted += OnOperationStarted;
        dispatcher.Hooks.OperationCompleted += OnOperationFinished;
        dispatcher.Hooks.OperationAborted += OnOperationFinished;
    }

    public void Start()
    {
        if (started)
        {
            return;
        }

        started = true;
        CompositionTarget.Rendering += OnRendering;
        probeThread = new Thread(ProbeLoop) { IsBackground = true, Name = "Pearl UI latency probe", Priority = ThreadPriority.AboveNormal };
        probeThread.Start();
        BeginSegment();
    }

    /// <summary>Starts a new measured interval (clears frame and latency samples).</summary>
    public void BeginSegment()
    {
        lock (sync)
        {
            frameIntervals.Clear();
            inputLatencies.Clear();
            lastFrameMs = -1;
            segmentStartMs = clock.Elapsed.TotalMilliseconds;
            segmentCounters = PerformanceCounters.Snapshot();
            slowOperations.Clear();
        }
    }

    public PerformanceSegment EndSegment(string name, string? note = null)
    {
        lock (sync)
        {
            var frames = frameIntervals.ToArray();
            var latencies = inputLatencies.ToArray();
            Array.Sort(frames);
            Array.Sort(latencies);
            return new PerformanceSegment(
                name,
                clock.Elapsed.TotalMilliseconds - segmentStartMs,
                frames.Length,
                Percentile(frames, 0.50),
                Percentile(frames, 0.95),
                Percentile(frames, 0.99),
                frames.Length == 0 ? 0 : frames[^1],
                frames.Count(value => value > 33.4),
                frames.Count(value => value > 50),
                Percentile(latencies, 0.95),
                latencies.Length == 0 ? 0 : latencies[^1],
                latencies.Count(value => value > 50),
                PerformanceCounters.Snapshot().Since(segmentCounters),
                AppendSlowOperations(note));
        }
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var now = clock.Elapsed.TotalMilliseconds;
        lock (sync)
        {
            if (lastFrameMs >= 0)
            {
                frameIntervals.Add(now - lastFrameMs);
            }

            lastFrameMs = now;
        }
    }

    private void ProbeLoop()
    {
        using var done = new ManualResetEventSlim();
        while (!stop.IsCancellationRequested)
        {
            done.Reset();
            var sent = clock.Elapsed.TotalMilliseconds;
            try
            {
                dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                {
                    var latency = clock.Elapsed.TotalMilliseconds - sent;
                    LastInputLatencyMs = latency;
                    lock (sync)
                    {
                        inputLatencies.Add(latency);
                    }

                    done.Set();
                }));
            }
            catch (InvalidOperationException)
            {
                return;
            }

            // A blocked UI thread shows up as one long latency sample, not as many.
            done.Wait(TimeSpan.FromSeconds(10));
            stop.Token.WaitHandle.WaitOne(25);
        }
    }

    private void OnOperationStarted(object? sender, DispatcherHookEventArgs e)
        => runningOperations[e.Operation] = clock.Elapsed.TotalMilliseconds;

    private void OnOperationFinished(object? sender, DispatcherHookEventArgs e)
    {
        if (!runningOperations.Remove(e.Operation, out var startedMs))
        {
            return;
        }

        var elapsed = clock.Elapsed.TotalMilliseconds - startedMs;
        if (elapsed < 50)
        {
            return;
        }

        var method = OperationMethodField?.GetValue(e.Operation) as Delegate;
        var name = method is null
            ? $"{e.Operation.Priority}"
            : $"{method.Method.DeclaringType?.Name}.{method.Method.Name} ({e.Operation.Priority})";
        lock (sync)
        {
            slowOperations[name] = slowOperations.TryGetValue(name, out var seen)
                ? (seen.Count + 1, Math.Max(seen.MaxMs, elapsed), seen.TotalMs + elapsed)
                : (1, elapsed, elapsed);
        }
    }

    /// <summary>The three slowest kinds of UI-thread work in the segment, for the report note.</summary>
    private string? AppendSlowOperations(string? note)
    {
        if (!profileOperations || slowOperations.Count == 0)
        {
            return note;
        }

        var slowest = string.Join(", ", slowOperations
            .OrderByDescending(item => item.Value.TotalMs)
            .Take(3)
            .Select(item => $"{item.Key} x{item.Value.Count} max {item.Value.MaxMs:0} ms"));
        return string.IsNullOrWhiteSpace(note) ? $"slow UI work: {slowest}" : $"{note}; slow UI work: {slowest}";
    }

    private static double Percentile(double[] sorted, double fraction)
        => sorted.Length == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(sorted.Length * fraction) - 1, 0, sorted.Length - 1)];

    public void Dispose()
    {
        stop.Cancel();
        if (started)
        {
            CompositionTarget.Rendering -= OnRendering;
        }

        if (profileOperations)
        {
            dispatcher.Hooks.OperationStarted -= OnOperationStarted;
            dispatcher.Hooks.OperationCompleted -= OnOperationFinished;
            dispatcher.Hooks.OperationAborted -= OnOperationFinished;
        }
    }
}
