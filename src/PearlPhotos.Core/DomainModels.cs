namespace PearlPhotos.Core;

/// <summary>
/// Supported media types tracked by the local library.
/// </summary>
public enum MediaType
{
    Unknown,
    Photo,
    Video,
    LivePhotoStill,
    LivePhotoMotion,
    Raw,
    Other
}

/// <summary>
/// Source families supported by the documented import pipeline.
/// </summary>
public enum ImportSourceKind
{
    Folder,
    IPhoneUsb
}

public enum ImportSessionStatus
{
    Pending,
    Running,
    Completed,
    Failed,
    Cancelled,
    /// <summary>The app stopped while the session was running; recovery closed it and recounted its items.</summary>
    Interrupted
}

public enum ImportItemStatus
{
    Pending,
    Imported,
    SkippedDuplicate,
    Failed,
    Unsupported
}

public enum ThumbnailStatus
{
    Pending,
    Running,
    Completed,
    Failed,
    Unsupported
}

public enum JobStatus
{
    Pending,
    Running,
    Completed,
    Failed,
    Retrying,
    Cancelled
}

public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error
}

public enum LibraryFolderKind
{
    InternalOriginals,
    UserMedia,
    IPhoneImportDestination
}

/// <summary>
/// A folder that participates in the local library catalog.
/// </summary>
public sealed record LibraryFolder(
    string Id,
    string DisplayName,
    string RootPath,
    LibraryFolderKind Kind,
    bool IsActive,
    bool IsDefaultImportDestination,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    bool IsRecursive = true,
    LibraryFolderAvailability Availability = LibraryFolderAvailability.Unknown,
    DateTimeOffset? LastReconciledAtUtc = null,
    int FileCount = 0,
    string? LastError = null,
    string? ImportSubfolder = null);

/// <summary>
/// Whether a library root could be reached the last time Pearl looked. Unavailable roots keep their
/// catalog records; they are reconciled again when the folder comes back.
/// </summary>
public enum LibraryFolderAvailability
{
    Unknown,
    Available,
    Unavailable
}

/// <summary>
/// Whether an asset's source file was found during the latest reconciliation of its library root.
/// Missing assets are hidden from browsing but never deleted automatically.
/// </summary>
public enum AssetSourceState
{
    Present,
    Missing
}

/// <summary>
/// A photo or video that has been accepted into the local Pearl Photos library.
/// </summary>
public sealed record Asset(
    string Id,
    MediaType MediaType,
    string LibraryPath,
    string OriginalFilename,
    string LibraryFilename,
    string Extension,
    long FileSize,
    DateTimeOffset ImportedAtUtc,
    DateTimeOffset? TakenAtUtc = null,
    DateTimeOffset? ModifiedAtUtc = null,
    int? Width = null,
    int? Height = null,
    long? DurationMs = null,
    bool IsFavorite = false,
    bool IsHidden = false,
    bool IsDeleted = false,
    DateTimeOffset? DeletedPermanentlyAtUtc = null,
    string? StorageFolderId = null,
    string? RelativePathWithinFolder = null,
    string? StorageFolderRootPath = null,
    LibraryFolderKind? StorageFolderKind = null,
    bool IsStorageFolderActive = true);

/// <summary>
/// One user-initiated import operation and its aggregate outcome counts.
/// </summary>
public sealed record ImportSession(
    string Id,
    string SourceType,
    ImportSessionStatus Status,
    DateTimeOffset StartedAtUtc,
    string? SourceName = null,
    string? SourcePath = null,
    DateTimeOffset? FinishedAtUtc = null,
    int TotalFound = 0,
    int ImportedCount = 0,
    int SkippedDuplicates = 0,
    int ErrorCount = 0,
    string? ScanStatus = null,
    string? ScanTerminationReason = null,
    string? ScanBackend = null,
    bool IsActionable = false,
    bool PartialImportAcknowledged = false,
    string? ScanProvenanceJson = null);

/// <summary>
/// One scanned import candidate and its current or final pipeline status.
/// </summary>
public sealed record ImportSessionItem(
    string Id,
    string SessionId,
    string SourceName,
    ImportItemStatus Status,
    string? AssetId = null,
    string? SourcePath = null,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    bool IsSelected = false,
    DateTimeOffset? SelectedAtUtc = null,
    string? PlanningStatus = null,
    string? MediaType = null,
    long? FileSize = null,
    DateTimeOffset? CapturedAtUtc = null,
    DateTimeOffset? ModifiedAtUtc = null,
    string? AccessStatus = null,
    // The iPhone folder it was found in ("Internal Storage/202501__"), to find it again after a reconnect (T75).
    string? SourceFolder = null);

/// <summary>
/// Basic locally extracted media metadata used by the grid and viewer.
/// </summary>
public sealed record MediaMetadata(
    string AssetId,
    string? CameraMake = null,
    string? CameraModel = null,
    string? LensModel = null,
    double? GpsLat = null,
    double? GpsLon = null,
    string? Orientation = null,
    string? Format = null,
    string? MetadataSource = null,
    string? MetadataConfidence = null,
    string? RawJson = null);

/// <summary>
/// A content hash used for exact duplicate detection.
/// </summary>
public sealed record AssetHash(
    string AssetId,
    string HashType,
    string HashValue,
    DateTimeOffset CreatedAtUtc);

/// <summary>
/// Rebuildable thumbnail or still-image cache metadata.
/// </summary>
public sealed record ThumbnailInfo(
    string AssetId,
    ThumbnailStatus SmallStatus,
    ThumbnailStatus MediumStatus,
    ThumbnailStatus LargeStatus,
    DateTimeOffset UpdatedAtUtc,
    string? SmallPath = null,
    string? MediumPath = null,
    string? LargePath = null);

/// <summary>
/// A reversible local trash move for an imported asset.
/// </summary>
public sealed record TrashItem(
    string Id,
    string AssetId,
    DateTimeOffset DeletedAtUtc,
    string? OriginalLocation = null,
    string? Reason = null);

/// <summary>
/// Library metadata stored in the local database.
/// </summary>
public sealed record LibraryInfo(
    string Id,
    LibraryId LibraryId,
    int SchemaVersion,
    DateTimeOffset CreatedAtUtc,
    string? AppVersion = null,
    DateTimeOffset? LastOpenedAtUtc = null)
{
    public static IReadOnlyList<string> RequiredFolders => LibraryPaths.RequiredRelativeFolders;
}

/// <summary>
/// Durable background work item used for media cache and metadata jobs.
/// </summary>
public sealed record Job(
    string Id,
    string JobType,
    JobStatus Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string? AssetId = null,
    int Priority = 0,
    int AttemptCount = 0,
    string? LastError = null);

/// <summary>
/// Local diagnostic event used for storage and future import diagnostics.
/// </summary>
public sealed record DiagnosticEvent(
    string Id,
    DiagnosticSeverity Severity,
    string Module,
    string EventCode,
    string Message,
    DateTimeOffset CreatedAtUtc,
    string? OperationId = null,
    string? AssetId = null);
