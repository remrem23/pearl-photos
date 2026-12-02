using System.IO;

namespace PearlPhotos.Desktop.QuickView;

public enum QuickViewKind
{
    Photo,
    Video
}

/// <summary>
/// The files the quick viewer opens and walks through: what the catalog takes (SupportedMediaTypePolicy) plus GIF and
/// BMP, which Windows can hand to Pearl from "Open with" and the viewer can show. The same lists are registered in
/// Windows (<see cref="FileAssociationRegistrar"/>), so a file Pearl is offered for is a file it can show.
/// </summary>
public static class QuickViewFormats
{
    public static IReadOnlyList<string> PhotoExtensions { get; } =
        [".jpg", ".jpeg", ".png", ".heic", ".heif", ".webp", ".gif", ".bmp", ".tif", ".tiff"];

    /// <summary>Camera RAW the catalog and the thumbnails read (Magick.NET): DNG.</summary>
    public static IReadOnlyList<string> RawExtensions { get; } = [".dng"];

    public static IReadOnlyList<string> VideoExtensions { get; } = [".mp4", ".mov", ".m4v"];

    // AVIF (T76), Sony RAW and the older video formats (T99) are shown and walked through, but are not among the types
    // registered with Windows: Pearl's registration stays as it was.
    private static readonly HashSet<string> Photos = new(PhotoExtensions.Concat(RawExtensions).Append(".avif").Append(".arw"), StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Videos = new(
        VideoExtensions.Concat([".3gp", ".vob", ".mpg", ".mpeg", ".avi", ".wmv", ".mkv", ".webm"]),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>Extensions WPF decodes itself (WIC codecs every Windows has); the rest go through Magick.NET.</summary>
    private static readonly HashSet<string> WicExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".tif", ".tiff"
    };

    public static bool IsSupported(string path) => Kind(path) is not null;

    public static QuickViewKind? Kind(string path)
    {
        var extension = Path.GetExtension(path);
        if (string.IsNullOrEmpty(extension))
        {
            return null;
        }

        return Photos.Contains(extension) ? QuickViewKind.Photo
            : Videos.Contains(extension) ? QuickViewKind.Video
            : null;
    }

    public static bool IsDecodedByWpf(string path) => WicExtensions.Contains(Path.GetExtension(path));

    /// <summary>A movie with the same name as a still beside it may be that still's Live Photo motion.</summary>
    public static bool CanBeLiveMotion(string path) => Path.GetExtension(path) is { } extension
        && (extension.Equals(".mov", StringComparison.OrdinalIgnoreCase) || extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase));

    public static bool CanBeLiveStill(string path) => Path.GetExtension(path) is { } extension
        && (extension.Equals(".heic", StringComparison.OrdinalIgnoreCase) || extension.Equals(".heif", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase));
}
