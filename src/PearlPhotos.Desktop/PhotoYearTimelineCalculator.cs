using System.Globalization;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

/// <summary>A year label of the year scrubber: where the year starts in the catalog and where its label sits.</summary>
public sealed record YearScrubberLabel(int Year, long StartIndex, double Y);

/// <summary>
/// The catalog's date runs for the year scrubber (T25), sorted once when the catalog changes: the period (month and
/// year) and the year at any position by binary search, positions on the track, and the year labels that fit. Nothing
/// here allocates or sorts per scroll tick.
/// </summary>
public sealed class PhotoYearTimeline
{
    /// <summary>Smallest distance between two year labels (their centres), as before (~24 px).</summary>
    public const double MinimumLabelSpacing = 24d;

    private readonly LibraryDateTimelineEntry[] periods;
    private readonly long[] periodStarts;
    private readonly (int Year, long StartIndex)[] years;

    public PhotoYearTimeline(IReadOnlyList<LibraryDateTimelineEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        periods = entries.Where(entry => entry.ItemCount > 0 || entry.TotalCount > 0).OrderBy(entry => entry.StartIndex).ToArray();
        periodStarts = periods.Select(entry => entry.StartIndex).ToArray();
        TotalCount = periods.Length == 0 ? 0 : periods.Max(entry => entry.TotalCount);
        // A year's label goes where it first appears (a sort by import date can bring a year back later).
        var seen = new HashSet<int>();
        years = periods.Where(entry => entry.Year > 0 && seen.Add(entry.Year)).Select(entry => (entry.Year, entry.StartIndex)).ToArray();
    }

    public static PhotoYearTimeline Empty { get; } = new([]);

    public long TotalCount { get; }

    public bool IsEmpty => TotalCount <= 0 || periods.Length == 0;

    /// <summary>One year only: no year labels, the capsule and the month in its bubble are enough.</summary>
    public bool IsSingleYear => years.Length <= 1;

    public IReadOnlyList<int> Years => years.Select(year => year.Year).ToArray();

    /// <summary>How many period lookups were made (tests check that a scroll tick costs one binary search at most).</summary>
    internal int PeriodLookups { get; private set; }

    /// <summary>The month run the item at <paramref name="index"/> belongs to (the first one before the start).</summary>
    public LibraryDateTimelineEntry? PeriodAt(long index)
    {
        if (periods.Length == 0)
        {
            return null;
        }

        PeriodLookups++;
        var found = Array.BinarySearch(periodStarts, index);
        var position = found >= 0 ? found : ~found - 1;
        return periods[Math.Clamp(position, 0, periods.Length - 1)];
    }

    /// <summary>"May 2024" (the bubble's text); "No date" for items without one.</summary>
    public static string FormatPeriod(LibraryDateTimelineEntry? period)
        => period is null ? ""
            : period.Year <= 0 || period.Month is < 1 or > 12 ? PearlPhotos.Core.Localization.Strings.Gallery_NoDate
            : PearlPhotos.Core.Localization.PearlText.MonthYear(period.Year, period.Month);

    /// <summary>The position of an item along the track, 0 (first) to 1 (last).</summary>
    public double RatioOf(long index) => RatioOf((double)index);

    /// <summary>The position of a fractional catalog position along the track (T37: the view can stop inside a row).</summary>
    public double RatioOf(double position)
        => TotalCount <= 1 ? 0d : Math.Clamp(position / (TotalCount - 1), 0d, 1d);

    /// <summary>The catalog position (fractional) at a point along the track (0 to 1).</summary>
    public double PositionAt(double ratio)
        => TotalCount <= 1 ? 0d : Math.Clamp(ratio, 0d, 1d) * (TotalCount - 1);

    /// <summary>The item at a position along the track (0 to 1).</summary>
    public long IndexAt(double ratio)
        => TotalCount <= 1 ? 0 : (long)Math.Round(Math.Clamp(ratio, 0d, 1d) * (TotalCount - 1));

    /// <summary>
    /// The year labels for a track whose positions run from <paramref name="top"/> over <paramref name="length"/> pixels.
    /// Labels never come closer than <paramref name="minimumSpacing"/>: the active, the first and the last year are kept
    /// (the active one wins when it is too close to the first or last), the others only where there is room. A
    /// single-year library has none.
    /// </summary>
    public IReadOnlyList<YearScrubberLabel> LayoutLabels(double top, double length, int? activeYear, double minimumSpacing = MinimumLabelSpacing)
    {
        if (IsSingleYear || !double.IsFinite(length) || length <= 0d)
        {
            return [];
        }

        var all = years.Select(year => new YearScrubberLabel(year.Year, year.StartIndex, top + (RatioOf(year.StartIndex) * length))).ToArray();
        var kept = new List<YearScrubberLabel>();

        bool Fits(YearScrubberLabel label) => kept.All(other => Math.Abs(other.Y - label.Y) >= minimumSpacing);

        if (activeYear is { } active && all.FirstOrDefault(label => label.Year == active) is { } activeLabel)
        {
            kept.Add(activeLabel);
        }

        foreach (var edge in new[] { all[0], all[^1] })
        {
            if (!kept.Contains(edge) && Fits(edge))
            {
                kept.Add(edge);
            }
        }

        foreach (var label in all)
        {
            if (!kept.Contains(label) && Fits(label))
            {
                kept.Add(label);
            }
        }

        return kept.OrderBy(label => label.Y).ToArray();
    }
}

public static class PhotoYearTimelineCalculator
{
    public static long MapPagePositionToCatalogIndex(
        int pageOffset,
        int loadedCount,
        long totalCount,
        double pageScrollRatio)
    {
        if (loadedCount <= 0 || totalCount <= 0)
        {
            return 0;
        }

        var ratio = Math.Clamp(pageScrollRatio, 0d, 1d);
        var localIndex = loadedCount <= 1 ? 0 : (long)Math.Round((loadedCount - 1) * ratio);
        return Math.Clamp(pageOffset + localIndex, 0, totalCount - 1);
    }
}
