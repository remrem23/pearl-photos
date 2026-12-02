namespace PearlPhotos.Import;

public sealed record LibraryFolderIndexingResult(
    string FolderId,
    string FolderRoot,
    int ScannedCount,
    int ImportedCount,
    int SkippedExistingPathCount,
    int SkippedDuplicateCount,
    int UnsupportedCount,
    int FailedCount,
    string ImportSessionId)
{
    public int ChangedCount { get; init; }

    public int MissingCount { get; init; }

    public int RenamedCount { get; init; }

    public int RestoredCount { get; init; }
}
