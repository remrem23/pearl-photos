namespace PearlPhotos.Core;

public static class AssetOriginalPathResolver
{
    public static string? ResolveAbsolutePath(LibraryPaths paths, Asset asset)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(asset);

        if (!string.IsNullOrWhiteSpace(asset.StorageFolderRootPath)
            && !string.IsNullOrWhiteSpace(asset.RelativePathWithinFolder))
        {
            var root = ResolveStorageRoot(paths, asset.StorageFolderRootPath);
            return ResolveInsideDirectory(root, asset.RelativePathWithinFolder);
        }

        return ResolveInsideDirectory(paths.Root, asset.LibraryPath);
    }

    public static bool IsOriginalFileManagedByLibrary(Asset asset)
        => asset.StorageFolderKind is null or LibraryFolderKind.InternalOriginals;

    public static string ResolveStorageRoot(LibraryPaths paths, string rootPath)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            throw new ArgumentException("Storage root cannot be empty.", nameof(rootPath));
        }

        return Path.GetFullPath(Path.IsPathRooted(rootPath)
            ? rootPath
            : Path.Combine(paths.Root, rootPath.Replace('/', Path.DirectorySeparatorChar)));
    }

    public static string ResolveInsideDirectory(string root, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("Relative path cannot be empty.", nameof(relativePath));
        }

        var fullRoot = Path.GetFullPath(root);
        var fullPath = Path.GetFullPath(Path.Combine(fullRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        var rootWithSeparator = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;

        if (!string.Equals(fullPath, fullRoot, StringComparison.OrdinalIgnoreCase)
            && !fullPath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Asset original path is outside its library folder.");
        }

        return fullPath;
    }
}
