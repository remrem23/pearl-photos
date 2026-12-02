namespace PearlPhotos.Core;

public sealed record DiagnosticSummaryView(
    int TotalEvents,
    int InfoCount,
    int WarningCount,
    int ErrorCount,
    int FailedJobsCount,
    int PendingJobsCount,
    int FailedThumbnailCount,
    int MetadataPendingCount,
    DateTimeOffset? LastErrorAtUtc,
    string? LastImportSessionId,
    string DatabasePath,
    string LibraryPath,
    int AssetCount,
    int PendingThumbnailCount = 0);

public sealed record DiagnosticEventView(
    string Id,
    DiagnosticSeverity Severity,
    string Module,
    string EventCode,
    string Message,
    DateTimeOffset CreatedAtUtc,
    string? AssetId = null,
    string? OperationId = null,
    string? Recommendation = null);

public sealed record DiagnosticExportOptions(
    bool IncludeFilePaths = false,
    bool IncludeRecentEvents = true,
    bool IncludeLibraryStats = true,
    bool IncludeJobStats = true,
    bool IncludeRawDetails = false);
