using PearlPhotos.Core;
using PearlPhotos.Media;
using PearlPhotos.Storage;

namespace PearlPhotos.Import;

public sealed record ImportRecoveryReport(
    int CompletedFromDestination,
    int CompletedFromStaging,
    int AlreadyCommitted,
    int MarkedInterrupted,
    int Conflicts,
    int SessionsClosed)
{
    public int Total => CompletedFromDestination + CompletedFromStaging + AlreadyCommitted + MarkedInterrupted + Conflicts;
}

/// <summary>
/// Completes or closes managed-import items that a crashed session left behind. Must run while no import is active
/// (the desktop runs it at startup under the library write lock). For each unfinished item with a plan:
/// - asset already in the catalog → only the item is marked imported;
/// - file at the planned destination with the planned size and SHA-256 → the catalog commit is completed (no copy);
/// - file still in Staging with the planned SHA-256 → moved to the planned destination (never over another file) and
///   committed;
/// - destination holds a different file → the item is reported as a conflict and NOTHING is moved or deleted;
/// - nothing left → the item is closed as interrupted ("import it again; exact duplicates are skipped").
/// Items without a plan never reached their destination and are closed as interrupted. Running it again changes
/// nothing, so a crash during recovery is harmless.
/// </summary>
public sealed class ImportRecoveryService
{
    public const string InterruptedErrorCode = "IMPORT_INTERRUPTED";
    public const string ConflictErrorCode = "RECOVERY_DESTINATION_CONFLICT";

    private readonly IFileHashService hashService;
    private readonly ISupportedMediaTypePolicy mediaTypePolicy;
    private readonly IStagingPathService stagingPathService;

    public ImportRecoveryService(IFileHashService? hashService = null, ISupportedMediaTypePolicy? mediaTypePolicy = null, IStagingPathService? stagingPathService = null)
    {
        this.hashService = hashService ?? new FileHashService();
        this.mediaTypePolicy = mediaTypePolicy ?? new SupportedMediaTypePolicy();
        this.stagingPathService = stagingPathService ?? new StagingPathService();
    }

    public async Task<ImportRecoveryReport> RecoverAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var store = new ImportFinalizationStore(paths);
        var folders = new LibraryFolderRepository(paths);
        int fromDestination = 0, fromStaging = 0, already = 0, interrupted = 0, conflicts = 0;

        foreach (var item in await store.ListInterruptedItemsAsync(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.Plan is not { } plan)
            {
                await store.MarkItemFailedAsync(item.ItemId, InterruptedErrorCode, InterruptedMessage, cancellationToken).ConfigureAwait(false);
                interrupted++;
                continue;
            }

            var asset = await BuildAssetAsync(paths, folders, plan, cancellationToken).ConfigureAwait(false);
            if (await store.AssetExistsAsync(plan.PlannedAssetId, cancellationToken).ConfigureAwait(false))
            {
                await store.CommitAsync(asset.Asset, plan.StagedSha256, plan.ItemId, cancellationToken).ConfigureAwait(false);
                already++;
                continue;
            }

            if (asset.Destination is null)
            {
                await store.MarkItemFailedAsync(item.ItemId, ConflictErrorCode, "The planned destination folder is no longer registered; nothing was moved.", cancellationToken).ConfigureAwait(false);
                conflicts++;
                continue;
            }

            // T92: a copy to another disk cut off by a crash; the whole file is still in Staging.
            ManagedImportFinalizer.DeletePartial(asset.Destination);

            if (File.Exists(asset.Destination))
            {
                if (await MatchesPlanAsync(asset.Destination, plan, cancellationToken).ConfigureAwait(false))
                {
                    await store.CommitAsync(asset.Asset, plan.StagedSha256, plan.ItemId, cancellationToken).ConfigureAwait(false);
                    fromDestination++;
                }
                else
                {
                    await store.MarkItemFailedAsync(
                        item.ItemId,
                        ConflictErrorCode,
                        "A different file already exists at the planned destination; it was left untouched and this item was not imported.",
                        cancellationToken).ConfigureAwait(false);
                    conflicts++;
                }

                continue;
            }

            var staged = TryGetStagingPath(paths, plan);
            if (staged is not null && File.Exists(staged) && await MatchesPlanAsync(staged, plan, cancellationToken).ConfigureAwait(false))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(asset.Destination)!);
                await ManagedImportFinalizer.MoveIntoPlaceAsync(staged, asset.Destination).ConfigureAwait(false);
                await store.CommitAsync(asset.Asset, plan.StagedSha256, plan.ItemId, cancellationToken).ConfigureAwait(false);
                fromStaging++;
                continue;
            }

            await store.MarkItemFailedAsync(item.ItemId, InterruptedErrorCode, InterruptedMessage, cancellationToken).ConfigureAwait(false);
            interrupted++;
        }

        var closed = await store.CloseInterruptedSessionsAsync(cancellationToken).ConfigureAwait(false);
        return new ImportRecoveryReport(fromDestination, fromStaging, already, interrupted, conflicts, closed);
    }

    private const string InterruptedMessage = "The import stopped before this file was saved. Import it again; exact duplicates are skipped.";

    private async Task<bool> MatchesPlanAsync(string path, ImportFinalizationPlan plan, CancellationToken cancellationToken)
    {
        if (plan.StagedSize >= 0 && new FileInfo(path).Length != plan.StagedSize)
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(plan.StagedSha256)
            || string.Equals(await hashService.ComputeSha256Async(path, cancellationToken).ConfigureAwait(false), plan.StagedSha256, StringComparison.OrdinalIgnoreCase);
    }

    private string? TryGetStagingPath(LibraryPaths paths, ImportFinalizationPlan plan)
    {
        try
        {
            return stagingPathService.GetCandidateStagingPath(paths, plan.SessionId, plan.ItemId, plan.SourceName);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private async Task<(Asset Asset, string? Destination)> BuildAssetAsync(
        LibraryPaths paths,
        LibraryFolderRepository folders,
        ImportFinalizationPlan plan,
        CancellationToken cancellationToken)
    {
        var asset = new Asset(
            Id: plan.PlannedAssetId,
            MediaType: mediaTypePolicy.GetMediaTypeGuess(plan.SourceName),
            LibraryPath: plan.PlannedLibraryPath,
            OriginalFilename: plan.SourceName,
            LibraryFilename: plan.PlannedLibraryFilename,
            Extension: Path.GetExtension(plan.SourceName).ToLowerInvariant(),
            FileSize: Math.Max(0, plan.StagedSize),
            ImportedAtUtc: plan.PlannedAtUtc,
            StorageFolderId: plan.PlannedStorageFolderId,
            RelativePathWithinFolder: plan.PlannedRelativePath);

        // The destination is resolved from the catalog's own folder record and must stay inside it.
        try
        {
            if (plan.PlannedStorageFolderId is { } folderId && plan.PlannedRelativePath is { } relative)
            {
                var folder = await folders.GetByIdAsync(folderId, cancellationToken).ConfigureAwait(false);
                return folder is null
                    ? (asset, null)
                    : (asset, AssetOriginalPathResolver.ResolveInsideDirectory(AssetOriginalPathResolver.ResolveStorageRoot(paths, folder.RootPath), relative));
            }

            return (asset, AssetOriginalPathResolver.ResolveInsideDirectory(paths.Root, plan.PlannedLibraryPath));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return (asset, null);
        }
    }
}
