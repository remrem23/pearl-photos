using PearlPhotos.Core;

namespace PearlPhotos.Import;

public interface IWindowsIPhoneMediaEnumerator
{
    Task<WindowsIPhoneMediaEnumerationResult> ListMediaObjectsAsync(
        IPhoneDeviceView device,
        CancellationToken cancellationToken = default);
}

public sealed record WindowsIPhoneMediaObject(
    string ObjectId,
    string Name,
    string? SourcePath = null,
    string? ParentPath = null,
    long? FileSize = null,
    DateTimeOffset? CreatedAtUtc = null,
    DateTimeOffset? ModifiedAtUtc = null,
    int? Width = null,
    int? Height = null,
    long? DurationMs = null,
    bool IsAccessible = true,
    bool IsICloudOnlyPossible = false);

public sealed record WindowsIPhoneMediaEnumerationResult(
    bool IsAvailable,
    IReadOnlyList<WindowsIPhoneMediaObject> Objects,
    string? WarningCode = null,
    string? WarningMessage = null,
    string? RecommendedAction = null,
    string BackendName = "Unknown",
    string ScanStatus = IPhoneMediaScanStatuses.Completed,
    int? TraversalLimit = null,
    int? ObjectsVisited = null,
    int? FoldersVisited = null,
    string TerminationReason = IPhoneScanTerminationReasons.Exhausted,
    int? DepthLimit = null,
    bool DepthLimitReached = false,
    IReadOnlyList<IPhoneTraversalContainerSummary>? ContainerSummaries = null)
{
    public static WindowsIPhoneMediaEnumerationResult Unavailable(
        string warningCode,
        string warningMessage,
        string recommendedAction,
        string backendName = "Unknown")
        => new(
            IsAvailable: false,
            Objects: Array.Empty<WindowsIPhoneMediaObject>(),
            WarningCode: warningCode,
            WarningMessage: warningMessage,
            RecommendedAction: recommendedAction,
            BackendName: backendName,
            ScanStatus: IPhoneMediaScanStatuses.Failed,
            TerminationReason: warningCode switch
            {
                DiagnosticEventCodes.IPhoneWpdAccessDenied => IPhoneScanTerminationReasons.AccessDenied,
                DiagnosticEventCodes.IPhoneWpdDeviceDisconnected => IPhoneScanTerminationReasons.DeviceDisconnected,
                DiagnosticEventCodes.IPhoneWpdUnsupportedBackend => IPhoneScanTerminationReasons.BackendUnavailable,
                DiagnosticEventCodes.IPhoneWpdStorageShownEmpty => IPhoneScanTerminationReasons.StorageShownEmpty,
                _ => IPhoneScanTerminationReasons.EnumerationError
            });

    /// <summary>
    /// The iPhone showed its storage and nothing in it (T72). iOS 18 does that while the iPhone is locked; an iPhone with
    /// no photos looks the same, so the text covers both.
    /// </summary>
    public static WindowsIPhoneMediaEnumerationResult StorageShownEmpty(int objectsVisited, string backendName)
        => Unavailable(
            DiagnosticEventCodes.IPhoneWpdStorageShownEmpty,
            "Pearl can see your iPhone, but no photos or videos on it.",
            "If it's locked, unlock it and keep it unlocked, then scan again. If it has no photos, there's nothing to import.",
            backendName) with { ObjectsVisited = objectsVisited };
}
