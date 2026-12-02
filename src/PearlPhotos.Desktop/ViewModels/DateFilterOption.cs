using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

public sealed record DateFilterOption(string Label, DateFilterKind Kind)
{
    private readonly string label = Label;

    /// <summary>
    /// The words, read from the resources in the language now when the option was made from one (<see cref="Key"/>), so a
    /// language applied after the options were first made is followed (T138: "Most space" stayed English).
    /// </summary>
    public string Label
    {
        get => Key is null ? label : Strings.ResourceManager.GetString(Key, Strings.Culture) ?? label;
        init => label = value;
    }

    /// <summary>The resource the words come from (null: the words as given).</summary>
    public string? Key { get; init; }

    public static IReadOnlyList<DateFilterOption> Defaults { get; } =
    [
        new(Strings.Filter_AnyTime, DateFilterKind.AnyTime) { Key = nameof(Strings.Filter_AnyTime) },
        new(Strings.Filter_Today, DateFilterKind.Today) { Key = nameof(Strings.Filter_Today) },
        new(Strings.Filter_ThisWeek, DateFilterKind.ThisWeek) { Key = nameof(Strings.Filter_ThisWeek) },
        new(Strings.Filter_ThisMonth, DateFilterKind.ThisMonth) { Key = nameof(Strings.Filter_ThisMonth) },
        new(Strings.Filter_ThisYear, DateFilterKind.ThisYear) { Key = nameof(Strings.Filter_ThisYear) }
    ];

    /// <summary>
    /// The range in UTC for the query, from local midnights: "Today" is the computer's calendar day (a photo taken at
    /// 01:30 local time belongs to it in any time zone). The query compares the stored UTC dates with these two values
    /// only, so it keeps using the date index.
    /// </summary>
    public (DateTimeOffset? FromUtc, DateTimeOffset? ToUtc) Resolve(DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        DateTimeOffset Utc(DateTime localMidnight) => new(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(StartOfDay(localMidnight, zone), DateTimeKind.Unspecified), zone), TimeSpan.Zero);
        var endOfToday = Utc(today.AddDays(1)).AddTicks(-1);
        return Kind switch
        {
            DateFilterKind.Today => (Utc(today), endOfToday),
            DateFilterKind.ThisWeek => (Utc(today.AddDays(-6)), endOfToday),
            DateFilterKind.ThisMonth => (Utc(new DateTime(today.Year, today.Month, 1)), endOfToday),
            DateFilterKind.ThisYear => (Utc(new DateTime(today.Year, 1, 1)), endOfToday),
            _ => (null, null)
        };
    }

    /// <summary>Midnight, or the first valid moment after it where a clock change skips midnight.</summary>
    private static DateTime StartOfDay(DateTime date, TimeZoneInfo zone)
    {
        var start = date.Date;
        while (zone.IsInvalidTime(start))
        {
            start = start.AddMinutes(15);
        }

        return start;
    }

    public override string ToString()
        => Label;
}

public enum DateFilterKind
{
    AnyTime,
    Today,
    ThisWeek,
    ThisMonth,
    ThisYear
}
