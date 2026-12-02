using PearlPhotos.Core;
using PearlPhotos.Diagnostics;

namespace PearlPhotos.Storage;

public sealed class TrashService : ITrashService
{
    public async Task MoveToTrashAsync(
        LibraryPaths paths,
        string assetId,
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        // A Live Photo is one item: its movie goes to Trash with the photo, in the same transaction (T90). A DVD movie is
        // one item too: its other VOBs go with its tile (T100 stage C).
        var motionId = await GetLivePhotoMotionAsync(paths, assetId, cancellationToken).ConfigureAwait(false);
        var parts = await GetDvdPartsAsync(paths, assetId, cancellationToken).ConfigureAwait(false);
        var items = new List<(string, string?)> { (assetId, reason) };
        if (motionId is not null)
        {
            items.Add((motionId, MotionReason));
        }

        items.AddRange(parts.Select(part => (part, (string?)DvdPartReason)));
        await MoveToTrashCoreAsync(paths, items, cancellationToken).ConfigureAwait(false);
    }

    private const string MotionReason = "Live Photo motion follows its photo";

    private const string DvdPartReason = "DVD part follows its movie";

    /// <summary>T100 stage C: the other VOBs of the DVD movie whose tile is <paramref name="assetId"/> (none for any other asset).</summary>
    private static async Task<IReadOnlyList<string>> GetDvdPartsAsync(LibraryPaths paths, string assetId, CancellationToken cancellationToken)
        => (await new DvdMovieStore(paths).FindAsync(assetId, cancellationToken).ConfigureAwait(false))?.PartAssetIds ?? [];

    public async Task RestoreAsync(
        LibraryPaths paths,
        string assetId,
        CancellationToken cancellationToken = default)
    {
        var motionId = await GetLivePhotoMotionAsync(paths, assetId, cancellationToken).ConfigureAwait(false);
        var parts = await GetDvdPartsAsync(paths, assetId, cancellationToken).ConfigureAwait(false);
        var assetIds = new List<string> { assetId };
        if (motionId is not null)
        {
            assetIds.Add(motionId);
        }

        var repository = new AssetRepository(paths);
        foreach (var part in parts)
        {
            if (await repository.GetByIdAsync(part, cancellationToken).ConfigureAwait(false) is { IsDeleted: true, DeletedPermanentlyAtUtc: null })
            {
                assetIds.Add(part);
            }
        }

        await RestoreCoreAsync(paths, assetIds, cancellationToken).ConfigureAwait(false);
    }

    public async Task PermanentlyDeleteAsync(
        LibraryPaths paths,
        string assetId,
        bool confirmPermanentDelete,
        CancellationToken cancellationToken = default)
    {
        var motionId = await GetLivePhotoMotionAsync(paths, assetId, cancellationToken).ConfigureAwait(false);
        var parts = await GetDvdPartsAsync(paths, assetId, cancellationToken).ConfigureAwait(false);
        await PermanentlyDeleteCoreAsync(paths, assetId, confirmPermanentDelete, cancellationToken).ConfigureAwait(false);
        foreach (var (companion, reason) in (motionId is null ? [] : new[] { (motionId, MotionReason) }).Concat(parts.Select(part => (part, DvdPartReason))))
        {
            var asset = await new AssetRepository(paths).GetByIdAsync(companion, cancellationToken).ConfigureAwait(false);
            if (asset is { DeletedPermanentlyAtUtc: null })
            {
                await MoveToTrashCoreAsync(paths, [(companion, reason)], cancellationToken).ConfigureAwait(false);
                await PermanentlyDeleteCoreAsync(paths, companion, confirmPermanentDelete, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>The movie of the complete Live Photo whose photo is <paramref name="assetId"/>, if any.</summary>
    private static async Task<string?> GetLivePhotoMotionAsync(LibraryPaths paths, string assetId, CancellationToken cancellationToken)
    {
        var pair = await new LivePhotoRepository(paths).GetCompleteByStillAssetIdAsync(assetId, cancellationToken).ConfigureAwait(false);
        return pair is { Status: LivePhotoPairingStatus.Complete, MotionAssetId: { } motionId } ? motionId : null;
    }

    /// <summary>
    /// Moves the assets (a photo and, for a Live Photo, its movie) to Pearl Trash in one transaction (T90). An asset that is
    /// already in Trash is left as it is; one marked deleted without its Trash row gets the row.
    /// </summary>
    private async Task MoveToTrashCoreAsync(
        LibraryPaths paths,
        IReadOnlyList<(string AssetId, string? Reason)> requested,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var assetRepository = new AssetRepository(paths);
        var trashRepository = new TrashRepository(paths);
        var items = new List<TrashItem>();
        var moved = new List<string>();
        var deletedAtUtc = DateTimeOffset.UtcNow;
        foreach (var (assetId, reason) in requested)
        {
            ValidateAssetId(assetId);
            var asset = await assetRepository.GetByIdAsync(assetId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Asset was not found: {assetId}");
            if (asset.DeletedPermanentlyAtUtc is not null)
            {
                throw new InvalidOperationException($"Asset has already been permanently deleted: {assetId}");
            }

            if (asset.IsDeleted && await trashRepository.GetByAssetIdAsync(assetId, cancellationToken).ConfigureAwait(false) is not null)
            {
                continue;
            }

            items.Add(new TrashItem(AssetId.New().Value, assetId, deletedAtUtc, asset.LibraryPath, NormalizeReason(reason)));
            if (!asset.IsDeleted)
            {
                moved.Add(assetId);
            }
        }

        if (items.Count == 0)
        {
            return;
        }

        await trashRepository.MoveIntoTrashAsync(items, cancellationToken).ConfigureAwait(false);
        var diagnosticWriter = CreateDiagnosticWriter(paths);
        foreach (var assetId in moved)
        {
            await diagnosticWriter.InfoAsync(
                DiagnosticModules.Trash,
                DiagnosticEventCodes.AssetMovedToTrash,
                "Asset moved to Pearl Photos Trash.",
                assetId: assetId,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RestoreCoreAsync(
        LibraryPaths paths,
        IReadOnlyList<string> assetIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var assetRepository = new AssetRepository(paths);
        foreach (var assetId in assetIds)
        {
            ValidateAssetId(assetId);
            var asset = await assetRepository.GetByIdAsync(assetId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Asset was not found: {assetId}");
            if (asset.DeletedPermanentlyAtUtc is not null)
            {
                throw new InvalidOperationException($"Permanently deleted assets cannot be restored: {assetId}");
            }
        }

        // The asset and its Trash row in one transaction (T90), the Live Photo movie with its photo.
        await new TrashRepository(paths).RestoreFromTrashAsync(assetIds, cancellationToken).ConfigureAwait(false);
        var diagnosticWriter = CreateDiagnosticWriter(paths);
        foreach (var assetId in assetIds)
        {
            await diagnosticWriter.InfoAsync(
                DiagnosticModules.Trash,
                DiagnosticEventCodes.AssetRestoredFromTrash,
                "Asset restored from Pearl Photos Trash.",
                assetId: assetId,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task PermanentlyDeleteCoreAsync(
        LibraryPaths paths,
        string assetId,
        bool confirmPermanentDelete,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ValidateAssetId(assetId);
        var diagnosticWriter = CreateDiagnosticWriter(paths);
        if (!confirmPermanentDelete)
        {
            await diagnosticWriter.ErrorAsync(
                DiagnosticModules.Trash,
                DiagnosticEventCodes.PermanentDeleteRefused,
                "Permanent delete was refused because explicit confirmation was missing.",
                assetId: assetId,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException("Permanent delete requires explicit confirmation.");
        }

        var assetRepository = new AssetRepository(paths);
        var trashRepository = new TrashRepository(paths);
        var thumbnailRepository = new ThumbnailRepository(paths);
        var asset = await assetRepository.GetByIdAsync(assetId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Asset was not found: {assetId}");
        var trashItem = await trashRepository.GetByAssetIdAsync(assetId, cancellationToken).ConfigureAwait(false);
        if (!asset.IsDeleted || trashItem is null)
        {
            throw new InvalidOperationException("Asset must be in Pearl Photos Trash before permanent delete.");
        }

        var managedFiles = await GetManagedFilesAsync(paths, asset, thumbnailRepository, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            ValidateManagedFiles(paths, managedFiles);
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException)
        {
            await diagnosticWriter.ErrorAsync(
                DiagnosticModules.Trash,
                DiagnosticEventCodes.PermanentDeletePathBlocked,
                $"Permanent delete path safety blocked deletion: {ex.Message}",
                assetId: assetId,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            throw;
        }

        try
        {
            foreach (var filePath in managedFiles.Select(file => file.Path))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (File.Exists(filePath))
                {
                    File.Delete(filePath);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await diagnosticWriter.ErrorAsync(
                DiagnosticModules.Trash,
                DiagnosticEventCodes.PermanentDeleteFailed,
                $"Permanent delete failed while removing managed files: {ex.Message}",
                assetId: assetId,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            throw;
        }

        var deletedAtUtc = DateTimeOffset.UtcNow;
        await assetRepository.MarkPermanentlyDeletedAsync(assetId, deletedAtUtc, cancellationToken).ConfigureAwait(false);
        await trashRepository.RemoveByAssetIdAsync(assetId, cancellationToken).ConfigureAwait(false);
        // T168: Similar photos forget the photo deleted for good (its fingerprint, decisions that kept it apart).
        await AssetRecordRemoval.ForgetSimilarAsync(paths, assetId, cancellationToken).ConfigureAwait(false);
        await diagnosticWriter.InfoAsync(
            DiagnosticModules.Trash,
            DiagnosticEventCodes.PermanentDeleteCompleted,
            "Permanent delete removed library-managed files.",
            assetId: assetId,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<TrashItemView>> ListTrashAsync(
        LibraryPaths paths,
        int limit = 200,
        int offset = 0,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return new TrashRepository(paths).ListAsync(paths, limit, offset, cancellationToken);
    }

    public Task<int> CountTrashAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return new TrashRepository(paths).CountAsync(cancellationToken);
    }

    private static string? NormalizeReason(string? reason)
        => string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();

    private static async Task<IReadOnlyList<ManagedDeletePath>> GetManagedFilesAsync(
        LibraryPaths paths,
        Asset asset,
        IThumbnailRepository thumbnailRepository,
        CancellationToken cancellationToken)
    {
        var files = new List<ManagedDeletePath>();
        if (AssetOriginalPathResolver.IsOriginalFileManagedByLibrary(asset))
        {
            var originalPath = AssetOriginalPathResolver.ResolveAbsolutePath(paths, asset)
                ?? LibraryPathSafety.ResolveLibraryPath(paths, asset.LibraryPath);
            files.Add(new ManagedDeletePath("Original", originalPath, paths.Originals));
        }

        var thumbnails = await thumbnailRepository.GetAsync(asset.Id, cancellationToken).ConfigureAwait(false);
        AddOptionalManagedPath(files, paths, thumbnails?.SmallPath, paths.ThumbnailCache, "Small thumbnail");
        AddOptionalManagedPath(files, paths, thumbnails?.MediumPath, paths.ThumbnailCache, "Medium thumbnail");
        AddOptionalManagedPath(files, paths, GetSidecarRelativePath(asset), paths.Sidecars, "Sidecar");
        return files;
    }

    private static void AddOptionalManagedPath(
        List<ManagedDeletePath> files,
        LibraryPaths paths,
        string? relativePath,
        string expectedDirectory,
        string description)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return;
        }

        files.Add(new ManagedDeletePath(
            description,
            LibraryPathSafety.ResolveLibraryPath(paths, relativePath),
            expectedDirectory));
    }

    private static void ValidateManagedFiles(LibraryPaths paths, IReadOnlyList<ManagedDeletePath> managedFiles)
    {
        foreach (var file in managedFiles)
        {
            LibraryPathSafety.EnsurePathInsideLibrary(paths, file.Path);
            LibraryPathSafety.EnsurePathInsideDirectory(file.ExpectedDirectory, file.Path, file.Description);
        }
    }

    private static string GetSidecarRelativePath(Asset asset)
    {
        if (!string.IsNullOrWhiteSpace(asset.StorageFolderId)
            && !string.Equals(asset.StorageFolderId, LibraryFolderRepository.InternalOriginalsFolderId, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(asset.RelativePathWithinFolder))
        {
            return $"Sidecars/LibraryFolders/{asset.StorageFolderId}/{asset.RelativePathWithinFolder.Replace('\\', '/')}.json";
        }

        const string originalsPrefix = "Originals/";
        var normalized = asset.LibraryPath.Replace('\\', '/');
        return normalized.StartsWith(originalsPrefix, StringComparison.OrdinalIgnoreCase)
            ? $"Sidecars/{normalized[originalsPrefix.Length..]}.json"
            : $"Sidecars/{normalized}.json";
    }

    private static void ValidateAssetId(string assetId)
    {
        if (string.IsNullOrWhiteSpace(assetId))
        {
            throw new ArgumentException("Asset id cannot be empty.", nameof(assetId));
        }
    }

    private static IDiagnosticEventWriter CreateDiagnosticWriter(LibraryPaths paths)
        => new DiagnosticEventWriter(new DiagnosticEventRepository(paths).AddAsync);

    private sealed record ManagedDeletePath(string Description, string Path, string ExpectedDirectory);
}
