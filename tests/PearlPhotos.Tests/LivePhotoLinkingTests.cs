using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>Regression tests for Live Photo pairing, the logical Live Photo asset and its migration.</summary>
[Trait("Category", "Slow")]
public sealed class LivePhotoLinkingTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task Apple_identifier_pairs_still_and_movie_even_with_unrelated_names()
    {
        var id = LivePhotoFixtures.NewIdentifier();
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "import_4de5c047.jpg"), id);
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "import_bba3674b.mov"), id);
        });

        var result = await new LivePhotoLinker().LinkAsync(fixture.Paths);

        Assert.Equal(1, result.StrongMatches);
        Assert.Equal(1, result.PairsCompleted);
        var pair = Assert.Single(await new LivePhotoRepository(fixture.Paths).ListAsync());
        Assert.Equal(LivePhotoPairingStatus.Complete, pair.Status);
        Assert.Equal(LivePhotoPairingMethod.ContentIdentifier, pair.PairingMethod);
        Assert.Equal(id, pair.ContentIdentifier);
    }

    [Fact]
    public async Task Same_name_without_matching_evidence_is_not_paired()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            // Conflicting Apple identifiers.
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_1000.JPG"), LivePhotoFixtures.NewIdentifier());
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_1000.MOV"), LivePhotoFixtures.NewIdentifier());
            // A regular video that happens to share a photo's name.
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_2000.JPG"), null);
            LivePhotoFixtures.CreatePlainVideo(Path.Combine(root, "IMG_2000.MOV"));
            // Live Photo markers but captured a minute apart.
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_3000.JPG"), null, captureTime: "2021:01:09 14:04:12");
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_3000.MOV"), null);
        });

        var result = await new LivePhotoLinker().LinkAsync(fixture.Paths);

        Assert.Equal(0, result.PairsCompleted);
        Assert.DoesNotContain(await new LivePhotoRepository(fixture.Paths).ListAsync(), pair => pair.Status == LivePhotoPairingStatus.Complete);
        Assert.Equal(6, (await fixture.ListCatalogAsync()).Count);
        Assert.Contains(result.AmbiguousReasons, reason => reason.Contains("identifiers differ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Name_folder_time_and_motion_markers_pair_without_identifiers()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_4000.JPG"), null);
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_4000.MOV"), null);
        });

        var result = await new LivePhotoLinker().LinkAsync(fixture.Paths);

        Assert.Equal(1, result.FallbackMatches);
        var pair = Assert.Single(await new LivePhotoRepository(fixture.Paths).ListAsync());
        Assert.Equal(LivePhotoPairingMethod.FilenameAndTimestamp, pair.PairingMethod);
    }

    [Fact]
    public void Live_photo_info_in_a_regular_iPhone_video_is_not_a_Live_Photo_marker()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var regular = Path.Combine(root, "IMG_1133.MOV");
            var motion = Path.Combine(root, "IMG_9930.MOV");
            LivePhotoFixtures.CreateRegularIPhoneVideo(regular);
            LivePhotoFixtures.CreateMotion(motion, null);

            var video = AppleLivePhotoMetadataReader.ReadMotion(regular);
            Assert.Null(video.ReadError);
            Assert.True(video.HasLivePhotoInfo);
            Assert.False(video.HasStillImageTime);
            Assert.Null(video.ContentIdentifier);
            Assert.Equal(4_000, video.DurationMs);
            Assert.Equal(new DateTimeOffset(2021, 1, 9, 14, 3, 12, TimeSpan.FromHours(2)), video.CreationDate);
            Assert.False(video.LooksLikeLivePhotoMotion);
            Assert.True(AppleLivePhotoMetadataReader.ReadMotion(motion).LooksLikeLivePhotoMotion);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Regular_iPhone_video_with_the_name_and_capture_time_of_a_photo_stays_a_visible_video()
    {
        // 114 regular iPhone XS videos in the user's library carry com.apple.quicktime.live-photo-info. A short one
        // next to a photo of the same name and time used to qualify as a fallback pair, which hides the video.
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_5000.JPG"), null);
            LivePhotoFixtures.CreateRegularIPhoneVideo(Path.Combine(root, "IMG_5000.MOV"), seconds: 4);
        });

        var result = await new LivePhotoLinker().LinkAsync(fixture.Paths);

        Assert.Equal(0, result.PairsCompleted);
        Assert.DoesNotContain(await new LivePhotoRepository(fixture.Paths).ListAsync(), pair => pair.Status == LivePhotoPairingStatus.Complete);
        var catalog = await fixture.ListCatalogAsync();
        Assert.Equal(2, catalog.Count);
        var video = Assert.Single(catalog, asset => asset.MediaType == MediaType.Video);
        Assert.Equal("IMG_5000.MOV", video.OriginalFilename);
        Assert.All(catalog, asset => Assert.False(asset.IsLivePhoto));
    }

    [Fact]
    public async Task Movie_evidence_cached_by_an_earlier_build_is_read_again()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_5000.JPG"), null);
            LivePhotoFixtures.CreateRegularIPhoneVideo(Path.Combine(root, "IMG_5000.MOV"), seconds: 4);
        });
        var movieId = await fixture.AssetIdAsync("IMG_5000.MOV");
        var moviePath = Path.Combine(fixture.SourceRoot, "IMG_5000.MOV");
        // What the previous build stored for this file: Live Photo markers, keyed by the plain file fingerprint.
        await new LivePhotoLinkStore(fixture.Paths).SaveEvidenceAsync(
        [
            new LivePhotoEvidenceRow(
                movieId, ThumbnailCacheLayout.TryFingerprint(moviePath)!, "Motion", null, true, null, null,
                new DateTimeOffset(2021, 1, 9, 14, 3, 12, TimeSpan.FromHours(2)), null, 4_000, "Apple", "iPhone XS", null)
        ]);

        var result = await new LivePhotoLinker().LinkAsync(fixture.Paths);

        Assert.Equal(0, result.PairsCompleted);
        Assert.DoesNotContain(await new LivePhotoRepository(fixture.Paths).ListAsync(), pair => pair.Status == LivePhotoPairingStatus.Complete);
        var cached = (await new LivePhotoLinkStore(fixture.Paths).LoadCandidatesAsync()).Single(candidate => candidate.AssetId == movieId).Evidence;
        Assert.NotNull(cached);
        Assert.False(cached.HasMotionMarkers);
        Assert.NotEqual(ThumbnailCacheLayout.TryFingerprint(moviePath), cached.SourceFingerprint);
    }

    [Fact]
    public async Task Strong_pair_is_one_logical_asset_and_the_movie_is_not_a_video_tile()
    {
        await using var fixture = await CreateLivePhotoLibraryAsync();
        await new LivePhotoLinker().LinkAsync(fixture.Paths);

        var catalog = await fixture.ListCatalogAsync();
        var asset = Assert.Single(catalog);
        Assert.Equal("IMG_9930.JPG", asset.OriginalFilename);
        Assert.True(asset.IsLivePhoto);
        Assert.True(asset.IsLivePhotoStillComponent);
        var videos = await new LibraryCatalogService().ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery(MediaType: MediaType.Video, Limit: 100));
        Assert.Empty(videos);
        var summary = await new LibraryCatalogService().GetSummaryAsync(fixture.Paths);
        Assert.Equal(1, summary.TotalAssets);
        Assert.Equal(0, summary.VideosCount);
        var details = await new LibraryCatalogService().GetAssetDetailsAsync(fixture.Paths, asset.AssetId);
        Assert.True(details!.IsLivePhoto);
        Assert.InRange(details.LivePhotoMotionDurationMs ?? 0, 1500, 2500);
    }

    [Fact]
    public async Task Live_Photo_tile_uses_the_still_thumbnail_and_the_movie_is_never_queued()
    {
        await using var fixture = await CreateLivePhotoLibraryAsync();
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        var asset = Assert.Single(await fixture.ListCatalogAsync());
        var backlog = await new ThumbnailStateStore(fixture.Paths).ListBacklogAsync(100, DateTimeOffset.UtcNow);
        Assert.Equal([asset.AssetId], backlog);

        await using var service = new ThumbnailService(fixture.Paths, options: new ThumbnailServiceOptions { EnableBacklog = true });
        await service.StartAsync();
        await WaitUntilAsync(async () => (await new ThumbnailStateStore(fixture.Paths).CountSmallAsync()).Ready == 1);

        var tile = Assert.Single(await fixture.ListCatalogAsync());
        Assert.Equal(ThumbnailStatus.Completed, tile.SmallThumbnailStatus);
        var counts = await new ThumbnailStateStore(fixture.Paths).CountSmallAsync();
        Assert.Equal(0, counts.Pending + counts.Processing + counts.Failed + counts.Unsupported);
    }

    [Fact]
    public async Task Photo_becomes_a_Live_Photo_when_its_movie_appears_later()
    {
        var id = LivePhotoFixtures.NewIdentifier();
        await using var fixture = await IndexedRootFixture.CreateAsync(root => LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_5000.JPG"), id));
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        Assert.False(Assert.Single(await fixture.ListCatalogAsync()).IsLivePhoto);

        LivePhotoFixtures.CreateMotion(Path.Combine(fixture.SourceRoot, "IMG_5000.MOV"), id);
        await fixture.ReconcileAsync();
        await new LivePhotoLinker().LinkAsync(fixture.Paths);

        var asset = Assert.Single(await fixture.ListCatalogAsync());
        Assert.True(asset.IsLivePhoto);
        Assert.Equal("IMG_5000.JPG", asset.OriginalFilename);
    }

    [Fact]
    public async Task Movie_first_is_paired_once_the_photo_appears()
    {
        var id = LivePhotoFixtures.NewIdentifier();
        await using var fixture = await IndexedRootFixture.CreateAsync(root => LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_6000.MOV"), id));
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        Assert.Equal(MediaType.Video, Assert.Single(await fixture.ListCatalogAsync()).MediaType);

        LivePhotoFixtures.CreateStill(Path.Combine(fixture.SourceRoot, "IMG_6000.JPG"), id);
        await fixture.ReconcileAsync();
        await new LivePhotoLinker().LinkAsync(fixture.Paths);

        var asset = Assert.Single(await fixture.ListCatalogAsync());
        Assert.True(asset.IsLivePhoto);
        Assert.Equal(MediaType.Photo, asset.MediaType);
    }

    [Fact]
    public async Task Removed_movie_leaves_a_normal_photo_and_the_pair_returns_with_the_movie()
    {
        await using var fixture = await CreateLivePhotoLibraryAsync();
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        var movie = Path.Combine(fixture.SourceRoot, "IMG_9930.MOV");
        var parked = movie + ".away";
        File.Move(movie, parked);

        await fixture.ReconcileAsync();
        await new LivePhotoLinker().LinkAsync(fixture.Paths);

        var photo = Assert.Single(await fixture.ListCatalogAsync());
        Assert.False(photo.IsLivePhoto);
        Assert.Equal(LivePhotoPairingStatus.IncompleteStillOnly, Assert.Single(await new LivePhotoRepository(fixture.Paths).ListAsync()).Status);

        File.Move(parked, movie);
        await fixture.ReconcileAsync();
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        Assert.True(Assert.Single(await fixture.ListCatalogAsync()).IsLivePhoto);
    }

    [Fact]
    public async Task Removed_photo_never_leaves_a_Live_Photo_without_an_image()
    {
        await using var fixture = await CreateLivePhotoLibraryAsync();
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        var photo = Path.Combine(fixture.SourceRoot, "IMG_9930.JPG");
        var parked = photo + ".away";
        File.Move(photo, parked);

        await fixture.ReconcileAsync();
        await new LivePhotoLinker().LinkAsync(fixture.Paths);

        // The movie is shown as the plain video it is; nothing claims to be a Live Photo without a photo.
        var remaining = Assert.Single(await fixture.ListCatalogAsync());
        Assert.Equal("IMG_9930.MOV", remaining.OriginalFilename);
        Assert.False(remaining.IsLivePhoto);
        Assert.Equal(LivePhotoPairingStatus.IncompleteMotionOnly, Assert.Single(await new LivePhotoRepository(fixture.Paths).ListAsync()).Status);

        File.Move(parked, photo);
        await fixture.ReconcileAsync();
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        var restored = Assert.Single(await fixture.ListCatalogAsync());
        Assert.Equal("IMG_9930.JPG", restored.OriginalFilename);
        Assert.True(restored.IsLivePhoto);
    }

    [Fact]
    public async Task Repeated_reconciliation_and_linking_do_not_duplicate_the_pair_and_survive_a_restart()
    {
        await using var fixture = await CreateLivePhotoLibraryAsync();
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        for (var pass = 0; pass < 3; pass++)
        {
            await fixture.ReconcileAsync();
            var again = await new LivePhotoLinker().LinkAsync(fixture.Paths);
            Assert.Equal(0, again.PairsCompleted);
            Assert.Equal(0, again.EvidenceRead);
        }

        Assert.Single(await new LivePhotoRepository(fixture.Paths).ListAsync());
        // A "restart" is a fresh process reading the same database: the pairing is persistent catalog state.
        await new LibraryDatabaseService().InitializeAsync(fixture.Paths);
        Assert.True(Assert.Single(await fixture.ListCatalogAsync()).IsLivePhoto);
    }

    [Fact]
    public async Task Existing_catalog_with_photo_and_video_is_migrated_to_one_Live_Photo()
    {
        var (paths, source) = await CreateCopyImportedPairAsync();
        try
        {
            // Before: the copy import renamed both files, and the old pairing left two separate assets.
            var before = await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(Limit: 100));
            Assert.Equal(2, before.Count);
            Assert.Contains(before, asset => asset.MediaType == MediaType.Video);

            var result = await new LivePhotoLinker().LinkAsync(paths);

            Assert.Equal(1, result.PairsCompleted);
            var after = Assert.Single(await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(Limit: 100)));
            Assert.True(after.IsLivePhoto);
            Assert.Equal(before.Single(asset => asset.MediaType == MediaType.Photo).AssetId, after.AssetId);
            Assert.Equal(2, Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories).Count());
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Favorite_on_the_movie_moves_to_the_Live_Photo()
    {
        await using var fixture = await CreateLivePhotoLibraryAsync();
        var movieId = await fixture.AssetIdAsync("IMG_9930.MOV");
        await new AssetRepository(fixture.Paths).SetFavoriteAsync(movieId, isFavorite: true);

        await new LivePhotoLinker().LinkAsync(fixture.Paths);

        // T106: paired from the folder walk on, a favorite given to the movie lands on its photo at once (before, the pass
        // moved it). Either way the Live Photo is the favorite, and only once.
        Assert.True(Assert.Single(await fixture.ListCatalogAsync()).IsFavorite);
        Assert.Equal(1, await new AssetRepository(fixture.Paths).CountFavoritesAsync());
    }

    [Fact]
    public async Task Album_membership_of_the_movie_moves_to_the_Live_Photo()
    {
        await using var fixture = await CreateLivePhotoLibraryAsync();
        var movieId = await fixture.AssetIdAsync("IMG_9930.MOV");
        var photoId = await fixture.AssetIdAsync("IMG_9930.JPG");
        var albums = new AlbumRepository(fixture.Paths);
        var album = await albums.CreateAsync("Holidays");
        await albums.AddAssetAsync(album.AlbumId, movieId);

        await new LivePhotoLinker().LinkAsync(fixture.Paths);

        var members = await new LibraryCatalogService().ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery(AlbumId: album.AlbumId, Limit: 100));
        Assert.Equal(photoId, Assert.Single(members).AssetId);
        Assert.Equal(1, Assert.Single(await albums.ListAsync()).AssetCount);
    }

    [Fact]
    public async Task Trash_state_follows_the_photo_during_migration_and_afterwards()
    {
        await using var fixture = await CreateLivePhotoLibraryAsync();
        var movieId = await fixture.AssetIdAsync("IMG_9930.MOV");
        var photoId = await fixture.AssetIdAsync("IMG_9930.JPG");
        var trash = new TrashService();
        // The movie was trashed on its own while it looked like a broken video.
        await trash.MoveToTrashAsync(fixture.Paths, movieId, "looked broken");

        var result = await new LivePhotoLinker().LinkAsync(fixture.Paths);

        Assert.Equal(1, result.MotionsRestoredFromTrash);
        Assert.Equal(0, await trash.CountTrashAsync(fixture.Paths));
        Assert.True(Assert.Single(await fixture.ListCatalogAsync()).IsLivePhoto);

        // Trashing and restoring the Live Photo moves both of its files together.
        await trash.MoveToTrashAsync(fixture.Paths, photoId);
        Assert.Empty(await fixture.ListCatalogAsync());
        Assert.True((await new AssetRepository(fixture.Paths).GetByIdAsync(movieId))!.IsDeleted);
        await trash.RestoreAsync(fixture.Paths, photoId);
        Assert.True(Assert.Single(await fixture.ListCatalogAsync()).IsLivePhoto);
        Assert.False((await new AssetRepository(fixture.Paths).GetByIdAsync(movieId))!.IsDeleted);
    }

    [Fact]
    public async Task Photo_in_trash_takes_its_movie_to_trash_when_paired()
    {
        await using var fixture = await CreateLivePhotoLibraryAsync();
        var movieId = await fixture.AssetIdAsync("IMG_9930.MOV");
        var photoId = await fixture.AssetIdAsync("IMG_9930.JPG");
        await new TrashService().MoveToTrashAsync(fixture.Paths, photoId);

        await new LivePhotoLinker().LinkAsync(fixture.Paths);

        // T106: the pair exists from the folder walk on, so Trash already takes the movie with its photo; before, the
        // pass moved it there afterwards. Either way the movie ends in Trash with its photo.
        Assert.Empty(await fixture.ListCatalogAsync());
        Assert.True((await new AssetRepository(fixture.Paths).GetByIdAsync(movieId))!.IsDeleted);
    }

    [Fact]
    public async Task Standalone_movie_stays_a_standalone_video()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreatePlainVideo(Path.Combine(root, "Holiday.MOV"));
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_7000.MOV"), LivePhotoFixtures.NewIdentifier());
        });

        var result = await new LivePhotoLinker().LinkAsync(fixture.Paths);

        Assert.Equal(0, result.PairsCompleted);
        var catalog = await fixture.ListCatalogAsync();
        Assert.Equal(2, catalog.Count);
        Assert.All(catalog, asset => Assert.Equal(MediaType.Video, asset.MediaType));
        Assert.All(catalog, asset => Assert.False(asset.IsLivePhoto));
    }

    [Fact]
    public async Task Standalone_videos_still_get_frame_thumbnails_or_an_honest_unsupported()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreatePlainVideo(Path.Combine(root, "Holiday.MOV"));
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Video", "prores-unsupported.mov"), Path.Combine(root, "Master.MOV"));
        });
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        var renderer = new ThumbnailRenderer();
        await using var service = new ThumbnailService(fixture.Paths, renderer, new ThumbnailServiceOptions { EnableBacklog = false });
        await service.StartAsync();

        var holiday = await service.RequestAsync(await fixture.AssetIdAsync("Holiday.MOV"), ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(Wait);
        var master = await service.RequestAsync(await fixture.AssetIdAsync("Master.MOV"), ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(Wait);

        Assert.Equal(renderer.CanRenderVideo ? ThumbnailStatus.Completed : ThumbnailStatus.Unsupported, holiday.Status);
        Assert.Equal(ThumbnailStatus.Unsupported, master.Status);
    }

    [Fact]
    public async Task Live_Photo_is_never_stuck_processing_because_its_movie_cannot_be_decoded()
    {
        await using var fixture = await CreateLivePhotoLibraryAsync();
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        // A machine without any video decoder: the movie could never produce a frame.
        var noVideo = new ThumbnailRenderer(new NoVideoDecoder());
        await using var service = new ThumbnailService(fixture.Paths, noVideo, new ThumbnailServiceOptions { EnableBacklog = true });
        await service.StartAsync();

        await WaitUntilAsync(async () => (await new ThumbnailStateStore(fixture.Paths).CountSmallAsync()).Ready == 1);
        await service.WaitForIdleAsync(Wait);

        var tile = Assert.Single(await fixture.ListCatalogAsync());
        Assert.True(tile.IsLivePhoto);
        Assert.Equal(ThumbnailStatus.Completed, tile.SmallThumbnailStatus);
        var counts = await new ThumbnailStateStore(fixture.Paths).CountSmallAsync();
        Assert.Equal(0, counts.Processing);
        Assert.Equal(0, counts.Pending);
    }

    [Fact]
    public async Task Library_folder_with_a_Live_Photo_shows_one_logical_asset_after_indexing()
    {
        await using var fixture = await CreateLivePhotoLibraryAsync();
        // T106: paired by name in the walk itself: the movie never shows as a tile, even before the pass.
        Assert.Single(await fixture.ListCatalogAsync());

        // The reconciler queued the pairing pass; the job handler runs it like the CLI job runner would.
        await new JobRunner(fixture.Paths, [new PairLivePhotoJobHandler(fixture.Paths)], skipUnhandledJobs: true).RunPendingAsync();

        var asset = Assert.Single(await fixture.ListCatalogAsync());
        Assert.True(asset.IsLivePhoto);
        Assert.Equal(Path.Combine(fixture.SourceRoot, "IMG_9930.JPG"), asset.AbsoluteLibraryPath);
        Assert.True(File.Exists(Path.Combine(fixture.SourceRoot, "IMG_9930.MOV")));
    }

    [Fact]
    public async Task Linking_never_modifies_originals()
    {
        await using var fixture = await CreateLivePhotoLibraryAsync();
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);

        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        await new TrashService().MoveToTrashAsync(fixture.Paths, await fixture.AssetIdAsync("IMG_9930.JPG"));

        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
    }

    [Fact]
    public async Task Legacy_v1_unsupported_video_thumbnails_are_retried_after_upgrade()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            await new LibraryManifestService().CreateManifestAsync(paths);
            var v9 = new LibraryDatabaseService(
                new SqliteConnectionFactory(),
                new DatabaseMigrationRunner([
                    new Migration001InitialSchema(), new Migration002AllowDuplicateAssetHashes(), new Migration003LivePhotos(), new Migration004PerformanceIndexes(),
                    new Migration005LibraryFolders(), new Migration006IPhoneSelectionAndScanState(), new Migration007IPhoneScanProvenance(),
                    new Migration008AlbumsAndPhotoMetadata(), new Migration009LibraryRootsAndThumbnailState()]));
            await v9.InitializeAsync(paths);
            var asset = new Asset(AssetId.New().Value, MediaType.Video, "Originals/Unknown/clip.mov", "clip.mov", "clip.mov", ".mov", 10, DateTimeOffset.UtcNow);
            await new AssetRepository(paths).AddAsync(asset);
            await new ThumbnailRepository(paths).UpsertPendingAsync(asset.Id);
            // What the v1 generator stored for every video: Unsupported, no fingerprint.
            await new ThumbnailRepository(paths).UpdateSmallAsync(asset.Id, ThumbnailStatus.Unsupported.ToString(), null);

            await new LibraryDatabaseService().InitializeAsync(paths);

            Assert.Equal(ThumbnailStatus.Pending, (await new ThumbnailStateStore(paths).GetAsync(asset.Id, ThumbnailVariant.Small))!.Status);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    private static Task<IndexedRootFixture> CreateLivePhotoLibraryAsync()
    {
        var id = LivePhotoFixtures.NewIdentifier();
        return IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_9930.JPG"), id);
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_9930.MOV"), id);
        });
    }

    /// <summary>A Live Photo copied in by the old Folder Import: files renamed in Originals, no pair record.</summary>
    private static async Task<(LibraryPaths Paths, string Source)> CreateCopyImportedPairAsync()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        var id = LivePhotoFixtures.NewIdentifier();
        LivePhotoFixtures.CreateStill(Path.Combine(source, "20210109_IMG_9930.JPG"), id);
        LivePhotoFixtures.CreateMotion(Path.Combine(source, "20210109_IMG_9930.MOV"), id);
        await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);
        return (paths, source);
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "condition was not met in time");
            await Task.Delay(50);
        }
    }

    private sealed class NoVideoDecoder : IVideoFrameSource
    {
        public bool IsAvailable => false;

        public VideoFrameResult GrabFrame(string sourcePath, int maxDimension, CancellationToken cancellationToken)
            => new(null, ThumbnailErrorCategories.DecoderUnavailable);
    }
}
