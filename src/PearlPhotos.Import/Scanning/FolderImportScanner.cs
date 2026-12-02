using PearlPhotos.Core;

namespace PearlPhotos.Import;

public sealed class FolderImportScanner : IFolderImportScanner
{
    private readonly ISupportedMediaTypePolicy mediaTypePolicy;
    private readonly IFastFingerprintService fastFingerprintService;

    public FolderImportScanner(
        ISupportedMediaTypePolicy? mediaTypePolicy = null,
        IFastFingerprintService? fastFingerprintService = null)
    {
        this.mediaTypePolicy = mediaTypePolicy ?? new SupportedMediaTypePolicy();
        this.fastFingerprintService = fastFingerprintService ?? new FastFingerprintService();
    }

    public Task<IReadOnlyList<ImportCandidate>> ScanAsync(string folderPath, CancellationToken cancellationToken = default)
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

        var candidates = new List<ImportCandidate>();
        foreach (var filePath in EnumerateFiles(fullFolderPath))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var extension = mediaTypePolicy.NormalizeExtension(filePath);
            if (!mediaTypePolicy.IsSupported(extension) || DvdMenuFiles.IsMenu(filePath))
            {
                continue;
            }

            if (TryCreateCandidate(filePath, fullFolderPath, extension, out var candidate))
            {
                var fingerprint = fastFingerprintService.CreateFingerprint(candidate);
                candidates.Add(candidate with { FastFingerprint = fingerprint });
            }
        }

        return Task.FromResult<IReadOnlyList<ImportCandidate>>(candidates);
    }

    internal static IEnumerable<string> EnumerateFiles(string folderPath)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false
        };

        return Directory.EnumerateFiles(folderPath, "*", options);
    }

    private bool TryCreateCandidate(string filePath, string sourceRoot, string extension, out ImportCandidate candidate)
    {
        candidate = null!;

        try
        {
            var fileInfo = new FileInfo(filePath);
            var originalFilename = fileInfo.Name;
            candidate = new ImportCandidate(
                CandidateId: AssetId.New().Value,
                SourceType: ImportSourceType.Folder,
                SourcePath: fileInfo.FullName,
                SourceName: sourceRoot,
                OriginalFilename: originalFilename,
                Extension: extension,
                FileSize: fileInfo.Length,
                MediaTypeGuess: mediaTypePolicy.GetMediaTypeGuess(extension),
                CreatedAtUtc: ToUtc(fileInfo.CreationTimeUtc),
                ModifiedAtUtc: ToUtc(fileInfo.LastWriteTimeUtc));
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PathTooLongException)
        {
            return false;
        }
    }

    private static DateTimeOffset? ToUtc(DateTime value)
        => value == default ? null : new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
