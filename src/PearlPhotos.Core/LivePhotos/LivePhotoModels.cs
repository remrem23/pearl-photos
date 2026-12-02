namespace PearlPhotos.Core;

public enum LivePhotoPairingStatus
{
    Complete,
    IncompleteStillOnly,
    IncompleteMotionOnly,
    Candidate,
    Rejected,
    Unknown
}

public enum LivePhotoPairingMethod
{
    ContentIdentifier,
    FilenameAndTimestamp,
    FilenameOnly,
    TimestampOnly,
    Manual,
    Unknown
}

public sealed record LivePhoto(
    string Id,
    string? StillAssetId,
    string? MotionAssetId,
    string? ContentIdentifier,
    LivePhotoPairingMethod PairingMethod,
    int PairingConfidenceScore,
    LivePhotoPairingStatus Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string? WarningCode = null,
    string? WarningMessage = null);
