using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Import;

public sealed class FolderImportPlanner : IFolderImportPlanner
{
    private readonly IFolderImportScanner scanner;
    private readonly ILibraryLayoutService layoutService;
    private readonly ILibraryDatabaseService databaseService;

    public FolderImportPlanner(
        IFolderImportScanner? scanner = null,
        ILibraryLayoutService? layoutService = null,
        ILibraryDatabaseService? databaseService = null)
    {
        this.scanner = scanner ?? new FolderImportScanner();
        this.layoutService = layoutService ?? new LibraryLayoutService();
        this.databaseService = databaseService ?? new LibraryDatabaseService();
    }

    public async Task<ImportPlan> PlanAsync(LibraryPaths libraryPaths, string folderPath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(libraryPaths);
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            throw new ArgumentException("Folder import source path cannot be empty.", nameof(folderPath));
        }

        var paths = await layoutService.CreateLayoutAsync(libraryPaths.Root, cancellationToken).ConfigureAwait(false);
        await databaseService.InitializeAsync(paths, cancellationToken).ConfigureAwait(false);

        var fullFolderPath = Path.GetFullPath(folderPath);
        ImportSourceSafetyGuard.EnsureFolderSourceIsOutsideLibrary(paths, fullFolderPath);
        var candidates = await scanner.ScanAsync(fullFolderPath, cancellationToken).ConfigureAwait(false);
        var unsupportedCount = CountAllFiles(fullFolderPath, cancellationToken) - candidates.Count;
        if (unsupportedCount < 0)
        {
            unsupportedCount = 0;
        }

        var session = new ImportSession(
            Id: AssetId.New().Value,
            SourceType: ImportSourceType.Folder.ToString(),
            Status: ImportSessionStatus.Pending,
            StartedAtUtc: DateTimeOffset.UtcNow,
            SourceName: GetSourceName(fullFolderPath),
            SourcePath: fullFolderPath,
            TotalFound: candidates.Count);
        var items = candidates
            .Select(candidate => new ImportSessionItem(
                Id: candidate.CandidateId,
                SessionId: session.Id,
                SourceName: candidate.OriginalFilename,
                Status: ImportItemStatus.Pending,
                SourcePath: candidate.SourcePath))
            .ToArray();

        var sessionRepository = new ImportSessionRepository(paths);
        var itemRepository = new ImportSessionItemRepository(paths);

        await sessionRepository.AddAsync(session, cancellationToken).ConfigureAwait(false);
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await itemRepository.AddAsync(item, cancellationToken).ConfigureAwait(false);
        }

        return new ImportPlan(
            ImportSession: session,
            Candidates: candidates,
            Items: items,
            TotalFound: candidates.Count,
            PhotoCount: candidates.Count(candidate => candidate.MediaTypeGuess == MediaType.Photo),
            VideoCount: candidates.Count(candidate => candidate.MediaTypeGuess == MediaType.Video),
            RawCount: candidates.Count(candidate => candidate.MediaTypeGuess == MediaType.Raw),
            UnknownCount: candidates.Count(candidate => candidate.MediaTypeGuess == MediaType.Unknown),
            UnsupportedCount: unsupportedCount,
            SkippedByExtensionCount: unsupportedCount);
    }

    private static int CountAllFiles(string folderPath, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(folderPath))
        {
            throw new DirectoryNotFoundException($"Folder import source folder was not found: {folderPath}");
        }

        var count = 0;
        foreach (var _ in FolderImportScanner.EnumerateFiles(folderPath))
        {
            cancellationToken.ThrowIfCancellationRequested();
            count++;
        }

        return count;
    }

    private static string GetSourceName(string folderPath)
    {
        var name = new DirectoryInfo(folderPath).Name;
        return string.IsNullOrWhiteSpace(name) ? folderPath : name;
    }
}
