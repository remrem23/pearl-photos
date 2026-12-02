using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface ILibraryBackupService
{
    Task<DatabaseBackupInfo> BackupDatabaseAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default);

    /// <summary>A validated catalog backup of the given kind (Manual or Automatic), with the manifest updated.</summary>
    Task<DatabaseBackupInfo> BackupDatabaseAsync(
        LibraryPaths paths,
        CatalogBackupKind kind,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DatabaseBackupInfo>> ListDatabaseBackupsAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default);

    Task<BackupStatusView> GetBackupStatusAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default);

    Task<LibraryManifest> RefreshManifestAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default);

    Task<string> ExportManifestAsync(
        LibraryPaths paths,
        string? outputPath = null,
        CancellationToken cancellationToken = default);
}
