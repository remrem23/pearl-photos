using PearlPhotos.Core;
using PearlPhotos.Diagnostics;
using PearlPhotos.Media;
using PearlPhotos.Storage;

namespace PearlPhotos.Import;

public sealed class FolderImportExecutor : IFolderImportExecutor
{
    public const string Sha256HashType = "SHA256";

    private readonly IAssetFileLayoutService fileLayoutService;
    private readonly IAssetSidecarService sidecarService;
    private readonly IStagingPathService stagingPathService;
    private readonly IFileHashService fileHashService;
    private readonly ISupportedMediaTypePolicy mediaTypePolicy;
    private readonly IFolderImportPlanner planner;
    private readonly Func<string, string, CancellationToken, Task> copyFile;
    private readonly Func<string, Task>? finalizationFaultHook;

    public FolderImportExecutor(
        IAssetFileLayoutService? fileLayoutService = null,
        IAssetSidecarService? sidecarService = null,
        IStagingPathService? stagingPathService = null,
        IFileHashService? fileHashService = null,
        ISupportedMediaTypePolicy? mediaTypePolicy = null,
        IFolderImportPlanner? planner = null,
        Func<string, string, CancellationToken, Task>? copyFile = null,
        Func<string, Task>? finalizationFaultHook = null)
    {
        this.copyFile = copyFile ?? CopyFileAsync;
        this.finalizationFaultHook = finalizationFaultHook;
        this.fileLayoutService = fileLayoutService ?? new AssetFileLayoutService();
        this.sidecarService = sidecarService ?? new AssetSidecarService();
        this.stagingPathService = stagingPathService ?? new StagingPathService();
        this.fileHashService = fileHashService ?? new FileHashService();
        this.mediaTypePolicy = mediaTypePolicy ?? new SupportedMediaTypePolicy();
        this.planner = planner ?? new FolderImportPlanner();
    }

    public async Task<FolderImportExecutionResult> PlanAndExecuteAsync(
        LibraryPaths libraryPaths,
        string folderPath,
        CancellationToken cancellationToken = default)
        => await PlanAndExecuteAsync(libraryPaths, folderPath, ImportOptions.Default, cancellationToken).ConfigureAwait(false);

    public async Task<FolderImportExecutionResult> PlanAndExecuteAsync(
        LibraryPaths libraryPaths,
        string folderPath,
        ImportOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var plan = await planner.PlanAsync(libraryPaths, folderPath, cancellationToken).ConfigureAwait(false);
        return await ExecuteAsync(libraryPaths, plan.ImportSession.Id, options, control: null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Plans and copies a folder, reporting progress and stopping between files when asked (<paramref name="control"/>).</summary>
    public async Task<FolderImportExecutionResult> PlanAndExecuteAsync(
        LibraryPaths libraryPaths,
        string folderPath,
        ImportOptions options,
        FolderImportRunControl? control,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var plan = await planner.PlanAsync(libraryPaths, folderPath, cancellationToken).ConfigureAwait(false);
        return await ExecuteAsync(libraryPaths, plan.ImportSession.Id, options, control, cancellationToken).ConfigureAwait(false);
    }

    public async Task<FolderImportExecutionResult> ExecuteAsync(
        LibraryPaths libraryPaths,
        string importSessionId,
        CancellationToken cancellationToken = default)
        => await ExecuteAsync(libraryPaths, importSessionId, ImportOptions.Default, cancellationToken).ConfigureAwait(false);

    public Task<FolderImportExecutionResult> ExecuteAsync(
        LibraryPaths libraryPaths,
        string importSessionId,
        ImportOptions options,
        CancellationToken cancellationToken = default)
        => ExecuteAsync(libraryPaths, importSessionId, options, control: null, cancellationToken);

    public async Task<FolderImportExecutionResult> ExecuteAsync(
        LibraryPaths libraryPaths,
        string importSessionId,
        ImportOptions options,
        FolderImportRunControl? control,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(libraryPaths);
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(importSessionId))
        {
            throw new ArgumentException("Import session id cannot be empty.", nameof(importSessionId));
        }

        var sessionRepository = new ImportSessionRepository(libraryPaths);
        var itemRepository = new ImportSessionItemRepository(libraryPaths);
        var assetRepository = new AssetRepository(libraryPaths);
        var hashRepository = new AssetHashRepository(libraryPaths);
        var jobRepository = new JobRepository(libraryPaths);
        var thumbnailRepository = new ThumbnailRepository(libraryPaths);
        var diagnosticWriter = CreateDiagnosticWriter(libraryPaths);

        var session = await sessionRepository.GetByIdAsync(importSessionId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Import session was not found: {importSessionId}");
        var pendingItems = await itemRepository.ListPendingBySessionIdAsync(importSessionId, cancellationToken).ConfigureAwait(false);
        var executionStartedAt = DateTimeOffset.UtcNow;
        session = session with { Status = ImportSessionStatus.Running };
        await sessionRepository.UpdateAsync(session, cancellationToken).ConfigureAwait(false);
        await diagnosticWriter.InfoAsync(
            DiagnosticModules.Import,
            DiagnosticEventCodes.ImportStarted,
            $"Folder import started with {pendingItems.Count} planned items.",
            operationId: session.Id,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var importedAssetIds = new List<string>();
        var errors = new List<ImportExecutionError>();
        var importedCount = 0;
        var skippedDuplicates = 0;
        var failedCount = 0;
        var importedDuplicatesCount = 0;
        var processed = 0;
        var stopped = false;
        var stopToken = control?.StopToken ?? CancellationToken.None;
        control?.Progress?.Report(new FolderImportProgress(pendingItems.Count, 0, 0, 0, 0, null, null));

        foreach (var item in pendingItems)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (stopToken.IsCancellationRequested)
            {
                // Stop between files: what is copied stays; the remaining items stay planned (Pending) in this session.
                stopped = true;
                break;
            }

            var outcome = await ProcessItemAsync(
                libraryPaths,
                session,
                item,
                assetRepository,
                hashRepository,
                jobRepository,
                thumbnailRepository,
                itemRepository,
                diagnosticWriter,
                options,
                cancellationToken).ConfigureAwait(false);

            switch (outcome.Status)
            {
                case ImportItemStatus.Imported:
                    importedCount++;
                    if (outcome.ImportedDuplicate)
                    {
                        importedDuplicatesCount++;
                    }

                    if (!string.IsNullOrWhiteSpace(outcome.AssetId))
                    {
                        importedAssetIds.Add(outcome.AssetId);
                    }

                    break;
                case ImportItemStatus.SkippedDuplicate:
                    skippedDuplicates++;
                    break;
                case ImportItemStatus.Failed:
                    failedCount++;
                    errors.Add(new ImportExecutionError(
                        outcome.Item.Id,
                        outcome.Item.SourcePath,
                        outcome.Item.ErrorCode ?? "IMPORT_ITEM_FAILED",
                        outcome.Item.ErrorMessage ?? "Import item failed."));
                    break;
            }

            processed++;
            control?.Progress?.Report(new FolderImportProgress(
                pendingItems.Count, processed, importedCount, skippedDuplicates, failedCount, item.SourcePath, outcome.Status));
        }

        var finishedAt = DateTimeOffset.UtcNow;
        session = session with
        {
            Status = stopped ? ImportSessionStatus.Cancelled : ImportSessionStatus.Completed,
            FinishedAtUtc = finishedAt,
            TotalFound = pendingItems.Count,
            ImportedCount = importedCount,
            SkippedDuplicates = skippedDuplicates,
            ErrorCount = failedCount
        };
        await sessionRepository.UpdateAsync(session, cancellationToken).ConfigureAwait(false);
        await diagnosticWriter.InfoAsync(
            DiagnosticModules.Import,
            DiagnosticEventCodes.ImportCompleted,
            (stopped ? $"Folder import stopped by the user after {processed} of {pendingItems.Count} items. " : "Folder import completed. ")
                + $"Imported {importedCount}, skipped duplicates {skippedDuplicates}, imported duplicate copies {importedDuplicatesCount}, failed {failedCount}.",
            operationId: session.Id,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        await diagnosticWriter.InfoAsync(
            DiagnosticModules.Import,
            DiagnosticEventCodes.ImportDuplicatePolicyUsed,
            options.SkipExactDuplicates
                ? "Import duplicate policy used: skip exact duplicates by staged SHA-256."
                : "Import duplicate policy used: allow exact duplicates as separate assets after staged SHA-256.",
            operationId: session.Id,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (importedCount > 0)
        {
            await TryEnqueueLivePhotoPairingJobAsync(jobRepository, diagnosticWriter, session.Id, finishedAt, cancellationToken)
                .ConfigureAwait(false);
        }

        return new FolderImportExecutionResult(
            SessionId: session.Id,
            TotalItems: pendingItems.Count,
            ImportedCount: importedCount,
            SkippedDuplicates: skippedDuplicates,
            FailedCount: failedCount,
            UnsupportedCount: 0,
            StartedAtUtc: executionStartedAt,
            FinishedAtUtc: finishedAt,
            ImportedAssetIds: importedAssetIds,
            Errors: errors,
            ImportedDuplicatesCount: importedDuplicatesCount,
            SkipExactDuplicates: options.SkipExactDuplicates,
            Stopped: stopped,
            NotStartedCount: pendingItems.Count - processed);
    }

    private async Task<ItemOutcome> ProcessItemAsync(
        LibraryPaths libraryPaths,
        ImportSession session,
        ImportSessionItem item,
        IAssetRepository assetRepository,
        IAssetHashRepository hashRepository,
        IJobRepository jobRepository,
        IThumbnailRepository thumbnailRepository,
        IImportSessionItemRepository itemRepository,
        IDiagnosticEventWriter diagnosticWriter,
        ImportOptions options,
        CancellationToken cancellationToken)
    {
        var errorCode = "IMPORT_ITEM_FAILED";
        string? stagingPath = null;

        try
        {
            errorCode = "SOURCE_NOT_FOUND";
            if (string.IsNullOrWhiteSpace(item.SourcePath) || !File.Exists(item.SourcePath))
            {
                throw new FileNotFoundException("Source file was not found.", item.SourcePath);
            }

            var sourceInfo = new FileInfo(item.SourcePath);
            if ((sourceInfo.Attributes & FileAttributes.Directory) == FileAttributes.Directory)
            {
                throw new IOException("Source path is a directory, not a file.");
            }

            var stagingDirectory = stagingPathService.GetSessionStagingDirectory(libraryPaths, session.Id);
            Directory.CreateDirectory(stagingDirectory);
            stagingPath = stagingPathService.GetCandidateStagingPath(libraryPaths, session.Id, item.Id, item.SourceName);

            errorCode = "STAGING_COPY_FAILED";
            TryDeleteStagingFile(libraryPaths, stagingPath, item.SourcePath, diagnosticWriter, session.Id);
            await copyFile(item.SourcePath, stagingPath, cancellationToken).ConfigureAwait(false);

            errorCode = "STAGING_VERIFY_FAILED";
            VerifyStagedFile(stagingPath, sourceInfo.Length);

            errorCode = "HASH_FAILED";
            var sha256 = await fileHashService.ComputeSha256Async(stagingPath, cancellationToken).ConfigureAwait(false);

            errorCode = "DUPLICATE_LOOKUP_FAILED";
            var existingAssetIds = await hashRepository.FindAssetsByHashAsync(Sha256HashType, sha256, cancellationToken).ConfigureAwait(false);
            var existingAssetId = existingAssetIds.FirstOrDefault();
            var isExactDuplicate = !string.IsNullOrWhiteSpace(existingAssetId);
            if (isExactDuplicate && options.SkipExactDuplicates)
            {
                TryDeleteStagingFile(libraryPaths, stagingPath, item.SourcePath, diagnosticWriter, session.Id);
                var duplicateItem = item with
                {
                    Status = ImportItemStatus.SkippedDuplicate,
                    AssetId = existingAssetId,
                    ErrorCode = null,
                    ErrorMessage = null
                };
                await itemRepository.UpdateAsync(duplicateItem, cancellationToken).ConfigureAwait(false);
                await diagnosticWriter.InfoAsync(
                    DiagnosticModules.Import,
                    DiagnosticEventCodes.ImportDuplicateSkipped,
                    "Exact duplicate was skipped after staged SHA-256 hash match.",
                    operationId: session.Id,
                    assetId: existingAssetId,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                return new ItemOutcome(ImportItemStatus.SkippedDuplicate, duplicateItem, existingAssetId, ImportedDuplicate: false);
            }

            if (isExactDuplicate && !options.SkipExactDuplicates)
            {
                await diagnosticWriter.InfoAsync(
                    DiagnosticModules.Import,
                    DiagnosticEventCodes.ImportDuplicateAllowed,
                    "Exact duplicate hash matched, but the import option allows duplicate copies as separate assets.",
                    operationId: session.Id,
                    assetId: existingAssetId,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }

            var assetId = AssetId.New();
            var importedAtUtc = DateTimeOffset.UtcNow;
            var layout = fileLayoutService.PlanOriginalPath(
                libraryPaths,
                assetId,
                item.SourceName,
                takenAtUtc: null,
                importedAtUtc);

            errorCode = "FINAL_MOVE_FAILED";
            var originalsDirectory = Path.GetDirectoryName(layout.AbsoluteOriginalsPath);
            if (!string.IsNullOrWhiteSpace(originalsDirectory))
            {
                Directory.CreateDirectory(originalsDirectory);
            }

            ImportSourceSafetyGuard.EnsureSafeStagingToOriginalsMove(
                libraryPaths,
                stagingPath,
                layout.AbsoluteOriginalsPath,
                item.SourcePath);

            var fileSize = new FileInfo(stagingPath).Length;
            var mediaType = mediaTypePolicy.GetMediaType(stagingPath, item.SourceName);
            var asset = new Asset(
                Id: assetId.Value,
                MediaType: mediaType,
                LibraryPath: layout.RelativeOriginalsPath,
                OriginalFilename: item.SourceName,
                LibraryFilename: layout.LibraryFilename,
                Extension: fileLayoutService.GetSafeExtension(item.SourceName),
                FileSize: fileSize,
                ImportedAtUtc: importedAtUtc,
                StorageFolderId: layout.StorageFolderId,
                RelativePathWithinFolder: layout.RelativePathWithinFolder);

            // Plan -> move -> single-transaction commit (asset, hash, thumbnail state, metadata job, item status).
            errorCode = "DATABASE_WRITE_FAILED";
            await new ManagedImportFinalizer(libraryPaths, faultHook: finalizationFaultHook).FinalizeAsync(
                    new ImportFinalizationPlan(
                        ItemId: item.Id,
                        SessionId: session.Id,
                        SourceName: item.SourceName,
                        SourcePath: item.SourcePath,
                        PlannedAssetId: asset.Id,
                        PlannedLibraryPath: layout.RelativeOriginalsPath,
                        PlannedStorageFolderId: layout.StorageFolderId,
                        PlannedRelativePath: layout.RelativePathWithinFolder,
                        PlannedLibraryFilename: layout.LibraryFilename,
                        StagedSha256: sha256,
                        StagedSize: fileSize,
                        PlannedAtUtc: importedAtUtc),
                    asset,
                    stagingPath,
                    layout.AbsoluteOriginalsPath,
                    cancellationToken)
                .ConfigureAwait(false);
            stagingPath = null;

            errorCode = "SIDECAR_WRITE_FAILED";
            try
            {
                await sidecarService.WriteAsync(
                    layout,
                    new AssetSidecar(
                        AssetId: assetId,
                        OriginalFilename: item.SourceName,
                        LibraryFilename: layout.LibraryFilename,
                        RelativeOriginalsPath: layout.RelativeOriginalsPath,
                        ImportedAtUtc: importedAtUtc,
                        MediaType: mediaType,
                        FileSize: fileSize,
                        Sha256: sha256,
                        SourcePath: item.SourcePath,
                        ImportSessionId: session.Id,
                        StorageFolderId: layout.StorageFolderId,
                        RelativePathWithinFolder: layout.RelativePathWithinFolder),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception sidecarError) when (sidecarError is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                // The asset is safely imported; the sidecar is a convenience copy of catalog facts.
                await diagnosticWriter.WarningAsync(
                    DiagnosticModules.Import,
                    DiagnosticEventCodes.ImportFailed,
                    $"Sidecar could not be written: {StorageErrors.Describe(sidecarError)}",
                    operationId: session.Id,
                    assetId: asset.Id,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }

            await diagnosticWriter.InfoAsync(
                DiagnosticModules.Import,
                DiagnosticEventCodes.MetadataJobQueued,
                "Imported; metadata job and thumbnails queued.",
                operationId: session.Id,
                assetId: asset.Id,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            var importedItem = item with
            {
                Status = ImportItemStatus.Imported,
                AssetId = asset.Id,
                ErrorCode = null,
                ErrorMessage = null
            };
            return new ItemOutcome(ImportItemStatus.Imported, importedItem, asset.Id, ImportedDuplicate: isExactDuplicate);
        }
        catch (ImportFinalizationPendingException pending)
        {
            // The file is in its destination and the item keeps its plan; startup recovery completes it.
            var pendingItem = item with
            {
                Status = ImportItemStatus.Failed,
                ErrorCode = "FINALIZATION_PENDING_RECOVERY",
                ErrorMessage = pending.Message
            };
            return new ItemOutcome(ImportItemStatus.Failed, pendingItem, null, ImportedDuplicate: false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!string.IsNullOrWhiteSpace(stagingPath))
            {
                TryDeleteStagingFile(libraryPaths, stagingPath, item.SourcePath, diagnosticWriter, session.Id);
            }

            var failedItem = item with
            {
                Status = ImportItemStatus.Failed,
                ErrorCode = StorageErrors.IsDiskFull(ex) ? "DISK_FULL" : errorCode,
                ErrorMessage = StorageErrors.IsDiskFull(ex) ? $"{StorageErrors.DiskFullMessage} This file was not imported." : ex.Message
            };
            try
            {
                await itemRepository.UpdateAsync(failedItem, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception writeError) when (writeError is not OperationCanceledException)
            {
                // Recording the failure itself failed (for example the disk is full); the item stays Pending and is
                // closed as interrupted by startup recovery. No asset was created for it.
            }

            try
            {
                await diagnosticWriter.ErrorAsync(
                    DiagnosticModules.Import,
                    MapImportErrorCode(errorCode),
                    $"Import item failed: {SanitizeMessage(StorageErrors.Describe(ex))}",
                    operationId: session.Id,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (Exception diagnosticError) when (diagnosticError is not OperationCanceledException)
            {
            }

            return new ItemOutcome(ImportItemStatus.Failed, failedItem, null, ImportedDuplicate: false);
        }
    }

    private static async Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken)
    {
        await using var source = new FileStream(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 128 * 1024,
            options: FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var destination = new FileStream(
            destinationPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 128 * 1024,
            options: FileOptions.Asynchronous | FileOptions.SequentialScan);
        await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
    }

    private static void VerifyStagedFile(string stagingPath, long sourceSize)
    {
        if (!File.Exists(stagingPath))
        {
            throw new FileNotFoundException("Staged copy was not created.", stagingPath);
        }

        var stagedInfo = new FileInfo(stagingPath);
        if (stagedInfo.Length == 0)
        {
            throw new IOException("Staged copy is empty.");
        }

        if (stagedInfo.Length != sourceSize)
        {
            throw new IOException("Staged copy size does not match the source file size.");
        }

        using var _ = new FileStream(stagingPath, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    private static void TryDeleteStagingFile(
        LibraryPaths paths,
        string stagingPath,
        string? sourcePath,
        IDiagnosticEventWriter diagnosticWriter,
        string importSessionId)
    {
        try
        {
            ImportSourceSafetyGuard.EnsureSafeStagingCleanup(paths, stagingPath, sourcePath);
            if (File.Exists(stagingPath))
            {
                File.Delete(stagingPath);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException)
        {
            _ = diagnosticWriter.ErrorAsync(
                DiagnosticModules.Import,
                DiagnosticEventCodes.StagingCleanupBlockedUnsafePath,
                $"Blocked unsafe staging cleanup: {SanitizeMessage(ex.Message)}",
                operationId: importSessionId);
            throw;
        }
        catch (IOException)
        {
        }
    }

    private static async Task TryEnqueueLivePhotoPairingJobAsync(
        IJobRepository jobRepository,
        IDiagnosticEventWriter diagnosticWriter,
        string importSessionId,
        DateTimeOffset createdAtUtc,
        CancellationToken cancellationToken)
    {
        try
        {
            await jobRepository.AddAsync(new Job(
                    Id: AssetId.New().Value,
                    JobType: JobTypes.PairLivePhoto,
                    Status: JobStatus.Pending,
                    CreatedAtUtc: createdAtUtc,
                    UpdatedAtUtc: createdAtUtc,
                    AssetId: null,
                    Priority: -10),
                cancellationToken).ConfigureAwait(false);
            await diagnosticWriter.InfoAsync(
                DiagnosticModules.Jobs,
                DiagnosticEventCodes.JobQueued,
                "Live Photo pairing job queued after import.",
                operationId: importSessionId,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await diagnosticWriter.WarningAsync(
                DiagnosticModules.Jobs,
                DiagnosticEventCodes.JobQueued,
                $"Live Photo pairing job enqueue failed: {SanitizeMessage(ex.Message)}",
                operationId: importSessionId,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }

    private static IDiagnosticEventWriter CreateDiagnosticWriter(LibraryPaths paths)
    {
        var repository = new DiagnosticEventRepository(paths);
        return new DiagnosticEventWriter(repository.AddAsync);
    }

    private static string MapImportErrorCode(string errorCode)
        => errorCode switch
        {
            "STAGING_COPY_FAILED" => DiagnosticEventCodes.FileCopyFailed,
            "STAGING_VERIFY_FAILED" => DiagnosticEventCodes.StagingVerificationFailed,
            "HASH_FAILED" => DiagnosticEventCodes.HashCalculationFailed,
            "DATABASE_WRITE_FAILED" => DiagnosticEventCodes.AssetCreateFailed,
            "SIDECAR_WRITE_FAILED" => DiagnosticEventCodes.SidecarWriteFailed,
            _ => DiagnosticEventCodes.ImportFailed
        };

    private static string SanitizeMessage(string message)
        => string.IsNullOrWhiteSpace(message) ? "Operation failed." : message.Trim();

    private static Job CreateAssetJob(string jobType, string assetId, int priority, DateTimeOffset createdAtUtc)
        => new(
            Id: AssetId.New().Value,
            JobType: jobType,
            Status: JobStatus.Pending,
            CreatedAtUtc: createdAtUtc,
            UpdatedAtUtc: createdAtUtc,
            AssetId: assetId,
            Priority: priority);

    private sealed record ItemOutcome(ImportItemStatus Status, ImportSessionItem Item, string? AssetId, bool ImportedDuplicate);
}
