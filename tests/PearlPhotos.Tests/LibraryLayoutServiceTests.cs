using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

public sealed class LibraryLayoutServiceTests
{
    [Fact]
    public async Task CreateLayoutAsync_creates_all_required_folders()
    {
        var root = CreateTempLibraryPath();
        try
        {
            var service = new LibraryLayoutService();

            var paths = await service.CreateLayoutAsync(root);

            Assert.True(Directory.Exists(paths.Root));
            foreach (var relativeFolder in LibraryPaths.RequiredRelativeFolders)
            {
                Assert.True(Directory.Exists(Path.Combine(paths.Root, relativeFolder)), relativeFolder);
            }

            Assert.False(File.Exists(Path.Combine(paths.Database, "pearl.db")));
        }
        finally
        {
            DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task CreateLayoutAsync_is_idempotent()
    {
        var root = CreateTempLibraryPath();
        try
        {
            var service = new LibraryLayoutService();

            var first = await service.CreateLayoutAsync(root);
            var second = await service.CreateLayoutAsync(root);

            Assert.Equal(first.Root, second.Root);
            Assert.True(Directory.Exists(second.Originals));
            Assert.True(Directory.Exists(second.ThumbnailCache));
        }
        finally
        {
            DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task ValidateLayout_returns_valid_for_created_layout()
    {
        var root = CreateTempLibraryPath();
        try
        {
            var service = new LibraryLayoutService();
            await service.CreateLayoutAsync(root);

            var result = service.ValidateLayout(root);

            Assert.True(result.IsValid);
            Assert.Empty(result.Errors);
        }
        finally
        {
            DeleteTempLibrary(root);
        }
    }

    [Fact]
    public void ValidateLayout_returns_invalid_when_required_folders_are_missing()
    {
        var root = CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(Path.Combine(root, LibraryPaths.OriginalsRelativePath));
            var service = new LibraryLayoutService();

            var result = service.ValidateLayout(root);

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.Contains("Database", StringComparison.Ordinal));
        }
        finally
        {
            DeleteTempLibrary(root);
        }
    }

    private static string CreateTempLibraryPath()
        => Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests", Guid.NewGuid().ToString("N"));

    private static void DeleteTempLibrary(string root)
    {
        var fullRoot = Path.GetFullPath(root);
        var allowedRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests"));
        if (Directory.Exists(fullRoot) && fullRoot.StartsWith(allowedRoot, StringComparison.OrdinalIgnoreCase))
        {
            Directory.Delete(fullRoot, recursive: true);
        }
    }
}
