using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public sealed class StagingPathService : IStagingPathService
{
    public string GetSessionStagingDirectory(LibraryPaths paths, string importSessionId)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var safeSessionId = FileNameSanitizer.SanitizePathSegment(importSessionId, nameof(importSessionId));
        var directory = Path.GetFullPath(Path.Combine(paths.Staging, safeSessionId));
        EnsureInsideRoot(paths.Staging, directory);
        return directory;
    }

    public string GetCandidateStagingPath(LibraryPaths paths, string importSessionId, string candidateId, string originalFilename)
    {
        var sessionDirectory = GetSessionStagingDirectory(paths, importSessionId);
        var safeCandidateId = FileNameSanitizer.SanitizePathSegment(candidateId, nameof(candidateId));
        var extension = FileNameSanitizer.GetSafeExtension(originalFilename);
        var candidatePath = Path.GetFullPath(Path.Combine(sessionDirectory, $"{safeCandidateId}{extension}"));
        EnsureInsideRoot(paths.Staging, candidatePath);
        return candidatePath;
    }

    private static void EnsureInsideRoot(string root, string path)
    {
        var fullRoot = Path.GetFullPath(root);
        var fullPath = Path.GetFullPath(path);
        var rootWithSeparator = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;

        if (!fullPath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Planned staging path is outside the Staging folder.");
        }
    }
}
