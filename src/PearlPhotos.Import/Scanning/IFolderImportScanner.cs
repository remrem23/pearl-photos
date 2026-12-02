namespace PearlPhotos.Import;

public interface IFolderImportScanner
{
    Task<IReadOnlyList<ImportCandidate>> ScanAsync(string folderPath, CancellationToken cancellationToken = default);
}
