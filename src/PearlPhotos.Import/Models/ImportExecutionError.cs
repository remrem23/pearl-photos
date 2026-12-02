namespace PearlPhotos.Import;

public sealed record ImportExecutionError(
    string ItemId,
    string? SourcePath,
    string ErrorCode,
    string Message);
