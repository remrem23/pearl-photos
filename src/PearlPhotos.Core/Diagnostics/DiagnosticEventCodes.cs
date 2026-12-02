namespace PearlPhotos.Core;

/// <summary>
/// Stable local diagnostic modules used by CLI, Desktop, tests, and exported reports.
/// </summary>
public static class DiagnosticModules
{
    public const string Import = "Import";
    public const string Thumbnail = "Thumbnail";
    public const string Metadata = "Metadata";
    public const string Jobs = "Jobs";
    public const string Trash = "Trash";
    public const string Library = "Library";
    public const string Storage = "Storage";
    public const string DeviceImport = "DeviceImport";
    public const string Viewer = "Viewer";
    public const string Performance = "Performance";
}

/// <summary>
/// User-facing diagnostic event codes for current MVP systems and documented future device checks.
/// </summary>
public static class DiagnosticEventCodes
{
    public const string ImportStarted = nameof(ImportStarted);
    public const string ImportCompleted = nameof(ImportCompleted);
    public const string ImportFailed = nameof(ImportFailed);
    public const string FileSkippedDuplicate = nameof(FileSkippedDuplicate);
    public const string ImportDuplicateSkipped = nameof(ImportDuplicateSkipped);
    public const string ImportDuplicateAllowed = nameof(ImportDuplicateAllowed);
    public const string ImportDuplicatePolicyUsed = nameof(ImportDuplicatePolicyUsed);
    public const string ImportDuplicateHashMatched = nameof(ImportDuplicateHashMatched);
    public const string FileCopyFailed = nameof(FileCopyFailed);
    public const string StagingVerificationFailed = nameof(StagingVerificationFailed);
    public const string HashCalculationFailed = nameof(HashCalculationFailed);
    public const string AssetCreateFailed = nameof(AssetCreateFailed);
    public const string SidecarWriteFailed = nameof(SidecarWriteFailed);
    public const string UnsupportedFileType = nameof(UnsupportedFileType);
    public const string SourceFileMutationBlocked = nameof(SourceFileMutationBlocked);
    public const string SourceFileMutationDetected = nameof(SourceFileMutationDetected);
    public const string ImportSourcePreservationViolation = nameof(ImportSourcePreservationViolation);
    public const string StagingCleanupBlockedUnsafePath = nameof(StagingCleanupBlockedUnsafePath);

    public const string ThumbnailJobQueued = nameof(ThumbnailJobQueued);
    public const string ThumbnailGenerated = nameof(ThumbnailGenerated);
    public const string ThumbnailFailed = nameof(ThumbnailFailed);
    public const string ThumbnailUnsupported = nameof(ThumbnailUnsupported);
    public const string ThumbnailSourceMissing = nameof(ThumbnailSourceMissing);

    public const string MetadataJobQueued = nameof(MetadataJobQueued);
    public const string MetadataExtracted = nameof(MetadataExtracted);
    public const string MetadataExtractionFailed = nameof(MetadataExtractionFailed);
    public const string ExifToolNotFound = nameof(ExifToolNotFound);
    public const string ExifToolTimedOut = nameof(ExifToolTimedOut);
    public const string ExifToolFailed = nameof(ExifToolFailed);
    public const string MetadataUnsupported = nameof(MetadataUnsupported);

    public const string JobQueued = nameof(JobQueued);
    public const string JobCompleted = nameof(JobCompleted);
    public const string JobFailed = nameof(JobFailed);
    public const string JobRetrying = nameof(JobRetrying);
    public const string JobNoHandler = nameof(JobNoHandler);
    public const string FailedJobsRetried = nameof(FailedJobsRetried);

    public const string AssetMovedToTrash = nameof(AssetMovedToTrash);
    public const string DuplicateCopyRemoved = nameof(DuplicateCopyRemoved);
    public const string DuplicateCopyMovedToWindowsRecycleBin = nameof(DuplicateCopyMovedToWindowsRecycleBin);
    /// <summary>T198: records of copies Duplicates had recycled, shown as missing before, marked as removed by the person.</summary>
    public const string RemovedCopiesNotMissing = nameof(RemovedCopiesNotMissing);
    public const string DuplicateGroupKept = nameof(DuplicateGroupKept);
    public const string DuplicateActionRefused = nameof(DuplicateActionRefused);
    public const string DuplicateRecycleBinIncident = nameof(DuplicateRecycleBinIncident);
    public const string AssetRestoredFromTrash = nameof(AssetRestoredFromTrash);
    public const string PermanentDeleteCompleted = nameof(PermanentDeleteCompleted);
    public const string PermanentDeleteRefused = nameof(PermanentDeleteRefused);
    public const string PermanentDeletePathBlocked = nameof(PermanentDeletePathBlocked);
    public const string PermanentDeleteFailed = nameof(PermanentDeleteFailed);

    public const string LibraryCreated = nameof(LibraryCreated);
    public const string LibraryOpened = nameof(LibraryOpened);
    public const string LibraryValidationFailed = nameof(LibraryValidationFailed);
    public const string DatabaseInitialized = nameof(DatabaseInitialized);
    public const string DatabaseValidationFailed = nameof(DatabaseValidationFailed);
    public const string ManifestValidationFailed = nameof(ManifestValidationFailed);
    public const string DatabaseBackupCreated = nameof(DatabaseBackupCreated);
    public const string DatabaseBackupFailed = nameof(DatabaseBackupFailed);
    public const string CatalogAutomaticBackupFailed = nameof(CatalogAutomaticBackupFailed);
    public const string MissingItemsRemoved = nameof(MissingItemsRemoved);
    public const string LibraryFolderRecordsRemoved = nameof(LibraryFolderRecordsRemoved);
    public const string RemovedFolderLeftoversRemoved = nameof(RemovedFolderLeftoversRemoved);
    public const string ManifestExported = nameof(ManifestExported);
    public const string ManifestRefreshFailed = nameof(ManifestRefreshFailed);
    public const string LibraryHealthCheckCompleted = nameof(LibraryHealthCheckCompleted);
    public const string LibraryHealthCheckFailed = nameof(LibraryHealthCheckFailed);
    public const string LibraryHealthWarning = nameof(LibraryHealthWarning);
    public const string BackupRecommended = nameof(BackupRecommended);
    public const string OnboardingStarted = nameof(OnboardingStarted);
    public const string OnboardingCompleted = nameof(OnboardingCompleted);
    public const string LibrarySelected = nameof(LibrarySelected);
    public const string LibraryOpenFailed = nameof(LibraryOpenFailed);
    public const string SettingsSaved = nameof(SettingsSaved);
    public const string SettingsLoadFailed = nameof(SettingsLoadFailed);
    public const string PrivacyDefaultsApplied = nameof(PrivacyDefaultsApplied);
    public const string LibraryLockAcquired = nameof(LibraryLockAcquired);
    public const string LibraryLockFailed = nameof(LibraryLockFailed);
    public const string LibraryLockReleased = nameof(LibraryLockReleased);
    public const string PreviousSessionEndedAbnormally = nameof(PreviousSessionEndedAbnormally);
    public const string StartupRecoveryCompleted = nameof(StartupRecoveryCompleted);
    public const string CatalogRecovered = nameof(CatalogRecovered);
    public const string CatalogRecoveryFailed = nameof(CatalogRecoveryFailed);
    public const string LibraryHealthChecked = nameof(LibraryHealthChecked);
    public const string SafeRepairApplied = nameof(SafeRepairApplied);
    public const string MigrationStarted = nameof(MigrationStarted);
    public const string MigrationCompleted = nameof(MigrationCompleted);
    public const string MigrationFailed = nameof(MigrationFailed);
    public const string MigrationSkippedAlreadyApplied = nameof(MigrationSkippedAlreadyApplied);
    public const string MigrationBackupCreated = nameof(MigrationBackupCreated);
    public const string MigrationBackupFailed = nameof(MigrationBackupFailed);
    public const string MigrationRollbackSucceeded = nameof(MigrationRollbackSucceeded);
    public const string MigrationRollbackNotNeeded = nameof(MigrationRollbackNotNeeded);
    public const string DatabaseBusyRetry = nameof(DatabaseBusyRetry);
    public const string DatabaseBusyFailed = nameof(DatabaseBusyFailed);

    public const string IPhoneDetectionStarted = nameof(IPhoneDetectionStarted);
    public const string IPhoneDetected = nameof(IPhoneDetected);
    public const string IPhoneNotDetected = nameof(IPhoneNotDetected);
    public const string IPhoneAccessUnknown = nameof(IPhoneAccessUnknown);
    public const string IPhoneLocked = nameof(IPhoneLocked);
    public const string IPhoneNotTrusted = nameof(IPhoneNotTrusted);
    public const string IPhoneAccessible = nameof(IPhoneAccessible);
    public const string IPhoneDetectionFailed = nameof(IPhoneDetectionFailed);
    public const string IPhoneMediaScanStarted = nameof(IPhoneMediaScanStarted);
    public const string IPhoneMediaScanCompleted = nameof(IPhoneMediaScanCompleted);
    public const string IPhoneMediaScanFailed = nameof(IPhoneMediaScanFailed);
    public const string IPhoneMediaAccessUnavailable = nameof(IPhoneMediaAccessUnavailable);
    public const string IPhoneMediaCandidateFound = nameof(IPhoneMediaCandidateFound);
    public const string IPhoneMediaUnsupported = nameof(IPhoneMediaUnsupported);
    public const string IPhoneMediaLikelyExisting = nameof(IPhoneMediaLikelyExisting);
    public const string IPhoneMediaUnknown = nameof(IPhoneMediaUnknown);
    public const string IPhoneMediaPlanningCompleted = nameof(IPhoneMediaPlanningCompleted);
    public const string IPhoneWpdEnumerationStarted = nameof(IPhoneWpdEnumerationStarted);
    public const string IPhoneWpdEnumerationCompleted = nameof(IPhoneWpdEnumerationCompleted);
    public const string IPhoneWpdEnumerationPartial = nameof(IPhoneWpdEnumerationPartial);
    public const string IPhoneWpdEnumerationFailed = nameof(IPhoneWpdEnumerationFailed);
    public const string IPhoneWpdAccessDenied = nameof(IPhoneWpdAccessDenied);
    public const string IPhoneWpdDeviceDisconnected = nameof(IPhoneWpdDeviceDisconnected);
    public const string IPhoneWpdNoMediaFound = nameof(IPhoneWpdNoMediaFound);
    public const string IPhoneWpdStorageShownEmpty = nameof(IPhoneWpdStorageShownEmpty);
    public const string IPhoneWpdUnsupportedBackend = nameof(IPhoneWpdUnsupportedBackend);
    public const string IPhoneWpdCandidateMapped = nameof(IPhoneWpdCandidateMapped);
    public const string IPhoneWpdHelperCrashed = nameof(IPhoneWpdHelperCrashed);
    public const string IPhoneWpdHelperTimedOut = nameof(IPhoneWpdHelperTimedOut);
    public const string IPhoneImportStarted = nameof(IPhoneImportStarted);
    public const string IPhoneImportCompleted = nameof(IPhoneImportCompleted);
    public const string IPhoneImportFailed = nameof(IPhoneImportFailed);
    public const string IPhoneTransferStarted = nameof(IPhoneTransferStarted);
    public const string IPhoneTransferCompleted = nameof(IPhoneTransferCompleted);
    public const string IPhoneTransferFailed = nameof(IPhoneTransferFailed);
    public const string IPhoneTransferInterrupted = nameof(IPhoneTransferInterrupted);
    public const string IPhoneStagingVerificationFailed = nameof(IPhoneStagingVerificationFailed);
    public const string IPhoneDuplicateSkipped = nameof(IPhoneDuplicateSkipped);
    public const string IPhoneDuplicateAllowed = nameof(IPhoneDuplicateAllowed);
    public const string IPhoneAssetCreated = nameof(IPhoneAssetCreated);
    public const string IPhoneSourceUnavailable = nameof(IPhoneSourceUnavailable);
    public const string IPhoneAccessDenied = nameof(IPhoneAccessDenied);
    public const string IPhoneDeviceDisconnectedDuringTransfer = nameof(IPhoneDeviceDisconnectedDuringTransfer);

    public const string DeviceLocked = nameof(DeviceLocked);
    public const string DeviceNotTrusted = nameof(DeviceNotTrusted);
    public const string DeviceDisconnected = nameof(DeviceDisconnected);
    public const string FileUnavailable = nameof(FileUnavailable);
    public const string PossiblyInICloud = nameof(PossiblyInICloud);
    public const string CopyFailed = nameof(CopyFailed);
    public const string HashMismatch = nameof(HashMismatch);
    public const string UnsupportedCodec = nameof(UnsupportedCodec);
    public const string IPhoneImportItemFailed = nameof(IPhoneImportItemFailed);
    public const string IPhoneImportReportCreated = nameof(IPhoneImportReportCreated);
    public const string IPhoneImportRecoveryActionSuggested = nameof(IPhoneImportRecoveryActionSuggested);

    public const string LivePhotoPairingStarted = nameof(LivePhotoPairingStarted);
    public const string LivePhotoPairingCompleted = nameof(LivePhotoPairingCompleted);
    public const string LivePhotoPairCreated = nameof(LivePhotoPairCreated);
    public const string LivePhotoPairCandidateRejected = nameof(LivePhotoPairCandidateRejected);
    public const string LivePhotoPairConflict = nameof(LivePhotoPairConflict);
    public const string LivePhotoIncomplete = nameof(LivePhotoIncomplete);
    public const string LivePhotoPairingFailed = nameof(LivePhotoPairingFailed);

    public const string ViewerOpened = nameof(ViewerOpened);
    public const string ViewerOriginalMissing = nameof(ViewerOriginalMissing);
    public const string ViewerDecodeFailed = nameof(ViewerDecodeFailed);
    public const string ViewerUnsupportedCodec = nameof(ViewerUnsupportedCodec);
    public const string ViewerVideoPlaybackFailed = nameof(ViewerVideoPlaybackFailed);
    public const string ViewerLivePhotoMotionUnavailable = nameof(ViewerLivePhotoMotionUnavailable);

    public const string CatalogQueryFailed = nameof(CatalogQueryFailed);
    public const string FavoriteChanged = nameof(FavoriteChanged);
    public const string DesktopUnhandledException = nameof(DesktopUnhandledException);
    public const string DesktopDispatcherUnhandledException = nameof(DesktopDispatcherUnhandledException);
    public const string DesktopUnobservedTaskException = nameof(DesktopUnobservedTaskException);

    public const string PerformanceSlowOperation = nameof(PerformanceSlowOperation);
    public const string PerformanceBudgetWarning = nameof(PerformanceBudgetWarning);
    public const string CatalogQuerySlow = nameof(CatalogQuerySlow);
    public const string SearchQuerySlow = nameof(SearchQuerySlow);
    public const string ThumbnailJobSlow = nameof(ThumbnailJobSlow);
    public const string ImportScanSlow = nameof(ImportScanSlow);
    public const string ViewerOpenSlow = nameof(ViewerOpenSlow);
}

public static class DiagnosticRecommendations
{
    public static string? GetRecommendation(string eventCode)
        => eventCode switch
        {
            DiagnosticEventCodes.ExifToolNotFound =>
                "Pearl uses its built-in local EXIF reader when ExifTool is absent. Configure PEARL_EXIFTOOL_PATH for additional uncommon metadata fields.",
            DiagnosticEventCodes.ThumbnailSourceMissing =>
                "The original file is missing. Restore the file or remove the asset from the library.",
            DiagnosticEventCodes.FileSkippedDuplicate =>
                "This file already exists in the library and was safely skipped.",
            DiagnosticEventCodes.ImportDuplicateSkipped =>
                "This exact duplicate was skipped because the import option was enabled.",
            DiagnosticEventCodes.ImportDuplicateAllowed =>
                "The user chose to allow exact duplicates for this import, so the duplicate copy was preserved as a separate asset.",
            DiagnosticEventCodes.ImportDuplicatePolicyUsed =>
                "Review the import report to confirm whether exact duplicates were skipped or imported as separate assets.",
            DiagnosticEventCodes.ImportDuplicateHashMatched =>
                "Exact duplicate matching uses staged SHA-256 only; similar-looking files are not treated as duplicates.",
            DiagnosticEventCodes.PermanentDeleteRefused =>
                "Permanent delete requires explicit confirmation.",
            DiagnosticEventCodes.UnsupportedFileType =>
                "This file type is not supported by the current MVP importer.",
            DiagnosticEventCodes.SourceFileMutationBlocked =>
                "Pearl Photos blocked an unsafe import cleanup path. Source files must remain unchanged.",
            DiagnosticEventCodes.SourceFileMutationDetected =>
                "Review the source folder and library copies. Source files should never be modified by import.",
            DiagnosticEventCodes.ImportSourcePreservationViolation =>
                "Choose a source folder outside the current Pearl Photos library. Import must copy from source to staging only.",
            DiagnosticEventCodes.StagingCleanupBlockedUnsafePath =>
                "Pearl Photos refused to delete a staging path that was not safely inside the library Staging folder.",
            DiagnosticEventCodes.PermanentDeletePathBlocked =>
                "Pearl Photos refused to delete a file path outside the managed library.",
            DiagnosticEventCodes.BackupRecommended =>
                "Create a fresh local database backup before relying on this library.",
            DiagnosticEventCodes.LibraryHealthWarning =>
                "Review the Library Health result in Settings before making more changes.",
            DiagnosticEventCodes.IPhoneNotDetected =>
                "Connect your iPhone via USB, unlock it, and tap Trust This Computer if prompted.",
            DiagnosticEventCodes.IPhoneAccessUnknown =>
                "Unlock the iPhone and keep it connected. Media access will be verified during a later scan step.",
            DiagnosticEventCodes.IPhoneLocked =>
                "Unlock the iPhone to allow local photo access.",
            DiagnosticEventCodes.IPhoneNotTrusted =>
                "Unlock the iPhone and tap Trust This Computer.",
            DiagnosticEventCodes.IPhoneDetectionFailed =>
                "Refresh device detection. If the problem persists, open Diagnostics for the local error.",
            DiagnosticEventCodes.IPhoneMediaAccessUnavailable =>
                "Unlock the iPhone, tap Trust This Computer if prompted, and try the read-only scan again.",
            DiagnosticEventCodes.IPhoneMediaUnsupported =>
                "This iPhone file type is not supported by the current MVP importer.",
            DiagnosticEventCodes.IPhoneMediaLikelyExisting =>
                "This is a planning hint only. Exact duplicate checking happens after staged SHA-256 during import.",
            DiagnosticEventCodes.IPhoneMediaUnknown =>
                "Review this item during import planning. It may still be safe to import later.",
            DiagnosticEventCodes.IPhoneWpdAccessDenied =>
                "Unlock the iPhone, tap Trust This Computer if prompted, and retry the scan.",
            DiagnosticEventCodes.IPhoneWpdDeviceDisconnected =>
                "Reconnect the iPhone, keep it unlocked, and retry the read-only scan.",
            DiagnosticEventCodes.IPhoneWpdNoMediaFound =>
                "Confirm the iPhone exposes DCIM media to Windows, then retry the scan.",
            DiagnosticEventCodes.IPhoneWpdStorageShownEmpty =>
                "Unlock the iPhone and keep it unlocked, then scan again. An iPhone with no photos looks the same.",
            DiagnosticEventCodes.IPhoneWpdEnumerationPartial =>
                "The scan stopped before exhausting reachable iPhone objects. Retry with a longer timeout and no explicit object limit.",
            DiagnosticEventCodes.IPhoneWpdUnsupportedBackend =>
                "Windows did not expose iPhone media through the current local backend.",
            DiagnosticEventCodes.IPhoneWpdHelperCrashed =>
                "The isolated iPhone helper process crashed. No Desktop process state or source iPhone media was modified.",
            DiagnosticEventCodes.IPhoneWpdHelperTimedOut =>
                "The isolated iPhone helper process timed out and was stopped. Retry after unlocking/trusting the iPhone.",
            DiagnosticEventCodes.IPhoneWpdEnumerationFailed =>
                "Retry the scan. If it fails again, open Diagnostics for the local error.",
            DiagnosticEventCodes.IPhoneTransferFailed =>
                "Keep the iPhone connected and unlocked, then try the import again.",
            DiagnosticEventCodes.IPhoneTransferInterrupted =>
                "The staged copy was interrupted. Reconnect the iPhone and retry.",
            DiagnosticEventCodes.IPhoneStagingVerificationFailed =>
                "Pearl Photos refused to import an unverified staged iPhone file.",
            DiagnosticEventCodes.IPhoneDuplicateSkipped =>
                "The iPhone item matched an existing staged SHA-256 and was skipped because duplicate skipping is enabled.",
            DiagnosticEventCodes.IPhoneDuplicateAllowed =>
                "The user allowed exact duplicates, so the iPhone item was imported as a separate asset.",
            DiagnosticEventCodes.IPhoneSourceUnavailable =>
                "Windows did not expose a readable iPhone media stream. Unlock/trust the device and retry.",
            DiagnosticEventCodes.IPhoneAccessDenied =>
                "Unlock the iPhone, tap Trust This Computer if prompted, and retry import.",
            DiagnosticEventCodes.IPhoneDeviceDisconnectedDuringTransfer =>
                "Reconnect the iPhone and retry the import. No source media was modified.",
            DiagnosticEventCodes.FileUnavailable =>
                "The iPhone entry was visible, but the file content was not readable. Unlock the iPhone and retry; if the original is only in iCloud, download it on the iPhone first.",
            DiagnosticEventCodes.PossiblyInICloud =>
                "The original may be stored only in iCloud. Enable Download and Keep Originals on iPhone.",
            DiagnosticEventCodes.CopyFailed =>
                "Pearl Photos could not copy the iPhone item to local staging. Reconnect the iPhone and retry.",
            DiagnosticEventCodes.HashMismatch =>
                "Pearl Photos refused to import a file whose verification did not match expectations.",
            DiagnosticEventCodes.UnsupportedCodec =>
                "This codec is not supported by the current MVP importer.",
            DiagnosticEventCodes.IPhoneImportItemFailed =>
                "Review the iPhone import report for the specific recovery action.",
            DiagnosticEventCodes.IPhoneImportReportCreated =>
                "The local iPhone import report summarizes imported, skipped, unavailable, and failed items.",
            DiagnosticEventCodes.IPhoneImportRecoveryActionSuggested =>
                "Follow the suggested recovery action, then retry the import.",
            DiagnosticEventCodes.LivePhotoPairingCompleted =>
                "Review the Library grid for LIVE badges and the Info Panel for paired still/motion resources.",
            DiagnosticEventCodes.LivePhotoPairConflict =>
                "Ambiguous Live Photo candidates were preserved as separate assets instead of being merged.",
            DiagnosticEventCodes.LivePhotoIncomplete =>
                "A possible Live Photo resource was preserved, but a safe complete pair was not available.",
            DiagnosticEventCodes.ViewerOriginalMissing =>
                "Run Library Health Check or restore the missing original before opening this item.",
            DiagnosticEventCodes.ViewerDecodeFailed =>
                "The original could not be decoded by the basic viewer. Try regenerating thumbnails or opening it in an external viewer.",
            DiagnosticEventCodes.ViewerUnsupportedCodec =>
                "This format is preserved in the library, but the basic viewer cannot play it with built-in Windows codecs.",
            DiagnosticEventCodes.ViewerVideoPlaybackFailed =>
                "Playback failed through the built-in Windows media stack. The original was not modified.",
            DiagnosticEventCodes.ViewerLivePhotoMotionUnavailable =>
                "The Live Photo still is preserved. Motion playback can be retried when the paired motion resource is available.",
            DiagnosticEventCodes.CatalogQueryFailed =>
                "Review the selected local filters. Search is filename and stored metadata only.",
            DiagnosticEventCodes.FavoriteChanged =>
                "Favorite state is local to this library and can be changed again at any time.",
            DiagnosticEventCodes.DesktopUnhandledException or
            DiagnosticEventCodes.DesktopDispatcherUnhandledException or
            DiagnosticEventCodes.DesktopUnobservedTaskException =>
                "Review the local Desktop crash log and export diagnostics before retrying the same action.",
            DiagnosticEventCodes.LibraryLockFailed =>
                "Close the other Pearl Photos process or try again when the current library operation finishes.",
            DiagnosticEventCodes.MigrationFailed =>
                "Do not delete the database. Review the local backup path and diagnostics before retrying.",
            DiagnosticEventCodes.MigrationBackupFailed =>
                "Pearl Photos stopped the schema upgrade because it could not create a safety backup.",
            DiagnosticEventCodes.DatabaseBusyFailed =>
                "Another local process is using the database. Close it or retry after a short wait.",
            DiagnosticEventCodes.FailedJobsRetried =>
                "Retryable failed jobs were returned to the local pending queue.",
            DiagnosticEventCodes.PerformanceSlowOperation or
            DiagnosticEventCodes.PerformanceBudgetWarning or
            DiagnosticEventCodes.CatalogQuerySlow or
            DiagnosticEventCodes.SearchQuerySlow or
            DiagnosticEventCodes.ThumbnailJobSlow or
            DiagnosticEventCodes.ImportScanSlow or
            DiagnosticEventCodes.ViewerOpenSlow =>
                "Review the local performance summary and keep catalog/grid operations bounded.",
            _ => null
        };
}
