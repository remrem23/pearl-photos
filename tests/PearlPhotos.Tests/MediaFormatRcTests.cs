using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

public sealed class MediaFormatRcTests
{
    [Fact]
    public async Task Heic_without_available_decoder_is_preserved_and_fails_preview_gracefully()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            var sourcePath = Path.Combine(source, "generated.heic");
            await File.WriteAllBytesAsync(sourcePath, [0, 0, 0, 24, 102, 116, 121, 112, 104, 101, 105, 99]);
            var sourceBytes = await File.ReadAllBytesAsync(sourcePath);

            var result = await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);

            Assert.Equal(1, result.ImportedCount);
            var asset = Assert.Single(await new AssetRepository(paths).ListAsync());
            Assert.Equal("generated.heic", asset.OriginalFilename);
            Assert.Equal(".heic", asset.Extension, ignoreCase: true);
            Assert.EndsWith(".heic", asset.LibraryFilename, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(sourceBytes, await File.ReadAllBytesAsync(sourcePath));

            var originalPath = AssetOriginalPathResolver.ResolveAbsolutePath(paths, asset);
            Assert.NotNull(originalPath);
            Assert.True(File.Exists(originalPath));
            Assert.Equal(sourceBytes, await File.ReadAllBytesAsync(originalPath!));

            var metadata = await new FallbackFileMetadataExtractor().ExtractAsync(paths, asset);
            Assert.True(metadata.Success);
            Assert.Equal("HEIC", metadata.Metadata?.Format);

            var thumbnail = await new ThumbnailGenerator().GenerateAsync(paths, asset, ThumbnailSize.Medium);
            // T130: these 12 bytes are a HEIF box that promises 24: a file cut short, said so ("File is damaged"), not
            // "no decoder here". The original is kept as it is.
            Assert.Equal(ThumbnailStatus.Failed, thumbnail.Status);
            Assert.Equal(ThumbnailErrorCategories.Damaged, thumbnail.ErrorCategory);
            Assert.False(File.Exists(thumbnail.OutputPath));

            var coordinator = new DesktopLibraryCoordinator();
            var viewerAsset = await coordinator.GetViewerAssetAsync(paths, asset.Id);
            Assert.Equal(ViewerMode.Photo, viewerAsset?.ViewerMode);

            var viewer = new ViewerViewModel(coordinator, paths, new LibraryCatalogQuery());
            await viewer.LoadAsync(asset.Id);
            Assert.EndsWith(".heic", viewer.DisplayImagePath, StringComparison.OrdinalIgnoreCase);
            // The viewer decodes the file itself when it opens; this one cannot be decoded, so the honest
            // placeholder is shown straight away instead of a blank image.
            Assert.Null(viewer.DisplayImageSource);
            Assert.False(viewer.ShowImage);
            Assert.True(viewer.ShowFallback);

            await viewer.NotifyDecodeFailedAsync("simulated Windows decoder failure");
            Assert.False(viewer.ShowImage);
            Assert.True(viewer.ShowFallback);
            Assert.Contains("preserved", viewer.FallbackMessage, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Heic_metadata_failure_is_non_fatal_and_preserves_imported_asset()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            await File.WriteAllBytesAsync(
                Path.Combine(source, "metadata-failure.heic"),
                [0, 0, 0, 24, 102, 116, 121, 112, 104, 101, 105, 99]);
            var import = await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);
            var asset = await new AssetRepository(paths).GetByIdAsync(Assert.Single(import.ImportedAssetIds));
            Assert.NotNull(asset);

            var job = new Job(
                Id: "heic-metadata-failure",
                JobType: JobTypes.ExtractMetadata,
                Status: JobStatus.Running,
                CreatedAtUtc: DateTimeOffset.UtcNow,
                UpdatedAtUtc: DateTimeOffset.UtcNow,
                AssetId: asset!.Id);

            await Assert.ThrowsAsync<PermanentJobException>(() =>
                new ExtractMetadataJobHandler(paths, metadataExtractor: new FailingMetadataExtractor())
                    .HandleAsync(job));

            Assert.NotNull(await new AssetRepository(paths).GetByIdAsync(asset.Id));
            Assert.True(File.Exists(AssetOriginalPathResolver.ResolveAbsolutePath(paths, asset)));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Media_format_smoke_preserves_supported_extensions_and_skips_unsupported_files()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            await File.WriteAllBytesAsync(
                Path.Combine(source, "photo.heic"),
                [0, 0, 0, 24, 102, 116, 121, 112, 104, 101, 105, 99]);
            TestImageFactory.CreateJpeg(Path.Combine(source, "photo.jpg"));
            TestImageFactory.CreatePng(Path.Combine(source, "photo.png"));
            await File.WriteAllBytesAsync(Path.Combine(source, "video.mov"), [0, 1, 2, 3]);
            await File.WriteAllBytesAsync(Path.Combine(source, "video.mp4"), [4, 5, 6, 7]);
            await File.WriteAllTextAsync(Path.Combine(source, "unsupported.txt"), "not media");

            var result = await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);
            var assets = await new AssetRepository(paths).ListAsync(limit: 20);

            Assert.Equal(5, result.ImportedCount);
            Assert.Equal(0, result.UnsupportedCount);
            Assert.Equal(5, assets.Count);
            Assert.Equal(
                [".heic", ".jpg", ".mov", ".mp4", ".png"],
                assets.Select(asset => asset.Extension.ToLowerInvariant()).Order().ToArray());
            Assert.DoesNotContain(assets, asset => asset.OriginalFilename.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));
            Assert.False(new SupportedMediaTypePolicy().IsSupported("unsupported.txt"));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    private sealed class FailingMetadataExtractor : IMetadataExtractor
    {
        public Task<MetadataExtractionResult> ExtractAsync(
            LibraryPaths paths,
            Asset asset,
            CancellationToken cancellationToken = default)
            => Task.FromResult(MetadataExtractionResult.Failed(
                asset.Id,
                "MetadataUnsupported",
                "Simulated HEIC metadata decoder failure."));
    }
}
