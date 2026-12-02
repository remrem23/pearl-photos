namespace PearlPhotos.Media;

/// <summary>
/// Turns a capture date read from a file into a point in time without ever throwing. A camera whose clock was never
/// set writes dates like 0001:01:01, and with a positive time zone that is before the first moment .NET can hold:
/// such a date means "no date", it must not stop the reading of every other photo (T87).
/// </summary>
public static class CaptureDates
{
    /// <summary>Photography is younger than this; anything earlier is a clock that was never set.</summary>
    public const int EarliestYear = 1800;

    /// <summary>The capture time in UTC, or null when the date is outside any sensible range.</summary>
    public static DateTimeOffset? ToUtc(DateTime local, TimeSpan offset)
    {
        if (local.Year < EarliestYear || local.Year > 9998 || offset.Duration() > TimeSpan.FromHours(14))
        {
            return null;
        }

        return new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), offset).ToUniversalTime();
    }

    /// <summary>The capture time in UTC for a date without a time zone: the computer's own zone at that date.</summary>
    public static DateTimeOffset? ToUtcInLocalZone(DateTime local)
    {
        if (local.Year < EarliestYear || local.Year > 9998)
        {
            return null;
        }

        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        return ToUtc(unspecified, TimeZoneInfo.Local.GetUtcOffset(unspecified));
    }

    /// <summary>A movie length in milliseconds, or null when the stored value cannot be a real length.</summary>
    public static long? DurationMs(double? seconds)
    {
        // Ten days is far beyond any camera recording; larger or broken values (NaN, infinity) mean "unknown".
        if (seconds is not { } value || double.IsNaN(value) || value < 0 || value > TimeSpan.FromDays(10).TotalSeconds)
        {
            return null;
        }

        return (long)Math.Round(value * 1000d);
    }
}
