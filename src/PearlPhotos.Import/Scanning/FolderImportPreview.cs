using PearlPhotos.Core;

namespace PearlPhotos.Import;

public sealed record FolderImportPreview(
    string FolderPath,
    int TotalFiles,
    int ImportableCount,
    int PhotoCount,
    int VideoCount,
    int RawCount,
    int UnknownCount,
    int UnsupportedCount,
    IReadOnlyList<FolderImportPreviewItem> SampleItems,
    long ImportableBytes = 0,
    IReadOnlyList<FolderImportPreviewFile>? Files = null)
{
    public IReadOnlyList<string> SampleFilenames => SampleItems.Select(item => item.Filename).ToArray();

    public bool HasImportableFiles => ImportableCount > 0;

    public string Summary => ImportableCount == 0
        ? $"Scanned {TotalFiles} file(s). No supported photo or video files were found."
        : $"Scanned {TotalFiles} file(s): {ImportableCount} supported ({PhotoCount} photos, {VideoCount} videos, {RawCount} raw, {UnknownCount} unknown). Not imported: {UnsupportedCount}.";
}

/// <summary>Every file the folder would import: where it is, its name and size (T55: what is already in the library).</summary>
public sealed record FolderImportPreviewFile(string SourcePath, string Filename, long FileSize);

public sealed record FolderImportPreviewItem(
    string SourcePath,
    string Filename,
    MediaType MediaType,
    long FileSize,
    DateTimeOffset? ModifiedAtUtc);

public interface IFolderImportPreviewService
{
    Task<FolderImportPreview> PreviewAsync(
        string folderPath,
        CancellationToken cancellationToken = default);
}

public sealed class FolderImportPreviewService : IFolderImportPreviewService
{
    private readonly IFolderImportScanner scanner;

    public FolderImportPreviewService(IFolderImportScanner? scanner = null)
    {
        this.scanner = scanner ?? new FolderImportScanner();
    }

    public Task<FolderImportPreview> PreviewAsync(
        string folderPath,
        CancellationToken cancellationToken = default)
        => PreviewAsync(folderPath, filesFound: null, cancellationToken);

    /// <summary>As <see cref="PreviewAsync(string, CancellationToken)"/>, telling <paramref name="filesFound"/> the running file count.</summary>
    public async Task<FolderImportPreview> PreviewAsync(
        string folderPath,
        IProgress<int>? filesFound,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            throw new ArgumentException("Folder import source path cannot be empty.", nameof(folderPath));
        }

        var fullFolderPath = Path.GetFullPath(folderPath);
        if (!Directory.Exists(fullFolderPath))
        {
            throw new DirectoryNotFoundException($"Folder import source folder was not found: {fullFolderPath}");
        }

        var totalFiles = 0;
        foreach (var _ in FolderImportScanner.EnumerateFiles(fullFolderPath))
        {
            cancellationToken.ThrowIfCancellationRequested();
            totalFiles++;
            if (totalFiles % 100 == 0)
            {
                filesFound?.Report(totalFiles);
            }
        }

        filesFound?.Report(totalFiles);

        var candidates = await scanner.ScanAsync(fullFolderPath, cancellationToken).ConfigureAwait(false);
        var samples = candidates
            .Take(16)
            .Select(candidate => new FolderImportPreviewItem(
                candidate.SourcePath,
                candidate.OriginalFilename,
                candidate.MediaTypeGuess,
                candidate.FileSize,
                candidate.ModifiedAtUtc))
            .ToArray();
        var unsupported = Math.Max(0, totalFiles - candidates.Count);

        return new FolderImportPreview(
            FolderPath: fullFolderPath,
            TotalFiles: totalFiles,
            ImportableCount: candidates.Count,
            PhotoCount: candidates.Count(candidate => candidate.MediaTypeGuess == MediaType.Photo),
            VideoCount: candidates.Count(candidate => candidate.MediaTypeGuess == MediaType.Video),
            RawCount: candidates.Count(candidate => candidate.MediaTypeGuess == MediaType.Raw),
            UnknownCount: candidates.Count(candidate => candidate.MediaTypeGuess == MediaType.Unknown),
            UnsupportedCount: unsupported,
            SampleItems: samples,
            ImportableBytes: candidates.Sum(candidate => candidate.FileSize),
            Files: candidates.Select(candidate => new FolderImportPreviewFile(candidate.SourcePath, candidate.OriginalFilename, candidate.FileSize)).ToArray());
    }
}
