using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Diagnostics;
using PearlPhotos.Import;
using PearlPhotos.Indexing;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

public sealed class SkeletonTests
{
    [Fact]
    public void Core_domain_types_can_be_instantiated()
    {
        var importedUtc = DateTimeOffset.Parse("2026-05-20T00:00:00Z");
        var assetId = AssetId.New();
        var assetFileName = new AssetFileName("photo.jpg", ".jpg", "photo");
        var assetLayout = new AssetFileLayout(
            assetId,
            "photo.jpg",
            "20260520_import_asset.jpg",
            "Originals/Unknown/20260520_import_asset.jpg",
            "C:/library/Originals/Unknown/20260520_import_asset.jpg",
            "Sidecars/Unknown/20260520_import_asset.jpg.json",
            "C:/library/Sidecars/Unknown/20260520_import_asset.jpg.json");
        var sidecar = new AssetSidecar(assetId, "photo.jpg", assetLayout.LibraryFilename, assetLayout.RelativeOriginalsPath, importedUtc, MediaType.Photo, 1234);
        var asset = new Asset(
            Id: "asset-1",
            MediaType: MediaType.Photo,
            LibraryPath: "Originals/2026/05/asset-1.jpg",
            OriginalFilename: "photo.jpg",
            LibraryFilename: "asset-1.jpg",
            Extension: ".jpg",
            FileSize: 1234,
            ImportedAtUtc: importedUtc);
        var session = new ImportSession(
            Id: "session-1",
            SourceType: "folder",
            Status: ImportSessionStatus.Running,
            StartedAtUtc: importedUtc,
            SourceName: "Test Folder",
            TotalFound: 1);
        var item = new ImportSessionItem(
            Id: "item-1",
            SessionId: session.Id,
            SourceName: "photo.jpg",
            Status: ImportItemStatus.Pending,
            SourcePath: "C:/source/photo.jpg");
        var metadata = new MediaMetadata(asset.Id, CameraMake: "Pearl Camera");
        var hash = new AssetHash(asset.Id, "sha256", new string('a', 64), importedUtc);
        var thumbnail = new ThumbnailInfo(asset.Id, ThumbnailStatus.Pending, ThumbnailStatus.Pending, ThumbnailStatus.Pending, importedUtc);
        var assetView = new LibraryAssetView(
            asset.Id,
            asset.MediaType,
            asset.OriginalFilename,
            asset.LibraryFilename,
            asset.LibraryPath,
            null,
            asset.FileSize,
            asset.TakenAtUtc,
            asset.ImportedAtUtc,
            asset.Width,
            asset.Height,
            asset.DurationMs,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            asset.IsFavorite,
            asset.IsHidden,
            asset.IsDeleted,
            null,
            ThumbnailStatus.Pending,
            null,
            ThumbnailStatus.Pending,
            session.Id,
            asset.ImportedAtUtc);
        var assetDetails = new AssetDetailsView(
            asset.Id,
            asset.MediaType,
            asset.OriginalFilename,
            asset.LibraryFilename,
            asset.LibraryPath,
            null,
            asset.FileSize,
            asset.ImportedAtUtc,
            asset.TakenAtUtc,
            asset.ModifiedAtUtc,
            asset.Width,
            asset.Height,
            asset.DurationMs,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            hash.HashValue,
            null,
            ThumbnailStatus.Pending,
            null,
            ThumbnailStatus.Pending,
            session.Id,
            session.SourceName,
            "Sidecars/2026/05/asset-1.jpg.json",
            asset.IsDeleted,
            asset.IsHidden,
            asset.IsFavorite);
        var timelineGroup = new LibraryTimelineGroup("2026-05-20", 2026, 5, 20, "2026-05-20", [assetView]);
        var recentImport = new RecentImportView(session.Id, session.SourceType, session.SourceName, session.SourcePath, session.Status, session.StartedAtUtc, session.FinishedAtUtc, session.TotalFound, session.ImportedCount, session.SkippedDuplicates, session.ErrorCount);
        var catalogQuery = new LibraryCatalogQuery(MediaType: MediaType.Photo, Limit: 10);
        var catalogSummary = new LibraryCatalogSummary(1, 1, 0, 0, 0, 0, 0, 0, 1);
        var trashItem = new TrashItem("trash-1", asset.Id, importedUtc, OriginalLocation: asset.LibraryPath);
        var trashItemView = new TrashItemView(
            trashItem.Id,
            asset.Id,
            asset.OriginalFilename,
            asset.MediaType,
            asset.FileSize,
            importedUtc,
            asset.LibraryPath,
            "test",
            null,
            ThumbnailStatus.Pending,
            null,
            ThumbnailStatus.Pending,
            asset.LibraryPath,
            null,
            "Sidecars/2026/05/asset-1.jpg.json");
        var library = new LibraryInfo("library-info", LibraryId.New(), 1, importedUtc);
        var job = new Job("job-1", JobTypes.ExtractMetadata, JobStatus.Pending, importedUtc, importedUtc, AssetId: asset.Id);
        var diagnosticEvent = new DiagnosticEvent("event-1", DiagnosticSeverity.Info, "storage", "TEST", "Test event", importedUtc);

        Assert.Equal("asset-1", asset.Id);
        Assert.False(string.IsNullOrWhiteSpace(assetId.Value));
        Assert.Equal(".jpg", assetFileName.Extension);
        Assert.Equal(assetId, assetLayout.AssetId);
        Assert.Equal(assetLayout.RelativeOriginalsPath, sidecar.RelativeOriginalsPath);
        Assert.Equal("session-1", session.Id);
        Assert.Equal("item-1", item.Id);
        Assert.Equal("Pearl Camera", metadata.CameraMake);
        Assert.Equal("sha256", hash.HashType);
        Assert.Equal(ThumbnailStatus.Pending, thumbnail.SmallStatus);
        Assert.Equal(asset.Id, assetView.AssetId);
        Assert.Equal(hash.HashValue, assetDetails.Sha256);
        Assert.Equal("2026-05-20", timelineGroup.DateKey);
        Assert.Equal(session.Id, recentImport.SessionId);
        Assert.Equal(MediaType.Photo, catalogQuery.MediaType);
        Assert.Equal(1, catalogSummary.TotalAssets);
        Assert.Equal(asset.LibraryPath, trashItem.OriginalLocation);
        Assert.Equal(asset.Id, trashItemView.AssetId);
        Assert.Contains("Cache/Thumbnails", LibraryInfo.RequiredFolders);
        Assert.Equal(JobTypes.ExtractMetadata, job.JobType);
        Assert.True(JobTypes.IsKnown(JobTypes.PairLivePhoto));
        Assert.False(JobTypes.IsKnown(JobTypes.GenerateMediumThumbnail));
        Assert.Equal("TEST", diagnosticEvent.EventCode);
    }

    [Fact]
    public void Assembly_markers_exist_for_all_documented_modules()
    {
        var markerTypes = new[]
        {
            typeof(PearlPhotos.App.AssemblyMarker),
            typeof(PearlPhotos.Desktop.AssemblyMarker),
            typeof(PearlPhotos.Core.AssemblyMarker),
            typeof(PearlPhotos.Storage.AssemblyMarker),
            typeof(PearlPhotos.Import.AssemblyMarker),
            typeof(PearlPhotos.Media.AssemblyMarker),
            typeof(PearlPhotos.Workers.AssemblyMarker),
            typeof(PearlPhotos.Indexing.AssemblyMarker),
            typeof(PearlPhotos.Diagnostics.AssemblyMarker)
        };

        Assert.All(markerTypes, type => Assert.NotNull(type.Assembly.GetName().Name));
    }

    [Fact]
    public void Module_interfaces_represent_the_documented_boundaries()
    {
        Assert.True(typeof(IStorageService).IsInterface);
        Assert.True(typeof(ILibraryLayoutService).IsInterface);
        Assert.True(typeof(ILibraryManifestService).IsInterface);
        Assert.True(typeof(ILibraryDatabaseService).IsInterface);
        Assert.True(typeof(IDatabaseConnectionFactory).IsInterface);
        Assert.True(typeof(IAssetRepository).IsInterface);
        Assert.True(typeof(IAssetHashRepository).IsInterface);
        Assert.True(typeof(IThumbnailRepository).IsInterface);
        Assert.True(typeof(ITrashRepository).IsInterface);
        Assert.True(typeof(ITrashService).IsInterface);
        Assert.True(typeof(ILibraryCatalogService).IsInterface);
        Assert.True(typeof(IJobRepository).IsInterface);
        Assert.True(typeof(IImportSessionRepository).IsInterface);
        Assert.True(typeof(IImportSessionItemRepository).IsInterface);
        Assert.True(typeof(IDiagnosticEventRepository).IsInterface);
        Assert.True(typeof(IAssetFileLayoutService).IsInterface);
        Assert.True(typeof(IAssetSidecarService).IsInterface);
        Assert.True(typeof(IStagingPathService).IsInterface);
        Assert.True(typeof(IImportSource).IsInterface);
        Assert.True(typeof(ISupportedMediaTypePolicy).IsInterface);
        Assert.True(typeof(IFolderImportScanner).IsInterface);
        Assert.True(typeof(IFastFingerprintService).IsInterface);
        Assert.True(typeof(IFolderImportPlanner).IsInterface);
        Assert.True(typeof(IFolderImportExecutor).IsInterface);
        Assert.True(typeof(IMediaMetadataReader).IsInterface);
        Assert.True(typeof(IFileHashService).IsInterface);
        Assert.True(typeof(IThumbnailPathService).IsInterface);
        Assert.True(typeof(IThumbnailGenerator).IsInterface);
        Assert.True(typeof(IBackgroundJobRunner).IsInterface);
        Assert.True(typeof(IJobQueue).IsInterface);
        Assert.True(typeof(IJobHandler).IsInterface);
        Assert.True(typeof(IJobRunner).IsInterface);
        Assert.True(typeof(ISearchService).IsInterface);
        Assert.True(typeof(IDiagnosticEventWriter).IsInterface);
    }
}
