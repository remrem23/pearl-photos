namespace PearlPhotos.Import;

/// <summary>
/// Per-run import options. Defaults keep the safe current behavior while allowing users to opt in to duplicate copies.
/// </summary>
public sealed record ImportOptions(
    bool SkipExactDuplicates = true,
    bool PreserveOriginalFilenames = true,
    bool CreateImportSession = true,
    bool ShowSimilarAfterImport = false,
    string? DestinationFolderId = null,
    string? DestinationFolderPath = null)
{
    public static ImportOptions Default { get; } = new();
}
