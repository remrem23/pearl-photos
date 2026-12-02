using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public static class LibraryPathSafety
{
    public static bool IsPathInsideLibrary(LibraryPaths paths, string fullPath)
        => IsPathInsideDirectory(paths.Root, fullPath);

    public static string ResolveLibraryPath(LibraryPaths paths, string relativeOrAbsolutePath)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (string.IsNullOrWhiteSpace(relativeOrAbsolutePath))
        {
            throw new ArgumentException("Path cannot be empty.", nameof(relativeOrAbsolutePath));
        }

        var candidate = Path.IsPathRooted(relativeOrAbsolutePath)
            ? relativeOrAbsolutePath
            : Path.Combine(paths.Root, relativeOrAbsolutePath.Replace('/', Path.DirectorySeparatorChar));
        var fullPath = Path.GetFullPath(candidate);
        EnsurePathInsideLibrary(paths, fullPath);
        return fullPath;
    }

    public static void EnsurePathInsideLibrary(LibraryPaths paths, string fullPath)
    {
        if (!IsPathInsideLibrary(paths, fullPath))
        {
            throw new InvalidOperationException($"Path is outside the Pearl Photos library: {fullPath}");
        }
    }

    public static bool IsPathInsideDirectory(string directoryPath, string fullPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || string.IsNullOrWhiteSpace(fullPath))
        {
            return false;
        }

        var fullDirectory = Path.GetFullPath(directoryPath);
        var normalizedPath = Path.GetFullPath(fullPath);
        var directoryWithSeparator = fullDirectory.EndsWith(Path.DirectorySeparatorChar)
            ? fullDirectory
            : fullDirectory + Path.DirectorySeparatorChar;

        return string.Equals(normalizedPath, fullDirectory, StringComparison.OrdinalIgnoreCase)
            || normalizedPath.StartsWith(directoryWithSeparator, StringComparison.OrdinalIgnoreCase);
    }

    public static void EnsurePathInsideDirectory(string directoryPath, string fullPath, string purpose)
    {
        if (!IsPathInsideDirectory(directoryPath, fullPath))
        {
            throw new InvalidOperationException($"{purpose} path is outside the expected library folder: {fullPath}");
        }
    }
}
