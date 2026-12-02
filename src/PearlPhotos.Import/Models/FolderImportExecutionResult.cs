namespace PearlPhotos.Import;

public sealed record FolderImportExecutionResult(
    string SessionId,
    int TotalItems,
    int ImportedCount,
    int SkippedDuplicates,
    int FailedCount,
    int UnsupportedCount,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset FinishedAtUtc,
    IReadOnlyList<string> ImportedAssetIds,
    IReadOnlyList<ImportExecutionError> Errors,
    int ImportedDuplicatesCount = 0,
    bool SkipExactDuplicates = true,
    bool Stopped = false,
    int NotStartedCount = 0);
