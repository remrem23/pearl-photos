using System.Diagnostics;

namespace PearlPhotos.Desktop;

/// <summary>Progress that runs a callback right away, on the reporting thread (no context capture).</summary>
internal sealed class CallbackProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}

/// <summary>
/// Progress for the UI from busy work: reports may come from any thread and as often as they like; the latest value is
/// applied on the UI thread at most once per interval, and the last one is never lost. An import reporting after every
/// file therefore updates its page about four times a second, not once per file.
/// </summary>
public sealed class ThrottledProgress<T> : IProgress<T>
{
    private readonly object gate = new();
    private readonly Action<T> apply;
    private readonly TimeSpan interval;
    private readonly Func<TimeSpan> clock;
    private readonly Action<TimeSpan, Action> schedule;
    private T? latest;
    private bool hasPending;
    private bool flushScheduled;
    private bool isCompleted;
    private TimeSpan? lastApplied;

    /// <param name="apply">Runs on the UI thread with the latest value.</param>
    /// <param name="interval">The shortest time between two applied values.</param>
    /// <param name="context">The UI thread's context (the current one by default).</param>
    /// <param name="clock">Elapsed time (tests pass their own).</param>
    /// <param name="schedule">Runs an action on the UI thread after a delay (tests pass their own).</param>
    public ThrottledProgress(
        Action<T> apply,
        TimeSpan interval,
        SynchronizationContext? context = null,
        Func<TimeSpan>? clock = null,
        Action<TimeSpan, Action>? schedule = null)
    {
        this.apply = apply ?? throw new ArgumentNullException(nameof(apply));
        this.interval = interval;
        var stopwatch = Stopwatch.StartNew();
        this.clock = clock ?? (() => stopwatch.Elapsed);
        var uiContext = context ?? SynchronizationContext.Current;
        this.schedule = schedule ?? ((delay, action) =>
        {
            void Post() => (uiContext is null ? action : () => uiContext.Post(_ => action(), null))();
            if (delay <= TimeSpan.Zero)
            {
                Post();
            }
            else
            {
                _ = Task.Delay(delay).ContinueWith(_ => Post(), TaskScheduler.Default);
            }
        });
    }

    /// <summary>How many values were applied (for tests and diagnostics).</summary>
    public int AppliedCount { get; private set; }

    public void Report(T value)
    {
        TimeSpan delay;
        lock (gate)
        {
            if (isCompleted)
            {
                return;
            }

            latest = value;
            hasPending = true;
            if (flushScheduled)
            {
                return;
            }

            flushScheduled = true;
            var now = clock();
            var due = lastApplied is { } last ? last + interval : now;
            delay = due > now ? due - now : TimeSpan.Zero;
        }

        schedule(delay, Flush);
    }

    /// <summary>On the UI thread when the work has ended: applies a value still waiting, then ignores later reports.</summary>
    public void Complete()
    {
        lock (gate)
        {
            isCompleted = true;
        }

        ApplyPending();
    }

    private void Flush()
    {
        lock (gate)
        {
            flushScheduled = false;
            if (isCompleted)
            {
                return;
            }
        }

        ApplyPending();
    }

    private void ApplyPending()
    {
        T value;
        lock (gate)
        {
            if (!hasPending)
            {
                return;
            }

            value = latest!;
            hasPending = false;
            lastApplied = clock();
        }

        AppliedCount++;
        apply(value);
    }
}
