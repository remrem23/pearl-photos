namespace PearlPhotos.Core;

/// <summary>
/// Read model for import lists (Import history, the grid's import filter) and reports. <see cref="DestinationPath"/> is
/// the library folder the session's items went into, when they went into one (an iPhone import's chosen folder); null
/// for copies into the library's own Originals and in the plain recent list.
/// </summary>
public sealed record RecentImportView(
    string SessionId,
    string SourceType,
    string? SourceName,
    string? SourcePath,
    ImportSessionStatus Status,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? FinishedAtUtc,
    int TotalFound,
    int ImportedCount,
    int SkippedDuplicates,
    int ErrorCount,
    string? DestinationPath = null);
