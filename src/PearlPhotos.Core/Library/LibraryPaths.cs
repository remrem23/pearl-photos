namespace PearlPhotos.Core;

/// <summary>
/// Absolute paths for the required local library layout. Video thumbnails share <c>Cache/Thumbnails</c>; the
/// <c>Cache/VideoStills</c> folder that older builds created is no longer part of the layout. It is left alone in
/// existing libraries (harmless and empty) and never deleted automatically.
/// </summary>
public sealed record LibraryPaths(
    string Root,
    string Originals,
    string Database,
    string Cache,
    string ThumbnailCache,
    string Staging,
    string Logs,
    string Sidecars,
    string Trash,
    string DatabaseBackups,
    string ManifestFile,
    string DatabaseFile)
{
    public const string ManifestFileName = "library_manifest.json";
    public const string DatabaseFileName = "library.sqlite";
    public const string OriginalsRelativePath = "Originals";
    public const string DatabaseRelativePath = "Database";
    public const string CacheRelativePath = "Cache";
    public const string ThumbnailCacheRelativePath = "Cache/Thumbnails";
    public const string StagingRelativePath = "Staging";
    public const string LogsRelativePath = "Logs";
    public const string SidecarsRelativePath = "Sidecars";
    public const string TrashRelativePath = "Trash";
    public const string DatabaseBackupsRelativePath = "Database/Backups";

    public static IReadOnlyList<string> RequiredRelativeFolders { get; } =
    [
        OriginalsRelativePath,
        DatabaseRelativePath,
        DatabaseBackupsRelativePath,
        CacheRelativePath,
        ThumbnailCacheRelativePath,
        StagingRelativePath,
        LogsRelativePath,
        SidecarsRelativePath,
        TrashRelativePath
    ];

    public static LibraryPaths FromRoot(string rootPath)
    {
        var root = Path.GetFullPath(rootPath);

        return new LibraryPaths(
            Root: root,
            Originals: Path.Combine(root, OriginalsRelativePath),
            Database: Path.Combine(root, DatabaseRelativePath),
            Cache: Path.Combine(root, CacheRelativePath),
            ThumbnailCache: Path.Combine(root, "Cache", "Thumbnails"),
            Staging: Path.Combine(root, StagingRelativePath),
            Logs: Path.Combine(root, LogsRelativePath),
            Sidecars: Path.Combine(root, SidecarsRelativePath),
            Trash: Path.Combine(root, TrashRelativePath),
            DatabaseBackups: Path.Combine(root, DatabaseRelativePath, "Backups"),
            ManifestFile: Path.Combine(root, ManifestFileName),
            DatabaseFile: Path.Combine(root, DatabaseRelativePath, DatabaseFileName));
    }
}
