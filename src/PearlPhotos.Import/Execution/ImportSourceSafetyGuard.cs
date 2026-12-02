using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Import;

public static class ImportSourceSafetyGuard
{
    /// <summary>
    /// A folder to add or copy from is the person's own: never the library's folder itself or one of Pearl's own folders
    /// in it (Originals, Trash, Cache…). T135 (D40): the person's folders inside the library's folder are theirs.
    /// </summary>
    public static void EnsureFolderSourceIsOutsideLibrary(LibraryPaths paths, string sourceFolderPath)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (string.IsNullOrWhiteSpace(sourceFolderPath))
        {
            throw new ArgumentException("Folder import source path cannot be empty.", nameof(sourceFolderPath));
        }

        var source = Path.GetFullPath(sourceFolderPath);
        if (LibraryServiceFolders.IsLibraryRoot(paths, source))
        {
            throw new InvalidOperationException(PearlPhotos.Core.Localization.Strings.Folders_LibraryRootItself);
        }

        if (LibraryServiceFolders.Containing(paths, source) is { } pearlFolder)
        {
            throw new InvalidOperationException(PearlPhotos.Core.Localization.PearlText.Format(PearlPhotos.Core.Localization.Strings.Folders_InsidePearlFolder, pearlFolder));
        }
    }

    public static void EnsureSafeStagingCleanup(LibraryPaths paths, string stagingPath, string? sourcePath = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        EnsureManagedStagingPath(paths, stagingPath, "Staging cleanup");
        EnsureNotSamePath(stagingPath, sourcePath, "Staging cleanup target matched the source file path.");
    }

    public static void EnsureSafeStagingToOriginalsMove(
        LibraryPaths paths,
        string stagingPath,
        string originalsPath,
        string? sourcePath = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        EnsureManagedStagingPath(paths, stagingPath, "Final import move source");
        LibraryPathSafety.EnsurePathInsideDirectory(paths.Originals, originalsPath, "Final import original");
        EnsureNotSamePath(stagingPath, sourcePath, "Final import move source matched the folder import source file.");
        EnsureNotSamePath(originalsPath, sourcePath, "Final import original path matched the folder import source file.");
    }

    public static void EnsureSafeStagingToDestinationMove(
        LibraryPaths paths,
        string stagingPath,
        string destinationRoot,
        string destinationPath,
        string? sourcePath = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        EnsureManagedStagingPath(paths, stagingPath, "Final import move source");
        LibraryPathSafety.EnsurePathInsideDirectory(destinationRoot, destinationPath, "Final import destination");
        EnsureNotSamePath(stagingPath, sourcePath, "Final import move source matched the import source file.");
        EnsureNotSamePath(destinationPath, sourcePath, "Final import destination path matched the import source file.");
    }

    public static void EnsureManagedStagingPath(LibraryPaths paths, string stagingPath, string purpose)
    {
        var fullPath = Path.GetFullPath(stagingPath);
        LibraryPathSafety.EnsurePathInsideLibrary(paths, fullPath);
        LibraryPathSafety.EnsurePathInsideDirectory(paths.Staging, fullPath, purpose);
    }

    private static void EnsureNotSamePath(string candidatePath, string? sourcePath, string message)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return;
        }

        if (string.Equals(
                Path.GetFullPath(candidatePath),
                Path.GetFullPath(sourcePath),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(message);
        }
    }
}
