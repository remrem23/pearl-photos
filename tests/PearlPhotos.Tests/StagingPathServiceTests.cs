using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

public sealed class StagingPathServiceTests
{
    [Fact]
    public async Task Session_staging_directory_is_under_staging_folder()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var service = new StagingPathService();

            var sessionDirectory = service.GetSessionStagingDirectory(paths, "session:1");

            Assert.StartsWith(paths.Staging, sessionDirectory, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith("session_1", sessionDirectory, StringComparison.Ordinal);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Candidate_staging_path_uses_session_candidate_and_safe_extension()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var service = new StagingPathService();

            var candidatePath = service.GetCandidateStagingPath(paths, "session:1", "candidate?2", "IMG_0001.HEIC");

            Assert.StartsWith(paths.Staging, candidatePath, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("session_1", candidatePath, StringComparison.Ordinal);
            Assert.EndsWith(Path.Combine("session_1", "candidate_2.heic"), candidatePath, StringComparison.Ordinal);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }
}
