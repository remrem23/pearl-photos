using System.Globalization;
using System.Text;

namespace PearlPhotos.Desktop.Places;

/// <summary>A photo on the map: its id (an asset id, T200) and where it was taken.</summary>
public sealed record PlacesPoint(string Id, double Longitude, double Latitude);

/// <summary>
/// T199: where the "Places" map takes its points from. T200 (Media) gives the photos' own places; until then the
/// developer preview shows <see cref="TrialPlacesPoints"/>.
/// </summary>
public interface IPlacesPointSource
{
    Task<IReadOnlyList<PlacesPoint>> GetPointsAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Trial points (not photos) for the developer preview and its measures: as T197, most around 30 cities of the world,
/// the rest over land; the same every time (a fixed seed).
/// </summary>
public sealed class TrialPlacesPoints(int count = TrialPlacesPoints.DefaultCount) : IPlacesPointSource
{
    public const int DefaultCount = 100_000;

    private static readonly (double Lon, double Lat)[] Cities =
    [
        (2.35, 48.86), (13.4, 52.52), (-0.12, 51.5), (12.5, 41.9), (-3.7, 40.42), (28.98, 41.01), (55.27, 25.2), (100.5, 13.75),
        (139.69, 35.68), (116.4, 39.9), (-74.0, 40.71), (-118.24, 34.05), (-43.2, -22.9), (151.2, -33.87), (18.42, -33.92),
        (31.24, 30.04), (77.2, 28.6), (14.42, 50.08), (23.7, 37.98), (44.8, 41.7), (-99.13, 19.43), (103.8, 1.35), (4.9, 52.37),
        (-9.14, 38.72), (19.04, 47.5), (-79.38, 43.65), (-58.38, -34.6), (126.98, 37.57), (36.82, -1.29), (174.76, -36.85)
    ];

    private static readonly (double West, double South, double East, double North)[] Areas =
    [
        (-10, 37, 40, 60), (60, 10, 120, 45), (-120, 30, -75, 50), (-75, -35, -45, 0), (15, -30, 35, 10), (115, -35, 150, -20),
        (-5, 5, 40, 30), (100, 20, 140, 45), (-100, 15, -80, 30), (65, 5, 90, 30)
    ];

    public Task<IReadOnlyList<PlacesPoint>> GetPointsAsync(CancellationToken cancellationToken)
        => Task.Run(() => Create(count), cancellationToken);

    public static IReadOnlyList<PlacesPoint> Create(int count)
    {
        var random = new Random(191);
        double Gauss()
        {
            var sum = 0.0;
            for (var i = 0; i < 6; i++)
            {
                sum += random.NextDouble();
            }

            return (sum - 3) / 1.2;
        }

        var points = new PlacesPoint[count];
        for (var i = 0; i < count; i++)
        {
            double lon, lat;
            if (random.NextDouble() < 0.75)
            {
                var city = Cities[random.Next(Cities.Length)];
                var spread = random.NextDouble() < 0.6 ? 0.08 : 1.2;
                lon = city.Lon + Gauss() * spread * 1.6;
                lat = city.Lat + Gauss() * spread;
            }
            else
            {
                var area = Areas[random.Next(Areas.Length)];
                lon = area.West + random.NextDouble() * (area.East - area.West);
                lat = area.South + random.NextDouble() * (area.North - area.South);
            }

            points[i] = new PlacesPoint("trial-" + i.ToString(CultureInfo.InvariantCulture), Math.Clamp(lon, -180, 180), Math.Clamp(lat, -84, 84));
        }

        return points;
    }
}

/// <summary>The points as the page reads them: GeoJSON, each point's id in its properties.</summary>
public static class PlacesPointsJson
{
    public static byte[] Write(IReadOnlyList<PlacesPoint> points)
    {
        var json = new StringBuilder(64 + points.Count * 96);
        json.Append("""{"type":"FeatureCollection","features":[""");
        for (var i = 0; i < points.Count; i++)
        {
            var point = points[i];
            if (!double.IsFinite(point.Longitude) || !double.IsFinite(point.Latitude))
            {
                continue;
            }

            if (json[^1] != '[')
            {
                json.Append(',');
            }

            json.Append("""{"type":"Feature","geometry":{"type":"Point","coordinates":[""")
                .Append(point.Longitude.ToString("0.######", CultureInfo.InvariantCulture)).Append(',')
                .Append(point.Latitude.ToString("0.######", CultureInfo.InvariantCulture))
                .Append("""]},"properties":{"id":""")
                .Append(System.Text.Json.JsonSerializer.Serialize(point.Id))
                .Append("}}");
        }

        json.Append("]}");
        return Encoding.UTF8.GetBytes(json.ToString());
    }
}
