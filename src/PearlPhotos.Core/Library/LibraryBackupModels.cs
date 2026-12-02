namespace PearlPhotos.Core;

/// <summary>
/// Local-only storage paths and high-level counts shown in Settings and diagnostics.
/// </summary>
public sealed record LibraryStorageSummary(
    string LibraryRoot,
    string OriginalsPath,
    string DatabasePath,
    string CachePath,
    string ThumbnailCachePath,
    string SidecarsPath,
    string LogsPath,
    string TrashPath,
    string DatabaseFilePath,
    string ManifestFilePath,
    long DatabaseSizeBytes,
    long? OriginalsSizeBytes,
    long? ThumbnailCacheSizeBytes,
    long? SidecarsSizeBytes,
    int AssetCount,
    int TrashCount,
    int PendingJobsCount,
    int FailedJobsCount,
    // The photo and video files the catalog shows (in library folders and Pearl Originals; not in Trash).
    long MediaFilesSizeBytes = 0);

/// <summary>
/// One manual SQLite database backup created under Database/Backups.
/// </summary>
public sealed record DatabaseBackupInfo(
    string BackupFilePath,
    DateTimeOffset CreatedAtUtc,
    long SizeBytes,
    string SourceDatabasePath,
    int SchemaVersion,
    string? AppVersion,
    string Kind = "Manual");

/// <summary>
/// User-facing backup reminder state. This is local-only and never schedules work.
/// </summary>
public sealed record BackupStatusView(
    DateTimeOffset? LastBackupAtUtc,
    string? LastBackupFilePath,
    int? DaysSinceLastBackup,
    bool BackupRecommended,
    string RecommendationMessage,
    int BackupCount);
