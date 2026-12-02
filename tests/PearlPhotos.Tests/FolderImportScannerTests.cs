using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

public sealed class FolderImportScannerTests
{
    [Fact]
    public async Task ScanAsync_scans_supported_files_recursively_and_ignores_unsupported()
    {
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(Path.Combine(source, "nested"));
            await WriteFixtureAsync(Path.Combine(source, "photo1.jpg"), "photo");
            await WriteFixtureAsync(Path.Combine(source, "nested", "photo2.HEIC"), "photo");
            await WriteFixtureAsync(Path.Combine(source, "video1.mov"), "video");
            await WriteFixtureAsync(Path.Combine(source, "raw1.dng"), "raw");
            await WriteFixtureAsync(Path.Combine(source, "notes.txt"), "notes");
            var scanner = new FolderImportScanner();

            var candidates = await scanner.ScanAsync(source);

            Assert.Equal(4, candidates.Count);
            Assert.Contains(candidates, candidate => candidate.OriginalFilename == "photo1.jpg" && candidate.MediaTypeGuess == Core.MediaType.Photo);
            Assert.Contains(candidates, candidate => candidate.OriginalFilename == "photo2.HEIC" && candidate.Extension == "heic");
            Assert.Contains(candidates, candidate => candidate.OriginalFilename == "video1.mov" && candidate.MediaTypeGuess == Core.MediaType.Video);
            Assert.Contains(candidates, candidate => candidate.OriginalFilename == "raw1.dng" && candidate.MediaTypeGuess == Core.MediaType.Raw);
            Assert.DoesNotContain(candidates, candidate => candidate.OriginalFilename == "notes.txt");
            Assert.All(candidates, candidate => Assert.False(string.IsNullOrWhiteSpace(candidate.FastFingerprint)));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task ScanAsync_preserves_filename_path_size_and_does_not_modify_source()
    {
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            var file = Path.Combine(source, "IMG_0001.JPG");
            await WriteFixtureAsync(file, "fixture-content");
            var originalWriteTime = DateTime.Parse("2024-01-02T03:04:05Z").ToUniversalTime();
            File.SetLastWriteTimeUtc(file, originalWriteTime);
            var scanner = new FolderImportScanner();

            var candidates = await scanner.ScanAsync(source);

            var candidate = Assert.Single(candidates);
            Assert.Equal("IMG_0001.JPG", candidate.OriginalFilename);
            Assert.Equal(Path.GetFullPath(file), candidate.SourcePath);
            Assert.Equal("fixture-content".Length, candidate.FileSize);
            Assert.Equal(originalWriteTime, File.GetLastWriteTimeUtc(file));
            Assert.Equal("fixture-content", await File.ReadAllTextAsync(file));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task ScanAsync_empty_folder_returns_empty_list()
    {
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            var scanner = new FolderImportScanner();

            var candidates = await scanner.ScanAsync(source);

            Assert.Empty(candidates);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Preview_summary_labels_supported_and_not_imported_counts_clearly()
    {
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            await WriteFixtureAsync(Path.Combine(source, "photo.jpg"), "photo");
            await WriteFixtureAsync(Path.Combine(source, "notes.txt"), "notes");

            var preview = await new FolderImportPreviewService().PreviewAsync(source);

            Assert.Equal(2, preview.TotalFiles);
            Assert.Equal(1, preview.ImportableCount);
            Assert.Equal(1, preview.UnsupportedCount);
            Assert.Contains("1 supported", preview.Summary);
            Assert.Contains("Not imported: 1", preview.Summary);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task ScanAsync_missing_root_throws_clear_exception()
    {
        var source = TestLibraryFactory.CreateTempLibraryPath();
        var scanner = new FolderImportScanner();

        var exception = await Assert.ThrowsAsync<DirectoryNotFoundException>(() => scanner.ScanAsync(source));

        Assert.Contains("Folder import source folder was not found", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ScanAsync_does_not_create_files_in_library()
    {
        var library = await TestLibraryFactory.CreateLayoutAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            await WriteFixtureAsync(Path.Combine(source, "photo.jpg"), "photo");
            var scanner = new FolderImportScanner();

            await scanner.ScanAsync(source);

            Assert.Empty(Directory.EnumerateFiles(library.Originals, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(library.Staging, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(library.Sidecars, "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(library.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    private static async Task WriteFixtureAsync(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, content);
    }
}
