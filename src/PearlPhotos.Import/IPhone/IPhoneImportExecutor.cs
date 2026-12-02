using PearlPhotos.Core;
using PearlPhotos.Diagnostics;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Import;

public sealed class IPhoneImportExecutor : IIPhoneImportExecutor
{
    private const string Sha256HashType = FolderImportExecutor.Sha256HashType;

    private readonly IIPhoneMediaScanner scanner;
    private readonly IIPhoneMediaTransferService transferService;
    private readonly IAssetFileLayoutService fileLayoutService;
    private readonly IAssetSidecarService sidecarService;
    private readonly IFileHashService fileHashService;
    private readonly ISupportedMediaTypePolicy mediaTypePolicy;
    private readonly ILibraryFolderService libraryFolderService;
    private readonly IIPhoneImportGate importGate;

    public IPhoneImportExecutor(
        IIPhoneMediaScanner? scanner = null,
        IIPhoneMediaTransferService? transferService = null,
        IAssetFileLayoutService? fileLayoutService = null,
        IAssetSidecarService? sidecarService = null,
        IFileHashService? fileHashService = null,
        ISupportedMediaTypePolicy? mediaTypePolicy = null,
        ILibraryFolderService? libraryFolderService = null,
        IIPhoneImportGate? importGate = null)
    {
        this.scanner = scanner ?? new WindowsIPhoneMediaScanner();
        this.transferService = transferService ?? new WindowsIPhoneMediaTransferService();
        this.fileLayoutService = fileLayoutService ?? new AssetFileLayoutService();
        this.sidecarService = sidecarService ?? new AssetSidecarService();
        this.fileHashService = fileHashService ?? new FileHashService();
        this.mediaTypePolicy = mediaTypePolicy ?? new SupportedMediaTypePolicy();
        this.libraryFolderService = libraryFolderService ?? new LibraryFolderService();
        this.importGate = importGate ?? new IPhoneImportGate(this.libraryFolderService);
    }

    public async Task<IPhoneImportExecutionResult> ScanPlanAndExecuteAsync(
        LibraryPaths libraryPaths,
        ImportOptions options,
        int? limit = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(libraryPaths);
        ArgumentNullException.ThrowIfNull(options);

        var scan = await scanner.ScanFirstAvailableAsync(libraryPaths, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(scan.ImportSessionId))
        {
            var now = DateTimeOffset.UtcNow;
            return new IPhoneImportExecutionResult(
                SessionId: "-",
                DeviceDisplayName: scan.Device?.DisplayName,
                TotalItems: 0,
                ImportedCount: 0,
                SkippedDuplicates: 0,
                ImportedDuplicatesCount: 0,
                FailedCount: 0,
                InaccessibleCount: scan.InaccessibleCount,
                UnsupportedCount: scan.UnsupportedCount,
                SkipExactDuplicates: options.SkipExactDuplicates,
                StartedAtUtc: now,
                FinishedAtUtc: now,
                ImportedAssetIds: [],
                Errors: [],
                Warnings: scan.Warnings.Select(warning => $"{warning.Code}: {warning.Message}").ToArray(),
                UserMessage: scan.UserMessage);
        }

        var plannedAt = DateTimeOffset.UtcNow;
        return new IPhoneImportExecutionResult(
            SessionId: scan.ImportSessionId,
            DeviceDisplayName: scan.Device?.DisplayName,
            TotalItems: 0,
            ImportedCount: 0,
            SkippedDuplicates: 0,
            ImportedDuplicatesCount: 0,
            FailedCount: 0,
            InaccessibleCount: scan.InaccessibleCount,
            UnsupportedCount: scan.UnsupportedCount,
            SkipExactDuplicates: options.SkipExactDuplicates,
            StartedAtUtc: plannedAt,
            FinishedAtUtc: plannedAt,
            ImportedAssetIds: [],
            Errors: [],
            Warnings: scan.Warnings.Select(warning => $"{warning.Code}: {warning.Message}").ToArray(),
            UserMessage: Strings.IPhoneHelper_ScanCompletedSelect);
    }

    public Task<IPhoneImportExecutionResult> ExecuteAsync(
        LibraryPaths libraryPaths,
        string importSessionId,
        ImportOptions options,
        CancellationToken cancellationToken = default)
        => ExecutePersistedSelectionAsync(libraryPaths, importSessionId, options, cancellationToken);

    public Task<IPhoneImportExecutionResult> ExecuteAsync(
        LibraryPaths libraryPaths,
        IPhoneImportRequest request,
        CancellationToken cancellationToken = default)
        => ExecuteCoreAsync(libraryPaths, request, limit: null, cancellationToken);

    private async Task<IPhoneImportExecutionResult> ExecutePersistedSelectionAsync(
        LibraryPaths libraryPaths,
        string importSessionId,
        ImportOptions options,
        CancellationToken cancellationToken)
    {
        var itemRepository = new ImportSessionItemRepository(libraryPaths);
        var selected = await itemRepository.ListSelectedEligibleBySessionIdAsync(importSessionId, cancellationToken).ConfigureAwait(false);
        return await ExecuteCoreAsync(
            libraryPaths,
            new IPhoneImportRequest(
                importSessionId,
                selected.Select(item => item.Id).ToArray(),
                options,
                ConfirmedDestinationFolderId: options.DestinationFolderId,
                ConfirmedDestinationFolderPath: options.DestinationFolderPath,
                ConfirmedSkipExactDuplicates: options.SkipExactDuplicates),
            limit: null,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<IPhoneImportExecutionResult> ExecuteCoreAsync(
        LibraryPaths libraryPaths,
        IPhoneImportRequest request,
        int? limit,
        CancellationToken cancellationToken)
    {
        // The notes about each file are written together, not one transaction each (T71); warnings and errors at once.
        var diagnosticWriter = new BufferedDiagnosticEventWriter(new DiagnosticEventRepository(libraryPaths).AddRangeAsync);
        try
        {
            return await ExecuteCoreAsync(libraryPaths, request, limit, diagnosticWriter, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await diagnosticWriter.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task<IPhoneImportExecutionResult> ExecuteCoreAsync(
        LibraryPaths libraryPaths,
        IPhoneImportRequest request,
        int? limit,
        IDiagnosticEventWriter diagnosticWriter,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(libraryPaths);
        ArgumentNullException.ThrowIfNull(request);
        var options = request.Options;
        var importSessionId = request.SessionId;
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

        var validated = await importGate.ValidateAsync(libraryPaths, request, cancellationToken).ConfigureAwait(false);
        var session = validated.Session;
        var selectedItems = validated.Items;
        var itemsToProcess = limit is > 0
            ? selectedItems.Take(limit.Value).ToArray()
            : selectedItems;
        var destinationFolder = validated.DestinationFolder;

        var executionStartedAt = DateTimeOffset.UtcNow;
        session = session with { Status = ImportSessionStatus.Running };
        await sessionRepository.UpdateAsync(session, cancellationToken).ConfigureAwait(false);
        await diagnosticWriter.InfoAsync(
            DiagnosticModules.DeviceImport,
            DiagnosticEventCodes.IPhoneImportStarted,
            $"iPhone import started with {itemsToProcess.Count} planned item(s).",
            operationId: session.Id,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var importedAssetIds = new List<string>();
        var errors = new List<ImportExecutionError>();
        var importedCount = 0;
        var skippedDuplicates = 0;
        var importedDuplicatesCount = 0;
        var failedCount = 0;
        var inaccessibleCount = 0;
        var unsupportedCount = 0;
        var possiblyICloudCount = 0;
        var deviceDisconnectedCount = 0;
        var accessDeniedCount = 0;
        var notOnIPhoneCount = 0;
        var convertedCopiesCount = 0;
        var itemResults = new List<IPhoneImportItemResult>();
        var control = request.RunControl;
        var stopToken = control?.StopToken ?? CancellationToken.None;
        var processed = 0;
        var stopped = false;
        string? stopReason = null;
        // Items an earlier import already brought in from an iPhone (T58): skipped without copying them again.
        var priorImports = options.SkipExactDuplicates
            ? await IPhonePriorImports.LoadAsync(libraryPaths, cancellationToken).ConfigureAwait(false)
            : IPhonePriorImports.Empty;
        control?.Progress?.Report(new IPhoneImportProgress(itemsToProcess.Count, 0, 0, 0, 0));

        // The iPhone is found and opened once for all the files (T71), and closed when they are done or the import stops.
        using var transfers = transferService.BeginTransfers();
        foreach (var item in itemsToProcess)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (stopToken.IsCancellationRequested)
            {
                // Stop between items: what is copied stays; the rest stay planned (Pending) in this session.
                stopped = true;
                stopReason = IPhoneImportStopReasons.User;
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
                    destinationFolder,
                    priorImports,
                    cancellationToken)
                .ConfigureAwait(false);
            if (outcome.Status == ImportItemStatus.Failed && DeviceLossReason(outcome.Result.ErrorCode) is { } lost)
            {
                // The iPhone went away or locked (T58): every later item would fail the same way. Stop once; this item
                // wasn't copied (its staging copy is gone), so it stays planned with the rest for after a reconnect.
                await itemRepository.UpdateAsync(item with { Status = ImportItemStatus.Pending, ErrorCode = null, ErrorMessage = null }, cancellationToken)
                    .ConfigureAwait(false);
                stopped = true;
                stopReason = lost;
                await diagnosticWriter.WarningAsync(
                    DiagnosticModules.DeviceImport,
                    lost == IPhoneImportStopReasons.DeviceLocked ? DiagnosticEventCodes.DeviceLocked : DiagnosticEventCodes.IPhoneDeviceDisconnectedDuringTransfer,
                    $"iPhone import stopped after {processed} of {itemsToProcess.Count} item(s): {StopWords(lost)}. The rest were not tried.",
                    operationId: session.Id,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                break;
            }

            itemResults.Add(outcome.Result);
            convertedCopiesCount += outcome.ConvertedCopy ? 1 : 0;
            if (outcome.Result.Status == IPhoneImportItemStatus.NotOnIPhone)
            {
                // T133: deleted on the phone since the scan: not a failure, counted on its own line.
                notOnIPhoneCount++;
                processed++;
                control?.Progress?.Report(new IPhoneImportProgress(itemsToProcess.Count, processed, importedCount, skippedDuplicates, failedCount, item.SourceName, outcome.Result.Status, null));
                continue;
            }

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
                    switch (outcome.Result.Status)
                    {
                        case IPhoneImportItemStatus.Inaccessible:
                            inaccessibleCount++;
                            break;
                        case IPhoneImportItemStatus.Unsupported:
                            unsupportedCount++;
                            break;
                        case IPhoneImportItemStatus.PossiblyInICloud:
                            possiblyICloudCount++;
                            break;
                        case IPhoneImportItemStatus.Interrupted:
                            deviceDisconnectedCount++;
                            break;
                    }

                    if (outcome.Result.ErrorCode is IPhoneImportErrorCodes.AccessDenied
                        or IPhoneImportErrorCodes.DeviceNotTrusted
                        or IPhoneImportErrorCodes.DeviceLocked)
                    {
                        accessDeniedCount++;
                    }

                    errors.Add(new ImportExecutionError(
                        outcome.Item.Id,
                        outcome.Item.SourcePath,
                        outcome.Item.ErrorCode ?? IPhoneImportErrorCodes.Unknown,
                        outcome.Item.ErrorMessage ?? "iPhone import item failed."));
                    break;
            }

            processed++;
            control?.Progress?.Report(new IPhoneImportProgress(
                itemsToProcess.Count,
                processed,
                importedCount,
                skippedDuplicates,
                failedCount,
                item.SourceName,
                outcome.Result.Status,
                outcome.DestinationPath));
        }

        transfers.Dispose();
        var finishedAt = DateTimeOffset.UtcNow;
        session = session with
        {
            Status = stopped ? ImportSessionStatus.Cancelled : ImportSessionStatus.Completed,
            FinishedAtUtc = finishedAt,
            TotalFound = session.TotalFound,
            ImportedCount = importedCount,
            SkippedDuplicates = skippedDuplicates,
            ErrorCount = failedCount
        };
        await sessionRepository.UpdateAsync(session, cancellationToken).ConfigureAwait(false);
        await diagnosticWriter.InfoAsync(
            DiagnosticModules.DeviceImport,
            DiagnosticEventCodes.IPhoneImportCompleted,
            $"iPhone import {(stopped ? $"stopped ({stopReason}) after {processed} of {itemsToProcess.Count} item(s)" : "completed")}. Imported {importedCount}, skipped duplicates {skippedDuplicates}, imported duplicate copies {importedDuplicatesCount}, failed {failedCount}, possibly iCloud/unavailable {possiblyICloudCount}, unsupported {unsupportedCount}.",
            operationId: session.Id,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        await diagnosticWriter.InfoAsync(
            DiagnosticModules.DeviceImport,
            DiagnosticEventCodes.IPhoneImportReportCreated,
            "Local iPhone import report created with recovery guidance for failed items.",
            operationId: session.Id,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (importedCount > 0)
        {
            await TryEnqueueLivePhotoPairingJobAsync(jobRepository, diagnosticWriter, session.Id, finishedAt, cancellationToken)
                .ConfigureAwait(false);
        }

        return new IPhoneImportExecutionResult(
            SessionId: session.Id,
            DeviceDisplayName: session.SourceName,
            TotalItems: itemsToProcess.Count,
            ImportedCount: importedCount,
            SkippedDuplicates: skippedDuplicates,
            ImportedDuplicatesCount: importedDuplicatesCount,
            FailedCount: failedCount,
            InaccessibleCount: inaccessibleCount,
            UnsupportedCount: unsupportedCount,
            SkipExactDuplicates: options.SkipExactDuplicates,
            StartedAtUtc: executionStartedAt,
            FinishedAtUtc: finishedAt,
            ImportedAssetIds: importedAssetIds,
            Errors: errors,
            // Said as it ended: a stop is never "finished" (T55, I4).
            UserMessage: stopped
                ? PearlText.Format(Strings.IPhoneHelper_ImportStopped, importedCount, itemsToProcess.Count - processed)
                : Strings.IPhoneHelper_ImportFinished,
            PossiblyICloudCount: possiblyICloudCount,
            DeviceDisconnectedCount: deviceDisconnectedCount,
            AccessDeniedCount: accessDeniedCount,
            ItemResults: itemResults,
            SummaryMessage: BuildSummaryMessage(importedCount, skippedDuplicates, importedDuplicatesCount, failedCount, possiblyICloudCount, unsupportedCount),
            Stopped: stopped,
            NotStartedCount: itemsToProcess.Count - processed,
            StopReason: stopReason,
            NotOnIPhoneCount: notOnIPhoneCount,
            ConvertedCopiesCount: convertedCopiesCount);
    }

    /// <summary>
    /// Gives the copy the iPhone's own dates instead of the moment it was copied (T58, META). A photo or video without a
    /// capture date in its metadata (a screenshot, a saved image, some movies) is then placed by the date the iPhone
    /// knows, not by "today": the library sorts such files by their file date. The earlier of the two WPD dates is used
    /// (a later "modified" can be when iCloud downloaded it). Returns that date, or null when the iPhone gave none.
    /// </summary>
    private static DateTimeOffset? ApplyDeviceDates(string stagingPath, ImportSessionItem item)
    {
        var created = item.CapturedAtUtc;
        var modified = item.ModifiedAtUtc;
        DateTimeOffset? date = created is { } c && modified is { } m ? (c <= m ? c : m) : created ?? modified;
        if (date is not { } known || known > DateTimeOffset.UtcNow.AddDays(1))
        {
            return null;
        }

        try
        {
            File.SetCreationTimeUtc(stagingPath, (created ?? known).UtcDateTime);
            File.SetLastWriteTimeUtc(stagingPath, known.UtcDateTime);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The catalog still gets the date; the file keeps the copy time.
        }

        return known;
    }

    /// <summary>
    /// The iPhone's saved file now links to the asset it became (T73b). The memory is a convenience: a failure here
    /// changes nothing about the import.
    /// </summary>
    private static async Task RememberImportAsync(LibraryPaths libraryPaths, IPhoneMediaCandidate candidate, ImportSessionItem item, string assetId)
    {
        if (string.IsNullOrWhiteSpace(item.SourceFolder) || IPhoneMemoryKeys.FromScannedDevice(candidate.DeviceId) is not { } deviceKey)
        {
            return;
        }

        try
        {
            await new IPhoneMemoryStore(libraryPaths).MarkImportedAsync(
                    deviceKey,
                    new IPhoneFileFacts(item.SourceFolder, item.SourceName, item.FileSize, item.CapturedAtUtc),
                    assetId,
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException)
        {
        }
    }

    private static string StopWords(string stopReason) => stopReason switch
    {
        IPhoneImportStopReasons.DeviceLocked => "the iPhone locked or stopped trusting this PC",
        IPhoneImportStopReasons.DeviceChanged => "another iPhone than the scanned one is connected",
        _ => "the iPhone disconnected"
    };

    /// <summary>Errors that mean the iPhone itself is gone or locked, not that one item failed.</summary>
    internal static string? DeviceLossReason(string? errorCode) => errorCode switch
    {
        IPhoneImportErrorCodes.DeviceDisconnected or IPhoneImportErrorCodes.TransferInterrupted or IPhoneImportErrorCodes.DeviceNotConnected
            => IPhoneImportStopReasons.DeviceDisconnected,
        IPhoneImportErrorCodes.AccessDenied or IPhoneImportErrorCodes.DeviceLocked or IPhoneImportErrorCodes.DeviceNotTrusted
            => IPhoneImportStopReasons.DeviceLocked,
        IPhoneImportErrorCodes.DeviceChanged => IPhoneImportStopReasons.DeviceChanged,
        _ => null
    };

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
        LibraryFolder? destinationFolder,
        IPhonePriorImports priorImports,
        CancellationToken cancellationToken)
    {
        string? stagingPath = null;
        var convertedCopy = false;
        IPhoneMediaCandidate? candidate = null;
        try
        {
            candidate = ReconstructCandidate(session, item);
            if ((priorImports.Find(item.SourceName, item.FileSize, item.CapturedAtUtc, item.ModifiedAtUtc)
                 ?? priorImports.FindOtherForm(item.SourceName, item.CapturedAtUtc)) is { } priorAssetId)
            {
                // Imported from an iPhone before (same name, size and date as the device reports it): not copied again.
                // An iPhone that converts while copying gives other bytes each time, so SHA-256 alone wouldn't see it.
                var skipped = item with { Status = ImportItemStatus.SkippedDuplicate, AssetId = priorAssetId, ErrorCode = null, ErrorMessage = null };
                await itemRepository.UpdateAsync(skipped, cancellationToken).ConfigureAwait(false);
                await diagnosticWriter.InfoAsync(
                    DiagnosticModules.DeviceImport,
                    DiagnosticEventCodes.IPhoneDuplicateSkipped,
                    "iPhone item skipped: an earlier iPhone import brought it in (same name, size and date). It was not copied again.",
                    operationId: session.Id,
                    assetId: priorAssetId,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                return new ItemOutcome(ImportItemStatus.SkippedDuplicate, skipped, priorAssetId, ImportedDuplicate: false, CreateItemResult(
                    skipped,
                    candidate,
                    IPhoneImportItemStatus.SkippedDuplicate,
                    priorAssetId,
                    sha256: null,
                    errorCode: null,
                    errorMessage: null,
                    wasDuplicate: true,
                    options,
                    stagingCleanedUp: true));
            }
            await diagnosticWriter.InfoAsync(
                DiagnosticModules.DeviceImport,
                DiagnosticEventCodes.IPhoneTransferStarted,
                "iPhone media transfer to staging started.",
                operationId: session.Id,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            var transfer = await transferService.TransferToStagingAsync(libraryPaths, candidate, session.Id, cancellationToken)
                .ConfigureAwait(false);
            stagingPath = transfer.StagingPath;
            if (!transfer.Success)
            {
                var errorCode = NormalizeErrorCode(transfer.ErrorCode ?? IPhoneImportErrorCodes.TransferFailed);
                var errorMessage = transfer.ErrorMessage ?? UserMessageFor(errorCode);
                var stagingCleaned = TryDeleteStagingFile(libraryPaths, stagingPath);
                await MarkFailedAsync(itemRepository, item, errorCode, errorMessage, cancellationToken)
                    .ConfigureAwait(false);
                await WriteFailureDiagnosticAsync(
                    diagnosticWriter,
                    session.Id,
                    errorCode,
                    $"iPhone media transfer failed: {SanitizeMessage(errorMessage)}",
                    cancellationToken).ConfigureAwait(false);
                await WriteRecoveryDiagnosticAsync(diagnosticWriter, session.Id, errorCode, cancellationToken).ConfigureAwait(false);
                var failedItem = item with
                {
                    Status = ImportItemStatus.Failed,
                    ErrorCode = errorCode,
                    ErrorMessage = errorMessage
                };
                return new ItemOutcome(ImportItemStatus.Failed, failedItem, null, ImportedDuplicate: false, CreateItemResult(
                    failedItem,
                    candidate,
                    MapReportStatus(errorCode),
                    assetId: null,
                    sha256: null,
                    errorCode,
                    errorMessage,
                    wasDuplicate: false,
                    options,
                    stagingCleaned));
            }

            await diagnosticWriter.InfoAsync(
                DiagnosticModules.DeviceImport,
                DiagnosticEventCodes.IPhoneTransferCompleted,
                "iPhone media transfer to staging completed.",
                operationId: session.Id,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            try
            {
                if (VerifyStagedFile(transfer))
                {
                    convertedCopy = true;
                    await diagnosticWriter.InfoAsync(
                        DiagnosticModules.DeviceImport,
                        DiagnosticEventCodes.IPhoneTransferCompleted,
                        $"The iPhone delivered {new FileInfo(transfer.StagingPath!).Length} bytes instead of the {transfer.BytesExpected} it reported, and the file is whole: it converted it while copying (Transfer to Mac or PC: Automatic).",
                        operationId: session.Id,
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                }
            }
            catch (IPhoneImportItemFailureException ex)
            {
                var stagingCleaned = TryDeleteStagingFile(libraryPaths, transfer.StagingPath);
                await MarkFailedAsync(itemRepository, item, ex.ErrorCode, ex.Message, cancellationToken).ConfigureAwait(false);
                await WriteFailureDiagnosticAsync(
                    diagnosticWriter,
                    session.Id,
                    ex.ErrorCode,
                    $"iPhone staging verification failed: {SanitizeMessage(ex.Message)}",
                    cancellationToken).ConfigureAwait(false);
                await WriteRecoveryDiagnosticAsync(diagnosticWriter, session.Id, ex.ErrorCode, cancellationToken).ConfigureAwait(false);
                var failedItem = item with
                {
                    Status = ImportItemStatus.Failed,
                    ErrorCode = ex.ErrorCode,
                    ErrorMessage = ex.Message
                };
                return new ItemOutcome(ImportItemStatus.Failed, failedItem, null, ImportedDuplicate: false, CreateItemResult(
                    failedItem,
                    candidate,
                    MapReportStatus(ex.ErrorCode),
                    assetId: null,
                    sha256: null,
                    ex.ErrorCode,
                    ex.Message,
                    wasDuplicate: false,
                    options,
                    stagingCleaned));
            }

            stagingPath = transfer.StagingPath!;
            string sha256;
            try
            {
                sha256 = await fileHashService.ComputeSha256Async(stagingPath, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var errorCode = IPhoneImportErrorCodes.HashCalculationFailed;
                var stagingCleaned = TryDeleteStagingFile(libraryPaths, stagingPath);
                await MarkFailedAsync(itemRepository, item, errorCode, ex.Message, cancellationToken).ConfigureAwait(false);
                await WriteFailureDiagnosticAsync(
                    diagnosticWriter,
                    session.Id,
                    errorCode,
                    $"iPhone staged hash calculation failed: {SanitizeMessage(ex.Message)}",
                    cancellationToken).ConfigureAwait(false);
                await WriteRecoveryDiagnosticAsync(diagnosticWriter, session.Id, errorCode, cancellationToken).ConfigureAwait(false);
                var failedItem = item with
                {
                    Status = ImportItemStatus.Failed,
                    ErrorCode = errorCode,
                    ErrorMessage = ex.Message
                };
                return new ItemOutcome(ImportItemStatus.Failed, failedItem, null, ImportedDuplicate: false, CreateItemResult(
                    failedItem,
                    candidate,
                    IPhoneImportItemStatus.Failed,
                    assetId: null,
                    sha256: null,
                    errorCode,
                    ex.Message,
                    wasDuplicate: false,
                    options,
                    stagingCleaned));
            }

            var existingAssetIds = await hashRepository.FindAssetsByHashAsync(Sha256HashType, sha256, cancellationToken).ConfigureAwait(false);
            var existingAssetId = existingAssetIds.FirstOrDefault();
            var isExactDuplicate = !string.IsNullOrWhiteSpace(existingAssetId);
            if (isExactDuplicate && options.SkipExactDuplicates)
            {
                var stagingCleaned = TryDeleteStagingFile(libraryPaths, stagingPath);
                var duplicateItem = item with
                {
                    Status = ImportItemStatus.SkippedDuplicate,
                    AssetId = existingAssetId,
                    ErrorCode = null,
                    ErrorMessage = null
                };
                await itemRepository.UpdateAsync(duplicateItem, cancellationToken).ConfigureAwait(false);
                await diagnosticWriter.InfoAsync(
                    DiagnosticModules.DeviceImport,
                    DiagnosticEventCodes.IPhoneDuplicateSkipped,
                    "iPhone exact duplicate was skipped after staged SHA-256 hash match.",
                    operationId: session.Id,
                    assetId: existingAssetId,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                return new ItemOutcome(ImportItemStatus.SkippedDuplicate, duplicateItem, existingAssetId, ImportedDuplicate: false, CreateItemResult(
                    duplicateItem,
                    candidate,
                    IPhoneImportItemStatus.SkippedDuplicate,
                    existingAssetId,
                    sha256,
                    errorCode: null,
                    errorMessage: null,
                    wasDuplicate: true,
                    options,
                    stagingCleaned));
            }

            if (isExactDuplicate && !options.SkipExactDuplicates)
            {
                await diagnosticWriter.InfoAsync(
                    DiagnosticModules.DeviceImport,
                    DiagnosticEventCodes.IPhoneDuplicateAllowed,
                    "iPhone exact duplicate hash matched, but this import allows duplicate copies as separate assets.",
                    operationId: session.Id,
                    assetId: existingAssetId,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }

            var assetId = AssetId.New();
            var importedAtUtc = DateTimeOffset.UtcNow;
            if (destinationFolder is null)
            {
                throw new InvalidOperationException("Choose an iPhone import destination folder before importing.");
            }

            var layout = fileLayoutService.PlanOriginalPathInFolder(
                libraryPaths,
                destinationFolder,
                assetId,
                item.SourceName,
                takenAtUtc: null,
                importedAtUtc);
            Directory.CreateDirectory(Path.GetDirectoryName(layout.AbsoluteOriginalsPath)!);
            ImportSourceSafetyGuard.EnsureSafeStagingToDestinationMove(
                libraryPaths,
                stagingPath,
                layout.DestinationRootPath ?? libraryPaths.Originals,
                layout.AbsoluteOriginalsPath);
            var fileSize = new FileInfo(stagingPath).Length;
            var mediaType = mediaTypePolicy.GetMediaType(stagingPath, item.SourceName);
            var deviceDate = ApplyDeviceDates(stagingPath, item);
            var asset = new Asset(
                Id: assetId.Value,
                MediaType: mediaType,
                LibraryPath: layout.RelativeOriginalsPath,
                OriginalFilename: item.SourceName,
                LibraryFilename: layout.LibraryFilename,
                Extension: fileLayoutService.GetSafeExtension(item.SourceName),
                FileSize: fileSize,
                ImportedAtUtc: importedAtUtc,
                ModifiedAtUtc: deviceDate,
                StorageFolderId: layout.StorageFolderId,
                RelativePathWithinFolder: layout.RelativePathWithinFolder);

            // Plan -> move -> single-transaction commit; recoverable after a crash at any point.
            await new ManagedImportFinalizer(libraryPaths).FinalizeAsync(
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

            // T92 (T85 review, 4): the photo is in the library and in the catalog by now; a sidecar that cannot be
            // written (a stale or broken one in its place, a full disk) is noted and never turns the item into Failed.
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
                        SourcePath: SanitizeSourceReference(item.SourcePath),
                        ImportSessionId: session.Id,
                        StorageFolderId: layout.StorageFolderId,
                        RelativePathWithinFolder: layout.RelativePathWithinFolder),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception sidecarError) when (sidecarError is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                await diagnosticWriter.WarningAsync(
                    DiagnosticModules.DeviceImport,
                    DiagnosticEventCodes.ImportFailed,
                    $"Sidecar could not be written: {StorageErrors.Describe(sidecarError)}",
                    operationId: session.Id,
                    assetId: asset.Id,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }

            await RememberImportAsync(libraryPaths, candidate, item, asset.Id).ConfigureAwait(false);
            var importedItem = item with
            {
                Status = ImportItemStatus.Imported,
                AssetId = asset.Id,
                ErrorCode = null,
                ErrorMessage = null
            };
            await diagnosticWriter.InfoAsync(
                DiagnosticModules.DeviceImport,
                DiagnosticEventCodes.IPhoneAssetCreated,
                "iPhone media asset created from verified staged file.",
                operationId: session.Id,
                assetId: asset.Id,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return new ItemOutcome(ImportItemStatus.Imported, importedItem, asset.Id, ImportedDuplicate: isExactDuplicate, CreateItemResult(
                importedItem,
                candidate,
                isExactDuplicate ? IPhoneImportItemStatus.ImportedDuplicate : IPhoneImportItemStatus.Imported,
                asset.Id,
                sha256,
                errorCode: null,
                errorMessage: null,
                wasDuplicate: isExactDuplicate,
                options,
                stagingCleanedUp: true))
            {
                DestinationPath = layout.AbsoluteOriginalsPath,
                ConvertedCopy = convertedCopy
            };
        }
        catch (ImportFinalizationPendingException pending)
        {
            // In the destination, plan kept, item still Pending: startup recovery completes it. Never re-copied.
            var pendingItem = item with { Status = ImportItemStatus.Failed, ErrorCode = "FINALIZATION_PENDING_RECOVERY", ErrorMessage = pending.Message };
            return new ItemOutcome(ImportItemStatus.Failed, pendingItem, null, ImportedDuplicate: false, CreateItemResult(
                pendingItem,
                candidate,
                MapReportStatus(IPhoneImportErrorCodes.CopyFailed),
                assetId: null,
                sha256: null,
                "FINALIZATION_PENDING_RECOVERY",
                pending.Message,
                wasDuplicate: false,
                options,
                stagingCleanedUp: true));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var errorCode = ex is IPhoneImportItemFailureException itemFailure
                ? itemFailure.ErrorCode
                : IPhoneImportErrorCodes.TransferFailed;
            var errorMessage = StorageErrors.IsDiskFull(ex) ? $"{StorageErrors.DiskFullMessage} This file was not imported." : ex.Message;
            var stagingCleaned = false;
            if (!string.IsNullOrWhiteSpace(stagingPath))
            {
                stagingCleaned = TryDeleteStagingFile(libraryPaths, stagingPath);
            }

            var failedItem = item with
            {
                Status = ImportItemStatus.Failed,
                ErrorCode = errorCode,
                ErrorMessage = errorMessage
            };
            try
            {
                await itemRepository.UpdateAsync(failedItem, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception writeError) when (writeError is not OperationCanceledException && StorageErrors.IsDiskFull(writeError))
            {
                // The failure could not be recorded (disk full); the item stays Pending and startup recovery closes it.
                return new ItemOutcome(ImportItemStatus.Failed, failedItem, null, ImportedDuplicate: false, CreateItemResult(
                    failedItem, candidate, MapReportStatus(errorCode), assetId: null, sha256: null, errorCode, errorMessage,
                    wasDuplicate: false, options, stagingCleaned));
            }

            await WriteFailureDiagnosticAsync(
                diagnosticWriter,
                session.Id,
                errorCode,
                $"iPhone import item failed: {SanitizeMessage(errorMessage)}",
                cancellationToken).ConfigureAwait(false);
            await WriteRecoveryDiagnosticAsync(diagnosticWriter, session.Id, errorCode, cancellationToken).ConfigureAwait(false);
            return new ItemOutcome(ImportItemStatus.Failed, failedItem, null, ImportedDuplicate: false, CreateItemResult(
                failedItem,
                candidate,
                MapReportStatus(errorCode),
                assetId: null,
                sha256: null,
                errorCode,
                errorMessage,
                wasDuplicate: false,
                options,
                stagingCleaned));
        }
    }

    internal static IPhoneMediaCandidate ReconstructCandidate(ImportSession session, ImportSessionItem item)
        => new(
            CandidateId: item.Id,
            DeviceId: session.SourcePath ?? session.Id,
            DeviceDisplayName: session.SourceName ?? "iPhone",
            OriginalFilename: item.SourceName,
            Extension: Path.GetExtension(item.SourceName),
            MediaTypeGuess: Enum.TryParse<MediaType>(item.MediaType, out var mediaType) ? mediaType : MediaType.Unknown,
            FastFingerprint: string.Empty,
            PlanningStatus: Enum.TryParse<IPhoneMediaPlanningStatus>(item.PlanningStatus, out var planningStatus)
                ? planningStatus
                : IPhoneMediaPlanningStatus.Unknown,
            AccessStatus: Enum.TryParse<IPhoneMediaAccessStatus>(item.AccessStatus, out var accessStatus)
                ? accessStatus
                : IPhoneMediaAccessStatus.Unknown,
            SourceObjectId: item.SourcePath,
            SourcePath: item.SourcePath,
            ParentPath: item.SourceFolder,
            FileSize: item.FileSize,
            CreatedAtUtc: item.CapturedAtUtc,
            ModifiedAtUtc: item.ModifiedAtUtc);

    private static async Task MarkFailedAsync(
        IImportSessionItemRepository itemRepository,
        ImportSessionItem item,
        string errorCode,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        await itemRepository.UpdateAsync(item with
        {
            Status = ImportItemStatus.Failed,
            ErrorCode = errorCode,
            ErrorMessage = errorMessage
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Checks the staged copy. Returns true when the iPhone delivered another size than it reported and the file is
    /// whole by its own structure (it converted while copying); a copy that ended early fails.
    /// </summary>
    private static bool VerifyStagedFile(IPhoneTransferResult transfer)
    {
        if (string.IsNullOrWhiteSpace(transfer.StagingPath) || !File.Exists(transfer.StagingPath))
        {
            throw new IPhoneImportItemFailureException(
                IPhoneImportErrorCodes.StagingWriteFailed,
                "Staged iPhone transfer file was not created.");
        }

        var info = new FileInfo(transfer.StagingPath);
        if (info.Length == 0)
        {
            throw new IPhoneImportItemFailureException(
                IPhoneImportErrorCodes.StagedFileEmpty,
                "Staged iPhone transfer file is empty.");
        }

        if (transfer.BytesWritten > 0 && info.Length != transfer.BytesWritten)
        {
            throw new IPhoneImportItemFailureException(
                IPhoneImportErrorCodes.HashMismatch,
                "Staged iPhone transfer byte count does not match the written file size.");
        }

        var converted = false;
        if (transfer.BytesExpected is { } expected && info.Length != expected)
        {
            // Transfer to Mac or PC = Automatic: iOS converts while Windows reads, so the size it reported is the
            // original's. A whole file is kept (its SHA-256 is what the library records); one that ended early is not.
            if (!StagedMediaIntegrity.LooksComplete(transfer.StagingPath))
            {
                throw new IPhoneImportItemFailureException(
                    IPhoneImportErrorCodes.StagedFileSizeMismatch,
                    $"The copy from the iPhone ended early ({info.Length:N0} of {expected:N0} bytes), so it wasn't added. Try again; if it keeps happening, set Settings › Photos › Transfer to Mac or PC › Keep Originals on the iPhone.");
            }

            converted = true;
        }

        using var _ = new FileStream(transfer.StagingPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return converted;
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
                "Live Photo pairing job queued after iPhone import.",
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

    private static Job CreateAssetJob(string jobType, string assetId, int priority, DateTimeOffset createdAtUtc)
        => new(
            Id: AssetId.New().Value,
            JobType: jobType,
            Status: JobStatus.Pending,
            CreatedAtUtc: createdAtUtc,
            UpdatedAtUtc: createdAtUtc,
            AssetId: assetId,
            Priority: priority);

    private static string MapTransferDiagnosticCode(string errorCode)
        => NormalizeErrorCode(errorCode) switch
        {
            IPhoneImportErrorCodes.AccessDenied => DiagnosticEventCodes.IPhoneAccessDenied,
            IPhoneImportErrorCodes.DeviceLocked => DiagnosticEventCodes.DeviceLocked,
            IPhoneImportErrorCodes.DeviceNotTrusted => DiagnosticEventCodes.DeviceNotTrusted,
            IPhoneImportErrorCodes.DeviceDisconnected => DiagnosticEventCodes.IPhoneDeviceDisconnectedDuringTransfer,
            IPhoneImportErrorCodes.TransferInterrupted => DiagnosticEventCodes.IPhoneTransferInterrupted,
            IPhoneImportErrorCodes.StagedFileEmpty => DiagnosticEventCodes.IPhoneStagingVerificationFailed,
            IPhoneImportErrorCodes.StagedFileSizeMismatch => DiagnosticEventCodes.IPhoneStagingVerificationFailed,
            IPhoneImportErrorCodes.StagingWriteFailed => DiagnosticEventCodes.IPhoneStagingVerificationFailed,
            IPhoneImportErrorCodes.HashCalculationFailed => DiagnosticEventCodes.HashCalculationFailed,
            IPhoneImportErrorCodes.HashMismatch => DiagnosticEventCodes.HashMismatch,
            IPhoneImportErrorCodes.UnsupportedBackend => DiagnosticEventCodes.IPhoneSourceUnavailable,
            IPhoneImportErrorCodes.UnsupportedCodec => DiagnosticEventCodes.UnsupportedCodec,
            IPhoneImportErrorCodes.UnsupportedFileType => DiagnosticEventCodes.UnsupportedFileType,
            IPhoneImportErrorCodes.SourceUnavailable => DiagnosticEventCodes.IPhoneSourceUnavailable,
            IPhoneImportErrorCodes.FileUnavailable => DiagnosticEventCodes.FileUnavailable,
            IPhoneImportErrorCodes.PossiblyInICloud => DiagnosticEventCodes.PossiblyInICloud,
            IPhoneImportErrorCodes.CopyFailed => DiagnosticEventCodes.CopyFailed,
            _ => DiagnosticEventCodes.IPhoneTransferFailed
        };

    private static bool TryDeleteStagingFile(LibraryPaths paths, string? stagingPath)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(stagingPath) && File.Exists(stagingPath))
            {
                ImportSourceSafetyGuard.EnsureSafeStagingCleanup(paths, stagingPath);
                File.Delete(stagingPath);
            }

            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static async Task WriteFailureDiagnosticAsync(
        IDiagnosticEventWriter diagnosticWriter,
        string sessionId,
        string errorCode,
        string message,
        CancellationToken cancellationToken)
    {
        var severity = IPhoneImportErrorAdvisor.GetSeverity(errorCode);
        var eventCode = MapTransferDiagnosticCode(errorCode);
        if (severity == IPhoneImportErrorSeverity.Error || severity == IPhoneImportErrorSeverity.Fatal)
        {
            await diagnosticWriter.ErrorAsync(
                DiagnosticModules.DeviceImport,
                eventCode,
                message,
                operationId: sessionId,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await diagnosticWriter.WarningAsync(
                DiagnosticModules.DeviceImport,
                eventCode,
                message,
                operationId: sessionId,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        await diagnosticWriter.WarningAsync(
            DiagnosticModules.DeviceImport,
            DiagnosticEventCodes.IPhoneImportItemFailed,
            $"iPhone import item failed with {NormalizeErrorCode(errorCode)}.",
            operationId: sessionId,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteRecoveryDiagnosticAsync(
        IDiagnosticEventWriter diagnosticWriter,
        string sessionId,
        string errorCode,
        CancellationToken cancellationToken)
    {
        foreach (var action in IPhoneImportErrorAdvisor.GetRecoveryActions(errorCode).Take(2))
        {
            await diagnosticWriter.InfoAsync(
                DiagnosticModules.DeviceImport,
                DiagnosticEventCodes.IPhoneImportRecoveryActionSuggested,
                $"Recovery action suggested: {action.Code}.",
                operationId: sessionId,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }

    private static IPhoneImportItemResult CreateItemResult(
        ImportSessionItem item,
        IPhoneMediaCandidate? candidate,
        IPhoneImportItemStatus status,
        string? assetId,
        string? sha256,
        string? errorCode,
        string? errorMessage,
        bool wasDuplicate,
        ImportOptions options,
        bool stagingCleanedUp)
        => new(
            CandidateId: item.Id,
            OriginalFilename: item.SourceName,
            MediaType: mediaTypeFrom(candidate, item.SourceName),
            FileSize: candidate?.FileSize,
            Status: status,
            AssetId: assetId,
            Sha256: sha256,
            ErrorCode: errorCode,
            ErrorMessage: errorMessage,
            RecoveryActions: string.IsNullOrWhiteSpace(errorCode) ? [] : IPhoneImportErrorAdvisor.GetRecoveryActions(errorCode),
            WasDuplicate: wasDuplicate,
            DuplicatePolicy: options.SkipExactDuplicates ? "SkipExactDuplicates" : "AllowExactDuplicates",
            StagingCleanedUp: stagingCleanedUp,
            SourcePathRedacted: SanitizeSourceReference(item.SourcePath));

    private static MediaType mediaTypeFrom(IPhoneMediaCandidate? candidate, string filename)
    {
        if (candidate is not null && candidate.MediaTypeGuess != MediaType.Unknown)
        {
            return candidate.MediaTypeGuess;
        }

        return new SupportedMediaTypePolicy().GetMediaTypeGuess(filename);
    }

    private static IPhoneImportItemStatus MapReportStatus(string errorCode)
        => NormalizeErrorCode(errorCode) switch
        {
            IPhoneImportErrorCodes.DeviceDisconnected => IPhoneImportItemStatus.Interrupted,
            IPhoneImportErrorCodes.TransferInterrupted => IPhoneImportItemStatus.Interrupted,
            IPhoneImportErrorCodes.AccessDenied => IPhoneImportItemStatus.Inaccessible,
            IPhoneImportErrorCodes.DeviceLocked => IPhoneImportItemStatus.Inaccessible,
            IPhoneImportErrorCodes.DeviceNotTrusted => IPhoneImportItemStatus.Inaccessible,
            IPhoneImportErrorCodes.DeviceAccessUnknown => IPhoneImportItemStatus.Inaccessible,
            IPhoneImportErrorCodes.PossiblyInICloud => IPhoneImportItemStatus.PossiblyInICloud,
            IPhoneImportErrorCodes.NotOnIPhone => IPhoneImportItemStatus.NotOnIPhone,
            IPhoneImportErrorCodes.UnsupportedBackend => IPhoneImportItemStatus.Unsupported,
            IPhoneImportErrorCodes.UnsupportedCodec => IPhoneImportItemStatus.Unsupported,
            IPhoneImportErrorCodes.UnsupportedFileType => IPhoneImportItemStatus.Unsupported,
            _ => IPhoneImportItemStatus.Failed
        };

    private static string NormalizeErrorCode(string? errorCode)
        => string.IsNullOrWhiteSpace(errorCode) ? IPhoneImportErrorCodes.Unknown : errorCode;

    private static string UserMessageFor(string errorCode)
        => NormalizeErrorCode(errorCode) switch
        {
            IPhoneImportErrorCodes.DeviceDisconnected => "The iPhone disconnected during import.",
            IPhoneImportErrorCodes.AccessDenied => "Pearl Photos could not access this iPhone item.",
            IPhoneImportErrorCodes.PossiblyInICloud => "This original may not be downloaded locally on the iPhone.",
            IPhoneImportErrorCodes.UnsupportedBackend => "Windows did not expose a readable media stream for this item.",
            IPhoneImportErrorCodes.FileUnavailable => "The iPhone file entry was visible but its content was unavailable.",
            IPhoneImportErrorCodes.FileChangedOnIPhone => IPhoneImportErrorAdvisor.FileChangedOnIPhoneMessage,
            IPhoneImportErrorCodes.NotOnIPhone => IPhoneImportErrorAdvisor.NotOnIPhoneMessage,
            _ => "iPhone import item failed."
        };

    private static string BuildSummaryMessage(
        int imported,
        int skippedDuplicates,
        int importedDuplicateCopies,
        int failed,
        int possiblyICloud,
        int unsupported)
        => $"Imported {imported}, skipped duplicates {skippedDuplicates}, imported duplicate copies {importedDuplicateCopies}, failed {failed}, possibly iCloud/unavailable {possiblyICloud}, unsupported {unsupported}.";

    private static string? SanitizeSourceReference(string? sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return null;
        }

        return Path.IsPathRooted(sourcePath)
            ? Path.GetFileName(sourcePath)
            : sourcePath;
    }

    private static string SanitizeMessage(string? message)
        => string.IsNullOrWhiteSpace(message) ? "Operation failed." : message.Trim();

    private sealed class IPhoneImportItemFailureException : IOException
    {
        public IPhoneImportItemFailureException(string errorCode, string message)
            : base(message)
        {
            ErrorCode = errorCode;
        }

        public string ErrorCode { get; }
    }

    private sealed record ItemOutcome(
        ImportItemStatus Status,
        ImportSessionItem Item,
        string? AssetId,
        bool ImportedDuplicate,
        IPhoneImportItemResult Result)
    {
        /// <summary>Imported items only: the file in the destination folder.</summary>
        public string? DestinationPath { get; init; }

        /// <summary>T133: the iPhone delivered a converted copy (Transfer to Mac or PC: Automatic), not the original.</summary>
        public bool ConvertedCopy { get; init; }
    }
}
