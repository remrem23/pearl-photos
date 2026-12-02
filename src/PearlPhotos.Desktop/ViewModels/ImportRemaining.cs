using System.Diagnostics;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// "143 left · 1,2 GB · about 4 min" under an import's bar (T55, I6). The items and the size left are known from the
/// start; the time is said only once the pace is steady (about 10 s of copying, a few items done), never as a guess
/// from the first file.
/// </summary>
public sealed class ImportRemaining
{
    /// <summary>The time left is said after this much copying.</summary>
    public static readonly TimeSpan SteadyAfter = TimeSpan.FromSeconds(10);

    private readonly Func<TimeSpan> elapsed;
    private TimeSpan? firstDoneAt;
    private long bytesAtFirstDone;

    /// <param name="elapsed">The time since the import started (tests pass their own clock).</param>
    public ImportRemaining(Func<TimeSpan>? elapsed = null)
    {
        if (elapsed is null)
        {
            var watch = Stopwatch.StartNew();
            elapsed = () => watch.Elapsed;
        }

        this.elapsed = elapsed;
    }

    /// <summary>"143 left · 1,2 GB", then "· about 4 min" once the pace is known; empty when nothing is left.</summary>
    public string Describe(int itemsLeft, long bytesLeft, long bytesDone, int itemsDone)
    {
        if (itemsLeft <= 0)
        {
            return "";
        }

        var text = PearlText.Format(Strings.IPhone_RemainingLeft, itemsLeft);
        if (bytesLeft > 0)
        {
            text += $" · {DesktopMetadataFormatter.FormatFileSize(bytesLeft)}";
        }

        var now = elapsed();
        if (itemsDone > 0 && firstDoneAt is null)
        {
            // The pace is measured from the first finished item: the time before it was getting ready.
            firstDoneAt = now;
            bytesAtFirstDone = bytesDone;
        }

        if (firstDoneAt is { } start && now - start >= SteadyAfter && itemsDone >= 3 && bytesDone > bytesAtFirstDone && bytesLeft > 0)
        {
            var perSecond = (bytesDone - bytesAtFirstDone) / (now - start).TotalSeconds;
            text += $" · {DescribeTime(TimeSpan.FromSeconds(bytesLeft / perSecond))}";
        }

        return text;
    }

    /// <summary>"less than a minute", "about 4 min", "about 1 h 20 min".</summary>
    internal static string DescribeTime(TimeSpan left)
        => left.TotalMinutes < 1
            ? Strings.IPhone_RemainingUnderMinute
            : left.TotalHours < 1
                ? PearlText.Format(Strings.IPhone_RemainingMinutes, Math.Ceiling(left.TotalMinutes))
                : PearlText.Format(Strings.IPhone_RemainingHours, (int)left.TotalHours, left.Minutes);
}
