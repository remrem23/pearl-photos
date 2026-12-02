using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface IStagingPathService
{
    string GetSessionStagingDirectory(LibraryPaths paths, string importSessionId);

    string GetCandidateStagingPath(LibraryPaths paths, string importSessionId, string candidateId, string originalFilename);
}
