using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

public sealed class AssetFileLayoutServiceTests
{
    [Fact]
    public async Task Known_taken_date_creates_dated_originals_path()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var service = new AssetFileLayoutService();
            var assetId = AssetId.Parse("abcdef1234567890");
            var takenAtUtc = DateTimeOffset.Parse("2024-01-02T03:04:05Z");
            var importedAtUtc = DateTimeOffset.Parse("2026-05-21T10:11:12Z");

            var layout = service.PlanOriginalPath(paths, assetId, "IMG_0001.HEIC", takenAtUtc, importedAtUtc);

            Assert.Equal("20240102_030405_abcdef123456.heic", layout.LibraryFilename);
            Assert.Equal("Originals/2024/01/02/20240102_030405_abcdef123456.heic", layout.RelativeOriginalsPath);
            Assert.Equal("Sidecars/2024/01/02/20240102_030405_abcdef123456.heic.json", layout.SidecarRelativePath);
            Assert.StartsWith(paths.Root, layout.AbsoluteOriginalsPath, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith(paths.Root, layout.SidecarAbsolutePath, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Unknown_taken_date_creates_unknown_originals_path()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var service = new AssetFileLayoutService();
            var assetId = AssetId.Parse("1234567890abcdef");
            var importedAtUtc = DateTimeOffset.Parse("2026-05-21T10:11:12Z");

            var layout = service.PlanOriginalPath(paths, assetId, "clip.MOV", null, importedAtUtc);

            Assert.Equal("20260521_import_1234567890ab.mov", layout.LibraryFilename);
            Assert.Equal("Originals/Unknown/20260521_import_1234567890ab.mov", layout.RelativeOriginalsPath);
            Assert.Equal(".mov", service.GetSafeExtension("clip.MOV"));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Original_filename_is_preserved_but_not_used_as_library_identifier()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var service = new AssetFileLayoutService();
            var layout = service.PlanOriginalPath(
                paths,
                AssetId.Parse("feedfacecafebeef"),
                "Vacation Photo 0001.HEIC",
                DateTimeOffset.Parse("2024-05-01T12:00:00Z"),
                DateTimeOffset.Parse("2026-05-21T10:00:00Z"));

            Assert.Equal("Vacation Photo 0001.HEIC", layout.OriginalFilename);
            Assert.DoesNotContain("Vacation", layout.LibraryFilename, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("feedfacecafe", layout.LibraryFilename, StringComparison.Ordinal);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public void Unsafe_filename_characters_are_sanitized_and_extension_is_normalized()
    {
        var service = new AssetFileLayoutService();

        var sanitized = service.SanitizeFileName("bad:file?name.HEIC");

        Assert.Equal("bad_file_name.HEIC", sanitized);
        Assert.Equal(".heic", service.GetSafeExtension("bad:file?name.HEIC"));
        Assert.All(sanitized, character => Assert.DoesNotContain(character, Path.GetInvalidFileNameChars()));
    }

    [Fact]
    public async Task Existing_target_file_is_not_overwritten()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var service = new AssetFileLayoutService();
            var assetId = AssetId.Parse("abcdefabcdefabcd");
            var layout = service.PlanOriginalPath(
                paths,
                assetId,
                "photo.jpg",
                DateTimeOffset.Parse("2024-01-02T03:04:05Z"),
                DateTimeOffset.Parse("2026-05-21T10:00:00Z"));
            Directory.CreateDirectory(Path.GetDirectoryName(layout.AbsoluteOriginalsPath)!);
            await File.WriteAllTextAsync(layout.AbsoluteOriginalsPath, "existing");

            var exception = Assert.Throws<IOException>(() => service.PlanOriginalPath(
                paths,
                assetId,
                "photo.jpg",
                DateTimeOffset.Parse("2024-01-02T03:04:05Z"),
                DateTimeOffset.Parse("2026-05-21T10:00:00Z")));

            Assert.Contains("will not be overwritten", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }
}
