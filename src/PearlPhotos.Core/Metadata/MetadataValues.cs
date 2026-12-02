namespace PearlPhotos.Core;

/// <summary>
/// T125: numbers read from a file's metadata that are no numbers (NaN, ±∞: a GPS rational of 0/0 in EXIF) or outside what
/// they can be (a latitude past 90°) are left empty. One beta tester's catalog refused a NaN latitude, and the whole batch
/// of photo details it was in was read again and again.
/// </summary>
public static class MetadataValues
{
    /// <summary>The value when it is a real, finite number; otherwise null.</summary>
    public static double? Finite(double? value) => value is { } number && double.IsFinite(number) ? number : null;

    /// <summary>A latitude in degrees, -90 to 90; anything else is null.</summary>
    public static double? Latitude(double? value) => Finite(value) is { } degrees && Math.Abs(degrees) <= 90 ? degrees : null;

    /// <summary>A longitude in degrees, -180 to 180; anything else is null.</summary>
    public static double? Longitude(double? value) => Finite(value) is { } degrees && Math.Abs(degrees) <= 180 ? degrees : null;
}
