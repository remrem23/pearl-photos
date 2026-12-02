namespace PearlPhotos.Desktop;

/// <summary>
/// T171: how fast the new installer comes, from the last few seconds of the download (a resumed download counts only
/// what comes now), and how long it has left. The owner's download ran at ~100 KB/s with nothing on screen to say so.
/// </summary>
internal sealed class UpdateDownloadSpeed
{
    /// <summary>The speed is read over this window, so a short stall or burst does not swing the time left.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(5);

    /// <summary>No speed is said before this much of the download (the first second is the connection, not the pace).</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(2);

    /// <summary>Longer than this left: "slow", with the hint to download in the browser.</summary>
    public static readonly TimeSpan SlowWhenLongerThan = TimeSpan.FromMinutes(3);

    private readonly Queue<(TimeSpan At, long Received)> samples = new();
    private TimeSpan? started;

    public void Add(TimeSpan at, long received)
    {
        started ??= at;
        samples.Enqueue((at, received));
        while (samples.Count > 2 && at - samples.Peek().At > Window)
        {
            samples.Dequeue();
        }
    }

    /// <summary>Bytes per second over the window; null until there is enough to say.</summary>
    public double? BytesPerSecond
    {
        get
        {
            if (samples.Count < 2 || started is not { } first)
            {
                return null;
            }

            var (fromAt, fromBytes) = samples.Peek();
            var (toAt, toBytes) = samples.Last();
            var seconds = (toAt - fromAt).TotalSeconds;
            return toAt - first < Settle || seconds <= 0 ? null : Math.Max(0, toBytes - fromBytes) / seconds;
        }
    }

    /// <summary>The time left for <paramref name="total"/> bytes; null without a size or a speed.</summary>
    public TimeSpan? Remaining(long total)
    {
        if (total <= 0 || BytesPerSecond is not { } speed || samples.Count == 0)
        {
            return null;
        }

        var left = Math.Max(0, total - samples.Last().Received);
        return speed <= 0 ? TimeSpan.MaxValue : TimeSpan.FromSeconds(Math.Min(left / speed, TimeSpan.FromDays(1).TotalSeconds));
    }

    public bool IsSlow(long total) => Remaining(total) is { } left && left > SlowWhenLongerThan;
}
