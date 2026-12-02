namespace PearlPhotos.Core;

public enum IPhoneMediaPlanningStatus
{
    New,
    LikelyExisting,
    Unknown,
    Unsupported,
    Inaccessible,
    Error
}

public enum IPhoneMediaAccessStatus
{
    Readable,
    Inaccessible,
    ICloudOnlyPossible,
    Unknown
}

public static class IPhoneImportSelectionPolicy
{
    public static bool IsEligible(string? planningStatus, string? accessStatus)
        => Enum.TryParse<IPhoneMediaPlanningStatus>(planningStatus, out var planning)
           && planning is IPhoneMediaPlanningStatus.New
               or IPhoneMediaPlanningStatus.Unknown
               or IPhoneMediaPlanningStatus.LikelyExisting
           && (!Enum.TryParse<IPhoneMediaAccessStatus>(accessStatus, out var access)
               || access is IPhoneMediaAccessStatus.Readable or IPhoneMediaAccessStatus.Unknown);
}

public static class IPhoneMediaScanStatuses
{
    public const string Completed = nameof(Completed);
    public const string Partial = nameof(Partial);
    public const string TimedOut = nameof(TimedOut);
    public const string Cancelled = nameof(Cancelled);
    public const string Failed = nameof(Failed);
}

public static class IPhoneScanTerminationReasons
{
    public const string Exhausted = nameof(Exhausted);

    /// <summary>
    /// The listing leaves out objects that exist (T73c): numbers in its holes answer. Nothing was read or saved from it; it
    /// lasts for this connection, so the iPhone has to be plugged in again.
    /// </summary>
    public const string ListedPartly = nameof(ListedPartly);
    public const string Cancelled = nameof(Cancelled);
    public const string TimedOut = nameof(TimedOut);
    public const string ExplicitItemLimit = nameof(ExplicitItemLimit);
    public const string DepthLimit = nameof(DepthLimit);
    public const string DeviceDisconnected = nameof(DeviceDisconnected);
    public const string AccessDenied = nameof(AccessDenied);

    /// <summary>
    /// The iPhone showed its storage with nothing in it (T72): how iOS 18 answers while it is locked, and how an iPhone
    /// with no photos looks. Pearl can't tell the two apart.
    /// </summary>
    public const string StorageShownEmpty = nameof(StorageShownEmpty);
    public const string EnumerationError = nameof(EnumerationError);
    public const string HelperCrashed = nameof(HelperCrashed);
    public const string BackendUnavailable = nameof(BackendUnavailable);
    public const string UnknownFailure = nameof(UnknownFailure);
}

public sealed record IPhoneMediaCandidate(
    string CandidateId,
    string DeviceId,
    string DeviceDisplayName,
    string OriginalFilename,
    string Extension,
    MediaType MediaTypeGuess,
    string FastFingerprint,
    IPhoneMediaPlanningStatus PlanningStatus,
    IPhoneMediaAccessStatus AccessStatus,
    string? SourceObjectId = null,
    string? SourcePath = null,
    string? ParentPath = null,
    long? FileSize = null,
    DateTimeOffset? CreatedAtUtc = null,
    DateTimeOffset? ModifiedAtUtc = null,
    int? Width = null,
    int? Height = null,
    long? DurationMs = null,
    string? WarningCode = null,
    string? WarningMessage = null);

public sealed record IPhoneMediaScanWarning(
    string Code,
    string Message,
    string RecommendedAction,
    string? CandidateId = null);

public sealed record IPhoneMediaScanResult(
    string ScanId,
    IPhoneDeviceView? Device,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? FinishedAtUtc,
    IReadOnlyList<IPhoneMediaCandidate> Candidates,
    IReadOnlyList<IPhoneMediaScanWarning> Warnings,
    string UserMessage,
    string? ImportSessionId = null,
    string BackendName = "Unknown",
    string ScanStatus = IPhoneMediaScanStatuses.Completed,
    bool IsFreshScan = true,
    int? TraversalLimit = null,
    int? ObjectsVisited = null,
    int? FoldersVisited = null,
    string TerminationReason = IPhoneScanTerminationReasons.Exhausted,
    int? DepthLimit = null,
    bool DepthLimitReached = false,
    IPhoneScanProvenance? Provenance = null)
{
    public int TotalFound => Candidates.Count;

    public int NewCount => Candidates.Count(candidate => candidate.PlanningStatus == IPhoneMediaPlanningStatus.New);

    public int LikelyExistingCount => Candidates.Count(candidate => candidate.PlanningStatus == IPhoneMediaPlanningStatus.LikelyExisting);

    public int UnknownCount => Candidates.Count(candidate => candidate.PlanningStatus == IPhoneMediaPlanningStatus.Unknown);

    public int UnsupportedCount => Candidates.Count(candidate => candidate.PlanningStatus == IPhoneMediaPlanningStatus.Unsupported);

    public int InaccessibleCount => Candidates.Count(candidate => candidate.PlanningStatus == IPhoneMediaPlanningStatus.Inaccessible);

    public int ErrorCount => Candidates.Count(candidate => candidate.PlanningStatus == IPhoneMediaPlanningStatus.Error);

    public static IPhoneMediaScanResult NoDevice(DateTimeOffset detectedAtUtc)
        => new(
            ScanId: AssetId.New().Value,
            Device: null,
            StartedAtUtc: detectedAtUtc,
            FinishedAtUtc: detectedAtUtc,
            Candidates: Array.Empty<IPhoneMediaCandidate>(),
            Warnings:
            [
                new IPhoneMediaScanWarning(
                    DiagnosticEventCodes.IPhoneNotDetected,
                    IPhoneDeviceStatusMessages.NoDeviceMessage,
                    IPhoneDeviceStatusMessages.NoDeviceAction)
            ],
            UserMessage: IPhoneDeviceStatusMessages.NoDeviceMessage,
            BackendName: "Detection",
            ScanStatus: IPhoneMediaScanStatuses.Failed,
            TerminationReason: IPhoneScanTerminationReasons.BackendUnavailable,
            IsFreshScan: true);
}
