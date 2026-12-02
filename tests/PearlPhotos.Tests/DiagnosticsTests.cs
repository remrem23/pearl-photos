using PearlPhotos.Core;
using PearlPhotos.Diagnostics;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

public sealed class DiagnosticsTests
{
    [Fact]
    public void Diagnostic_row_keeps_recommendation_and_short_asset_context_together()
    {
        var row = new DiagnosticEventRowViewModel(new DiagnosticEventView(
            Id: "event-1",
            Severity: DiagnosticSeverity.Warning,
            Module: DiagnosticModules.Metadata,
            EventCode: DiagnosticEventCodes.ExifToolNotFound,
            Message: "Optional metadata could not be read.",
            CreatedAtUtc: DateTimeOffset.UtcNow,
            AssetId: "asset-abcdef012345",
            Recommendation: "Retry the metadata job."));

        Assert.Equal("Retry the metadata job. · Asset asset-abcdef", row.DetailsLine);

        var generalRow = new DiagnosticEventRowViewModel(new DiagnosticEventView(
            Id: "event-2",
            Severity: DiagnosticSeverity.Info,
            Module: DiagnosticModules.Library,
            EventCode: DiagnosticEventCodes.LibraryOpened,
            Message: "Library opened.",
            CreatedAtUtc: DateTimeOffset.UtcNow));
        Assert.Equal(string.Empty, generalRow.DetailsLine);
    }

    [Fact]
    public async Task DiagnosticEventWriter_writes_events_and_swallows_write_failures()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var repository = new DiagnosticEventRepository(paths);
            var writer = new DiagnosticEventWriter(repository.AddAsync);

            await writer.InfoAsync(DiagnosticModules.Library, DiagnosticEventCodes.LibraryOpened, "Library opened.");
            await writer.WarningAsync(DiagnosticModules.Import, DiagnosticEventCodes.FileSkippedDuplicate, "Duplicate skipped.");
            await writer.ErrorAsync(DiagnosticModules.Jobs, DiagnosticEventCodes.JobFailed, "Job failed.", operationId: "job-1");
            await new DiagnosticEventWriter((_, _) => throw new IOException("diagnostic store unavailable"))
                .ErrorAsync(DiagnosticModules.Storage, DiagnosticEventCodes.DatabaseValidationFailed, "Should not throw.");

            var recent = await repository.ListRecentAsync(10);
            var written = recent
                .Where(item => item.EventCode is DiagnosticEventCodes.LibraryOpened
                    or DiagnosticEventCodes.FileSkippedDuplicate
                    or DiagnosticEventCodes.JobFailed)
                .ToArray();
            Assert.Equal(3, written.Length);
            Assert.Contains(written, item => item.EventCode == DiagnosticEventCodes.LibraryOpened);
            Assert.Contains(written, item => item.Severity == DiagnosticSeverity.Error);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task DiagnosticService_returns_summary_and_exports_privacy_safe_report()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var writer = new DiagnosticEventWriter(new DiagnosticEventRepository(paths).AddAsync);
            var service = new DiagnosticService();
            var baseline = await service.GetSummaryAsync(paths);
            await writer.InfoAsync(DiagnosticModules.Library, DiagnosticEventCodes.LibraryOpened, "Library opened.");
            await writer.WarningAsync(DiagnosticModules.Import, DiagnosticEventCodes.FileSkippedDuplicate, "Duplicate skipped.");
            await writer.ErrorAsync(DiagnosticModules.Metadata, DiagnosticEventCodes.ExifToolNotFound, "ExifTool missing.");

            var summary = await service.GetSummaryAsync(paths);
            var errors = await service.ListErrorsAsync(paths, 10);
            var reportPath = await service.ExportReportAsync(paths, new DiagnosticExportOptions());
            var report = await File.ReadAllTextAsync(reportPath);
            var reportWithPaths = await File.ReadAllTextAsync(
                await service.ExportReportAsync(paths, new DiagnosticExportOptions(IncludeFilePaths: true)));

            Assert.Equal(3, summary.TotalEvents - baseline.TotalEvents);
            Assert.Equal(1, summary.InfoCount - baseline.InfoCount);
            Assert.Equal(1, summary.WarningCount - baseline.WarningCount);
            Assert.Equal(1, summary.ErrorCount - baseline.ErrorCount);
            Assert.Single(errors);
            Assert.Equal(DiagnosticEventCodes.ExifToolNotFound, errors[0].EventCode);
            Assert.True(File.Exists(reportPath));
            Assert.DoesNotContain(paths.Root, report, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("raw_json", report, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("OCR", report, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("FaceEmbedding", report, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(paths.Root.Replace("\\", "\\\\"), reportWithPaths, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task Import_jobs_metadata_and_trash_write_useful_diagnostics()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "diagnostic.png"));

            var executor = new FolderImportExecutor();
            var first = await executor.PlanAndExecuteAsync(paths, source);
            var second = await executor.PlanAndExecuteAsync(paths, source);
            var assetId = first.ImportedAssetIds.Single();

            var runner = new JobRunner(
                paths,
                [
                    new ExtractMetadataJobHandler(paths, metadataExtractor: new FailingMetadataExtractor())
                ],
                skipUnhandledJobs: false);
            await runner.RunPendingAsync(10);
            await ThumbnailDrain.RunAsync(paths);

            var trashService = new TrashService();
            await trashService.MoveToTrashAsync(paths, assetId, "diagnostics-test");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                trashService.PermanentlyDeleteAsync(paths, assetId, confirmPermanentDelete: false));

            var events = await new DiagnosticService().ListRecentAsync(paths, 200);

            Assert.Equal(1, second.SkippedDuplicates);
            Assert.Contains(events, item => item.EventCode == DiagnosticEventCodes.ImportCompleted);
            Assert.Contains(events, item => item.EventCode == DiagnosticEventCodes.ImportDuplicateSkipped);
            Assert.Equal(ThumbnailStatus.Completed, (await new ThumbnailRepository(paths).GetAsync(assetId))?.SmallStatus);
            Assert.Contains(events, item => item.EventCode == DiagnosticEventCodes.ExifToolNotFound);
            Assert.Contains(events, item => item.EventCode == DiagnosticEventCodes.AssetMovedToTrash);
            Assert.Contains(events, item => item.EventCode == DiagnosticEventCodes.PermanentDeleteRefused);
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
        {
            _ = paths;
            _ = cancellationToken;
            return Task.FromResult(MetadataExtractionResult.Failed(
                asset.Id,
                DiagnosticEventCodes.ExifToolNotFound,
                "ExifTool missing for diagnostics test."));
        }
    }
}
