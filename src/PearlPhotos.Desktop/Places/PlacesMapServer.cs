using System.Globalization;
using System.IO;
using System.Text;

namespace PearlPhotos.Desktop.Places;

/// <summary>What <see cref="PlacesMapServer"/> answers one request with.</summary>
public sealed record PlacesMapResponse(int Status, string Reason, string Headers, Stream? Body)
{
    public static PlacesMapResponse Refused { get; } = new(403, "Forbidden", "Cache-Control: no-store", null);

    public static PlacesMapResponse NotFound { get; } = new(404, "Not Found", "Cache-Control: no-store", null);
}

/// <summary>
/// T199 (D54, T197): everything the "Places" map page reads, given by Pearl itself to WebView2 (its
/// WebResourceRequested): the page, MapLibre, the glyphs, the world map file and the photo points. Nothing comes from the
/// internet and the page can reach nothing else: any other address is refused. Files are given in pieces when the page
/// asks for a range (PMTiles reads the map that way), each piece read on its own (never the whole map into memory).
/// The address is <see cref="Origin"/>: a name of the reserved ".example" zone, never a real site, and not ".local",
/// which costs about 2 s a start while Windows looks for such a computer (T197).
/// </summary>
public sealed class PlacesMapServer
{
    public const string Host = "pearl-map.example";

    public const string Origin = "https://" + Host;

    /// <summary>The photo points (GeoJSON), from <see cref="IPlacesPointSource"/> (T200).</summary>
    public const string PointsPath = "points.geojson";

    /// <summary>A piece larger than this is cut (PMTiles asks for at most a few hundred KB).</summary>
    public const long MaxRangeBytes = 16L * 1024 * 1024;

    private readonly string webRoot;
    private byte[] points = Encoding.UTF8.GetBytes("""{"type":"FeatureCollection","features":[]}""");
    private long served;
    private long refused;

    /// <param name="webRoot">The folder of the page and its files (Places beside Pearl's exe).</param>
    public PlacesMapServer(string webRoot)
    {
        this.webRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(webRoot)) + Path.DirectorySeparatorChar;
    }

    /// <summary>The page and its files beside Pearl's exe.</summary>
    public static string DefaultWebRoot => Path.Combine(AppContext.BaseDirectory, "Places");

    /// <summary>Requests answered with a file or the points.</summary>
    public long Served => Interlocked.Read(ref served);

    /// <summary>Requests refused: another address than the page's own (the internet) or a path outside its folder.</summary>
    public long Refused => Interlocked.Read(ref refused);

    /// <summary>The points the page shows from now on (read again when the page loads).</summary>
    public void SetPoints(IReadOnlyList<PlacesPoint> photoPoints) => points = PlacesPointsJson.Write(photoPoints);

    public int PointsBytes => points.Length;

    /// <summary>
    /// T203: the detailed country maps downloaded and checked (null: none). The page reads their list at
    /// <c>maps/index.json</c> and each map at <c>maps/&lt;ID&gt;.pmtiles</c>; nothing else of the Maps folder is given.
    /// </summary>
    public Func<IReadOnlyList<CountryMaps.InstalledCountryMap>>? CountryMaps { get; set; }

    /// <summary>True for an address of the page itself (anything else is refused).</summary>
    public static bool IsOwnAddress(string uri)
        => uri.StartsWith(Origin + "/", StringComparison.OrdinalIgnoreCase) || string.Equals(uri, Origin, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The answer to one request. Data and blob addresses are the page's own memory (null: WebView2 answers them); every
    /// other address that is not the page's is refused.
    /// </summary>
    public PlacesMapResponse? Answer(string uri, string? range)
    {
        if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!IsOwnAddress(uri) || !Uri.TryCreate(uri, UriKind.Absolute, out var parsed))
        {
            Interlocked.Increment(ref refused);
            return PlacesMapResponse.Refused;
        }

        var relative = Uri.UnescapeDataString(parsed.AbsolutePath).TrimStart('/');
        if (relative.Length == 0)
        {
            relative = "index.html";
        }

        if (string.Equals(relative, PointsPath, StringComparison.Ordinal))
        {
            Interlocked.Increment(ref served);
            var snapshot = points;
            return new PlacesMapResponse(200, "OK", "Content-Type: application/geo+json\r\nCache-Control: no-store", new MemoryStream(snapshot, writable: false));
        }

        if (string.Equals(relative, "maps/index.json", StringComparison.Ordinal))
        {
            Interlocked.Increment(ref served);
            var list = (CountryMaps?.Invoke() ?? []).Select(map => new { id = map.Id, bounds = map.Bounds, maxZoom = map.MaxZoom });
            return new PlacesMapResponse(200, "OK", "Content-Type: application/json\r\nCache-Control: no-store",
                new MemoryStream(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(list), writable: false));
        }

        if (relative.StartsWith("maps/", StringComparison.Ordinal))
        {
            // Only a map of the list, by its id: never another file of the Maps folder.
            var id = relative["maps/".Length..];
            var map = id.EndsWith(".pmtiles", StringComparison.OrdinalIgnoreCase)
                ? (CountryMaps?.Invoke() ?? []).FirstOrDefault(map => string.Equals(map.Id + ".pmtiles", id, StringComparison.OrdinalIgnoreCase))
                : null;
            return map is not null && File.Exists(map.File) ? ServeFile(map.File, range) : PlacesMapResponse.NotFound;
        }

        string path;
        try
        {
            path = Path.GetFullPath(Path.Combine(webRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            Interlocked.Increment(ref refused);
            return PlacesMapResponse.Refused;
        }

        if (!path.StartsWith(webRoot, StringComparison.OrdinalIgnoreCase))
        {
            Interlocked.Increment(ref refused);
            return PlacesMapResponse.Refused;
        }

        if (!File.Exists(path))
        {
            return PlacesMapResponse.NotFound;
        }

        return ServeFile(path, range);
    }

    /// <summary>A file whole, or the piece asked for.</summary>
    private PlacesMapResponse ServeFile(string path, string? range)
    {
        var type = ContentType(path);
        var length = new FileInfo(path).Length;
        Interlocked.Increment(ref served);
        if (range is null)
        {
            return new PlacesMapResponse(200, "OK", $"Content-Type: {type}\r\nAccept-Ranges: bytes\r\nContent-Length: {length.ToString(CultureInfo.InvariantCulture)}\r\nCache-Control: no-store",
                new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 81920, FileOptions.SequentialScan));
        }

        if (ParseRange(range, length) is not { } piece)
        {
            return new PlacesMapResponse(416, "Range Not Satisfiable", $"Content-Range: bytes */{length.ToString(CultureInfo.InvariantCulture)}\r\nCache-Control: no-store", null);
        }

        var buffer = new byte[piece.To - piece.From + 1];
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, FileOptions.RandomAccess))
        {
            file.Position = piece.From;
            file.ReadExactly(buffer);
        }

        return new PlacesMapResponse(206, "Partial Content",
            string.Create(CultureInfo.InvariantCulture,
                $"Content-Type: {type}\r\nAccept-Ranges: bytes\r\nContent-Range: bytes {piece.From}-{piece.To}/{length}\r\nContent-Length: {buffer.Length}\r\nCache-Control: no-store"),
            new MemoryStream(buffer, writable: false));
    }

    /// <summary>"bytes=a-b", "bytes=a-" or "bytes=-n" of a file of <paramref name="length"/> bytes; null when it cannot be given.</summary>
    internal static (long From, long To)? ParseRange(string range, long length)
    {
        var text = range.Trim();
        if (!text.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) || text.Contains(',', StringComparison.Ordinal) || length == 0)
        {
            return null;
        }

        var parts = text[6..].Split('-', 2);
        if (parts.Length != 2)
        {
            return null;
        }

        long from, to;
        if (parts[0].Length == 0)
        {
            // The last n bytes.
            if (!long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var suffix) || suffix <= 0)
            {
                return null;
            }

            from = Math.Max(0, length - suffix);
            to = length - 1;
        }
        else
        {
            if (!long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out from))
            {
                return null;
            }

            to = parts[1].Length == 0 ? length - 1
                : long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var end) ? end : -1;
            if (to < from)
            {
                return null;
            }
        }

        if (from >= length)
        {
            return null;
        }

        to = Math.Min(Math.Min(to, length - 1), from + MaxRangeBytes - 1);
        return (from, to);
    }

    private static string ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".js" => "text/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".json" or ".geojson" => "application/json",
        ".pbf" => "application/x-protobuf",
        ".png" => "image/png",
        ".svg" => "image/svg+xml",
        _ => "application/octet-stream"
    };
}
