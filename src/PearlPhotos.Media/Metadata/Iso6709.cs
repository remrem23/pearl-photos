using System.Globalization;
using System.Text.RegularExpressions;

namespace PearlPhotos.Media;

/// <summary>
/// T200: a place as QuickTime movies write it (ISO 6709): "+37.3317-122.0302+012.345/" in iPhone videos
/// (com.apple.quicktime.location.ISO6709) and Android ones (the ©xyz atom). Degrees with a fraction, or degrees and
/// minutes (and seconds) run together: +DDMM.MMM / +DDDMM.MMM, +DDMMSS.SS / +DDDMMSS.SS. Altitude and the CRS are ignored.
/// </summary>
public static partial class Iso6709
{
    [GeneratedRegex(@"^\s*(?<lat>[+-]\d{2,6}(?:\.\d+)?)(?<lon>[+-]\d{3,7}(?:\.\d+)?)")]
    private static partial Regex Pattern();

    public static bool TryParse(string? text, out double latitude, out double longitude)
    {
        latitude = longitude = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var match = Pattern().Match(text);
        if (!match.Success
            || Degrees(match.Groups["lat"].Value, 2) is not { } lat
            || Degrees(match.Groups["lon"].Value, 3) is not { } lon
            || !double.IsFinite(lat) || !double.IsFinite(lon)
            || Math.Abs(lat) > 90 || Math.Abs(lon) > 180)
        {
            return false;
        }

        latitude = lat;
        longitude = lon;
        return true;
    }

    /// <summary>One coordinate: <paramref name="degreeDigits"/> digits of degrees, then minutes and seconds when there are more.</summary>
    private static double? Degrees(string value, int degreeDigits)
    {
        var sign = value[0] == '-' ? -1 : 1;
        var body = value[1..];
        var dot = body.IndexOf('.');
        var whole = dot < 0 ? body : body[..dot];
        var fraction = dot < 0 ? "" : body[dot..];
        double Number(string digits) => double.Parse(digits, NumberStyles.Float, CultureInfo.InvariantCulture);
        if (whole.Length == degreeDigits)
        {
            return sign * Number(whole + fraction);
        }

        if (whole.Length == degreeDigits + 2)
        {
            return sign * (Number(whole[..degreeDigits]) + Number(whole[degreeDigits..] + fraction) / 60);
        }

        if (whole.Length == degreeDigits + 4)
        {
            return sign * (Number(whole[..degreeDigits]) + Number(whole.Substring(degreeDigits, 2)) / 60 + Number(whole[(degreeDigits + 2)..] + fraction) / 3600);
        }

        return null;
    }
}
