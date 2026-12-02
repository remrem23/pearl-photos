using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using AppProgram = PearlPhotos.App.Program;

namespace PearlPhotos.Tests;

[Trait("Category", "Slow")]
public sealed class AppSmokeTests
{
    [Fact]
    public async Task Main_without_args_prints_skeleton_message()
    {
        var result = await CaptureConsoleAsync(() => AppProgram.Main([]));

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Pearl Photos skeleton initialized.", result.StandardOutput);
    }

    [Fact]
    public async Task Main_version_prints_the_beta_version_and_channel()
    {
        var result = await CaptureConsoleAsync(() => AppProgram.Main(["--version"]));

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Pearl Photos", result.StandardOutput);
        Assert.Contains("0.9.0-beta.14", result.StandardOutput);
        Assert.Contains("Release channel: Beta", result.StandardOutput);
        Assert.Contains("no account, no cloud sync, no telemetry upload", result.StandardOutput);
    }

    [Fact]
    public async Task Main_settings_commands_show_reset_library_and_theme_state()
    {
        var root = CreateTempLibraryPath();
        var settingsPath = Path.Combine(CreateTempLibraryPath(), "settings.json");
        var previous = Environment.GetEnvironmentVariable(AppSettingsService.SettingsPathEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(AppSettingsService.SettingsPathEnvironmentVariable, settingsPath);

            var showDefaults = await CaptureConsoleAsync(() => AppProgram.Main(["--settings-show"]));
            Assert.Equal(0, showDefaults.ExitCode);
            Assert.Contains("onboarding_completed: False", showDefaults.StandardOutput);
            Assert.Contains("theme: Light", showDefaults.StandardOutput);
            Assert.Contains("diagnostics_enabled: False", showDefaults.StandardOutput);
            Assert.Contains("allow_cloud_features: False", showDefaults.StandardOutput);
            Assert.Contains("allow_telemetry_upload: False", showDefaults.StandardOutput);
            Assert.Contains("face_recognition_enabled: False", showDefaults.StandardOutput);
            Assert.Contains("ocr_enabled: False", showDefaults.StandardOutput);
            Assert.Contains("semantic_search_enabled: False", showDefaults.StandardOutput);
            Assert.Contains("default_skip_exact_duplicates: True", showDefaults.StandardOutput);
            Assert.Contains("thumbnail_corner_style: Rounded", showDefaults.StandardOutput);

            var setLibrary = await CaptureConsoleAsync(() => AppProgram.Main(["--settings-set-library", root]));
            Assert.Equal(0, setLibrary.ExitCode);
            Assert.Contains("Last library path saved:", setLibrary.StandardOutput);
            Assert.True(File.Exists(Path.Combine(root, LibraryPaths.ManifestFileName)));

            var setTheme = await CaptureConsoleAsync(() => AppProgram.Main(["--settings-set-theme", "Dark"]));
            Assert.Equal(0, setTheme.ExitCode);
            Assert.Contains("Theme saved: Dark", setTheme.StandardOutput);

            await new AppSettingsService(settingsPath).SaveAsync(
                AppSettings.CreateDefault() with { OnboardingCompleted = true, LastLibraryPath = root });
            var reset = await CaptureConsoleAsync(() => AppProgram.Main(["--settings-reset-onboarding"]));
            var showAfter = await CaptureConsoleAsync(() => AppProgram.Main(["--settings-show"]));

            Assert.Equal(0, reset.ExitCode);
            Assert.Contains("Onboarding reset.", reset.StandardOutput);
            Assert.Contains("onboarding_completed: False", showAfter.StandardOutput);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AppSettingsService.SettingsPathEnvironmentVariable, previous);
            DeleteTempLibrary(root);
            DeleteTempLibrary(Path.GetDirectoryName(settingsPath)!);
        }
    }

    [Fact]
    public async Task Main_create_library_initializes_layout_and_manifest()
    {
        var root = CreateTempLibraryPath();
        try
        {
            var result = await CaptureConsoleAsync(() => AppProgram.Main(["--create-library", root]));

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("Pearl Photos library initialized:", result.StandardOutput);
            Assert.True(File.Exists(Path.Combine(root, LibraryPaths.ManifestFileName)));
            foreach (var relativeFolder in LibraryPaths.RequiredRelativeFolders)
            {
                Assert.True(Directory.Exists(Path.Combine(root, relativeFolder)), relativeFolder);
            }
        }
        finally
        {
            DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Main_init_db_initializes_layout_manifest_and_database()
    {
        var root = CreateTempLibraryPath();
        try
        {
            var result = await CaptureConsoleAsync(() => AppProgram.Main(["--init-db", root]));

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("Pearl Photos database initialized:", result.StandardOutput);
            Assert.True(File.Exists(Path.Combine(root, LibraryPaths.ManifestFileName)));
            Assert.True(File.Exists(Path.Combine(root, LibraryPaths.DatabaseRelativePath, LibraryPaths.DatabaseFileName)));
        }
        finally
        {
            DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Main_library_lock_status_and_locked_startup_are_readable()
    {
        var root = CreateTempLibraryPath();
        try
        {
            var init = await CaptureConsoleAsync(() => AppProgram.Main(["--init-db", root]));
            var status = await CaptureConsoleAsync(() => AppProgram.Main(["--library-lock-status", root]));

            Assert.Equal(0, init.ExitCode);
            Assert.Equal(0, status.ExitCode);
            Assert.Contains("Locked: False", status.StandardOutput);
            Assert.Contains("Lock file:", status.StandardOutput);

            var paths = LibraryPaths.FromRoot(root);
            Directory.CreateDirectory(paths.Database);
            await using var handle = new FileStream(
                LibraryLockService.GetLockFilePath(paths),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);

            var locked = await CaptureConsoleAsync(() => AppProgram.Main(["--init-db", root]));
            Assert.Equal(1, locked.ExitCode);
            Assert.Contains("Library is busy", locked.StandardError);
            Assert.Contains("Close the other process", locked.StandardError);
        }
        finally
        {
            DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Main_plan_asset_path_prints_layout_without_creating_media_file()
    {
        var root = CreateTempLibraryPath();
        try
        {
            var result = await CaptureConsoleAsync(() => AppProgram.Main(["--plan-asset-path", root, "IMG_0001.HEIC"]));

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("Asset id:", result.StandardOutput);
            Assert.Contains("Library filename:", result.StandardOutput);
            Assert.Contains("Relative Originals path: Originals/Unknown/", result.StandardOutput);
            Assert.Contains(".heic", result.StandardOutput, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Sidecar path: Sidecars/Unknown/", result.StandardOutput);
            Assert.True(Directory.Exists(Path.Combine(root, LibraryPaths.OriginalsRelativePath)));
            Assert.Empty(Directory.EnumerateFiles(Path.Combine(root, LibraryPaths.OriginalsRelativePath), "*", SearchOption.AllDirectories));
        }
        finally
        {
            DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Main_scan_folder_plans_session_and_items_without_creating_imported_files()
    {
        var root = CreateTempLibraryPath();
        var source = CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            await File.WriteAllTextAsync(Path.Combine(source, "photo1.jpg"), "photo");
            await File.WriteAllTextAsync(Path.Combine(source, "video1.mov"), "video");
            await File.WriteAllTextAsync(Path.Combine(source, "notes.txt"), "notes");

            var result = await CaptureConsoleAsync(() => AppProgram.Main(["--scan-folder", root, source]));

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("Folder import planned:", result.StandardOutput);
            Assert.Contains("Total supported candidates: 2", result.StandardOutput);
            Assert.Contains("Photo count: 1", result.StandardOutput);
            Assert.Contains("Video count: 1", result.StandardOutput);
            Assert.Contains("Unsupported/skipped count: 1", result.StandardOutput);

            var sessionId = result.StandardOutput
                .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
                .Single(line => line.StartsWith("Folder import planned:", StringComparison.Ordinal))
                .Split(':', 2)[1]
                .Trim();
            var paths = LibraryPaths.FromRoot(root);
            var session = await new ImportSessionRepository(paths).GetByIdAsync(sessionId);
            var items = await new ImportSessionItemRepository(paths).ListBySessionIdAsync(sessionId);

            Assert.NotNull(session);
            Assert.Equal(2, items.Count);
            Assert.Empty(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(paths.Sidecars, "*", SearchOption.AllDirectories));
        }
        finally
        {
            DeleteTempLibrary(root);
            DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Main_import_folder_imports_files_and_skips_exact_duplicates_on_second_run()
    {
        var root = CreateTempLibraryPath();
        var source = CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            await File.WriteAllTextAsync(Path.Combine(source, "photo1.jpg"), "photo");
            await File.WriteAllTextAsync(Path.Combine(source, "photo2.HEIC"), "photo2");
            await File.WriteAllTextAsync(Path.Combine(source, "video1.mov"), "video");
            await File.WriteAllTextAsync(Path.Combine(source, "raw1.dng"), "raw");
            await File.WriteAllTextAsync(Path.Combine(source, "notes.txt"), "notes");

            var first = await CaptureConsoleAsync(() => AppProgram.Main(["--import-folder", root, source]));
            var second = await CaptureConsoleAsync(() => AppProgram.Main(["--import-folder", root, source]));
            var paths = LibraryPaths.FromRoot(root);

            Assert.Equal(0, first.ExitCode);
            Assert.Contains("Folder import completed:", first.StandardOutput);
            Assert.Contains("Imported count: 4", first.StandardOutput);
            Assert.Contains("Skip exact duplicates: True", first.StandardOutput);
            Assert.Contains("Skipped duplicates: 0", first.StandardOutput);
            Assert.Equal(0, second.ExitCode);
            Assert.Contains("Folder import completed:", second.StandardOutput);
            Assert.Contains("Imported count: 0", second.StandardOutput);
            Assert.Contains("Skipped duplicates: 4", second.StandardOutput);
            Assert.Contains("Exact duplicate check uses staged SHA-256.", second.StandardOutput);
            Assert.Equal(4, await new AssetRepository(paths).CountAsync());
            Assert.Equal(5, await new JobRepository(paths).CountByStatusAsync(JobStatus.Pending));
            Assert.Equal(4, Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories).Count());
            Assert.Equal(4, Directory.EnumerateFiles(paths.Sidecars, "*.json", SearchOption.AllDirectories).Count());
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));
            Assert.True(File.Exists(Path.Combine(source, "photo1.jpg")));

            var sessionId = second.StandardOutput
                .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
                .Single(line => line.StartsWith("Folder import completed:", StringComparison.Ordinal))
                .Split(':', 2)[1]
                .Trim();
            var duplicateItems = await new ImportSessionItemRepository(paths).ListBySessionIdAsync(sessionId);
            Assert.All(duplicateItems, item => Assert.Equal(ImportItemStatus.SkippedDuplicate, item.Status));
        }
        finally
        {
            DeleteTempLibrary(root);
            DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Main_import_folder_allow_duplicates_imports_duplicate_copies_and_conflicting_flags_fail()
    {
        var root = CreateTempLibraryPath();
        var source = CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            await File.WriteAllTextAsync(Path.Combine(source, "photo1.jpg"), "photo");

            var first = await CaptureConsoleAsync(() => AppProgram.Main(["--import-folder", root, source]));
            var second = await CaptureConsoleAsync(() => AppProgram.Main(["--import-folder", root, source, "--allow-duplicates"]));
            var conflict = await CaptureConsoleAsync(() => AppProgram.Main(["--import-folder", root, source, "--skip-duplicates", "--allow-duplicates"]));
            var paths = LibraryPaths.FromRoot(root);

            Assert.Equal(0, first.ExitCode);
            Assert.Equal(0, second.ExitCode);
            Assert.Equal(2, conflict.ExitCode);
            Assert.Contains("Skip exact duplicates: False", second.StandardOutput);
            Assert.Contains("Imported count: 1", second.StandardOutput);
            Assert.Contains("Imported duplicate copies: 1", second.StandardOutput);
            Assert.Contains("Exact duplicates allowed: 1 duplicate files imported as separate assets", second.StandardOutput);
            Assert.Contains("Use either --skip-duplicates or --allow-duplicates, not both.", conflict.StandardError);
            Assert.Equal(2, await new AssetRepository(paths).CountAsync());
            Assert.Equal(2, Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories).Count());
            Assert.True(File.Exists(Path.Combine(source, "photo1.jpg")));
        }
        finally
        {
            DeleteTempLibrary(root);
            DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Main_locate_imported_source_files_is_read_only_and_prints_library_paths()
    {
        var root = CreateTempLibraryPath();
        var source = CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            var sourceFile = Path.Combine(source, "locate-source.jpg");
            await File.WriteAllTextAsync(sourceFile, "locate-source");

            var import = await CaptureConsoleAsync(() => AppProgram.Main(["--import-folder", root, source]));
            var locate = await CaptureConsoleAsync(() => AppProgram.Main(["--locate-imported-source-files", root, "locate-source"]));

            Assert.Equal(0, import.ExitCode);
            Assert.Equal(0, locate.ExitCode);
            Assert.Contains("Locate imported source files: 1 match(es)", locate.StandardOutput);
            Assert.Contains("This command is read-only", locate.StandardOutput);
            Assert.Contains("Original filename: locate-source.jpg", locate.StandardOutput);
            Assert.Contains("Library original:", locate.StandardOutput);
            Assert.Contains("SHA256:", locate.StandardOutput);
            Assert.True(File.Exists(sourceFile));
            Assert.Equal("locate-source", await File.ReadAllTextAsync(sourceFile));
        }
        finally
        {
            DeleteTempLibrary(root);
            DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Main_list_jobs_run_jobs_and_list_thumbnails_generate_real_still_image_thumbnails()
    {
        var root = CreateTempLibraryPath();
        var source = CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "photo1.png"));
            TestImageFactory.CreateJpeg(Path.Combine(source, "photo2.jpg"));
            await CaptureConsoleAsync(() => AppProgram.Main(["--import-folder", root, source]));

            var listBefore = await CaptureConsoleAsync(() => AppProgram.Main(["--list-jobs", root]));
            var run = await CaptureConsoleAsync(() => AppProgram.Main(["--run-jobs", root, "10"]));
            var listAfter = await CaptureConsoleAsync(() => AppProgram.Main(["--list-jobs", root]));
            var thumbnails = await CaptureConsoleAsync(() => AppProgram.Main(["--list-thumbnails", root]));
            var paths = LibraryPaths.FromRoot(root);
            // Two metadata jobs and one Live Photo pass. Thumbnails are never jobs: run-jobs makes them with the
            // thumbnail service (2 small + 2 medium).
            const int expectedProcessed = 3;
            const int expectedPendingAfterRun = 0;
            const int expectedCompletedAfterRun = 3;

            Assert.Equal(0, listBefore.ExitCode);
            Assert.Contains("Total recent jobs: 3", listBefore.StandardOutput);
            Assert.Contains("Pending count: 3", listBefore.StandardOutput);
            Assert.Contains(JobTypes.ExtractMetadata, listBefore.StandardOutput);
            Assert.DoesNotContain(JobTypes.GenerateSmallThumbnail, listBefore.StandardOutput);
            Assert.DoesNotContain(JobTypes.GenerateMediumThumbnail, listBefore.StandardOutput);
            Assert.Contains(JobTypes.PairLivePhoto, listBefore.StandardOutput);

            Assert.Equal(0, run.ExitCode);
            Assert.Contains($"Jobs processed: {expectedProcessed}", run.StandardOutput);
            Assert.Contains("Thumbnails requested: 4; generated: 4", run.StandardOutput);
            Assert.Contains($"Completed count: {expectedCompletedAfterRun}", run.StandardOutput);
            Assert.Contains("Failed count: 0", run.StandardOutput);

            Assert.Equal(0, listAfter.ExitCode);
            Assert.Contains($"Pending count: {expectedPendingAfterRun}", listAfter.StandardOutput);
            Assert.Contains($"Completed count: {expectedCompletedAfterRun}", listAfter.StandardOutput);

            Assert.Equal(0, thumbnails.ExitCode);
            Assert.Contains("Total thumbnail rows: 2", thumbnails.StandardOutput);
            Assert.Contains("Completed", thumbnails.StandardOutput);
            Assert.Equal(2, Directory.EnumerateFiles(Path.Combine(paths.ThumbnailCache, $"v{ThumbnailRenderer.CacheVersion}", "small"), "*.jpg", SearchOption.AllDirectories).Count());
            Assert.Equal(2, Directory.EnumerateFiles(Path.Combine(paths.ThumbnailCache, $"v{ThumbnailRenderer.CacheVersion}", "medium"), "*.jpg", SearchOption.AllDirectories).Count());
        }
        finally
        {
            DeleteTempLibrary(root);
            DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Main_catalog_commands_show_summary_assets_timeline_recent_imports_and_session_assets()
    {
        var root = CreateTempLibraryPath();
        var source = CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "catalog1.png"));
            TestImageFactory.CreateJpeg(Path.Combine(source, "catalog2.jpg"));
            var import = await CaptureConsoleAsync(() => AppProgram.Main(["--import-folder", root, source]));
            var sessionId = import.StandardOutput
                .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
                .Single(line => line.StartsWith("Folder import completed:", StringComparison.Ordinal))
                .Split(':', 2)[1]
                .Trim();
            await CaptureConsoleAsync(() => AppProgram.Main(["--run-jobs", root, "10"]));

            var summary = await CaptureConsoleAsync(() => AppProgram.Main(["--library-summary", root]));
            var assets = await CaptureConsoleAsync(() => AppProgram.Main(["--list-assets", root, "10"]));
            var timeline = await CaptureConsoleAsync(() => AppProgram.Main(["--timeline", root, "10"]));
            var recentImports = await CaptureConsoleAsync(() => AppProgram.Main(["--recent-imports", root, "10"]));
            var importAssets = await CaptureConsoleAsync(() => AppProgram.Main(["--list-import-assets", root, sessionId, "10"]));
            var assetId = assets.StandardOutput
                .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
                .First(line => line.Contains("catalog1.png", StringComparison.Ordinal))
                .Split('|', 2)[0]
                .Trim();
            var search = await CaptureConsoleAsync(() => AppProgram.Main(["--search-assets", root, "catalog1", "10"]));
            var filter = await CaptureConsoleAsync(() => AppProgram.Main(["--filter-assets", root, "--media", "photo", "--import-session", sessionId, "--sort", "filename", "--limit", "10"]));
            var favorite = await CaptureConsoleAsync(() => AppProgram.Main(["--favorite", root, assetId]));
            var favorites = await CaptureConsoleAsync(() => AppProgram.Main(["--list-favorites", root, "10"]));
            var unfavorite = await CaptureConsoleAsync(() => AppProgram.Main(["--unfavorite", root, assetId]));
            var favoritesAfterClear = await CaptureConsoleAsync(() => AppProgram.Main(["--list-favorites", root, "10"]));
            var invalidFilter = await CaptureConsoleAsync(() => AppProgram.Main(["--filter-assets", root, "--date-from", "not-a-date"]));
            var details = await CaptureConsoleAsync(() => AppProgram.Main(["--asset-details", root, assetId]));
            var viewerCheck = await CaptureConsoleAsync(() => AppProgram.Main(["--viewer-check", root, assetId]));

            Assert.Equal(0, summary.ExitCode);
            Assert.Contains("Total assets: 2", summary.StandardOutput);
            Assert.Contains("Photos count: 2", summary.StandardOutput);
            Assert.Contains("Completed small thumbnails count: 2", summary.StandardOutput);
            Assert.Contains("Recent import sessions count: 1", summary.StandardOutput);

            Assert.Equal(0, assets.ExitCode);
            Assert.Contains("Total listed assets: 2", assets.StandardOutput);
            Assert.Contains("catalog1.png", assets.StandardOutput);
            Assert.Contains("catalog2.jpg", assets.StandardOutput);
            Assert.Contains($"small=Completed:Cache/Thumbnails/v{ThumbnailRenderer.CacheVersion}/small/", assets.StandardOutput);
            Assert.Contains($"medium=Completed:Cache/Thumbnails/v{ThumbnailRenderer.CacheVersion}/medium/", assets.StandardOutput);

            Assert.Equal(0, timeline.ExitCode);
            Assert.Contains("Timeline groups:", timeline.StandardOutput);
            Assert.Contains("count=2", timeline.StandardOutput);

            Assert.Equal(0, recentImports.ExitCode);
            Assert.Contains("Recent import sessions: 1", recentImports.StandardOutput);
            Assert.Contains(sessionId, recentImports.StandardOutput);
            Assert.Contains("imported=2", recentImports.StandardOutput);

            Assert.Equal(0, importAssets.ExitCode);
            Assert.Contains("Import session assets: 2", importAssets.StandardOutput);
            Assert.Contains("catalog1.png", importAssets.StandardOutput);
            Assert.Contains("catalog2.jpg", importAssets.StandardOutput);

            Assert.Equal(0, search.ExitCode);
            Assert.Contains("Matched assets: 1", search.StandardOutput);
            Assert.Contains("catalog1.png", search.StandardOutput);
            Assert.Contains("favorite=False", search.StandardOutput);

            Assert.Equal(0, filter.ExitCode);
            Assert.Contains("Filtered assets: 2", filter.StandardOutput);
            Assert.Contains("sort=FilenameAscending", filter.StandardOutput);
            Assert.Contains(sessionId, filter.StandardOutput);

            Assert.Equal(0, favorite.ExitCode);
            Assert.Contains($"Favorite set: {assetId}", favorite.StandardOutput);
            Assert.Equal(0, favorites.ExitCode);
            Assert.Contains("Favorite assets: 1", favorites.StandardOutput);
            Assert.Contains(assetId, favorites.StandardOutput);
            Assert.Contains("favorite=True", favorites.StandardOutput);
            Assert.Equal(0, unfavorite.ExitCode);
            Assert.Contains($"Favorite cleared: {assetId}", unfavorite.StandardOutput);
            Assert.Equal(0, favoritesAfterClear.ExitCode);
            Assert.Contains("Favorite assets: 0", favoritesAfterClear.StandardOutput);
            Assert.Equal(2, invalidFilter.ExitCode);
            Assert.Contains("Invalid --date-from value", invalidFilter.StandardError);

            Assert.Equal(0, details.ExitCode);
            Assert.Contains("Original filename: catalog1.png", details.StandardOutput);
            Assert.Contains("Media type: Photo", details.StandardOutput);
            Assert.Contains("SHA256:", details.StandardOutput);
            Assert.Contains($"Small thumbnail: Completed:Cache/Thumbnails/v{ThumbnailRenderer.CacheVersion}/small/", details.StandardOutput);
            Assert.Contains($"Medium thumbnail: Completed:Cache/Thumbnails/v{ThumbnailRenderer.CacheVersion}/medium/", details.StandardOutput);
            Assert.Contains("Metadata:", details.StandardOutput);
            Assert.Contains($"Import session: {sessionId}", details.StandardOutput);

            Assert.Equal(0, viewerCheck.ExitCode);
            Assert.Contains("Viewer asset:", viewerCheck.StandardOutput);
            Assert.Contains("Mode: Photo", viewerCheck.StandardOutput);
            Assert.Contains("Original exists: True", viewerCheck.StandardOutput);
            Assert.Contains("Thumbnail fallback exists: True", viewerCheck.StandardOutput);
            Assert.Contains("Navigation:", viewerCheck.StandardOutput);
        }
        finally
        {
            DeleteTempLibrary(root);
            DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Main_trash_commands_move_restore_and_require_confirmed_permanent_delete()
    {
        var root = CreateTempLibraryPath();
        var source = CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "trash-cli-1.png"));
            TestImageFactory.CreateJpeg(Path.Combine(source, "trash-cli-2.jpg"));
            await CaptureConsoleAsync(() => AppProgram.Main(["--import-folder", root, source]));
            await CaptureConsoleAsync(() => AppProgram.Main(["--run-jobs", root, "10"]));

            var assetsBefore = await CaptureConsoleAsync(() => AppProgram.Main(["--list-assets", root, "10"]));
            var assetLine = assetsBefore.StandardOutput
                .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
                .First(line => line.Contains("trash-cli-1.png", StringComparison.Ordinal));
            var assetId = assetLine.Split('|', 2)[0].Trim();
            var detailsBefore = await CaptureConsoleAsync(() => AppProgram.Main(["--asset-details", root, assetId]));
            var originalPath = ResolveOutputPath(root, ReadOutputValue(detailsBefore.StandardOutput, "Library path:"));
            var sidecarPath = ResolveOutputPath(root, ReadOutputValue(detailsBefore.StandardOutput, "Sidecar path:"));
            var smallPath = ResolveStatusPath(root, ReadOutputValue(detailsBefore.StandardOutput, "Small thumbnail:"));
            var mediumPath = ResolveStatusPath(root, ReadOutputValue(detailsBefore.StandardOutput, "Medium thumbnail:"));

            var moved = await CaptureConsoleAsync(() => AppProgram.Main(["--move-to-trash", root, assetId, "cli-test"]));
            var assetsAfterMove = await CaptureConsoleAsync(() => AppProgram.Main(["--list-assets", root, "10"]));
            var trashAfterMove = await CaptureConsoleAsync(() => AppProgram.Main(["--list-trash", root, "10"]));

            Assert.Equal(0, moved.ExitCode);
            Assert.Contains($"Moved to trash: {assetId}", moved.StandardOutput);
            Assert.DoesNotContain(assetId, assetsAfterMove.StandardOutput);
            Assert.Contains(assetId, trashAfterMove.StandardOutput);
            Assert.Contains("cli-test", trashAfterMove.StandardOutput);
            Assert.True(File.Exists(originalPath));
            Assert.True(File.Exists(sidecarPath));
            Assert.True(File.Exists(smallPath));
            Assert.True(File.Exists(mediumPath));

            var restored = await CaptureConsoleAsync(() => AppProgram.Main(["--restore-from-trash", root, assetId]));
            var assetsAfterRestore = await CaptureConsoleAsync(() => AppProgram.Main(["--list-assets", root, "10"]));
            var trashAfterRestore = await CaptureConsoleAsync(() => AppProgram.Main(["--list-trash", root, "10"]));

            Assert.Equal(0, restored.ExitCode);
            Assert.Contains($"Restored from trash: {assetId}", restored.StandardOutput);
            Assert.Contains(assetId, assetsAfterRestore.StandardOutput);
            Assert.DoesNotContain(assetId, trashAfterRestore.StandardOutput);

            await CaptureConsoleAsync(() => AppProgram.Main(["--move-to-trash", root, assetId, "delete-cli"]));
            var refused = await CaptureConsoleAsync(() => AppProgram.Main(["--delete-permanently", root, assetId]));
            Assert.Equal(2, refused.ExitCode);
            Assert.Contains("--confirm", refused.StandardError);
            Assert.True(File.Exists(originalPath));

            var deleted = await CaptureConsoleAsync(() => AppProgram.Main(["--delete-permanently", root, assetId, "--confirm"]));
            var trashAfterDelete = await CaptureConsoleAsync(() => AppProgram.Main(["--list-trash", root, "10"]));
            var assetsAfterDelete = await CaptureConsoleAsync(() => AppProgram.Main(["--list-assets", root, "10"]));

            Assert.Equal(0, deleted.ExitCode);
            Assert.Contains($"Permanently deleted: {assetId}", deleted.StandardOutput);
            Assert.DoesNotContain(assetId, trashAfterDelete.StandardOutput);
            Assert.DoesNotContain(assetId, assetsAfterDelete.StandardOutput);
            Assert.False(File.Exists(originalPath));
            Assert.False(File.Exists(sidecarPath));
            Assert.False(File.Exists(smallPath));
            Assert.False(File.Exists(mediumPath));
            Assert.True(File.Exists(Path.Combine(source, "trash-cli-1.png")));
        }
        finally
        {
            DeleteTempLibrary(root);
            DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Main_list_metadata_prints_recent_metadata_rows()
    {
        var root = CreateTempLibraryPath();
        try
        {
            var paths = await new LibraryLayoutService().CreateLayoutAsync(root);
            await new LibraryManifestService().CreateManifestAsync(paths);
            await new LibraryDatabaseService().InitializeAsync(paths);
            var asset = new Asset(
                Id: "asset-metadata-cli",
                MediaType: MediaType.Photo,
                LibraryPath: "Originals/Unknown/metadata.jpg",
                OriginalFilename: "metadata.jpg",
                LibraryFilename: "metadata.jpg",
                Extension: ".jpg",
                FileSize: 100,
                ImportedAtUtc: DateTimeOffset.Parse("2026-05-21T12:00:00Z"));
            await new AssetRepository(paths).AddAsync(asset);
            var metadata = new ExtractedMetadata(
                AssetId: asset.Id,
                MetadataSource: MetadataSources.ExifTool,
                MetadataConfidence: MetadataConfidence.High.ToString(),
                TakenAtUtc: DateTimeOffset.Parse("2024-03-15T10:34:56Z"),
                Width: 1024,
                Height: 768,
                CameraMake: "Pearl",
                CameraModel: "TestCam",
                GpsLat: 50.1,
                GpsLon: 8.6);
            await new AssetMetadataRepository(paths).UpsertAsync(metadata);
            await new AssetRepository(paths).UpdateMetadataFieldsAsync(asset.Id, metadata.TakenAtUtc, metadata.Width, metadata.Height, metadata.DurationMs);

            var result = await CaptureConsoleAsync(() => AppProgram.Main(["--list-metadata", root, "10"]));

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("Total metadata rows: 1", result.StandardOutput);
            Assert.Contains(asset.Id, result.StandardOutput);
            Assert.Contains("Pearl TestCam", result.StandardOutput);
            Assert.Contains("gps=present", result.StandardOutput);
        }
        finally
        {
            DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Main_diagnostics_commands_show_counts_errors_and_export_report()
    {
        var root = CreateTempLibraryPath();
        var source = CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "diagnostics-cli.png"));
            await CaptureConsoleAsync(() => AppProgram.Main(["--import-folder", root, source]));
            await CaptureConsoleAsync(() => AppProgram.Main(["--import-folder", root, source]));

            var assets = await CaptureConsoleAsync(() => AppProgram.Main(["--list-assets", root, "10"]));
            var assetId = assets.StandardOutput
                .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
                .First(line => line.Contains("diagnostics-cli.png", StringComparison.Ordinal))
                .Split('|', 2)[0]
                .Trim();
            await CaptureConsoleAsync(() => AppProgram.Main(["--move-to-trash", root, assetId, "diagnostics-cli"]));
            var refused = await CaptureConsoleAsync(() => AppProgram.Main(["--delete-permanently", root, assetId]));

            var summary = await CaptureConsoleAsync(() => AppProgram.Main(["--diagnostics-summary", root]));
            var diagnostics = await CaptureConsoleAsync(() => AppProgram.Main(["--list-diagnostics", root, "50"]));
            var errors = await CaptureConsoleAsync(() => AppProgram.Main(["--list-errors", root, "50"]));
            var export = await CaptureConsoleAsync(() => AppProgram.Main(["--export-diagnostics", root]));
            var reportPath = ReadOutputValue(export.StandardOutput, "Diagnostic report exported:");
            var report = await File.ReadAllTextAsync(reportPath);

            Assert.Equal(2, refused.ExitCode);
            Assert.Equal(0, summary.ExitCode);
            Assert.Contains("Total diagnostic events:", summary.StandardOutput);
            Assert.Contains("Warning count:", summary.StandardOutput);
            Assert.Contains("Error count:", summary.StandardOutput);

            Assert.Equal(0, diagnostics.ExitCode);
            Assert.Contains("Diagnostic events:", diagnostics.StandardOutput);
            Assert.Contains(DiagnosticEventCodes.ImportDuplicateSkipped, diagnostics.StandardOutput);
            Assert.Contains(DiagnosticEventCodes.PermanentDeleteRefused, diagnostics.StandardOutput);

            Assert.Equal(0, errors.ExitCode);
            Assert.Contains("Diagnostic errors:", errors.StandardOutput);

            Assert.Equal(0, export.ExitCode);
            Assert.True(File.Exists(reportPath));
            Assert.DoesNotContain(root, report, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("raw_json", report, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("FaceEmbedding", report, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteTempLibrary(root);
            DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Main_performance_synthetic_and_retry_commands_run_locally()
    {
        var root = CreateTempLibraryPath();
        try
        {
            var synthetic = await CaptureConsoleAsync(() => AppProgram.Main(["--create-synthetic-library", root, "120"]));
            var summary = await CaptureConsoleAsync(() => AppProgram.Main(["--performance-summary", root]));
            var search = await CaptureConsoleAsync(() => AppProgram.Main(["--search-assets", root, "IMG", "20"]));
            var retry = await CaptureConsoleAsync(() => AppProgram.Main(["--retry-failed-jobs", root, "20"]));

            Assert.Equal(0, synthetic.ExitCode);
            Assert.Contains("Assets inserted: 120", synthetic.StandardOutput);
            Assert.Contains("No real media files were created", synthetic.StandardOutput);

            Assert.Equal(0, summary.ExitCode);
            Assert.Contains("Asset count: 120", summary.StandardOutput);
            Assert.Contains("Performance diagnostics are local-only", summary.StandardOutput);

            Assert.Equal(0, search.ExitCode);
            Assert.Contains("Matched assets: 20", search.StandardOutput);

            Assert.Equal(0, retry.ExitCode);
            Assert.Contains("Failed jobs retried:", retry.StandardOutput);
        }
        finally
        {
            DeleteTempLibrary(root);
        }
    }

    // T109: --create-library made a library anywhere. It now follows the Desktop's rules; T117: inside the program
    // folder it warns and goes on, as the Desktop does after its question.
    [Fact]
    public async Task Create_library_refuses_the_places_the_Desktop_refuses()
    {
        var package = TestLibraryFactory.CreateTempLibraryPath();
        var before = PearlPhotos.Storage.LibraryLocationPolicy.ProgramFolder;
        try
        {
            Directory.CreateDirectory(Path.Combine(package, "Cli"));
            File.WriteAllText(Path.Combine(package, "RELEASE_MANIFEST.json"), "{}");
            PearlPhotos.Storage.LibraryLocationPolicy.ProgramFolder = PearlPhotos.Storage.LibraryLocationPolicy.FindProgramFolder(Path.Combine(package, "Cli"));

            var inside = Path.Combine(package, "My Library");
            var warned = await CaptureConsoleAsync(() => AppProgram.Main(["--create-library", inside]));
            Assert.Equal(0, warned.ExitCode);
            Assert.Contains("Warning: The library will be inside the program folder. " + PearlPhotos.Storage.LibraryLocationPolicy.InsideProgramFolderMessage, warned.StandardError, StringComparison.Ordinal);
            Assert.True(Directory.Exists(Path.Combine(inside, "Database")));

            var withFiles = Path.Combine(package + "-photos");
            Directory.CreateDirectory(withFiles);
            File.WriteAllText(Path.Combine(withFiles, "notes.txt"), "not a library");
            var notEmpty = await CaptureConsoleAsync(() => AppProgram.Main(["--create-library", withFiles]));
            Assert.Equal(1, notEmpty.ExitCode);
            Assert.Contains(PearlPhotos.Storage.LibraryLocationPolicy.NotEmptyMessage, notEmpty.StandardError, StringComparison.Ordinal);

            var outside = package + "-library";
            var created = await CaptureConsoleAsync(() => AppProgram.Main(["--create-library", outside]));
            Assert.Equal(0, created.ExitCode);
            Assert.True(Directory.Exists(Path.Combine(outside, "Database")));
        }
        finally
        {
            PearlPhotos.Storage.LibraryLocationPolicy.ProgramFolder = before;
            TestLibraryFactory.DeleteTempLibrary(package);
            TestLibraryFactory.DeleteTempLibrary(package + "-photos");
            TestLibraryFactory.DeleteTempLibrary(package + "-library");
        }
    }
    private static async Task<(int ExitCode, string StandardOutput, string StandardError)> CaptureConsoleAsync(Func<Task<int>> action)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var standardOutput = new StringWriter();
        using var standardError = new StringWriter();

        try
        {
            Console.SetOut(standardOutput);
            Console.SetError(standardError);
            var exitCode = await action();
            return (exitCode, standardOutput.ToString(), standardError.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private static string CreateTempLibraryPath()
        => Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests", Guid.NewGuid().ToString("N"));

    private static string ReadOutputValue(string output, string prefix)
        => output
            .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
            .Single(line => line.StartsWith(prefix, StringComparison.Ordinal))
            [prefix.Length..]
            .Trim();

    private static string ResolveOutputPath(string root, string relativePath)
        => Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));

    private static string ResolveStatusPath(string root, string statusAndPath)
    {
        var parts = statusAndPath.Split(':', 2);
        return ResolveOutputPath(root, parts.Length == 2 ? parts[1] : statusAndPath);
    }

    private static void DeleteTempLibrary(string root)
    {
        var fullRoot = Path.GetFullPath(root);
        var allowedRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests"));
        if (Directory.Exists(fullRoot) && fullRoot.StartsWith(allowedRoot, StringComparison.OrdinalIgnoreCase))
        {
            Directory.Delete(fullRoot, recursive: true);
        }
    }
}
