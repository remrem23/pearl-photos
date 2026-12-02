using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

public sealed class AssetSidecarServiceTests
{
    [Fact]
    public async Task WriteAsync_writes_and_ReadAsync_reads_sidecar_json()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var layoutService = new AssetFileLayoutService();
            var sidecarService = new AssetSidecarService();
            var assetId = AssetId.Parse("abcdef1234567890");
            var layout = layoutService.PlanOriginalPath(
                paths,
                assetId,
                "IMG_0001.HEIC",
                DateTimeOffset.Parse("2024-01-02T03:04:05Z"),
                DateTimeOffset.Parse("2026-05-21T10:00:00Z"));
            var sidecar = new AssetSidecar(
                AssetId: assetId,
                OriginalFilename: "IMG_0001.HEIC",
                LibraryFilename: layout.LibraryFilename,
                RelativeOriginalsPath: layout.RelativeOriginalsPath,
                ImportedAtUtc: DateTimeOffset.Parse("2026-05-21T10:00:00Z"),
                MediaType: MediaType.Photo,
                FileSize: 12345,
                Sha256: new string('a', 64),
                SourcePath: "C:/source/IMG_0001.HEIC",
                ImportSessionId: "session-1",
                Metadata: new Dictionary<string, string> { ["camera_make"] = "Pearl" });

            await sidecarService.WriteAsync(layout, sidecar);
            var read = await sidecarService.ReadAsync(layout.SidecarAbsolutePath);

            Assert.True(await sidecarService.ExistsAsync(layout.SidecarAbsolutePath));
            Assert.NotNull(read);
            Assert.Equal(assetId, read.AssetId);
            Assert.Equal("IMG_0001.HEIC", read.OriginalFilename);
            Assert.Equal(layout.LibraryFilename, read.LibraryFilename);
            Assert.Equal(layout.RelativeOriginalsPath, read.RelativeOriginalsPath);
            Assert.True(File.Exists(layout.SidecarAbsolutePath));
            Assert.True(Directory.Exists(Path.GetDirectoryName(layout.SidecarAbsolutePath)));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Sidecar_json_contains_mvp_fields_and_no_private_ml_fields()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var layoutService = new AssetFileLayoutService();
            var sidecarService = new AssetSidecarService();
            var assetId = AssetId.Parse("1234567890abcdef");
            var layout = layoutService.PlanOriginalPath(
                paths,
                assetId,
                "photo.jpg",
                null,
                DateTimeOffset.Parse("2026-05-21T10:00:00Z"));
            var sidecar = new AssetSidecar(
                assetId,
                "photo.jpg",
                layout.LibraryFilename,
                layout.RelativeOriginalsPath,
                DateTimeOffset.Parse("2026-05-21T10:00:00Z"),
                MediaType.Photo,
                10);

            await sidecarService.WriteAsync(layout, sidecar);
            var json = await File.ReadAllTextAsync(layout.SidecarAbsolutePath);
            var lower = json.ToLowerInvariant();

            Assert.Contains("\"original_filename\"", json, StringComparison.Ordinal);
            Assert.Contains("\"relative_originals_path\"", json, StringComparison.Ordinal);
            Assert.DoesNotContain("ocr", lower, StringComparison.Ordinal);
            Assert.DoesNotContain("face", lower, StringComparison.Ordinal);
            Assert.DoesNotContain("embedding", lower, StringComparison.Ordinal);
            Assert.DoesNotContain("ml", lower, StringComparison.Ordinal);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }
}
