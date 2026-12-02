namespace PearlPhotos.Core;

/// <summary>
/// Knows whether the user is interacting right now (scrolling, dragging the timeline, stepping through the viewer)
/// so background work can step aside: thumbnail backlog, photo details and folder checks wait until the input has
/// been quiet for <see cref="QuietPeriod"/>. Work the user is waiting for (visible thumbnails, the next viewer image)
/// never waits. Deferred work is only delayed, never dropped, and never longer than the caller's cap.
/// </summary>
public static class InteractionGovernor
{
    public static readonly TimeSpan QuietPeriod = TimeSpan.FromMilliseconds(400);

    private static long lastInteractionTicks = long.MinValue / 2;
    private static long deferrals;

    /// <summary>True while the last input was less than <see cref="QuietPeriod"/> ago.</summary>
    public static bool IsInteracting => Environment.TickCount64 - Volatile.Read(ref lastInteractionTicks) < (long)QuietPeriod.TotalMilliseconds;

    /// <summary>How many times background work stepped aside for input (Diagnostics → Performance).</summary>
    public static long Deferrals => Interlocked.Read(ref deferrals);

    /// <summary>Called by the UI on scroll, timeline drag and viewer navigation. Cheap: one memory write.</summary>
    public static void NotifyInteraction() => Volatile.Write(ref lastInteractionTicks, Environment.TickCount64);

    /// <summary>Returns once input has been quiet for <see cref="QuietPeriod"/>, or after <paramref name="maxWait"/>.</summary>
    public static async Task WaitForQuietAsync(CancellationToken cancellationToken, TimeSpan? maxWait = null)
    {
        if (!IsInteracting)
        {
            return;
        }

        Interlocked.Increment(ref deferrals);
        var deadline = Environment.TickCount64 + (long)(maxWait ?? TimeSpan.FromSeconds(10)).TotalMilliseconds;
        while (IsInteracting && Environment.TickCount64 < deadline)
        {
            var remaining = (long)QuietPeriod.TotalMilliseconds - (Environment.TickCount64 - Volatile.Read(ref lastInteractionTicks));
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(remaining, 30, 400)), cancellationToken).ConfigureAwait(false);
        }
    }
}
