using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

public sealed class LibraryManifestServiceTests
{
    [Fact]
    public async Task CreateManifestAsync_creates_manifest_file()
    {
        var root = CreateTempLibraryPath();
        try
        {
            var paths = await new LibraryLayoutService().CreateLayoutAsync(root);
            var service = new LibraryManifestService();

            var manifest = await service.CreateManifestAsync(paths);

            Assert.True(File.Exists(paths.ManifestFile));
            Assert.Equal("Pearl Photos", manifest.AppName);
            Assert.Equal(0, manifest.AssetCount);
            Assert.Equal(LibraryPaths.OriginalsRelativePath, manifest.OriginalsPath);
            Assert.Equal(LibraryPaths.DatabaseRelativePath, manifest.DatabasePath);
            Assert.Equal(LibraryPaths.CacheRelativePath, manifest.CachePath);

            var json = await File.ReadAllTextAsync(paths.ManifestFile);
            Assert.Contains("\"library_id\"", json);
            Assert.Contains("\"created_at_utc\"", json);
            Assert.Contains("\"originals_path\"", json);
        }
        finally
        {
            DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task ReadManifestAsync_reads_manifest_file()
    {
        var root = CreateTempLibraryPath();
        try
        {
            var paths = await new LibraryLayoutService().CreateLayoutAsync(root);
            var service = new LibraryManifestService();
            var created = await service.CreateManifestAsync(paths);

            var read = await service.ReadManifestAsync(paths);

            Assert.NotNull(read);
            Assert.Equal(created.LibraryId, read.LibraryId);
            Assert.Equal(created.CreatedAtUtc, read.CreatedAtUtc);
        }
        finally
        {
            DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task CreateManifestAsync_keeps_existing_manifest_and_stable_library_id()
    {
        var root = CreateTempLibraryPath();
        try
        {
            var paths = await new LibraryLayoutService().CreateLayoutAsync(root);
            var service = new LibraryManifestService();
            var created = await service.CreateManifestAsync(paths);
            var updated = created with { AssetCount = 42 };
            await service.WriteManifestAsync(paths, updated);

            var recreated = await service.CreateManifestAsync(paths);

            Assert.Equal(created.LibraryId, recreated.LibraryId);
            Assert.Equal(42, recreated.AssetCount);
        }
        finally
        {
            DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task ValidateManifest_fails_when_manifest_is_null()
    {
        var root = CreateTempLibraryPath();
        try
        {
            var paths = await new LibraryLayoutService().CreateLayoutAsync(root);
            var service = new LibraryManifestService();

            var result = service.ValidateManifest(paths, null);

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.Contains("library_manifest.json", StringComparison.Ordinal));
        }
        finally
        {
            DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task ValidateManifest_fails_when_paths_do_not_match_expected_layout()
    {
        var root = CreateTempLibraryPath();
        try
        {
            var paths = await new LibraryLayoutService().CreateLayoutAsync(root);
            var service = new LibraryManifestService();
            var manifest = await service.CreateManifestAsync(paths);

            var result = service.ValidateManifest(paths, manifest with { OriginalsPath = "Media" });

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.Contains("originals_path", StringComparison.Ordinal));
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
