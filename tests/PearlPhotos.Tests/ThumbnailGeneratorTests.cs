using PearlPhotos.Core;
using PearlPhotos.Media;

namespace PearlPhotos.Tests;

public sealed class ThumbnailGeneratorTests
{
    [Fact]
    public async Task GenerateAsync_creates_small_and_medium_jpegs_without_modifying_original()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var assetId = AssetId.New().Value;
            var originalPath = Path.Combine(paths.Originals, "Unknown", "photo.png");
            TestImageFactory.CreatePng(originalPath, width: 1200, height: 800);
            var originalBytes = await File.ReadAllBytesAsync(originalPath);
            var asset = CreatePhotoAsset(assetId, "Originals/Unknown/photo.png", ".png");
            var generator = new ThumbnailGenerator();

            var small = await generator.GenerateAsync(paths, asset, ThumbnailSize.Small);
            var medium = await generator.GenerateAsync(paths, asset, ThumbnailSize.Medium);

            Assert.Equal(ThumbnailStatus.Completed, small.Status);
            Assert.Equal(ThumbnailStatus.Completed, medium.Status);
            Assert.True(File.Exists(small.OutputPath));
            Assert.True(File.Exists(medium.OutputPath));
            Assert.EndsWith(".jpg", small.OutputPath, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith(".jpg", medium.OutputPath, StringComparison.OrdinalIgnoreCase);
            Assert.True(small.Width <= ThumbnailDimensions.SmallMaxDimension);
            Assert.True(small.Height <= ThumbnailDimensions.SmallMaxDimension);
            Assert.True(medium.Width <= ThumbnailDimensions.MediumMaxDimension);
            Assert.True(medium.Height <= ThumbnailDimensions.MediumMaxDimension);
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(originalPath));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task GenerateAsync_does_not_upscale_small_images()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var originalPath = Path.Combine(paths.Originals, "Unknown", "tiny.png");
            TestImageFactory.CreatePng(originalPath, width: 80, height: 60);
            var asset = CreatePhotoAsset(AssetId.New().Value, "Originals/Unknown/tiny.png", ".png");

            var result = await new ThumbnailGenerator().GenerateAsync(paths, asset, ThumbnailSize.Small);

            Assert.Equal(ThumbnailStatus.Completed, result.Status);
            Assert.Equal((80, 60), TestImageFactory.ReadDimensions(result.OutputPath!));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task GenerateAsync_returns_failure_for_missing_source()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var asset = CreatePhotoAsset(AssetId.New().Value, "Originals/Unknown/missing.jpg", ".jpg");

            var result = await new ThumbnailGenerator().GenerateAsync(paths, asset, ThumbnailSize.Small);

            Assert.Equal(ThumbnailStatus.Failed, result.Status);
            Assert.Contains("not found", result.Error, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task GenerateAsync_returns_controlled_failure_for_corrupt_supported_file()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var originalPath = Path.Combine(paths.Originals, "Unknown", "corrupt.jpg");
            Directory.CreateDirectory(Path.GetDirectoryName(originalPath)!);
            await File.WriteAllTextAsync(originalPath, "not a jpeg");
            var asset = CreatePhotoAsset(AssetId.New().Value, "Originals/Unknown/corrupt.jpg", ".jpg");

            var result = await new ThumbnailGenerator().GenerateAsync(paths, asset, ThumbnailSize.Small);

            Assert.Equal(ThumbnailStatus.Failed, result.Status);
            Assert.False(string.IsNullOrWhiteSpace(result.Error));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task GenerateAsync_marks_video_without_a_usable_decoder_unsupported()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var asset = CreatePhotoAsset(AssetId.New().Value, "Originals/Unknown/video.mov", ".mov") with
            {
                MediaType = MediaType.Video
            };
            var originalPath = Path.Combine(paths.Originals, "Unknown", "video.mov");
            Directory.CreateDirectory(Path.GetDirectoryName(originalPath)!);
            await File.WriteAllTextAsync(originalPath, "not a playable video");

            var result = await new ThumbnailGenerator().GenerateAsync(paths, asset, ThumbnailSize.Small);

            Assert.Equal(ThumbnailStatus.Unsupported, result.Status);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    internal static Asset CreatePhotoAsset(string assetId, string libraryPath, string extension)
        => new(
            Id: assetId,
            MediaType: MediaType.Photo,
            LibraryPath: libraryPath,
            OriginalFilename: Path.GetFileName(libraryPath),
            LibraryFilename: Path.GetFileName(libraryPath),
            Extension: extension,
            FileSize: 100,
            ImportedAtUtc: DateTimeOffset.Parse("2026-05-21T12:00:00Z"));
}
