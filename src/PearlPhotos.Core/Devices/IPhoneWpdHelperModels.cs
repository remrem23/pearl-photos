namespace PearlPhotos.Core;

public static class IPhoneWpdHelperStatuses
{
    public const string Completed = nameof(Completed);
    public const string Partial = nameof(Partial);
    public const string NoDevice = nameof(NoDevice);
    public const string TimedOut = nameof(TimedOut);
    public const string Cancelled = nameof(Cancelled);
    public const string Crashed = nameof(Crashed);
    public const string Failed = nameof(Failed);
    public const string InvalidJson = nameof(InvalidJson);
    public const string FailedExitCode = nameof(FailedExitCode);
    public const string MediaNotAccessible = nameof(MediaNotAccessible);
}

public sealed record IPhoneWpdHelperDevice(
    string DisplayName,
    string? Manufacturer,
    string? Model,
    string? DeviceIdHash,
    string AccessStatus);

public sealed record IPhoneWpdHelperCandidate(
    string CandidateId,
    string Filename,
    string Extension,
    string MediaType,
    string PlanningStatus,
    long? SizeBytes,
    DateTimeOffset? TakenAtUtc,
    string? ObjectIdHash);

public sealed record IPhoneWpdHelperImportItem(
    string CandidateId,
    string Filename,
    string Status,
    string? ErrorCode,
    string? ErrorMessage);

public sealed record IPhoneWpdHelperImportReport(
    string SessionId,
    int TotalItems,
    int ImportedCount,
    int SkippedDuplicates,
    int ImportedDuplicatesCount,
    int FailedCount,
    int InaccessibleCount,
    int UnsupportedCount,
    int PossiblyICloudCount,
    int DeviceDisconnectedCount,
    int AccessDeniedCount,
    bool SkipExactDuplicates,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<IPhoneWpdHelperImportItem> ItemResults,
    string? UserMessage,
    bool Stopped = false,
    int NotStartedCount = 0,
    string? StopReason = null);

public sealed record IPhoneWpdHelperResult(
    bool Ok,
    string Backend,
    string Status,
    long ElapsedMs,
    int DeviceCount,
    IReadOnlyList<IPhoneWpdHelperDevice> Devices,
    int CandidateCount,
    IReadOnlyList<IPhoneWpdHelperCandidate> Candidates,
    IReadOnlyList<string> Warnings,
    string? ErrorCode,
    string? ErrorMessage,
    string? DiagnosticLogPath,
    string? ImportSessionId = null,
    int NewCount = 0,
    int LikelyExistingCount = 0,
    int UnknownCount = 0,
    int UnsupportedCount = 0,
    int InaccessibleCount = 0,
    int ErrorCount = 0,
    int? ObjectCount = null,
    int? MediaObjectCount = null,
    int? DcimObjectCount = null,
    IPhoneWpdHelperImportReport? ImportReport = null,
    int? FolderCount = null,
    int? TraversalLimit = null,
    bool IsFreshScan = true,
    string TerminationReason = IPhoneScanTerminationReasons.UnknownFailure,
    int? DepthLimit = null,
    bool DepthLimitReached = false,
    IPhoneScanProvenance? Provenance = null)
{
    public static IPhoneWpdHelperResult NoDevice(long elapsedMs, string? diagnosticLogPath = null)
        => new(
            Ok: true,
            Backend: "WPD",
            Status: IPhoneWpdHelperStatuses.NoDevice,
            ElapsedMs: elapsedMs,
            DeviceCount: 0,
            Devices: [],
            CandidateCount: 0,
            Candidates: [],
            Warnings: [IPhoneDeviceStatusMessages.NoDeviceAction],
            ErrorCode: null,
            ErrorMessage: IPhoneDeviceStatusMessages.NoDeviceMessage,
            DiagnosticLogPath: diagnosticLogPath,
            TerminationReason: IPhoneScanTerminationReasons.BackendUnavailable);
}
