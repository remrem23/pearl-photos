using PearlPhotos.Core;

namespace PearlPhotos.Import;

public static class IPhoneImportErrorCodes
{
    public const string None = nameof(None);
    public const string DeviceNotConnected = nameof(DeviceNotConnected);
    public const string DeviceLocked = nameof(DeviceLocked);
    public const string DeviceNotTrusted = nameof(DeviceNotTrusted);
    public const string DeviceAccessUnknown = nameof(DeviceAccessUnknown);
    public const string DeviceDisconnected = nameof(DeviceDisconnected);

    /// <summary>Another iPhone than the one scanned is connected (T58, MULTI-02).</summary>
    public const string DeviceChanged = nameof(DeviceChanged);

    /// <summary>
    /// The scanned file isn't on this iPhone as it was scanned, or Pearl can't tell which file it is now (T75): after a
    /// reconnect the iPhone numbers its files anew. That file is not read; the others go on.
    /// </summary>
    public const string FileChangedOnIPhone = nameof(FileChangedOnIPhone);

    /// <summary>
    /// T133: the scanned file is in no folder of the iPhone on a fresh connection (no file of its name and date): it was
    /// deleted on the phone. It is neither new nor "couldn't copy"; the result says how many such files there were.
    /// </summary>
    public const string NotOnIPhone = nameof(NotOnIPhone);
    public const string SourceUnavailable = nameof(SourceUnavailable);
    public const string FileUnavailable = nameof(FileUnavailable);
    public const string PossiblyInICloud = nameof(PossiblyInICloud);
    public const string AccessDenied = nameof(AccessDenied);
    public const string UnsupportedFileType = nameof(UnsupportedFileType);
    public const string UnsupportedCodec = nameof(UnsupportedCodec);
    public const string UnsupportedBackend = nameof(UnsupportedBackend);
    public const string TransferFailed = nameof(TransferFailed);
    public const string TransferInterrupted = nameof(TransferInterrupted);
    public const string CopyFailed = nameof(CopyFailed);
    public const string StagingWriteFailed = nameof(StagingWriteFailed);
    public const string StagedFileEmpty = nameof(StagedFileEmpty);
    public const string StagedFileSizeMismatch = nameof(StagedFileSizeMismatch);
    public const string HashCalculationFailed = nameof(HashCalculationFailed);
    public const string HashMismatch = nameof(HashMismatch);
    public const string AssetCreateFailed = nameof(AssetCreateFailed);
    public const string SidecarWriteFailed = nameof(SidecarWriteFailed);
    public const string JobEnqueueFailed = nameof(JobEnqueueFailed);
    public const string Unknown = nameof(Unknown);
}

public enum IPhoneImportErrorSeverity
{
    Info,
    Warning,
    Error,
    Fatal
}

public static class IPhoneTransferErrorCodes
{
    public const string SourceUnavailable = IPhoneImportErrorCodes.SourceUnavailable;
    public const string AccessDenied = IPhoneImportErrorCodes.AccessDenied;
    public const string DeviceDisconnected = IPhoneImportErrorCodes.DeviceDisconnected;
    public const string TransferInterrupted = IPhoneImportErrorCodes.TransferInterrupted;
    public const string TransferFailed = IPhoneImportErrorCodes.TransferFailed;
    public const string StagingWriteFailed = IPhoneImportErrorCodes.StagingWriteFailed;
    public const string StagedFileEmpty = IPhoneImportErrorCodes.StagedFileEmpty;
    public const string StagedFileSizeMismatch = IPhoneImportErrorCodes.StagedFileSizeMismatch;
    public const string UnsupportedBackend = IPhoneImportErrorCodes.UnsupportedBackend;
    public const string Unknown = IPhoneImportErrorCodes.Unknown;
}

public static class IPhoneImportRecoveryActionCodes
{
    public const string UnlockIPhone = nameof(UnlockIPhone);
    public const string TrustThisComputer = nameof(TrustThisComputer);
    public const string ReconnectCable = nameof(ReconnectCable);
    public const string KeepOriginalsDownloaded = nameof(KeepOriginalsDownloaded);
    public const string TryAgain = nameof(TryAgain);
    public const string UseFolderFallback = nameof(UseFolderFallback);
    public const string CheckWindowsPhotosAccess = nameof(CheckWindowsPhotosAccess);
    public const string UnsupportedFormat = nameof(UnsupportedFormat);
    public const string ScanAgain = nameof(ScanAgain);
}

public sealed record IPhoneImportRecoveryAction(
    string Code,
    string Title,
    string Message,
    int Priority,
    bool IsUserActionable);

public static class IPhoneImportErrorAdvisor
{
    /// <summary>What a person reads for <see cref="IPhoneImportErrorCodes.FileChangedOnIPhone"/> (T75).</summary>
    public const string FileChangedOnIPhoneMessage = "This file changed on the iPhone or isn't there any more. Scan again to import it.";

    /// <summary>What the log says for <see cref="IPhoneImportErrorCodes.NotOnIPhone"/> (T133).</summary>
    public const string NotOnIPhoneMessage = "This file is in no folder of the iPhone any more: it was deleted on the phone.";

    private static readonly IPhoneImportRecoveryAction UnlockIPhone = new(
        IPhoneImportRecoveryActionCodes.UnlockIPhone,
        "Unlock iPhone",
        "Unlock your iPhone and keep it unlocked during import.",
        Priority: 10,
        IsUserActionable: true);

    private static readonly IPhoneImportRecoveryAction TrustThisComputer = new(
        IPhoneImportRecoveryActionCodes.TrustThisComputer,
        "Trust this computer",
        "Tap Trust This Computer on your iPhone if prompted.",
        Priority: 20,
        IsUserActionable: true);

    private static readonly IPhoneImportRecoveryAction ReconnectCable = new(
        IPhoneImportRecoveryActionCodes.ReconnectCable,
        "Reconnect USB cable",
        "Reconnect the USB cable and try again.",
        Priority: 30,
        IsUserActionable: true);

    private static readonly IPhoneImportRecoveryAction KeepOriginalsDownloaded = new(
        IPhoneImportRecoveryActionCodes.KeepOriginalsDownloaded,
        "Download originals",
        "On iPhone, enable Download and Keep Originals if the original appears unavailable.",
        Priority: 40,
        IsUserActionable: true);

    private static readonly IPhoneImportRecoveryAction TryAgain = new(
        IPhoneImportRecoveryActionCodes.TryAgain,
        "Try again",
        "Try importing this item again.",
        Priority: 90,
        IsUserActionable: true);

    private static readonly IPhoneImportRecoveryAction UseFolderFallback = new(
        IPhoneImportRecoveryActionCodes.UseFolderFallback,
        "Use Folder Import",
        "Export the files to a folder and use Folder Import.",
        Priority: 70,
        IsUserActionable: true);

    private static readonly IPhoneImportRecoveryAction CheckWindowsPhotosAccess = new(
        IPhoneImportRecoveryActionCodes.CheckWindowsPhotosAccess,
        "Check Windows access",
        "Check that Windows can see the iPhone under This PC / Apple iPhone.",
        Priority: 60,
        IsUserActionable: true);

    private static readonly IPhoneImportRecoveryAction UnsupportedFormat = new(
        IPhoneImportRecoveryActionCodes.UnsupportedFormat,
        "Unsupported format",
        "This media type is not supported by the current MVP importer.",
        Priority: 50,
        IsUserActionable: false);

    private static readonly IPhoneImportRecoveryAction ScanAgain = new(
        IPhoneImportRecoveryActionCodes.ScanAgain,
        "Scan again",
        "Scan the iPhone again to see this file as it is now.",
        Priority: 15,
        IsUserActionable: true);

    public static IReadOnlyList<IPhoneImportRecoveryAction> GetRecoveryActions(string? errorCode)
        => (errorCode ?? IPhoneImportErrorCodes.Unknown) switch
        {
            IPhoneImportErrorCodes.DeviceNotConnected => [ReconnectCable, UnlockIPhone, TrustThisComputer],
            IPhoneImportErrorCodes.DeviceLocked => [UnlockIPhone],
            IPhoneImportErrorCodes.DeviceNotTrusted => [TrustThisComputer, UnlockIPhone],
            IPhoneImportErrorCodes.DeviceAccessUnknown => [UnlockIPhone, TrustThisComputer, CheckWindowsPhotosAccess],
            IPhoneImportErrorCodes.DeviceDisconnected => [ReconnectCable, TryAgain],
            IPhoneImportErrorCodes.DeviceChanged => [ReconnectCable, TryAgain],
            IPhoneImportErrorCodes.FileChangedOnIPhone => [ScanAgain],
            IPhoneImportErrorCodes.TransferInterrupted => [ReconnectCable, TryAgain],
            IPhoneImportErrorCodes.AccessDenied => [UnlockIPhone, TrustThisComputer, CheckWindowsPhotosAccess],
            IPhoneImportErrorCodes.FileUnavailable => [TryAgain, KeepOriginalsDownloaded],
            IPhoneImportErrorCodes.SourceUnavailable => [TryAgain, CheckWindowsPhotosAccess],
            IPhoneImportErrorCodes.PossiblyInICloud => [KeepOriginalsDownloaded, TryAgain],
            IPhoneImportErrorCodes.UnsupportedBackend => [CheckWindowsPhotosAccess, UseFolderFallback],
            IPhoneImportErrorCodes.UnsupportedFileType => [UnsupportedFormat],
            IPhoneImportErrorCodes.UnsupportedCodec => [UnsupportedFormat],
            IPhoneImportErrorCodes.StagedFileEmpty => [TryAgain, KeepOriginalsDownloaded],
            IPhoneImportErrorCodes.StagedFileSizeMismatch => [TryAgain, ReconnectCable],
            IPhoneImportErrorCodes.CopyFailed => [TryAgain, ReconnectCable],
            IPhoneImportErrorCodes.TransferFailed => [TryAgain, ReconnectCable],
            IPhoneImportErrorCodes.HashCalculationFailed => [TryAgain],
            IPhoneImportErrorCodes.HashMismatch => [TryAgain],
            IPhoneImportErrorCodes.AssetCreateFailed => [TryAgain],
            IPhoneImportErrorCodes.SidecarWriteFailed => [TryAgain],
            IPhoneImportErrorCodes.JobEnqueueFailed => [TryAgain],
            _ => [TryAgain]
        };

    public static IPhoneImportErrorSeverity GetSeverity(string? errorCode)
        => (errorCode ?? IPhoneImportErrorCodes.Unknown) switch
        {
            IPhoneImportErrorCodes.None => IPhoneImportErrorSeverity.Info,
            IPhoneImportErrorCodes.DeviceNotConnected => IPhoneImportErrorSeverity.Info,
            IPhoneImportErrorCodes.PossiblyInICloud => IPhoneImportErrorSeverity.Warning,
            IPhoneImportErrorCodes.UnsupportedFileType => IPhoneImportErrorSeverity.Warning,
            IPhoneImportErrorCodes.UnsupportedCodec => IPhoneImportErrorSeverity.Warning,
            IPhoneImportErrorCodes.UnsupportedBackend => IPhoneImportErrorSeverity.Warning,
            IPhoneImportErrorCodes.DeviceLocked => IPhoneImportErrorSeverity.Warning,
            IPhoneImportErrorCodes.DeviceNotTrusted => IPhoneImportErrorSeverity.Warning,
            IPhoneImportErrorCodes.DeviceAccessUnknown => IPhoneImportErrorSeverity.Warning,
            _ => IPhoneImportErrorSeverity.Error
        };
}

public sealed record IPhoneTransferResult(
    string CandidateId,
    bool Success,
    string? StagingPath,
    long? BytesExpected,
    long BytesWritten,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? FinishedAtUtc = null,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    string? WarningCode = null,
    string? WarningMessage = null);

public enum IPhoneImportItemStatus
{
    Imported,
    SkippedDuplicate,
    ImportedDuplicate,
    Failed,
    Inaccessible,
    Unsupported,
    PossiblyInICloud,
    Interrupted,

    /// <summary>T133: no longer on the iPhone (deleted on the phone): neither copied nor a failure.</summary>
    NotOnIPhone
}

public sealed record IPhoneImportItemResult(
    string CandidateId,
    string OriginalFilename,
    MediaType MediaType,
    long? FileSize,
    IPhoneImportItemStatus Status,
    string? AssetId = null,
    string? Sha256 = null,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    IReadOnlyList<IPhoneImportRecoveryAction>? RecoveryActions = null,
    bool WasDuplicate = false,
    string? DuplicatePolicy = null,
    bool StagingCleanedUp = false,
    string? SourcePathRedacted = null);

public sealed record IPhoneImportExecutionResult(
    string SessionId,
    int TotalItems,
    int ImportedCount,
    int SkippedDuplicates,
    int ImportedDuplicatesCount,
    int FailedCount,
    int InaccessibleCount,
    int UnsupportedCount,
    bool SkipExactDuplicates,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? FinishedAtUtc,
    IReadOnlyList<string> ImportedAssetIds,
    IReadOnlyList<ImportExecutionError> Errors,
    string? DeviceDisplayName = null,
    IReadOnlyList<string>? Warnings = null,
    string? UserMessage = null,
    int PossiblyICloudCount = 0,
    int DeviceDisconnectedCount = 0,
    int AccessDeniedCount = 0,
    IReadOnlyList<IPhoneImportItemResult>? ItemResults = null,
    string? SummaryMessage = null,
    bool Stopped = false,
    int NotStartedCount = 0,
    string? StopReason = null,
    int NotOnIPhoneCount = 0,
    int ConvertedCopiesCount = 0);

/// <summary>Why an iPhone import stopped before its last item (T58).</summary>
public static class IPhoneImportStopReasons
{
    /// <summary>The person pressed Stop.</summary>
    public const string User = nameof(User);

    /// <summary>The iPhone went away (cable pulled, USB reset, "device not functioning").</summary>
    public const string DeviceDisconnected = nameof(DeviceDisconnected);

    /// <summary>The iPhone locked (or stopped trusting the PC) and refused reads.</summary>
    public const string DeviceLocked = nameof(DeviceLocked);

    /// <summary>Nothing came from the iPhone for minutes (a hung read), so the desktop ended the helper.</summary>
    public const string DeviceNotResponding = nameof(DeviceNotResponding);

    /// <summary>Another iPhone than the one scanned is connected; nothing is read from it.</summary>
    public const string DeviceChanged = nameof(DeviceChanged);
}
