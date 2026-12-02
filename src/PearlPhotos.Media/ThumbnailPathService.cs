using PearlPhotos.Core;

namespace PearlPhotos.Media;

public sealed class ThumbnailPathService : IThumbnailPathService
{
    public string GetSmallThumbnailPath(LibraryPaths paths, string assetId)
        => ToAbsolutePath(paths, GetRelativeSmallThumbnailPath(assetId));

    public string GetMediumThumbnailPath(LibraryPaths paths, string assetId)
        => ToAbsolutePath(paths, GetRelativeMediumThumbnailPath(assetId));

    public string GetRelativeSmallThumbnailPath(string assetId)
        => CombineRelative(LibraryPaths.ThumbnailCacheRelativePath, "small", $"{SanitizeAssetId(assetId)}.jpg");

    public string GetRelativeMediumThumbnailPath(string assetId)
        => CombineRelative(LibraryPaths.ThumbnailCacheRelativePath, "medium", $"{SanitizeAssetId(assetId)}.jpg");

    private static string ToAbsolutePath(LibraryPaths paths, string relativePath)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var absolute = Path.GetFullPath(Path.Combine(paths.Root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        EnsureInsideRoot(paths.Root, absolute);
        return absolute;
    }

    private static string SanitizeAssetId(string assetId)
        => AssetId.Parse(assetId).Value;

    private static string CombineRelative(params string[] parts)
        => string.Join('/', parts.Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part.Replace('\\', '/').Trim('/')));

    private static void EnsureInsideRoot(string root, string path)
    {
        var fullRoot = Path.GetFullPath(root);
        var fullPath = Path.GetFullPath(path);
        var rootWithSeparator = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;

        if (!fullPath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Thumbnail path is outside the library root.");
        }
    }
}
