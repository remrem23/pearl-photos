using PearlPhotos.Core;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

public sealed class MetadataExtractionTests
{
    private const string PhotoJson =
        """
        [{
          "SourceFile": "C:/private/source/photo.jpg",
          "Directory": "C:/private/source",
          "DateTimeOriginal": "2024:03:15 12:34:56+02:00",
          "ImageWidth": 4032,
          "ImageHeight": 3024,
          "Duration": 1.5,
          "Make": "Canon",
          "Model": "PearlCam",
          "LensModel": "Pearl 50mm",
          "ISO": 100,
          "Aperture": 1.8,
          "ShutterSpeed": "1/250",
          "FocalLength": "50 mm",
          "GPSLatitude": 50.1234,
          "GPSLongitude": 8.6789,
          "Orientation": "Rotate 90 CW",
          "FileType": "JPEG",
          "MIMEType": "image/jpeg"
        }]
        """;

    [Fact]
    public void ExifToolJsonParser_parses_photo_metadata_fixture()
    {
        var metadata = new ExifToolJsonParser().Parse("asset-1", PhotoJson);

        Assert.Equal("asset-1", metadata.AssetId);
        Assert.Equal(MetadataSources.ExifTool, metadata.MetadataSource);
        Assert.Equal(MetadataConfidence.High.ToString(), metadata.MetadataConfidence);
        Assert.Equal(DateTimeOffset.Parse("2024-03-15T10:34:56Z"), metadata.TakenAtUtc);
        Assert.Equal(4032, metadata.Width);
        Assert.Equal(3024, metadata.Height);
        Assert.Equal(1500, metadata.DurationMs);
        Assert.Equal("Canon", metadata.CameraMake);
        Assert.Equal("PearlCam", metadata.CameraModel);
        Assert.Equal("Pearl 50mm", metadata.LensModel);
        Assert.Equal("100", metadata.Iso);
        Assert.Equal("1.8", metadata.Aperture);
        Assert.Equal("1/250", metadata.ShutterSpeed);
        Assert.Equal("50 mm", metadata.FocalLength);
        Assert.Equal(50.1234, metadata.GpsLat);
        Assert.Equal(8.6789, metadata.GpsLon);
        Assert.Equal("Rotate 90 CW", metadata.Orientation);
        Assert.Equal("JPEG", metadata.Format);
        Assert.DoesNotContain("SourceFile", metadata.RawJson, StringComparison.Ordinal);
        Assert.DoesNotContain("Directory", metadata.RawJson, StringComparison.Ordinal);
    }

    [Fact]
    public void ExifToolJsonParser_preserves_timezone_less_camera_date_as_local_time()
    {
        const string json =
            """
            [{ "CreateDate": "2024:03:15 12:34:56", "ExifImageWidth": "1200", "ExifImageHeight": "800" }]
            """;

        var metadata = new ExifToolJsonParser().Parse("asset-2", json);

        Assert.NotNull(metadata.TakenAtUtc);
        Assert.Equal(1200, metadata.Width);
        Assert.Equal(800, metadata.Height);
        Assert.Equal(MetadataConfidence.High.ToString(), metadata.MetadataConfidence);
    }

    [Fact]
    public void ExifToolJsonParser_parses_live_photo_content_identifiers()
    {
        const string json =
            """
            [{
              "ContentIdentifier": "live-content-1",
              "MediaGroupUUID": "group-1",
              "QuickTime:ContentIdentifier": "qt-content-1",
              "FileType": "MOV"
            }]
            """;

        var metadata = new ExifToolJsonParser().Parse("asset-live", json);

        Assert.Equal("live-content-1", metadata.ContentIdentifier);
        Assert.Equal("group-1", metadata.MediaGroupUuid);
        Assert.Equal("qt-content-1", metadata.QuickTimeContentIdentifier);
        Assert.True(metadata.LivePhotoHint);
    }

    [Fact]
    public void ExifToolJsonParser_handles_empty_and_invalid_json_clearly()
    {
        var parser = new ExifToolJsonParser();

        Assert.Throws<ExifToolFailedException>(() => parser.Parse("asset", "[]"));
        Assert.Throws<ExifToolFailedException>(() => parser.Parse("asset", "{ not valid json"));
    }

    [Fact]
    public async Task AssetMetadataRepository_upserts_gets_updates_and_lists_metadata()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var assetRepository = new AssetRepository(paths);
            var metadataRepository = new AssetMetadataRepository(paths);
            var asset = CreateAsset("asset-1", "photo.jpg", DateTimeOffset.Parse("2026-05-21T12:00:00Z"));
            await assetRepository.AddAsync(asset);

            var first = new ExtractedMetadata(
                AssetId: asset.Id,
                MetadataSource: MetadataSources.ExifTool,
                MetadataConfidence: MetadataConfidence.High.ToString(),
                TakenAtUtc: DateTimeOffset.Parse("2024-03-15T10:34:56Z"),
                Width: 4032,
                Height: 3024,
                CameraMake: "Canon",
                CameraModel: "PearlCam",
                GpsLat: 50.1,
                GpsLon: 8.6,
                ContentIdentifier: "live-content-1",
                MediaGroupUuid: "group-1",
                QuickTimeContentIdentifier: "qt-content-1",
                LivePhotoHint: true,
                RawJson: """{"Make":"Canon"}""");
            await metadataRepository.UpsertAsync(first);
            await assetRepository.UpdateMetadataFieldsAsync(asset.Id, first.TakenAtUtc, first.Width, first.Height, first.DurationMs);

            var byId = await metadataRepository.GetByAssetIdAsync(asset.Id);
            Assert.Equal("Canon", byId?.CameraMake);
            Assert.Equal(4032, byId?.Width);
            Assert.Equal(DateTimeOffset.Parse("2024-03-15T10:34:56Z"), byId?.TakenAtUtc);
            Assert.Equal("live-content-1", byId?.ContentIdentifier);
            Assert.Equal("group-1", byId?.MediaGroupUuid);
            Assert.Equal("qt-content-1", byId?.QuickTimeContentIdentifier);
            Assert.True(byId?.LivePhotoHint);

            await metadataRepository.UpsertAsync(first with { CameraModel = "UpdatedCam" });
            var updated = await metadataRepository.GetByAssetIdAsync(asset.Id);
            var recent = await metadataRepository.ListRecentAsync();

            Assert.Equal("UpdatedCam", updated?.CameraModel);
            Assert.Single(recent);
            Assert.Equal(asset.Id, recent[0].AssetId);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task ExifToolMetadataExtractor_uses_runner_and_resolves_asset_original_path()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var asset = await AddAssetWithOriginalAsync(paths, "asset-extract", "photo.jpg");
            var extractor = new ExifToolMetadataExtractor(new FakeExifToolRunner(PhotoJson));

            var result = await extractor.ExtractAsync(paths, asset);

            Assert.True(result.Success);
            Assert.Equal(asset.Id, result.Metadata?.AssetId);
            Assert.Equal(4032, result.Metadata?.Width);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task ExifToolMetadataExtractor_reports_missing_source_and_runner_failure()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var missingAsset = CreateAsset("missing", "missing.jpg", DateTimeOffset.UtcNow);
            await new AssetRepository(paths).AddAsync(missingAsset);
            var missing = await new ExifToolMetadataExtractor(new FakeExifToolRunner(PhotoJson)).ExtractAsync(paths, missingAsset);
            var runnerFailure = await new ExifToolMetadataExtractor(new ThrowingExifToolRunner())
                .ExtractAsync(paths, await AddAssetWithOriginalAsync(paths, "asset-runner-fail", "runner.jpg"));

            Assert.False(missing.Success);
            Assert.Equal("MetadataSourceMissing", missing.ErrorCode);
            Assert.False(runnerFailure.Success);
            Assert.Equal("ExifToolNotFound", runnerFailure.ErrorCode);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task ExtractMetadataJobHandler_stores_metadata_and_updates_asset_fields()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var asset = await AddAssetWithOriginalAsync(paths, "asset-job", "job.jpg");
            var repository = new JobRepository(paths);
            var job = CreateJob("metadata-job", asset.Id);
            await repository.AddAsync(job);

            var processed = await new JobRunner(
                paths,
                [new ExtractMetadataJobHandler(paths, metadataExtractor: new SuccessfulMetadataExtractor(asset.Id))])
                .RunPendingAsync();

            var storedJob = await repository.GetByIdAsync(job.Id);
            var metadata = await new AssetMetadataRepository(paths).GetByAssetIdAsync(asset.Id);
            var storedAsset = await new AssetRepository(paths).GetByIdAsync(asset.Id);

            Assert.Equal(1, processed);
            Assert.Equal(JobStatus.Completed, storedJob?.Status);
            Assert.Equal(800, metadata?.Width);
            Assert.Equal(600, storedAsset?.Height);
            Assert.DoesNotContain("OCR", metadata?.RawJson ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Face", metadata?.RawJson ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task ExtractMetadataJobHandler_marks_missing_exiftool_failure_permanent()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var asset = await AddAssetWithOriginalAsync(paths, "asset-missing-tool", "missing-tool.jpg");
            var repository = new JobRepository(paths);
            var job = CreateJob("metadata-missing-tool", asset.Id);
            await repository.AddAsync(job);

            var processed = await new JobRunner(
                paths,
                [new ExtractMetadataJobHandler(paths, metadataExtractor: new FailingMetadataExtractor(asset.Id))])
                .RunPendingAsync();

            var storedJob = await repository.GetByIdAsync(job.Id);
            var metadata = await new AssetMetadataRepository(paths).GetByAssetIdAsync(asset.Id);

            Assert.Equal(1, processed);
            Assert.Equal(JobStatus.Failed, storedJob?.Status);
            Assert.Equal(1, storedJob?.AttemptCount);
            Assert.Contains("ExifToolNotFound", storedJob?.LastError);
            Assert.Null(metadata);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    private static async Task<Asset> AddAssetWithOriginalAsync(LibraryPaths paths, string assetId, string fileName)
    {
        var asset = CreateAsset(assetId, fileName, DateTimeOffset.Parse("2026-05-21T12:00:00Z"));
        var absolutePath = Path.Combine(paths.Root, asset.LibraryPath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(absolutePath)!);
        await File.WriteAllTextAsync(absolutePath, "metadata source");
        await new AssetRepository(paths).AddAsync(asset);
        return asset;
    }

    private static Asset CreateAsset(string id, string fileName, DateTimeOffset importedAtUtc)
        => new(
            Id: id,
            MediaType: MediaType.Photo,
            LibraryPath: $"Originals/Unknown/{fileName}",
            OriginalFilename: fileName,
            LibraryFilename: fileName,
            Extension: Path.GetExtension(fileName),
            FileSize: 128,
            ImportedAtUtc: importedAtUtc);

    private static Job CreateJob(string id, string assetId)
    {
        var timestamp = DateTimeOffset.Parse("2026-05-21T12:00:00Z");
        return new Job(
            Id: id,
            JobType: JobTypes.ExtractMetadata,
            Status: JobStatus.Pending,
            CreatedAtUtc: timestamp,
            UpdatedAtUtc: timestamp,
            AssetId: assetId);
    }

    private sealed class FakeExifToolRunner : IExifToolRunner
    {
        private readonly string json;

        public FakeExifToolRunner(string json)
        {
            this.json = json;
        }

        public Task<string> ReadJsonAsync(string filePath, CancellationToken cancellationToken = default)
            => Task.FromResult(json);
    }

    private sealed class ThrowingExifToolRunner : IExifToolRunner
    {
        public Task<string> ReadJsonAsync(string filePath, CancellationToken cancellationToken = default)
            => throw new ExifToolNotFoundException("ExifTool missing.");
    }

    private sealed class SuccessfulMetadataExtractor : IMetadataExtractor
    {
        private readonly string assetId;

        public SuccessfulMetadataExtractor(string assetId)
        {
            this.assetId = assetId;
        }

        public Task<MetadataExtractionResult> ExtractAsync(LibraryPaths paths, Asset asset, CancellationToken cancellationToken = default)
        {
            var metadata = new ExtractedMetadata(
                AssetId: assetId,
                MetadataSource: MetadataSources.ExifTool,
                MetadataConfidence: MetadataConfidence.High.ToString(),
                TakenAtUtc: DateTimeOffset.Parse("2024-03-15T10:34:56Z"),
                Width: 800,
                Height: 600,
                CameraMake: "Pearl",
                RawJson: """{"FileType":"JPEG"}""");
            return Task.FromResult(MetadataExtractionResult.Succeeded(metadata));
        }
    }

    private sealed class FailingMetadataExtractor : IMetadataExtractor
    {
        private readonly string assetId;

        public FailingMetadataExtractor(string assetId)
        {
            this.assetId = assetId;
        }

        public Task<MetadataExtractionResult> ExtractAsync(LibraryPaths paths, Asset asset, CancellationToken cancellationToken = default)
            => Task.FromResult(MetadataExtractionResult.Failed(assetId, "ExifToolNotFound", "ExifTool missing."));
    }
}
