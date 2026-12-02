namespace PearlPhotos.Core;

/// <summary>T200: a photo or video on the map of Places (D54): where, when, and which kind.</summary>
/// <param name="Date">Its date as the library sorts it: the capture date, or the file's date when there is none.</param>
public readonly record struct PhotoPlacePoint(string AssetId, double Latitude, double Longitude, DateTimeOffset Date, bool IsVideo);

/// <summary>
/// T200: every photo and video with a usable place, the number without one ("N photos without a place"), and the
/// version of these data: when it changes, the map reads them again.
/// </summary>
public sealed record PhotoPlaceSet(IReadOnlyList<PhotoPlacePoint> Points, int WithoutPlace, long Version);

/// <summary>
/// T200: a rectangle on the map, in degrees. <see cref="West"/> greater than <see cref="East"/> crosses the 180th
/// meridian (the Pacific): from West eastwards to 180, then from -180 to East.
/// </summary>
public sealed record PhotoPlaceBounds(double South, double West, double North, double East)
{
    public bool CrossesAntimeridian => West > East;

    public bool Contains(double latitude, double longitude)
        => latitude >= South && latitude <= North
           && (CrossesAntimeridian ? longitude >= West || longitude <= East : longitude >= West && longitude <= East);
}

/// <summary>T200: which coordinates are a place. The same rule as the catalog's queries (PhotoPlaceStore).</summary>
public static class PhotoPlaceRules
{
    /// <summary>Within this of 0, 0 ("Null Island"): a camera that wrote zeros, not a photo taken in the Gulf of Guinea.</summary>
    public const double NullIsland = 0.000_001;

    public static bool IsUsable(double? latitude, double? longitude)
        => latitude is { } lat && longitude is { } lon
           && double.IsFinite(lat) && double.IsFinite(lon)
           && lat is >= -90 and <= 90 && lon is >= -180 and <= 180
           && !(Math.Abs(lat) < NullIsland && Math.Abs(lon) < NullIsland);
}
