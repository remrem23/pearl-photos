using PearlPhotos.Storage;

namespace PearlPhotos.Workers;

/// <summary>
/// T158: what the similar-photos search leaves out, and why. Decided from the catalog as it is now (a photo's camera may
/// come a moment after its import), never stored.
/// </summary>
public static class SimilarExclusions
{
    public const string Video = "video";
    public const string Screenshot = "screenshot";
    public const string Panorama = "panorama";
    public const string RawBesideJpeg = "raw-beside-jpeg";

    /// <summary>Wider than this (long side over short side): a panorama.</summary>
    public const double PanoramaShape = 2.5;

    private static readonly HashSet<string> RawExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".dng", ".arw", ".cr2", ".cr3", ".nef", ".nrw", ".raf", ".orf", ".rw2", ".pef", ".srw", ".x3f", ".3fr", ".iiq", ".rwl"
    };

    /// <summary>
    /// Screens people take screenshots of (either way round): iPhones, common Android phones, iPads, laptops and monitors.
    /// A picture of exactly such a size without a camera in its details is a screenshot.
    /// </summary>
    private static readonly HashSet<(int, int)> ScreenSizes = new[]
    {
        (640, 960), (640, 1136), (750, 1334), (828, 1792), (1080, 1920), (1125, 2436), (1170, 2532), (1179, 2556),
        (1206, 2622), (1242, 2208), (1242, 2688), (1284, 2778), (1290, 2796), (1320, 2868), (1080, 2340), (1080, 2400),
        (1080, 2412), (1440, 3200), (1440, 3120), (1440, 2960), (720, 1600), (720, 1520), (1536, 2048), (1620, 2160),
        (1668, 2224), (1668, 2388), (2048, 2732), (1640, 2360), (1488, 2266), (1366, 768), (1280, 720), (1280, 800),
        (1440, 900), (1536, 864), (1600, 900), (1680, 1050), (1920, 1080), (1920, 1200), (2560, 1440), (2560, 1600),
        (2880, 1800), (3024, 1964), (3456, 2234), (3840, 2160), (2256, 1504), (2736, 1824), (2880, 1920), (1366, 912),
    }.SelectMany(size => new[] { size, (size.Item2, size.Item1) }).ToHashSet();

    /// <summary>Null when the photo takes part; otherwise why not.</summary>
    public static string? Reason(SimilarSourceRow row, ISet<string>? rawBesideJpeg = null)
    {
        if (!string.Equals(row.MediaType, "Photo", StringComparison.OrdinalIgnoreCase))
        {
            return Video;
        }

        if (row is { Width: > 0, Height: > 0 }
            && Math.Max(row.Width.Value, row.Height.Value) / (double)Math.Min(row.Width.Value, row.Height.Value) > PanoramaShape)
        {
            return Panorama;
        }

        var noCamera = string.IsNullOrWhiteSpace(row.CameraMake) && string.IsNullOrWhiteSpace(row.CameraModel);
        if (noCamera && (string.Equals(row.Extension, ".png", StringComparison.OrdinalIgnoreCase)
                         || row is { Width: > 0, Height: > 0 } && ScreenSizes.Contains((row.Width.Value, row.Height.Value))))
        {
            return Screenshot;
        }

        return rawBesideJpeg?.Contains(row.AssetId) == true ? RawBesideJpeg : null;
    }

    /// <summary>
    /// RAW files that have their JPEG (or HEIC) beside them: same name, taken within 2 s. The pair is one photo, and the
    /// JPEG stands for it here.
    /// </summary>
    public static ISet<string> FindRawBesideJpeg(IReadOnlyList<SimilarSourceRow> rows)
        => FindRawPairs(rows).Values.ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// T163: each JPEG (or HEIC) and the RAW shot with it (same name, within 2 s; the closest in time when there are
    /// several), by the JPEG's id. A RAW goes with one picture only.
    /// </summary>
    public static IReadOnlyDictionary<string, string> FindRawPairs(IReadOnlyList<SimilarSourceRow> rows)
    {
        var pictures = rows
            .Where(row => !RawExtensions.Contains(row.Extension) && string.Equals(row.MediaType, "Photo", StringComparison.OrdinalIgnoreCase))
            .ToLookup(row => Path.GetFileNameWithoutExtension(row.OriginalFilename), StringComparer.OrdinalIgnoreCase);
        var pairs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in rows.Where(row => RawExtensions.Contains(row.Extension)).OrderBy(row => row.AssetId, StringComparer.Ordinal))
        {
            var picture = pictures[Path.GetFileNameWithoutExtension(raw.OriginalFilename)]
                .Where(candidate => !pairs.ContainsKey(candidate.AssetId))
                .Select(candidate => (Row: candidate, Gap: candidate.TakenUtc is null || raw.TakenUtc is null ? TimeSpan.Zero : (candidate.TakenUtc.Value - raw.TakenUtc.Value).Duration()))
                .Where(candidate => candidate.Gap <= TimeSpan.FromSeconds(2))
                .OrderBy(candidate => candidate.Gap)
                .ThenBy(candidate => candidate.Row.AssetId, StringComparer.Ordinal)
                .Select(candidate => candidate.Row)
                .FirstOrDefault();
            if (picture is not null)
            {
                pairs[picture.AssetId] = raw.AssetId;
            }
        }

        return pairs;
    }
}
