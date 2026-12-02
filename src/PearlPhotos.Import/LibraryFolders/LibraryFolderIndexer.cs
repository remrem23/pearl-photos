using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Import;

/// <summary>
/// CLI-facing rescan of an indexed-in-place library folder. Delegates to <see cref="LibraryRootReconciler"/>,
/// so a rescan never copies, moves or hashes originals and never duplicates assets that are already indexed.
/// </summary>
public sealed class LibraryFolderIndexer
{
    private readonly LibraryRootReconciler reconciler;

    public LibraryFolderIndexer(ISupportedMediaTypePolicy? mediaTypePolicy = null)
    {
        reconciler = new LibraryRootReconciler(mediaTypePolicy);
    }

    public async Task<LibraryFolderIndexingResult> RescanAsync(
        LibraryPaths paths,
        string folderIdOrPath,
        ImportOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var folder = await ResolveFolderAsync(paths, folderIdOrPath, cancellationToken).ConfigureAwait(false);
        if (!folder.IsActive)
        {
            throw new InvalidOperationException($"Library folder is removed from the catalog: {folder.DisplayName}");
        }

        if (folder.Kind == LibraryFolderKind.InternalOriginals)
        {
            throw new InvalidOperationException("Rescan external library folders only. Internal Originals are maintained by imports.");
        }

        var result = await reconciler.ReconcileAsync(paths, folder.Id, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!result.IsAvailable)
        {
            throw new InvalidOperationException($"Library folder unavailable: {folder.RootPath}");
        }

        return new LibraryFolderIndexingResult(
            FolderId: folder.Id,
            FolderRoot: AssetOriginalPathResolver.ResolveStorageRoot(paths, folder.RootPath),
            ScannedCount: result.FilesSeen,
            ImportedCount: result.Added,
            SkippedExistingPathCount: result.FilesSeen - result.UnsupportedFiles - result.Added - result.Renamed,
            SkippedDuplicateCount: 0,
            UnsupportedCount: result.UnsupportedFiles,
            FailedCount: 0,
            ImportSessionId: string.Empty)
        {
            ChangedCount = result.Changed,
            MissingCount = result.Missing,
            RenamedCount = result.Renamed,
            RestoredCount = result.Restored
        };
    }

    private static async Task<LibraryFolder> ResolveFolderAsync(
        LibraryPaths paths,
        string folderIdOrPath,
        CancellationToken cancellationToken)
    {
        var folders = await new LibraryFolderService().ListAsync(paths, includeInactive: true, cancellationToken).ConfigureAwait(false);
        var pathKey = Path.IsPathRooted(folderIdOrPath)
            ? LibraryPathKeys.RootKey(LibraryPathKeys.NormalizeRoot(folderIdOrPath))
            : null;
        return folders.FirstOrDefault(folder =>
                   string.Equals(folder.Id, folderIdOrPath, StringComparison.Ordinal)
                   || (pathKey is not null
                       && Path.IsPathRooted(folder.RootPath)
                       && LibraryPathKeys.RootKey(LibraryPathKeys.NormalizeRoot(folder.RootPath)) == pathKey))
               ?? throw new InvalidOperationException($"Library folder was not found: {folderIdOrPath}");
    }
}
