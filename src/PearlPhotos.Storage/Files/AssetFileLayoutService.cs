using System.Globalization;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public sealed class AssetFileLayoutService : IAssetFileLayoutService
{
    private const int ShortIdLength = 12;

    public AssetFileLayout PlanOriginalPath(
        LibraryPaths libraryPaths,
        AssetId assetId,
        string originalFilename,
        DateTimeOffset? takenAtUtc,
        DateTimeOffset importedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(libraryPaths);
        if (string.IsNullOrWhiteSpace(originalFilename))
        {
            throw new ArgumentException("Original filename cannot be empty.", nameof(originalFilename));
        }

        var extension = GetSafeExtension(originalFilename);
        var shortId = GetShortId(assetId);
        var importedUtc = importedAtUtc.ToUniversalTime();
        var (relativeFolder, timestamp) = takenAtUtc is { } taken
            ? GetTakenFolderAndTimestamp(taken.ToUniversalTime())
            : GetUnknownFolderAndTimestamp(importedUtc);

        var libraryFilename = $"{timestamp}_{shortId}{extension}";
        var relativeOriginalsPath = CombineRelative(relativeFolder, libraryFilename);
        var absoluteOriginalsPath = ToAbsolutePath(libraryPaths.Root, relativeOriginalsPath);
        EnsureInsideRoot(libraryPaths.Root, absoluteOriginalsPath, "Planned original path is outside the library root.");

        if (File.Exists(absoluteOriginalsPath) || Directory.Exists(absoluteOriginalsPath))
        {
            throw new IOException($"Planned original path already exists and will not be overwritten: {absoluteOriginalsPath}");
        }

        var relativeOriginalsDirectory = relativeOriginalsPath[..relativeOriginalsPath.LastIndexOf('/')];
        var relativeSidecarDirectory = CombineRelative(
            LibraryPaths.SidecarsRelativePath,
            relativeOriginalsDirectory[LibraryPaths.OriginalsRelativePath.Length..].TrimStart('/'));
        var sidecarRelativePath = CombineRelative(relativeSidecarDirectory, $"{libraryFilename}.json");
        var absoluteSidecarPath = ToAbsolutePath(libraryPaths.Root, sidecarRelativePath);
        EnsureInsideRoot(libraryPaths.Root, absoluteSidecarPath, "Planned sidecar path is outside the library root.");

        return new AssetFileLayout(
            AssetId: assetId,
            OriginalFilename: originalFilename,
            LibraryFilename: libraryFilename,
            RelativeOriginalsPath: relativeOriginalsPath,
            AbsoluteOriginalsPath: absoluteOriginalsPath,
            SidecarRelativePath: sidecarRelativePath,
            SidecarAbsolutePath: absoluteSidecarPath,
            StorageFolderId: LibraryFolderRepository.InternalOriginalsFolderId,
            RelativePathWithinFolder: relativeOriginalsPath[LibraryPaths.OriginalsRelativePath.Length..].TrimStart('/'),
            DestinationRootPath: libraryPaths.Originals,
            IsLibraryManagedOriginal: true);
    }

    public AssetFileLayout PlanOriginalPathInFolder(
        LibraryPaths libraryPaths,
        LibraryFolder destinationFolder,
        AssetId assetId,
        string originalFilename,
        DateTimeOffset? takenAtUtc,
        DateTimeOffset importedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(libraryPaths);
        ArgumentNullException.ThrowIfNull(destinationFolder);
        if (string.IsNullOrWhiteSpace(originalFilename))
        {
            throw new ArgumentException("Original filename cannot be empty.", nameof(originalFilename));
        }

        if (!destinationFolder.IsActive)
        {
            throw new InvalidOperationException($"Destination folder is not active in the library: {destinationFolder.DisplayName}");
        }

        if (destinationFolder.Kind == LibraryFolderKind.InternalOriginals)
        {
            return PlanOriginalPath(libraryPaths, assetId, originalFilename, takenAtUtc, importedAtUtc);
        }

        var folderRoot = AssetOriginalPathResolver.ResolveStorageRoot(libraryPaths, destinationFolder.RootPath);
        // T127: imports into a folder inside a library folder belong to that library folder, with their path in it.
        var subfolder = string.IsNullOrWhiteSpace(destinationFolder.ImportSubfolder) ? null : destinationFolder.ImportSubfolder.Replace('\\', '/').Trim('/');
        var destinationRoot = subfolder is null ? folderRoot : AssetOriginalPathResolver.ResolveInsideDirectory(folderRoot, subfolder);
        Directory.CreateDirectory(destinationRoot);
        // T92 (T85 review, 4): a name is taken when its photo or its sidecar is there; a sidecar left behind by a photo
        // deleted outside Pearl would otherwise refuse the new photo's sidecar after the photo was already moved in.
        var sidecarRoot = ToAbsolutePath(libraryPaths.Root, subfolder is null
            ? CombineRelative(LibraryPaths.SidecarsRelativePath, "LibraryFolders", destinationFolder.Id)
            : CombineRelative(LibraryPaths.SidecarsRelativePath, "LibraryFolders", destinationFolder.Id, subfolder));
        var libraryFilename = GetUniqueDestinationFileName(destinationRoot, originalFilename, sidecarRoot);
        var relativeWithinFolder = (subfolder is null ? libraryFilename : $"{subfolder}/{libraryFilename}").Replace('\\', '/');
        var absoluteOriginalsPath = AssetOriginalPathResolver.ResolveInsideDirectory(folderRoot, relativeWithinFolder);
        var relativeOriginalsPath = CombineRelative("LibraryFolders", destinationFolder.Id, relativeWithinFolder);
        var sidecarRelativePath = CombineRelative(
            LibraryPaths.SidecarsRelativePath,
            "LibraryFolders",
            destinationFolder.Id,
            $"{relativeWithinFolder}.json");
        var absoluteSidecarPath = ToAbsolutePath(libraryPaths.Root, sidecarRelativePath);
        EnsureInsideRoot(libraryPaths.Root, absoluteSidecarPath, "Planned sidecar path is outside the library root.");

        return new AssetFileLayout(
            AssetId: assetId,
            OriginalFilename: originalFilename,
            LibraryFilename: libraryFilename,
            RelativeOriginalsPath: relativeOriginalsPath,
            AbsoluteOriginalsPath: absoluteOriginalsPath,
            SidecarRelativePath: sidecarRelativePath,
            SidecarAbsolutePath: absoluteSidecarPath,
            StorageFolderId: destinationFolder.Id,
            RelativePathWithinFolder: relativeWithinFolder,
            DestinationRootPath: destinationRoot,
            IsLibraryManagedOriginal: false);
    }

    public string SanitizeFileName(string filename) => FileNameSanitizer.SanitizeFileName(filename);

    public string GetSafeExtension(string filename) => FileNameSanitizer.GetSafeExtension(filename);

    private static string GetShortId(AssetId assetId)
        => assetId.Value[..Math.Min(ShortIdLength, assetId.Value.Length)];

    private static (string RelativeFolder, string Timestamp) GetTakenFolderAndTimestamp(DateTimeOffset takenUtc)
    {
        var relativeFolder = CombineRelative(
            LibraryPaths.OriginalsRelativePath,
            takenUtc.ToString("yyyy", CultureInfo.InvariantCulture),
            takenUtc.ToString("MM", CultureInfo.InvariantCulture),
            takenUtc.ToString("dd", CultureInfo.InvariantCulture));
        var timestamp = takenUtc.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        return (relativeFolder, timestamp);
    }

    private static (string RelativeFolder, string Timestamp) GetUnknownFolderAndTimestamp(DateTimeOffset importedUtc)
    {
        var relativeFolder = CombineRelative(LibraryPaths.OriginalsRelativePath, "Unknown");
        var timestamp = importedUtc.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "_import";
        return (relativeFolder, timestamp);
    }

    private static string CombineRelative(params string[] parts)
        => string.Join('/', parts.Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part.Replace('\\', '/').Trim('/')));

    private static string ToAbsolutePath(string root, string relativePath)
        => Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));

    private static string GetUniqueDestinationFileName(string destinationRoot, string originalFilename, string sidecarRoot)
    {
        // The file keeps the name it had, extension case included (T67: IMG_0001.HEIC, not IMG_0001.heic).
        var safeName = FileNameSanitizer.SanitizeFileName(originalFilename);
        var extension = FileNameSanitizer.GetSafeExtension(safeName, keepCase: true);
        var nameWithoutExtension = Path.GetFileNameWithoutExtension(safeName);
        if (string.IsNullOrWhiteSpace(nameWithoutExtension))
        {
            nameWithoutExtension = "asset";
        }

        var candidate = $"{nameWithoutExtension}{extension}";
        for (var index = 1;
             File.Exists(Path.Combine(destinationRoot, candidate))
             || Directory.Exists(Path.Combine(destinationRoot, candidate))
             || File.Exists(Path.Combine(sidecarRoot, candidate + ".json"));
             index++)
        {
            candidate = $"{nameWithoutExtension}_{index:00}{extension}";
        }

        return candidate;
    }

    private static void EnsureInsideRoot(string root, string path, string message)
    {
        var fullRoot = Path.GetFullPath(root);
        var fullPath = Path.GetFullPath(path);
        var rootWithSeparator = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;

        if (!fullPath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(message);
        }
    }
}
