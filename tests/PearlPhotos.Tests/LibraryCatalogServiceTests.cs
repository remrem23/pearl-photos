using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

[Trait("Category", "Slow")]
public sealed class LibraryCatalogServiceTests
{
    [Fact]
    public async Task ListAssetsAsync_lists_imported_assets_with_completed_thumbnail_paths_after_jobs_run()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "photo1.png"));
            TestImageFactory.CreateJpeg(Path.Combine(source, "photo2.jpg"));
            var import = await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);
            await RunThumbnailJobsAsync(paths);

            var assets = await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery());
            var byId = await new LibraryCatalogService().GetAssetViewByIdAsync(paths, assets[0].AssetId);

            Assert.Equal(2, assets.Count);
            Assert.All(assets, asset =>
            {
                Assert.Equal(MediaType.Photo, asset.MediaType);
                Assert.Equal(ThumbnailStatus.Completed, asset.SmallThumbnailStatus);
                Assert.Equal(ThumbnailStatus.Completed, asset.MediumThumbnailStatus);
                Assert.StartsWith($"Cache/Thumbnails/v{ThumbnailRenderer.CacheVersion}/small/", asset.SmallThumbnailPath, StringComparison.Ordinal);
                Assert.StartsWith($"Cache/Thumbnails/v{ThumbnailRenderer.CacheVersion}/medium/", asset.MediumThumbnailPath, StringComparison.Ordinal);
                Assert.False(string.IsNullOrWhiteSpace(asset.ImportSessionId));
                Assert.Equal(import.SessionId, asset.ImportSessionId);
                Assert.Equal(asset.TakenAtUtc ?? asset.ImportedAtUtc, asset.DisplayDateUtc);
                Assert.True(File.Exists(asset.AbsoluteLibraryPath));
            });
            Assert.NotNull(byId);
            Assert.Equal(assets[0].AssetId, byId.AssetId);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task GetAssetDetailsAsync_returns_metadata_hash_thumbnail_and_import_context()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "details.png"));
            var import = await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);
            await RunThumbnailJobsAsync(paths);
            var assetId = import.ImportedAssetIds.Single();
            var metadata = new ExtractedMetadata(
                AssetId: assetId,
                MetadataSource: MetadataSources.ExifTool,
                MetadataConfidence: MetadataConfidence.High.ToString(),
                TakenAtUtc: DateTimeOffset.Parse("2024-03-15T10:34:56Z"),
                Width: 4032,
                Height: 3024,
                DurationMs: 1500,
                CameraMake: "Canon",
                CameraModel: "PearlCam",
                LensModel: "Pearl 50mm",
                GpsLat: 50.1234,
                GpsLon: 8.6789,
                Orientation: "Rotate 90 CW",
                Format: "PNG",
                RawJson: """{"Make":"Canon"}""");
            await new AssetMetadataRepository(paths).UpsertAsync(metadata);
            await new AssetRepository(paths).UpdateMetadataFieldsAsync(
                assetId,
                metadata.TakenAtUtc,
                metadata.Width,
                metadata.Height,
                metadata.DurationMs);

            var service = new LibraryCatalogService();
            var details = await service.GetAssetDetailsAsync(paths, assetId);
            var listed = await service.ListAssetsAsync(paths, new LibraryCatalogQuery());
            var listedAsset = listed.Single(asset => asset.AssetId == assetId);

            Assert.NotNull(details);
            Assert.Equal("details.png", details.OriginalFilename);
            Assert.Equal(MediaType.Photo, details.MediaType);
            Assert.Equal("Canon", details.CameraMake);
            Assert.Equal("PearlCam", details.CameraModel);
            Assert.Equal("Pearl 50mm", details.LensModel);
            Assert.Equal(50.1234, details.GpsLat);
            Assert.Equal(8.6789, details.GpsLon);
            Assert.Equal("PNG", details.Format);
            Assert.Equal(MetadataSources.ExifTool, details.MetadataSource);
            Assert.Equal(MetadataConfidence.High.ToString(), details.MetadataConfidence);
            Assert.Equal(DateTimeOffset.Parse("2024-03-15T10:34:56Z"), details.TakenAtUtc);
            Assert.Equal(4032, details.Width);
            Assert.Equal(3024, details.Height);
            Assert.Equal(1500, details.DurationMs);
            Assert.False(string.IsNullOrWhiteSpace(details.Sha256));
            Assert.Equal(64, details.Sha256.Length);
            Assert.Equal(ThumbnailStatus.Completed, details.SmallThumbnailStatus);
            Assert.Equal(ThumbnailStatus.Completed, details.MediumThumbnailStatus);
            Assert.StartsWith($"Cache/Thumbnails/v{ThumbnailRenderer.CacheVersion}/small/", details.SmallThumbnailPath, StringComparison.Ordinal);
            Assert.StartsWith($"Cache/Thumbnails/v{ThumbnailRenderer.CacheVersion}/medium/", details.MediumThumbnailPath, StringComparison.Ordinal);
            Assert.Equal(import.SessionId, details.ImportSessionId);
            Assert.Equal(Path.GetFileName(source), details.ImportSessionSource);
            Assert.StartsWith("Sidecars/", details.SidecarPath, StringComparison.Ordinal);
            Assert.EndsWith(".json", details.SidecarPath, StringComparison.Ordinal);
            Assert.Equal("Canon", listedAsset.CameraMake);
            Assert.Equal("PearlCam", listedAsset.CameraModel);
            Assert.Equal("PNG", listedAsset.Format);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task GetAssetDetailsAsync_handles_missing_metadata_and_unknown_asset()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "plain.png"));
            var import = await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);

            var service = new LibraryCatalogService();
            var details = await service.GetAssetDetailsAsync(paths, import.ImportedAssetIds.Single());
            var missing = await service.GetAssetDetailsAsync(paths, "missing-asset");

            Assert.NotNull(details);
            Assert.Null(details.CameraMake);
            Assert.Null(details.MetadataSource);
            Assert.False(string.IsNullOrWhiteSpace(details.Sha256));
            Assert.Equal(ThumbnailStatus.Pending, details.SmallThumbnailStatus);
            Assert.Null(missing);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task ListAssetsAsync_excludes_deleted_and_hidden_by_default_and_can_include_them()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await AddAssetAsync(paths, "active", MediaType.Photo, importedAtUtc: "2026-05-21T12:00:00Z");
            await AddAssetAsync(paths, "deleted", MediaType.Photo, importedAtUtc: "2026-05-20T12:00:00Z", isDeleted: true);
            await AddAssetAsync(paths, "hidden", MediaType.Photo, importedAtUtc: "2026-05-19T12:00:00Z", isHidden: true);

            var defaultRows = await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery());
            var allRows = await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(
                IncludeDeleted: true,
                IncludeHidden: true));

            Assert.Single(defaultRows);
            Assert.Equal("active.jpg", defaultRows[0].OriginalFilename);
            Assert.Equal(3, allRows.Count);
            Assert.Contains(allRows, asset => asset.IsDeleted);
            Assert.Contains(allRows, asset => asset.IsHidden);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task ListAssetsAsync_filters_media_type_limit_offset_and_filename_search()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await AddAssetAsync(paths, "alpha", MediaType.Photo, importedAtUtc: "2026-05-21T12:00:00Z");
            await AddAssetAsync(paths, "beta-live", MediaType.LivePhotoStill, importedAtUtc: "2026-05-20T12:00:00Z");
            await AddAssetAsync(paths, "clip", MediaType.Video, importedAtUtc: "2026-05-19T12:00:00Z", extension: ".mov");
            await AddAssetAsync(paths, "raw", MediaType.Raw, importedAtUtc: "2026-05-18T12:00:00Z", extension: ".dng");

            var photos = await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(MediaType: MediaType.Photo));
            var videos = await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(MediaType: MediaType.Video));
            var raw = await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(MediaType: MediaType.Raw));
            var page = await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(Limit: 2, Offset: 1));
            var search = await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(SearchText: "ALP"));

            Assert.Equal(["alpha.jpg", "beta-live.jpg"], photos.Select(asset => asset.OriginalFilename).ToArray());
            Assert.Single(videos);
            Assert.Equal("clip.mov", videos[0].OriginalFilename);
            Assert.Single(raw);
            Assert.Equal("raw.dng", raw[0].OriginalFilename);
            Assert.Equal(["beta-live.jpg", "clip.mov"], page.Select(asset => asset.OriginalFilename).ToArray());
            Assert.Single(search);
            Assert.Equal("alpha.jpg", search[0].OriginalFilename);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task ListAssetsAsync_applies_structured_search_filters_and_sort_modes()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var canonId = await AddAssetAsync(
                paths,
                "canon-trip",
                MediaType.Photo,
                importedAtUtc: "2026-05-21T12:00:00Z",
                takenAtUtc: "2024-03-15T10:00:00Z",
                isFavorite: true);
            var nikonId = await AddAssetAsync(
                paths,
                "nikon-home",
                MediaType.Photo,
                importedAtUtc: "2026-05-20T12:00:00Z",
                takenAtUtc: "2024-05-01T10:00:00Z");
            var videoId = await AddAssetAsync(
                paths,
                "beach-video",
                MediaType.Video,
                importedAtUtc: "2026-05-19T12:00:00Z",
                extension: ".mov");

            await new AssetMetadataRepository(paths).UpsertAsync(new ExtractedMetadata(
                AssetId: canonId,
                MetadataSource: "Test",
                MetadataConfidence: "High",
                CameraMake: "Canon",
                CameraModel: "R5",
                LensModel: "RF 35mm",
                GpsLat: 50.1,
                GpsLon: 8.6,
                Format: "JPEG"));
            await new AssetMetadataRepository(paths).UpsertAsync(new ExtractedMetadata(
                AssetId: nikonId,
                MetadataSource: "Test",
                MetadataConfidence: "High",
                CameraMake: "Nikon",
                CameraModel: "Zf",
                Format: "JPEG"));

            var session = new ImportSession(
                Id: "import-structured",
                SourceType: ImportSourceType.Folder.ToString(),
                Status: ImportSessionStatus.Completed,
                StartedAtUtc: DateTimeOffset.Parse("2026-05-21T12:00:00Z"));
            await new ImportSessionRepository(paths).AddAsync(session);
            await new ImportSessionItemRepository(paths).AddAsync(new ImportSessionItem(
                Id: AssetId.New().Value,
                SessionId: session.Id,
                SourceName: "canon-trip.jpg",
                Status: ImportItemStatus.Imported,
                AssetId: canonId));

            var service = new LibraryCatalogService();
            var dateFiltered = await service.ListAssetsAsync(paths, new LibraryCatalogQuery(
                DateFromUtc: DateTimeOffset.Parse("2024-03-01T00:00:00Z"),
                DateToUtc: DateTimeOffset.Parse("2024-03-31T23:59:59Z")));
            var importedFiltered = await service.ListAssetsAsync(paths, new LibraryCatalogQuery(
                ImportedFromUtc: DateTimeOffset.Parse("2026-05-20T00:00:00Z"),
                ImportedToUtc: DateTimeOffset.Parse("2026-05-21T23:59:59Z"),
                SortMode: LibraryCatalogSortMode.ImportedOldestFirst));
            var cameraFiltered = await service.ListAssetsAsync(paths, new LibraryCatalogQuery(CameraMake: "canon"));
            var cameraSearch = await service.ListAssetsAsync(paths, new LibraryCatalogQuery(SearchText: "rf 35"));
            var gpsFiltered = await service.ListAssetsAsync(paths, new LibraryCatalogQuery(HasGps: true));
            var favorites = await service.ListAssetsAsync(paths, new LibraryCatalogQuery(IsFavorite: true));
            var sessionFiltered = await service.ListAssetsAsync(paths, new LibraryCatalogQuery(ImportSessionId: session.Id));
            var filenameSort = await service.ListAssetsAsync(paths, new LibraryCatalogQuery(SortMode: LibraryCatalogSortMode.FilenameAscending));

            Assert.Equal(canonId, Assert.Single(dateFiltered).AssetId);
            Assert.Equal([nikonId, canonId], importedFiltered.Select(asset => asset.AssetId).ToArray());
            Assert.Equal(canonId, Assert.Single(cameraFiltered).AssetId);
            Assert.Equal(canonId, Assert.Single(cameraSearch).AssetId);
            Assert.Equal(canonId, Assert.Single(gpsFiltered).AssetId);
            Assert.Equal(canonId, Assert.Single(favorites).AssetId);
            Assert.Equal(canonId, Assert.Single(sessionFiltered).AssetId);
            Assert.Equal(["beach-video.mov", "canon-trip.jpg", "nikon-home.jpg"], filenameSort.Select(asset => asset.OriginalFilename).ToArray());
            Assert.DoesNotContain(favorites, asset => asset.AssetId == videoId);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task GetTimelineAsync_groups_by_taken_date_then_imported_date_and_orders_descending()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await AddAssetAsync(
                paths,
                "taken",
                MediaType.Photo,
                importedAtUtc: "2026-05-19T12:00:00Z",
                takenAtUtc: "2026-05-20T08:00:00Z");
            await AddAssetAsync(
                paths,
                "same-taken-day",
                MediaType.Photo,
                importedAtUtc: "2026-05-18T12:00:00Z",
                takenAtUtc: "2026-05-20T10:00:00Z");
            await AddAssetAsync(paths, "fallback", MediaType.Photo, importedAtUtc: "2026-05-19T14:00:00Z");

            var groups = await new LibraryCatalogService().GetTimelineAsync(paths, new LibraryCatalogQuery());

            Assert.Equal(["2026-05-20", "2026-05-19"], groups.Select(group => group.DateKey).ToArray());
            Assert.Equal(2, groups[0].Items.Count);
            Assert.Equal("2026-05-20", groups[0].DisplayLabel);
            Assert.Contains(groups[0].Items, asset => asset.OriginalFilename == "taken.jpg");
            Assert.Contains(groups[1].Items, asset => asset.OriginalFilename == "fallback.jpg");
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task ListRecentImportsAsync_orders_sessions_newest_first_and_reports_duplicate_counts()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "photo1.png"));
            TestImageFactory.CreateJpeg(Path.Combine(source, "photo2.jpg"));
            var executor = new FolderImportExecutor();
            var first = await executor.PlanAndExecuteAsync(paths, source);
            var second = await executor.PlanAndExecuteAsync(paths, source);

            var sessions = await new LibraryCatalogService().ListRecentImportsAsync(paths);

            Assert.Equal(2, sessions.Count);
            Assert.Equal(second.SessionId, sessions[0].SessionId);
            Assert.Equal(first.SessionId, sessions[1].SessionId);
            Assert.Equal(0, sessions[0].ImportedCount);
            Assert.Equal(2, sessions[0].SkippedDuplicates);
            Assert.Equal(2, sessions[1].ImportedCount);
            Assert.Equal(0, sessions[1].SkippedDuplicates);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task ListAssetsByImportSessionAsync_returns_only_assets_imported_by_that_session()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "photo1.png"));
            TestImageFactory.CreateJpeg(Path.Combine(source, "photo2.jpg"));
            var executor = new FolderImportExecutor();
            var first = await executor.PlanAndExecuteAsync(paths, source);
            var second = await executor.PlanAndExecuteAsync(paths, source);

            var firstAssets = await new LibraryCatalogService().ListAssetsByImportSessionAsync(paths, first.SessionId, limit: 1);
            var firstAssetsOffset = await new LibraryCatalogService().ListAssetsByImportSessionAsync(paths, first.SessionId, limit: 1, offset: 1);
            var duplicateAssets = await new LibraryCatalogService().ListAssetsByImportSessionAsync(paths, second.SessionId);
            var unknown = await new LibraryCatalogService().ListAssetsByImportSessionAsync(paths, "unknown-session");

            Assert.Single(firstAssets);
            Assert.Single(firstAssetsOffset);
            Assert.NotEqual(firstAssets[0].AssetId, firstAssetsOffset[0].AssetId);
            Assert.Empty(duplicateAssets);
            Assert.Empty(unknown);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task GetSummaryAsync_counts_assets_media_thumbnails_and_sessions()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "photo1.png"));
            TestImageFactory.CreateJpeg(Path.Combine(source, "photo2.jpg"));
            await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);
            await RunThumbnailJobsAsync(paths);
            await AddAssetAsync(paths, "clip", MediaType.Video, importedAtUtc: "2026-05-19T12:00:00Z", extension: ".mov");
            await AddAssetAsync(paths, "raw", MediaType.Raw, importedAtUtc: "2026-05-18T12:00:00Z", extension: ".dng");
            await AddAssetAsync(paths, "deleted", MediaType.Photo, importedAtUtc: "2026-05-17T12:00:00Z", isDeleted: true);
            await AddAssetAsync(paths, "hidden", MediaType.Photo, importedAtUtc: "2026-05-16T12:00:00Z", isHidden: true);

            var summary = await new LibraryCatalogService().GetSummaryAsync(paths);

            Assert.Equal(5, summary.TotalAssets);
            // T121: the RAW file is one of the photos (Home showed photos + videos without RAW).
            Assert.Equal(4, summary.PhotosCount);
            Assert.Equal(1, summary.VideosCount);
            Assert.Equal(1, summary.RawCount);
            Assert.Equal(1, summary.DeletedCount);
            Assert.Equal(1, summary.HiddenCount);
            Assert.Equal(2, summary.CompletedSmallThumbnailsCount);
            Assert.Equal(2, summary.CompletedMediumThumbnailsCount);
            Assert.Equal(1, summary.RecentImportSessionsCount);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Viewer_read_model_reports_photo_video_missing_and_unsupported_modes()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await AddAssetAsync(paths, "photo", MediaType.Photo, importedAtUtc: "2026-05-21T12:00:00Z", extension: ".jpg");
            await AddAssetAsync(paths, "clip", MediaType.Video, importedAtUtc: "2026-05-20T12:00:00Z", extension: ".mov");
            await AddAssetAsync(paths, "raw", MediaType.Raw, importedAtUtc: "2026-05-19T12:00:00Z", extension: ".dng");
            await AddAssetAsync(paths, "missing", MediaType.Photo, importedAtUtc: "2026-05-18T12:00:00Z", extension: ".jpg");

            var service = new LibraryCatalogService();
            var assets = await service.ListAssetsAsync(paths, new LibraryCatalogQuery(IncludeLivePhotoComponents: true));
            var missing = assets.Single(asset => asset.OriginalFilename == "missing.jpg");
            File.Delete(missing.AbsoluteLibraryPath!);

            var photo = await service.GetViewerAssetAsync(paths, assets.Single(asset => asset.OriginalFilename == "photo.jpg").AssetId);
            var video = await service.GetViewerAssetAsync(paths, assets.Single(asset => asset.OriginalFilename == "clip.mov").AssetId);
            var raw = await service.GetViewerAssetAsync(paths, assets.Single(asset => asset.OriginalFilename == "raw.dng").AssetId);
            var missingViewer = await service.GetViewerAssetAsync(paths, missing.AssetId);

            Assert.Equal(ViewerMode.Photo, photo?.ViewerMode);
            Assert.True(photo?.CanLoadOriginal);
            Assert.Equal(ViewerMode.Video, video?.ViewerMode);
            Assert.Equal(ViewerMode.Unsupported, raw?.ViewerMode);
            Assert.False(raw?.CanLoadOriginal);
            Assert.Equal(ViewerMode.Missing, missingViewer?.ViewerMode);
            Assert.True(missingViewer?.MissingOriginal);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Viewer_navigation_matches_catalog_query_and_skips_complete_live_photo_motion_component()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var stillId = await AddAssetAsync(paths, "IMG_7001", MediaType.Photo, importedAtUtc: "2026-05-21T12:00:00Z", extension: ".JPG");
            var motionId = await AddAssetAsync(paths, "IMG_7001", MediaType.Video, importedAtUtc: "2026-05-21T12:00:01Z", extension: ".MOV");
            await AddAssetAsync(paths, "alpha", MediaType.Photo, importedAtUtc: "2026-05-20T12:00:00Z", extension: ".jpg");
            await new LivePhotoRepository(paths).UpsertAsync(new LivePhoto(
                Id: "pair-7001",
                StillAssetId: stillId,
                MotionAssetId: motionId,
                ContentIdentifier: "content-7001",
                PairingMethod: LivePhotoPairingMethod.ContentIdentifier,
                PairingConfidenceScore: 100,
                Status: LivePhotoPairingStatus.Complete,
                CreatedAtUtc: DateTimeOffset.UtcNow,
                UpdatedAtUtc: DateTimeOffset.UtcNow));

            var service = new LibraryCatalogService();
            var defaultAssets = await service.ListAssetsAsync(paths, new LibraryCatalogQuery());
            var allAssets = await service.ListAssetsAsync(paths, new LibraryCatalogQuery(IncludeLivePhotoComponents: true));
            var liveStill = defaultAssets.Single(asset => asset.OriginalFilename == "IMG_7001.JPG");
            var liveMotion = allAssets.Single(asset => asset.OriginalFilename == "IMG_7001.MOV");
            var liveViewer = await service.GetViewerAssetAsync(paths, liveStill.AssetId);
            var motionViewer = await service.GetViewerAssetAsync(paths, liveMotion.AssetId);
            var navigation = await service.GetNavigationContextAsync(paths, new LibraryCatalogQuery(Limit: 20), liveStill.AssetId);
            var searchNavigation = await service.GetNavigationContextAsync(
                paths,
                new LibraryCatalogQuery(SearchText: "alpha", Limit: 20),
                defaultAssets.Single(asset => asset.OriginalFilename == "alpha.jpg").AssetId);

            Assert.Equal(2, defaultAssets.Count);
            Assert.Equal(3, allAssets.Count);
            Assert.Equal(ViewerMode.LivePhoto, liveViewer?.ViewerMode);
            Assert.Equal(liveMotion.AssetId, liveViewer?.LivePhotoMotionAssetId);
            Assert.Equal(ViewerMode.Video, motionViewer?.ViewerMode);
            Assert.Equal(2, navigation.TotalCount);
            Assert.DoesNotContain(liveMotion.AssetId, new[] { navigation.PreviousAssetId, navigation.NextAssetId });
            Assert.Equal(1, searchNavigation.TotalCount);
            Assert.Contains("search=\"alpha\"", searchNavigation.QuerySummary);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task GetDateTimelineAsync_indexes_the_full_filtered_catalog_independent_of_page_limit()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await AddAssetAsync(paths, "newest", MediaType.Photo, "2026-05-21T12:00:00Z", "2025-10-01T12:00:00Z", isFavorite: true);
            await AddAssetAsync(paths, "middle-a", MediaType.Photo, "2026-05-20T12:00:00Z", "2024-06-01T12:00:00Z", isFavorite: true);
            await AddAssetAsync(paths, "middle-b", MediaType.Photo, "2026-05-19T12:00:00Z", "2024-01-01T12:00:00Z");
            await AddAssetAsync(paths, "old-video", MediaType.Video, "2026-05-18T12:00:00Z", "2022-03-01T12:00:00Z", extension: ".mov");

            var service = new LibraryCatalogService();
            var newest = await service.GetDateTimelineAsync(
                paths,
                new LibraryCatalogQuery(Limit: 1, SortMode: LibraryCatalogSortMode.NewestFirst));
            var oldest = await service.GetDateTimelineAsync(
                paths,
                new LibraryCatalogQuery(Limit: 1, SortMode: LibraryCatalogSortMode.OldestFirst));
            var favorites = await service.GetDateTimelineAsync(
                paths,
                new LibraryCatalogQuery(Limit: 1, IsFavorite: true));

            Assert.Equal([2025, 2024, 2024, 2022], newest.Select(entry => entry.Year));
            Assert.Equal([10, 6, 1, 3], newest.Select(entry => entry.Month));
            Assert.All(newest, entry => Assert.Equal(4, entry.TotalCount));
            Assert.Equal([0L, 1L, 2L, 3L], newest.Select(entry => entry.StartIndex));
            Assert.Equal([2022, 2024, 2024, 2025], oldest.Select(entry => entry.Year));
            Assert.Equal([2025, 2024], favorites.Select(entry => entry.Year));
            Assert.All(favorites, entry => Assert.Equal(2, entry.TotalCount));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    private static async Task RunThumbnailJobsAsync(LibraryPaths paths)
        => await ThumbnailDrain.RunAsync(paths);

    private static async Task<string> AddAssetAsync(
        LibraryPaths paths,
        string name,
        MediaType mediaType,
        string importedAtUtc,
        string? takenAtUtc = null,
        string extension = ".jpg",
        bool isDeleted = false,
        bool isHidden = false,
        bool isFavorite = false)
    {
        var assetId = AssetId.New().Value;
        var fileName = $"{name}{extension}";
        var relativePath = $"Originals/Unknown/{fileName}";
        var absolutePath = Path.Combine(paths.Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(absolutePath)!);
        await File.WriteAllTextAsync(absolutePath, name);
        var asset = new Asset(
            Id: assetId,
            MediaType: mediaType,
            LibraryPath: relativePath,
            OriginalFilename: fileName,
            LibraryFilename: fileName,
            Extension: extension,
            FileSize: new FileInfo(absolutePath).Length,
            ImportedAtUtc: DateTimeOffset.Parse(importedAtUtc),
            TakenAtUtc: takenAtUtc is null ? null : DateTimeOffset.Parse(takenAtUtc),
            IsFavorite: isFavorite,
            IsDeleted: isDeleted,
            IsHidden: isHidden);
        await new AssetRepository(paths).AddAsync(asset);
        return assetId;
    }

}
