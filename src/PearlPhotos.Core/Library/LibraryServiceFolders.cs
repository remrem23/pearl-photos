namespace PearlPhotos.Core;

/// <summary>
/// Pearl's own folders inside a library (T135, the owner's decision D40). A person may keep their own photo folders inside
/// the library's folder (a tester's library is E:\Фото and his photos E:\Фото\сами фото); only these folders are Pearl's:
/// they are never a photo folder or an import folder, and a folder walk never goes into them.
/// </summary>
public static class LibraryServiceFolders
{
    /// <summary>Cache, Database, Logs, Originals, Trash, Staging, Sidecars: their full paths in <paramref name="paths"/>.</summary>
    public static IReadOnlyList<string> FullPaths(LibraryPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return new[] { paths.Cache, paths.Database, paths.Logs, paths.Originals, paths.Trash, paths.Staging, paths.Sidecars }
            .Select(folder => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)))
            .ToList();
    }

    /// <summary>The service folder <paramref name="path"/> is (or is inside); null when it is the person's own.</summary>
    public static string? Containing(LibraryPaths paths, string path)
        => Containing(FullPaths(paths), path);

    /// <summary>The same with the folders already listed (a walk asks for every folder it meets).</summary>
    public static string? Containing(IReadOnlyList<string> serviceFolders, string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return serviceFolders.FirstOrDefault(folder => LibraryPathKeys.IsSameOrInside(full, folder));
    }

    /// <summary>The library's own folder itself (it holds the service folders, so it is not a photo folder).</summary>
    public static bool IsLibraryRoot(LibraryPaths paths, string path)
        => string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(paths.Root)),
            StringComparison.OrdinalIgnoreCase);
}
