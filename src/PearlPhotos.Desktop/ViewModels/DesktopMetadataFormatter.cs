using System.Globalization;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

public static class DesktopMetadataFormatter
{
    /// <summary>A size with one decimal, as Pearl's language writes it (T151): "40.2 KB", "1,5 МБ".</summary>
    public static string FormatFileSize(long bytes) => PearlFormat.Size(bytes);

    /// <summary>The local day in words (D20): "Today", "Yesterday", or "24 October 2026".</summary>
    public static string FormatDayWords(DateTimeOffset value, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var day = TimeZoneInfo.ConvertTime(value, zone).Date;
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        return day == today ? Strings.Format_Today
            : day == today.AddDays(-1) ? Strings.Format_Yesterday
            : PearlText.Date(day, "d MMMM yyyy");
    }

    /// <summary>"Today · 14:03", "24 October 2026 · 14:03": local time, the time as Pearl's language writes it (T151).</summary>
    /// <param name="separator">Between the day and the time: " · " in lists; ", " where the line already has a " · " (T150).</param>
    public static string FormatDayAndTime(DateTimeOffset value, DateTimeOffset now, TimeZoneInfo? zone = null, string separator = " · ")
    {
        zone ??= TimeZoneInfo.Local;
        return $"{FormatDayWords(value, now, zone)}{separator}{PearlFormat.Time(TimeZoneInfo.ConvertTime(value, zone))}";
    }

    public static string FormatDimensions(int? width, int? height)
        => width is null || height is null ? Strings.Format_DimensionsUnavailable : $"{width} \u00D7 {height}";

    public static string FormatDuration(long? durationMs)
    {
        if (durationMs is null)
        {
            return "-";
        }

        var duration = TimeSpan.FromMilliseconds(durationMs.Value);
        return duration.TotalHours >= 1
            ? duration.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : duration.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }

    /// <summary>A Live Photo's motion: "2 s", "2,1 с" (one decimal at most, as Pearl's language writes it, T151).</summary>
    public static string FormatMotionSeconds(long durationMs)
        => PearlText.Format(Strings.Format_Seconds, PearlFormat.Number(durationMs / 1000d, "0.#"));

    /// <summary>A video's clock: "0:03", "1:02:07" (for "0:03 / 0:06" beside the seek bar).</summary>
    public static string FormatClock(TimeSpan time)
    {
        if (time < TimeSpan.Zero)
        {
            time = TimeSpan.Zero;
        }

        return time.TotalHours >= 1
            ? time.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : time.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }

    public static string FormatCamera(string? make, string? model)
    {
        // "Canon EOS 5D", never "Canon Canon EOS 5D" (T56).
        return CameraName.Format(make, model) ?? Strings.Format_CameraInfoUnavailable;
    }

    public static string FormatLens(string? lensModel)
        => string.IsNullOrWhiteSpace(lensModel) ? Strings.Format_LensInfoUnavailable : lensModel;

    public static string FormatGps(double? latitude, double? longitude)
        => latitude is null || longitude is null
            ? Strings.Format_LocationUnavailable
            : $"{latitude.Value.ToString("0.#####", CultureInfo.InvariantCulture)}, {longitude.Value.ToString("0.#####", CultureInfo.InvariantCulture)}";

    /// <summary>A moment as people read it (D20): "Today · 14:03", "1 May 2024 · 14:03" (local, no seconds).</summary>
    public static string FormatDate(DateTimeOffset? value)
        => value is null ? "-" : FormatDayAndTime(value.Value, DateTimeOffset.Now);

    /// <summary>In a sentence ("Deleted today · 14:03", "Checked yesterday · 9:15"): Today and Yesterday in lower case.</summary>
    public static string FormatDateInSentence(DateTimeOffset value, DateTimeOffset now, TimeZoneInfo? zone = null, string separator = " · ")
    {
        var text = FormatDayAndTime(value, now, zone, separator);
        return text.StartsWith(Strings.Format_Today, StringComparison.Ordinal) || text.StartsWith(Strings.Format_Yesterday, StringComparison.Ordinal)
            ? char.ToLower(text[0], PearlLanguage.Current) + text[1..]
            : text;
    }

    /// <summary>For the diagnostics log only (For support): to the second.</summary>
    public static string FormatDateWithSeconds(DateTimeOffset? value)
        => value is null ? "-" : value.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>The details panel's date: the same as <see cref="FormatDate"/>.</summary>
    public static string FormatDisplayDateTime(DateTimeOffset? value) => FormatDate(value);

    /// <summary>A day (D20): "Today", "Yesterday", "1 May 2024".</summary>
    public static string FormatDateOnly(DateTimeOffset? value)
        => value is null ? "-" : FormatDayWords(value.Value, DateTimeOffset.Now);

    /// <summary>A month (D20): "May 2024" (the year scrubber's bubble, Import history's months).</summary>
    public static string FormatMonth(int year, int month)
        => PearlText.MonthYear(year, month);

    /// <summary>A calendar day of the library (a day header): "Today", "Yesterday", "24 October 2026".</summary>
    public static string FormatCalendarDay(int year, int month, int day, DateTime today)
    {
        var date = new DateTime(year, month, day);
        return date == today.Date ? Strings.Format_Today
            : date == today.Date.AddDays(-1) ? Strings.Format_Yesterday
            : PearlText.Date(date, "d MMMM yyyy");
    }

    public static string FormatMetadataStatus(string? source, string? confidence)
    {
        if (string.IsNullOrWhiteSpace(source) && string.IsNullOrWhiteSpace(confidence))
        {
            return Strings.Format_MetadataNotExtracted;
        }

        if (string.IsNullOrWhiteSpace(source))
        {
            return string.IsNullOrWhiteSpace(confidence) ? Strings.Format_MetadataNotExtracted : confidence;
        }

        return string.IsNullOrWhiteSpace(confidence) ? source : $"{source} / {confidence}";
    }
}
