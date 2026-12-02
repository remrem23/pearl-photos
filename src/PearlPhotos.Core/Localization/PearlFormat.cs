using System.Globalization;

namespace PearlPhotos.Core.Localization;

/// <summary>
/// T151: the one place numbers, sizes and times are written. Numbers and sizes as Pearl's language writes them, whatever
/// Windows' region says: "48 189", "1,5 ГБ" in Russian; "48,189", "1.5 GB" in English. (Before, the left menu wrote by
/// the language and the pages by the region, so a page could say "48,189" beside "48 189".) The time of day (D50, T161):
/// 12 or 24 hours as the person set Windows' clock ("21:21" or "9:21 PM"), in the language's words. Read at the moment
/// of writing, so a language applied later is followed. Words with a number (<see cref="PearlText"/>) use it too.
/// </summary>
public static class PearlFormat
{
    /// <summary>Windows' short time as the person set it (Settings → Time and language), read when Pearl starts.</summary>
    private static readonly string WindowsClock = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern;

    [ThreadStatic]
    private static string? clockOverride;

    /// <summary>Tests: the clock as if Windows were set to it ("HH:mm", "h:mm tt"), on this thread only; null: Windows' own.</summary>
    internal static string? ClockOverride
    {
        get => clockOverride;
        set => clockOverride = value;
    }

    /// <summary>The time pattern used: Windows' clock ("HH:mm", "H:mm", "h:mm tt").</summary>
    public static string ClockPattern => ClockOverride ?? WindowsClock;

    /// <summary>Windows' clock shows 12 hours (an "h" outside quotes; "H" is 24).</summary>
    public static bool IsTwelveHourClock => UsesTwelveHours(ClockPattern);

    internal static bool UsesTwelveHours(string pattern)
    {
        var quoted = false;
        foreach (var letter in pattern)
        {
            if (letter is '\'' or '"')
            {
                quoted = !quoted;
            }
            else if (!quoted && letter == 'h')
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The culture numbers and times are written in: Russian or English (en-US).</summary>
    public static CultureInfo Culture => PearlLanguage.IsRussian ? PearlLanguage.Russian : PearlLanguage.English;

    /// <summary>A whole number with groups: "48 189", "48,189".</summary>
    public static string Number(long value) => value.ToString("N0", Culture);

    /// <summary>A number with its own pattern ("0.#", "N1"): "2,1", "2.1".</summary>
    public static string Number(double value, string pattern) => value.ToString(pattern, Culture);

    /// <summary>A size with one decimal and the language's units: "1,5 ГБ", "1.5 GB", "512 B".</summary>
    public static string Size(long bytes) => Size(bytes, whole: false);

    /// <summary>
    /// A size for a short line (T196, the sidebar card): at most three digits, as Explorer writes it: whole from 100 up,
    /// where a tenth tells nothing ("357 ГБ"), one decimal below ("99,5 ГБ"), the next unit from 1000 ("1,0 ТБ"); the
    /// number and its unit never part on two lines.
    /// </summary>
    public static string ShortSize(long bytes) => Size(bytes, whole: true).Replace(' ', ' ');

    private static string Size(long bytes, bool whole)
    {
        string[] units = [Strings.Format_UnitB, Strings.Format_UnitKB, Strings.Format_UnitMB, Strings.Format_UnitGB, Strings.Format_UnitTB];
        var value = (double)Math.Max(bytes, 0);
        var unit = 0;
        while ((whole ? Math.Round(value) >= 1000 : value >= 1024) && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{Number(Math.Max(bytes, 0))} {units[0]}"
            : whole && Math.Round(value, 1) >= 100 ? $"{Number(value, "N0")} {units[unit]}"
            : $"{Number(value, "N1")} {units[unit]}";
    }

    /// <summary>A time of day on Windows' clock: "21:21" or "9:21 PM" (D50).</summary>
    public static string Time(DateTime local) => local.ToString(ClockPattern, ClockCulture);

    /// <inheritdoc cref="Time(DateTime)" />
    public static string Time(DateTimeOffset local) => Time(local.DateTime);

    /// <summary>A time with its seconds on Windows' clock: "18:42:05", "6:42:05 PM" (Similar photos' bursts, T160).</summary>
    public static string TimeWithSeconds(DateTimeOffset local)
        => local.DateTime.ToString(ClockPattern.Contains("ss", StringComparison.Ordinal) ? ClockPattern : ClockPattern.Replace("mm", "mm:ss", StringComparison.Ordinal), ClockCulture);

    /// <summary>A short date in the language and the time on Windows' clock: "12.11.2026 21:21", "11/12/2026 9:21 PM".</summary>
    public static string DateAndTime(DateTime local) => local.ToString(Culture.DateTimeFormat.ShortDatePattern, Culture) + " " + Time(local);

    /// <summary>The language's culture, with "AM"/"PM" where it has none of its own (a 12-hour clock in any language).</summary>
    private static CultureInfo ClockCulture
    {
        get
        {
            var culture = Culture;
            if (!IsTwelveHourClock || (culture.DateTimeFormat.AMDesignator.Length > 0 && culture.DateTimeFormat.PMDesignator.Length > 0))
            {
                return culture;
            }

            var withMarks = (CultureInfo)culture.Clone();
            withMarks.DateTimeFormat.AMDesignator = "AM";
            withMarks.DateTimeFormat.PMDesignator = "PM";
            return withMarks;
        }
    }
}
