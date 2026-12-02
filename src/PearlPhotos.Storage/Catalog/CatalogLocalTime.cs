using System.Collections.Concurrent;
using System.Globalization;

namespace PearlPhotos.Storage;

/// <summary>
/// The catalog stores dates in UTC; days and months in the grid, the year scale and the date filters are the person's
/// local calendar. The year scale counts rows per UTC month in SQL (a prefix of the stored text, as before) and makes
/// local months from those counts here: a UTC day in which no local month begins lies wholly in one local month, which
/// is its UTC month. Only the few UTC days in which a local month begins (local midnight of the 1st is not a UTC
/// midnight) are counted per minute, so every photo lands in its own local month in any time zone (half and quarter
/// hours, clock changes).
/// </summary>
public static class CatalogLocalTime
{
    public const int MonthKeyLength = 7;
    public const int DayKeyLength = 10;
    public const int MinuteKeyLength = 16;

    private static readonly ConcurrentDictionary<string, string> BoundaryDayLists = new(StringComparer.Ordinal);

    /// <summary>"yyyy-MM-dd" of the local date.</summary>
    public static string DayKey(DateTimeOffset utc, TimeZoneInfo zone)
        => TimeZoneInfo.ConvertTime(utc, zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// The local month of a bucket: "yyyy-MM" (rows on days without a local month boundary: that month) or
    /// "yyyy-MM-ddTHH:mm" (a minute on a boundary day: the local month of that minute).
    /// </summary>
    public static (int Year, int Month) MonthOf(string bucket, TimeZoneInfo zone)
    {
        if (bucket.Length < MinuteKeyLength)
        {
            return (int.Parse(bucket.AsSpan(0, 4), CultureInfo.InvariantCulture), int.Parse(bucket.AsSpan(5, 2), CultureInfo.InvariantCulture));
        }

        var local = TimeZoneInfo.ConvertTime(StartOf(bucket), zone);
        return (local.Year, local.Month);
    }

    /// <summary>
    /// The SQL bucket of a stored date (column <paramref name="column"/>): its UTC month, or its UTC minute on a day in
    /// which a local month of <paramref name="zone"/> begins. The day list is a constant of the time zone.
    /// </summary>
    public static string BucketSql(string column, TimeZoneInfo zone)
    {
        var days = BoundaryDayLists.GetOrAdd(zone.ToSerializedString(), _ => BuildBoundaryDayList(zone));
        return days.Length == 0
            ? $"substr({column}, 1, {MonthKeyLength})"
            : $"CASE WHEN substr({column}, 1, {DayKeyLength}) IN ({days}) THEN substr({column}, 1, {MinuteKeyLength}) ELSE substr({column}, 1, {MonthKeyLength}) END";
    }

    /// <summary>The UTC days (1900–2100) in which a local month begins somewhere other than at UTC midnight.</summary>
    public static IReadOnlyList<string> MonthBoundaryUtcDays(TimeZoneInfo zone)
    {
        var days = new List<string>();
        for (var year = 1900; year <= 2100; year++)
        {
            for (var month = 1; month <= 12; month++)
            {
                var start = new DateTime(year, month, 1);
                while (zone.IsInvalidTime(start))
                {
                    // A clock change skips local midnight: the month begins at the first valid moment.
                    start = start.AddMinutes(15);
                }

                var utc = TimeZoneInfo.ConvertTimeToUtc(start, zone);
                if (utc.TimeOfDay != TimeSpan.Zero)
                {
                    days.Add(utc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                }
            }
        }

        return days;
    }

    private static string BuildBoundaryDayList(TimeZoneInfo zone)
        => string.Join(",", MonthBoundaryUtcDays(zone).Distinct(StringComparer.Ordinal).Select(day => $"'{day}'"));

    private static DateTimeOffset StartOf(string minute)
        => DateTimeOffset.ParseExact(minute[..MinuteKeyLength], "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
}
