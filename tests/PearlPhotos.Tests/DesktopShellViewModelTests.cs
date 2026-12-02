using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Media;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

[Trait("Category", "Slow")]
public sealed class DesktopShellViewModelTests
{
    [Fact]
    public async Task Startup_without_library_shows_onboarding_when_not_completed()
    {
        var settingsPath = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        try
        {
            var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settingsPath));

            await viewModel.StartAsync(null);

            Assert.True(viewModel.IsOnboardingVisible);
            Assert.True(viewModel.IsOnboardingWelcomeStep);
            Assert.False(viewModel.HasLibrary);
            Assert.Contains("First run", viewModel.StatusMessage);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(Path.GetDirectoryName(settingsPath)!);
        }
    }

    [Fact]
    public async Task Startup_with_completed_onboarding_opens_last_library()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var settingsPath = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        try
        {
            await new AppSettingsService(settingsPath).SaveAsync(AppSettings.CreateDefault() with
            {
                OnboardingCompleted = true,
                LastLibraryPath = root
            });
            var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settingsPath));

            await viewModel.StartAsync(null);

            Assert.False(viewModel.IsOnboardingVisible);
            Assert.Equal(Path.GetFullPath(root), viewModel.CurrentLibraryPath);
            Assert.True(File.Exists(Path.Combine(root, LibraryPaths.ManifestFileName)));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(Path.GetDirectoryName(settingsPath)!);
        }
    }

    [Fact]
    public async Task Opened_empty_library_shows_dashboard_instead_of_welcome()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var viewModel = new LibraryShellViewModel();

            await viewModel.OpenLibraryAsync(root);

            Assert.True(viewModel.HasLibrary);
            Assert.True(viewModel.IsLibraryPage);
            Assert.False(viewModel.WelcomeVisible);
            Assert.False(viewModel.IsOnboardingVisible);
            Assert.Equal(0, viewModel.AssetCount);
            Assert.Empty(viewModel.TimelineGroups);
            Assert.Contains("Catalog loaded", viewModel.StatusMessage);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public void Search_placeholder_state_tracks_search_text()
    {
        var viewModel = new LibraryShellViewModel();

        Assert.True(viewModel.IsSearchPlaceholderVisible);

        viewModel.SearchText = "vacation";
        Assert.False(viewModel.IsSearchPlaceholderVisible);

        viewModel.SearchText = " ";
        Assert.True(viewModel.IsSearchPlaceholderVisible);
    }

    [Fact]
    public async Task Startup_with_broken_last_library_falls_back_without_crashing()
    {
        var blockingFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "not-a-folder");
        var settingsPath = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(blockingFile)!);
            await File.WriteAllTextAsync(blockingFile, "not a library folder");
            await new AppSettingsService(settingsPath).SaveAsync(AppSettings.CreateDefault() with
            {
                OnboardingCompleted = true,
                LastLibraryPath = blockingFile
            });
            var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settingsPath));

            await viewModel.StartAsync(null);

            Assert.False(viewModel.IsOnboardingVisible);
            Assert.False(viewModel.HasLibrary);
            Assert.Contains("The last library could not be opened: ", viewModel.StatusMessage);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(Path.GetDirectoryName(blockingFile)!);
            TestLibraryFactory.DeleteTempLibrary(Path.GetDirectoryName(settingsPath)!);
        }
    }

    [Fact]
    public async Task Onboarding_creates_library_saves_privacy_defaults_and_opens_Home()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var settingsPath = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        try
        {
            var settingsService = new AppSettingsService(settingsPath);
            var viewModel = new LibraryShellViewModel(appSettingsService: settingsService);
            await viewModel.StartAsync(null);

            // D41 (T138): the welcome, the library's place, then Start: the library opens and Home shows.
            await viewModel.ContinueOnboardingAsync();
            viewModel.OnboardingLibraryPath = root;
            Assert.Equal("Start", viewModel.OnboardingContinueText);
            await viewModel.ContinueOnboardingAsync();
            Assert.True(viewModel.HasLibrary);

            var settings = await settingsService.LoadAsync();
            Assert.True(settings.OnboardingCompleted);
            Assert.Equal(Path.GetFullPath(root), settings.LastLibraryPath);
            Assert.Equal(AppTheme.Light, settings.Theme);
            Assert.False(settings.DiagnosticsEnabled);
            Assert.False(settings.AllowCloudFeatures);
            Assert.False(settings.AllowTelemetryUpload);
            Assert.False(settings.FaceRecognitionEnabled);
            Assert.False(settings.OcrEnabled);
            Assert.False(settings.SemanticSearchEnabled);
            Assert.False(viewModel.IsOnboardingVisible);
            Assert.Equal(LibraryShellViewModel.LibraryPage, viewModel.CurrentPage);
            Assert.Equal(LibraryShellViewModel.HomeNavigation, viewModel.ActiveNavigation);
            // The empty library says what to do first, with both ways in.
            Assert.True(viewModel.IsEmptyLibraryWelcomeVisible);
            Assert.False(viewModel.IsCatalogEmptyNoteVisible);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(Path.GetDirectoryName(settingsPath)!);
        }
    }

    [Fact]
    public async Task Choose_import_folder_sets_source_path_and_requires_existing_folder()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            var picker = new FakeFolderPickerService(source);
            var viewModel = new LibraryShellViewModel(folderPickerService: picker);
            await viewModel.OpenLibraryAsync(root);

            Assert.False(viewModel.CanImportFolder);
            await viewModel.ChooseImportFolderAsync();

            Assert.Equal(source, viewModel.ImportSourcePath);
            Assert.False(viewModel.CanImportFolder);
            Assert.False(viewModel.ImportFolderCommand.CanExecute(null));
            Assert.Equal(0, viewModel.ImportFolderPreviewImportableCount);
            Assert.Contains("No supported", viewModel.ImportFolderPreviewSummary);
            Assert.Equal(1, picker.CallCount);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Dropped_folder_is_previewed_recursively_and_can_be_cleared_without_copying_files()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var nested = Path.Combine(source, "Camera", "2026");
            Directory.CreateDirectory(nested);
            TestImageFactory.CreatePng(Path.Combine(nested, "drop-preview.png"));
            await File.WriteAllTextAsync(Path.Combine(source, "readme.txt"), "not media");
            var viewModel = new LibraryShellViewModel();
            await viewModel.OpenLibraryAsync(root);

            Assert.False(viewModel.ClearImportFolderCommand.CanExecute(null));
            await viewModel.ImportFolderFromDropAsync([source]);

            Assert.Equal(Path.GetFullPath(source), viewModel.ImportSourcePath);
            Assert.Equal(FolderImportState.Ready, viewModel.FolderImportState);
            Assert.Equal(2, viewModel.ImportFolderPreviewTotalFiles);
            Assert.Equal(1, viewModel.ImportFolderPreviewImportableCount);
            Assert.Contains(viewModel.FolderImportSamples, sample => sample.Name == "drop-preview.png");
            Assert.True(viewModel.ImportFolderCommand.CanExecute(null));
            Assert.True(viewModel.ClearImportFolderCommand.CanExecute(null));
            Assert.Empty(Directory.GetFiles(Path.Combine(root, "Originals"), "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.GetFiles(Path.Combine(root, "Staging"), "*", SearchOption.AllDirectories));

            viewModel.ClearImportFolderCommand.Execute(null);

            Assert.False(viewModel.HasImportSourcePath);
            Assert.Equal(FolderImportState.Empty, viewModel.FolderImportState);
            Assert.False(viewModel.ImportFolderCommand.CanExecute(null));
            Assert.False(viewModel.ClearImportFolderCommand.CanExecute(null));
            Assert.Empty(viewModel.FolderImportSamples);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Dropping_a_file_or_multiple_paths_does_not_start_a_folder_preview()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            var sourceFile = Path.Combine(source, "photo.jpg");
            await File.WriteAllTextAsync(sourceFile, "not a folder");
            var viewModel = new LibraryShellViewModel();
            await viewModel.OpenLibraryAsync(root);

            await viewModel.ImportFolderFromDropAsync([sourceFile]);
            Assert.False(viewModel.HasImportSourcePath);
            Assert.Contains("Drop one folder", viewModel.StatusMessage);

            await viewModel.ImportFolderFromDropAsync([source, source]);
            Assert.False(viewModel.HasImportSourcePath);
            Assert.Contains("Drop one folder", viewModel.StatusMessage);
            Assert.Equal(0, viewModel.AssetCount);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Choose_import_folder_scans_preview_counts_without_importing()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "preview-photo.png"));
            await File.WriteAllTextAsync(Path.Combine(source, "preview-video.mov"), "video bytes");
            await File.WriteAllTextAsync(Path.Combine(source, "readme.txt"), "not media");
            var viewModel = new LibraryShellViewModel(folderPickerService: new FakeFolderPickerService(source));
            await viewModel.OpenLibraryAsync(root);

            await viewModel.ChooseImportFolderAsync();

            Assert.Equal(3, viewModel.ImportFolderPreviewTotalFiles);
            Assert.Equal(2, viewModel.ImportFolderPreviewImportableCount);
            Assert.Equal(1, viewModel.ImportFolderPreviewPhotoCount);
            Assert.Equal(1, viewModel.ImportFolderPreviewVideoCount);
            Assert.Equal(1, viewModel.ImportFolderPreviewUnsupportedCount);
            Assert.Contains(viewModel.FolderImportSamples, sample => sample.Name == "preview-photo.png");
            Assert.Equal(0, viewModel.AssetCount);
            Assert.Empty(Directory.GetFiles(Path.Combine(root, "Originals"), "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.GetFiles(Path.Combine(root, "Staging"), "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task OpenLibrary_loads_catalog_summary_and_thumbnail_tiles()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "grid1.png"));
            TestImageFactory.CreateJpeg(Path.Combine(source, "grid2.jpg"));

            var viewModel = new LibraryShellViewModel(confirmationService: new FakeConfirmationService(confirm: true));
            await viewModel.OpenLibraryAsync(paths.Root);
            viewModel.ImportSourcePath = source;
            await viewModel.ScanImportFolderPreviewAsync();
            await viewModel.ImportFolderAsync();
            await viewModel.RunJobsAsync();

            Assert.Equal(paths.Root, viewModel.CurrentLibraryPath);
            Assert.Equal(2, viewModel.AssetCount);
            Assert.Equal(2, viewModel.PhotoCount);
            Assert.Equal(ExpectedCompletedAfterRun(), viewModel.CompletedJobCount);
            Assert.Equal(2, viewModel.TimelineGroups.Sum(group => group.Count));
            Assert.All(
                viewModel.TimelineGroups.SelectMany(group => group.Items),
                item => Assert.True(item.HasThumbnail, item.OriginalFilename));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public void Sidebar_navigation_command_switches_dashboard_pages()
    {
        var viewModel = new LibraryShellViewModel();

        viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
        Assert.Equal(LibraryShellViewModel.LibraryPage, viewModel.CurrentPage);
        Assert.Equal(LibraryShellViewModel.HomeNavigation, viewModel.ActiveNavigation);
        // Home and All Photos are one page (T41): the hero on top, the grid of the whole library under it.
        Assert.True(viewModel.IsHomePage);
        Assert.True(viewModel.IsCatalogViewVisible);
        Assert.True(viewModel.IsLibraryHeroVisible);
        Assert.Equal("All photos", viewModel.LibraryGridTitle);

        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        Assert.Equal(LibraryShellViewModel.LibraryPage, viewModel.CurrentPage);
        Assert.Equal(LibraryShellViewModel.AllPhotosNavigation, viewModel.ActiveNavigation);
        Assert.False(viewModel.IsHomePage);
        Assert.True(viewModel.IsCatalogViewVisible);
        Assert.True(viewModel.IsLibraryHeroVisible);
        Assert.Equal("All photos", viewModel.LibraryGridTitle);

        viewModel.NavigateToPage(LibraryShellViewModel.RecentlyAddedNavigation);
        Assert.Equal(LibraryShellViewModel.LibraryPage, viewModel.CurrentPage);
        Assert.Equal(LibraryShellViewModel.RecentlyAddedNavigation, viewModel.ActiveNavigation);
        Assert.Equal("Recently added", viewModel.LibraryGridTitle);
        Assert.Equal(LibraryCatalogSortMode.ImportedNewestFirst, viewModel.SelectedSortFilter.SortMode);

        viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
        Assert.Equal(LibraryCatalogSortMode.NewestFirst, viewModel.SelectedSortFilter.SortMode);

        viewModel.NavigateToPage(LibraryShellViewModel.FavoritesNavigation);
        Assert.Equal(LibraryShellViewModel.LibraryPage, viewModel.CurrentPage);
        Assert.Equal(LibraryShellViewModel.FavoritesNavigation, viewModel.ActiveNavigation);
        Assert.Equal("Favorites", viewModel.LibraryGridTitle);
        Assert.False(viewModel.IsLibraryHeroVisible);
        Assert.True(viewModel.FavoriteOnly);

        viewModel.NavigateToPage(LibraryShellViewModel.ImportIPhonePage);
        Assert.Equal(LibraryShellViewModel.ImportIPhonePage, viewModel.CurrentPage);
        Assert.Equal(LibraryShellViewModel.ImportIPhonePage, viewModel.ActiveNavigation);
        Assert.True(viewModel.IsImportIPhonePage);
        Assert.False(viewModel.IsImportFolderPage);
        Assert.True(viewModel.IsImportPage);

        viewModel.NavigateToPage(LibraryShellViewModel.ImportFolderPage);
        Assert.Equal(LibraryShellViewModel.ImportFolderPage, viewModel.CurrentPage);
        Assert.Equal(LibraryShellViewModel.ImportFolderPage, viewModel.ActiveNavigation);
        Assert.False(viewModel.IsImportIPhonePage);
        Assert.True(viewModel.IsImportFolderPage);
        Assert.True(viewModel.IsImportPage);

        viewModel.NavigateToPage(LibraryShellViewModel.TrashPage);
        Assert.Equal(LibraryShellViewModel.TrashPage, viewModel.CurrentPage);
        Assert.Equal(LibraryShellViewModel.TrashPage, viewModel.ActiveNavigation);
        Assert.True(viewModel.IsTrashPage);

        viewModel.NavigateToPage(LibraryShellViewModel.LibraryHealthPage);
        Assert.Equal(LibraryShellViewModel.LibraryHealthPage, viewModel.CurrentPage);
        Assert.Equal(LibraryShellViewModel.LibraryHealthPage, viewModel.ActiveNavigation);
        Assert.True(viewModel.IsLibraryHealthPage);
    }

    [Fact]
    public void Settings_navigation_opens_general_and_its_sections()
    {
        var viewModel = new LibraryShellViewModel();

        viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
        Assert.Equal(LibraryShellViewModel.SettingsPage, viewModel.CurrentPage);
        Assert.Equal(LibraryShellViewModel.SettingsPage, viewModel.ActiveNavigation);
        Assert.True(viewModel.IsSettingsGeneralSection);
        Assert.False(viewModel.IsSettingsPrivacySection);
        Assert.Equal("General", viewModel.SettingsSectionTitle);

        viewModel.SettingsSectionCommand.Execute(LibraryShellViewModel.SettingsPrivacySection);
        Assert.Equal(LibraryShellViewModel.SettingsPage, viewModel.CurrentPage);
        Assert.False(viewModel.IsSettingsGeneralSection);
        Assert.True(viewModel.IsSettingsPrivacySection);
        Assert.Equal("Privacy", viewModel.SettingsSectionTitle);
    }

    [Fact]
    public async Task Library_navigation_requests_home_and_grid_scroll_targets()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var scrollTargets = new List<LibraryScrollRequest>();
            var viewModel = new LibraryShellViewModel();
            await viewModel.OpenLibraryAsync(root);
            viewModel.ScrollRequested += (_, request) => scrollTargets.Add(request);

            viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
            viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);

            // On the library page: glides to the anchors (T41).
            Assert.Equal(
                [new LibraryScrollRequest(LibraryShellViewModel.AllPhotosNavigation, Smoothly: true), new LibraryScrollRequest(LibraryShellViewModel.HomeNavigation, Smoothly: true)],
                scrollTargets);
            Assert.Equal(LibraryShellViewModel.HomeNavigation, viewModel.ActiveNavigation);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Filters_and_filename_search_reload_library_grid()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "alpha.png"));
            await File.WriteAllTextAsync(Path.Combine(source, "clip.mov"), "video");

            var viewModel = new LibraryShellViewModel(confirmationService: new FakeConfirmationService(confirm: true));
            await viewModel.OpenLibraryAsync(paths.Root);
            viewModel.ImportSourcePath = source;
            await viewModel.ScanImportFolderPreviewAsync();
            await viewModel.ImportFolderAsync();

            viewModel.SelectedMediaFilter = MediaFilterOption.Defaults.Single(option => option.MediaType == MediaType.Video);
            await viewModel.RefreshCatalogAsync();
            Assert.Single(viewModel.TimelineGroups.SelectMany(group => group.Items));
            Assert.Equal("clip.mov", viewModel.TimelineGroups.SelectMany(group => group.Items).Single().OriginalFilename);

            viewModel.SelectedMediaFilter = MediaFilterOption.Defaults[0];
            viewModel.SearchText = "alpha";
            await viewModel.RefreshCatalogAsync();
            Assert.Single(viewModel.TimelineGroups.SelectMany(group => group.Items));
            Assert.Equal("alpha.png", viewModel.TimelineGroups.SelectMany(group => group.Items).Single().OriginalFilename);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Large_library_grid_loads_bounded_page_and_load_more_appends()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            await new SyntheticLibraryBuilder().CreateAsync(root, assetCount: 250);
            var viewModel = new LibraryShellViewModel();

            await viewModel.OpenLibraryAsync(root);

            Assert.Equal(250, viewModel.AssetCount);
            Assert.Equal(200, viewModel.CatalogLoadedCount);
            Assert.Equal(200, viewModel.TimelineGroups.Sum(group => group.Count));
            // Home shows the grid of the whole library (T41): Select All takes what the grid shows.
            viewModel.SelectAllVisibleAssetsCommand.Execute(null);
            Assert.Equal(200, viewModel.SelectedAssetCount);
            viewModel.ClearAssetSelection();
            Assert.True(viewModel.CanLoadMoreAssets);

            await viewModel.LoadMoreAssetsAsync();

            Assert.Equal(250, viewModel.CatalogLoadedCount);
            Assert.Equal(250, viewModel.TimelineGroups.Sum(group => group.Count));
            Assert.False(viewModel.CanLoadMoreAssets);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Missing_thumbnail_paths_show_placeholder_tile_without_crashing()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            await File.WriteAllTextAsync(Path.Combine(source, "pending.mov"), "not a real movie");

            var viewModel = new LibraryShellViewModel(confirmationService: new FakeConfirmationService(confirm: true));
            await viewModel.OpenLibraryAsync(paths.Root);
            viewModel.ImportSourcePath = source;
            await viewModel.ScanImportFolderPreviewAsync();
            await viewModel.ImportFolderAsync();

            var item = viewModel.TimelineGroups.SelectMany(group => group.Items).Single();
            Assert.Equal("pending.mov", item.OriginalFilename);
            Assert.False(item.HasThumbnail);
            // Not a decodable video: the tile ends in a clear "unsupported" state instead of loading forever.
            Assert.Equal(ThumbnailStatus.Unsupported, item.ThumbnailState);
            // T99: a quiet placeholder that names the format, never an error.
            Assert.Equal($"MOV video{Environment.NewLine}Windows can't show a preview", item.ThumbnailStatusText);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Selecting_asset_loads_read_only_details_and_handles_missing_metadata()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "details-panel.png"));

            var viewModel = new LibraryShellViewModel(confirmationService: new FakeConfirmationService(confirm: true));
            await viewModel.OpenLibraryAsync(paths.Root);
            viewModel.ImportSourcePath = source;
            await viewModel.ScanImportFolderPreviewAsync();
            await viewModel.ImportFolderAsync();

            var item = viewModel.TimelineGroups.SelectMany(group => group.Items).Single();
            await viewModel.SelectAssetAsync(item);

            Assert.Equal(item.AssetId, viewModel.SelectedAsset?.AssetId);
            Assert.Equal("details-panel.png", viewModel.AssetDetails.Title);
            Assert.Equal("Photo", viewModel.AssetDetails.MediaType);
            Assert.StartsWith("BuiltInExif /", viewModel.AssetDetails.MetadataStatus, StringComparison.Ordinal);
            Assert.Contains("Built-in EXIF reader active", viewModel.AssetDetails.MetadataProviderHint, StringComparison.Ordinal);
            Assert.Equal("Camera info unavailable", viewModel.AssetDetails.Camera);
            Assert.Equal("Location unavailable", viewModel.AssetDetails.Gps);
            Assert.NotNull(viewModel.AssetDetails.PreviewThumbnailPath);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Asset_details_prefers_medium_thumbnail_after_jobs_run()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "medium-preview.png"));

            var viewModel = new LibraryShellViewModel(confirmationService: new FakeConfirmationService(confirm: true));
            await viewModel.OpenLibraryAsync(root);
            viewModel.ImportSourcePath = source;
            await viewModel.ScanImportFolderPreviewAsync();
            await viewModel.ImportFolderAsync();
            await viewModel.RunJobsAsync();

            var item = viewModel.TimelineGroups.SelectMany(group => group.Items).Single();
            await viewModel.SelectAssetAsync(item);

            Assert.True(viewModel.AssetDetails.HasPreviewThumbnail);
            Assert.Contains(Path.Combine("Cache", "Thumbnails"), viewModel.AssetDetails.PreviewThumbnailPath);
            Assert.Contains($"{Path.DirectorySeparatorChar}medium{Path.DirectorySeparatorChar}", viewModel.AssetDetails.PreviewThumbnailPath);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public void Desktop_metadata_formatter_formats_common_missing_and_present_values()
    {
        // Pearl's language writes the decimal (T151): "1.5 KB" or "1,5 КБ".
        Assert.Equal($"{PearlPhotos.Core.Localization.PearlFormat.Number(1.5, "N1")} KB", DesktopMetadataFormatter.FormatFileSize(1536));
        Assert.Equal("4032 \u00D7 3024", DesktopMetadataFormatter.FormatDimensions(4032, 3024));
        Assert.Equal("Dimensions unavailable", DesktopMetadataFormatter.FormatDimensions(null, 3024));
        Assert.Equal("1:05", DesktopMetadataFormatter.FormatDuration(65_000));
        Assert.Equal("Canon PearlCam", DesktopMetadataFormatter.FormatCamera("Canon", "PearlCam"));
        Assert.Equal("Camera info unavailable", DesktopMetadataFormatter.FormatCamera(null, null));
        Assert.Equal("50.12346, 8.67891", DesktopMetadataFormatter.FormatGps(50.123456, 8.678912));
        Assert.Equal("ExifTool / High", DesktopMetadataFormatter.FormatMetadataStatus("ExifTool", "High"));
        Assert.Equal("Metadata not extracted yet.", DesktopMetadataFormatter.FormatMetadataStatus(null, null));
    }

    [Fact]
    public async Task Import_page_view_model_imports_folder_and_reports_duplicate_reimport()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "import1.png"));
            TestImageFactory.CreateJpeg(Path.Combine(source, "import2.jpg"));

            var viewModel = new LibraryShellViewModel(confirmationService: new FakeConfirmationService(confirm: true));
            await viewModel.OpenLibraryAsync(root);
            viewModel.ImportSourcePath = source;

            await viewModel.ScanImportFolderPreviewAsync();
            await viewModel.ImportFolderAsync();
            Assert.Equal(2, viewModel.AssetCount);
            Assert.Equal(ExpectedPendingAfterRun(), viewModel.PendingJobCount);
            Assert.Contains("Imported 2, skipped duplicates 0, failed 0.", viewModel.ImportSummary);

            await viewModel.ImportFolderAsync();
            Assert.Equal(2, viewModel.AssetCount);
            Assert.Equal(ExpectedPendingAfterRun(), viewModel.PendingJobCount);
            Assert.Contains("Imported 0, skipped duplicates 2, failed 0.", viewModel.ImportSummary);

            viewModel.SkipExactDuplicatesForImport = false;
            await viewModel.ImportFolderAsync();
            Assert.Equal(4, viewModel.AssetCount);
            Assert.Equal(ExpectedPendingAfterRun() * 2, viewModel.PendingJobCount);
            Assert.Contains("imported duplicate copies 2", viewModel.ImportSummary);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Import_page_refreshes_iphone_devices_with_clean_no_device_state()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var detector = new FakeIPhoneDeviceDetector(IPhoneDetectionResult.NoDevices(DateTimeOffset.UtcNow));
            var coordinator = new DesktopLibraryCoordinator(iphoneDeviceDetector: detector);
            var viewModel = new LibraryShellViewModel(coordinator: coordinator);

            await viewModel.OpenLibraryAsync(root);
            await viewModel.RefreshIPhoneDevicesAsync();

            Assert.Equal(1, detector.CallCount);
            Assert.Empty(viewModel.IPhoneDevices);
            Assert.Equal(0, viewModel.IPhoneDeviceCount);
            Assert.False(viewModel.CanScanIPhone);
            Assert.Contains("No iPhone detected", viewModel.IPhoneDetectionSummary);
            Assert.Contains("Connect your iPhone", viewModel.IPhoneDetectionRecommendation);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Import_page_shows_locked_or_not_trusted_recommended_action()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var device = new IPhoneDeviceView(
                DeviceId: "iphone-test",
                DisplayName: "Test iPhone",
                BackendKind: DeviceImportBackendKind.Wpd,
                AccessStatus: IPhoneDeviceAccessStatus.NotTrusted,
                IsAccessible: false,
                LastSeenAtUtc: DateTimeOffset.UtcNow,
                UserMessage: IPhoneDeviceStatusMessages.GetUserMessage(IPhoneDeviceAccessStatus.NotTrusted),
                RecommendedAction: IPhoneDeviceStatusMessages.GetRecommendedAction(IPhoneDeviceAccessStatus.NotTrusted),
                StableDeviceHash: "abcdef1234567890");
            var detector = new FakeIPhoneDeviceDetector(new IPhoneDetectionResult(DateTimeOffset.UtcNow, [device], []));
            var coordinator = new DesktopLibraryCoordinator(iphoneDeviceDetector: detector);
            var viewModel = new LibraryShellViewModel(coordinator: coordinator);

            await viewModel.OpenLibraryAsync(root);
            await viewModel.RefreshIPhoneDevicesAsync();

            var row = Assert.Single(viewModel.IPhoneDevices);
            Assert.Equal("Test iPhone", row.DisplayName);
            Assert.Equal("NotTrusted", row.Status);
            Assert.Contains("Trust This Computer", row.RecommendedAction);
            Assert.False(viewModel.CanScanIPhone);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Import_page_scan_iphone_media_updates_preview_without_copying_files()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var device = new IPhoneDeviceView(
                DeviceId: "iphone-test",
                DisplayName: "Test iPhone",
                BackendKind: DeviceImportBackendKind.Wpd,
                AccessStatus: IPhoneDeviceAccessStatus.Connected,
                IsAccessible: false,
                LastSeenAtUtc: DateTimeOffset.UtcNow,
                UserMessage: IPhoneDeviceStatusMessages.GetUserMessage(IPhoneDeviceAccessStatus.Connected),
                RecommendedAction: IPhoneDeviceStatusMessages.GetRecommendedAction(IPhoneDeviceAccessStatus.Connected),
                StableDeviceHash: "abcdef1234567890");
            var detectionResult = new IPhoneDetectionResult(DateTimeOffset.UtcNow, [device], []);
            var scannerResult = new IPhoneMediaScanResult(
                ScanId: "scan-test",
                Device: device,
                StartedAtUtc: DateTimeOffset.UtcNow,
                FinishedAtUtc: DateTimeOffset.UtcNow,
                Candidates:
                [
                    new IPhoneMediaCandidate(
                        CandidateId: "candidate-1",
                        DeviceId: device.DeviceId,
                        DeviceDisplayName: device.DisplayName,
                        OriginalFilename: "IMG_2001.JPG",
                        Extension: "jpg",
                        MediaTypeGuess: MediaType.Photo,
                        FileSize: 1024,
                        ModifiedAtUtc: DateTimeOffset.UtcNow,
                        FastFingerprint: "fingerprint",
                        PlanningStatus: IPhoneMediaPlanningStatus.New,
                        AccessStatus: IPhoneMediaAccessStatus.Readable)
                ],
                Warnings: [],
                UserMessage: "Read-only scan completed.",
                ScanStatus: IPhoneMediaScanStatuses.Completed,
                TerminationReason: IPhoneScanTerminationReasons.Exhausted,
                BackendName: "FakeWPD");
            var scanner = new FakeIPhoneMediaScanner(scannerResult);
            var coordinator = new DesktopLibraryCoordinator(
                iphoneDeviceDetector: new FakeIPhoneDeviceDetector(detectionResult),
                iphoneMediaScanner: scanner);
            var viewModel = new LibraryShellViewModel(coordinator: coordinator);

            await viewModel.OpenLibraryAsync(root);
            Assert.True(viewModel.HasLibrary, viewModel.StatusMessage);
            await viewModel.RefreshIPhoneDevicesAsync();
            await viewModel.ScanIPhoneAsync();

            Assert.True(viewModel.CanScanIPhone);
            Assert.True(scanner.CallCount == 1, $"Scanner calls: {scanner.CallCount}. Status: {viewModel.StatusMessage}. Scan: {viewModel.IPhoneScanMessage}");
            Assert.Equal(1, viewModel.IPhoneScanTotalFound);
            Assert.Equal(1, viewModel.IPhoneScanNewCount);
            Assert.Contains("Read-only scan completed", viewModel.IPhoneScanMessage);
            var candidate = Assert.Single(viewModel.IPhoneMediaCandidates);
            Assert.Equal("IMG_2001.JPG", candidate.OriginalFilename);
            Assert.Equal("New", candidate.PlanningStatus);
            Assert.Empty(Directory.GetFiles(Path.Combine(root, "Originals"), "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.GetFiles(Path.Combine(root, "Staging"), "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Import_page_scan_iphone_timeout_recovers_without_blocking_viewmodel()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var scanner = new HangingIPhoneMediaScanner();
            var coordinator = new DesktopLibraryCoordinator(iphoneMediaScanner: scanner);
            var viewModel = new LibraryShellViewModel(
                coordinator: coordinator,
                iphoneScanTimeout: TimeSpan.FromMilliseconds(25));

            await viewModel.OpenLibraryAsync(root);
            await viewModel.ScanIPhoneAsync();

            Assert.Equal(1, scanner.CallCount);
            Assert.False(viewModel.IsIPhoneScanInProgress);
            Assert.False(viewModel.IsBusy);
            Assert.False(viewModel.HasActionableIPhoneSession);
            Assert.True(string.IsNullOrWhiteSpace(viewModel.IPhoneScanImportSessionId));
            Assert.Contains("timed out", viewModel.IPhoneScanMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("No files were copied", viewModel.IPhoneScanSummary, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Import_page_scan_iphone_cancel_transitions_to_cancelled_state()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var scanner = new HangingIPhoneMediaScanner();
            var coordinator = new DesktopLibraryCoordinator(iphoneMediaScanner: scanner);
            var viewModel = new LibraryShellViewModel(
                coordinator: coordinator,
                iphoneScanTimeout: TimeSpan.FromSeconds(5));

            await viewModel.OpenLibraryAsync(root);
            var scanTask = viewModel.ScanIPhoneAsync();
            await Task.Delay(25);

            Assert.True(viewModel.CanCancelIPhoneScan);
            Assert.True(viewModel.CancelIPhoneScanCommand.CanExecute(null));
            Assert.Contains("Scanning iPhone read-only", viewModel.IPhoneScanProgressText, StringComparison.OrdinalIgnoreCase);
            viewModel.CancelIPhoneScan();
            await scanTask;

            Assert.False(viewModel.IsIPhoneScanInProgress);
            Assert.False(viewModel.IsBusy);
            Assert.False(viewModel.HasActionableIPhoneSession);
            Assert.True(string.IsNullOrWhiteSpace(viewModel.IPhoneScanImportSessionId));
            Assert.Contains("cancelled", viewModel.IPhoneScanMessage, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Import_page_executes_iphone_import_with_duplicate_option_and_report()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var device = new IPhoneDeviceView(
                DeviceId: "iphone-test",
                DisplayName: "Test iPhone",
                BackendKind: DeviceImportBackendKind.Wpd,
                AccessStatus: IPhoneDeviceAccessStatus.Connected,
                IsAccessible: false,
                LastSeenAtUtc: DateTimeOffset.UtcNow,
                UserMessage: IPhoneDeviceStatusMessages.GetUserMessage(IPhoneDeviceAccessStatus.Connected),
                RecommendedAction: IPhoneDeviceStatusMessages.GetRecommendedAction(IPhoneDeviceAccessStatus.Connected),
                StableDeviceHash: "abcdef1234567890");
            var sessionId = await CreateIPhoneSessionAsync(paths, "IMG_3001.JPG", "device://IMG_3001.JPG", "candidate-3001");
            await new ImportSessionItemRepository(paths).SetSelectionAsync(sessionId, ["candidate-3001"], selected: true);
            var scannerResult = new IPhoneMediaScanResult(
                ScanId: "scan-import-test",
                Device: device,
                StartedAtUtc: DateTimeOffset.UtcNow,
                FinishedAtUtc: DateTimeOffset.UtcNow,
                Candidates:
                [
                    new IPhoneMediaCandidate(
                        CandidateId: "candidate-3001",
                        DeviceId: device.DeviceId,
                        DeviceDisplayName: device.DisplayName,
                        OriginalFilename: "IMG_3001.JPG",
                        Extension: "jpg",
                        MediaTypeGuess: MediaType.Photo,
                        FileSize: 1024,
                        ModifiedAtUtc: DateTimeOffset.UtcNow,
                        FastFingerprint: "fingerprint",
                        PlanningStatus: IPhoneMediaPlanningStatus.New,
                        AccessStatus: IPhoneMediaAccessStatus.Readable)
                ],
                Warnings: [],
                UserMessage: "Read-only scan completed.",
                ImportSessionId: sessionId,
                ScanStatus: IPhoneMediaScanStatuses.Completed,
                TerminationReason: IPhoneScanTerminationReasons.Exhausted,
                BackendName: "FakeWPD");
            var executor = new FakeIPhoneImportExecutor(new IPhoneImportExecutionResult(
                SessionId: sessionId,
                TotalItems: 1,
                ImportedCount: 1,
                SkippedDuplicates: 0,
                ImportedDuplicatesCount: 0,
                FailedCount: 0,
                InaccessibleCount: 0,
                UnsupportedCount: 0,
                SkipExactDuplicates: false,
                StartedAtUtc: DateTimeOffset.UtcNow,
                FinishedAtUtc: DateTimeOffset.UtcNow,
                ImportedAssetIds: ["asset-imported"],
                Errors: [],
                DeviceDisplayName: "Test iPhone",
                UserMessage: "Fake import completed."));
            var coordinator = new DesktopLibraryCoordinator(
                iphoneDeviceDetector: new FakeIPhoneDeviceDetector(new IPhoneDetectionResult(DateTimeOffset.UtcNow, [device], [])),
                iphoneMediaScanner: new FakeIPhoneMediaScanner(scannerResult),
                iphoneImportExecutor: executor);
            var confirmation = new FakeConfirmationService(confirm: false);
            var viewModel = new LibraryShellViewModel(
                coordinator: coordinator,
                confirmationService: confirmation);

            await viewModel.OpenLibraryAsync(paths.Root);
            await viewModel.ScanIPhoneAsync();
            var destination = TestLibraryFactory.CreateIPhoneDestination(paths);
            Directory.CreateDirectory(destination);
            viewModel.IPhoneDestinationFolderPath = destination;
            viewModel.SkipExactDuplicatesForImport = false;
            await viewModel.ImportIPhoneAsync();

            Assert.Equal(0, executor.ExecuteCallCount);
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories));
            // The confirmation states the count, the folder, that it becomes a library folder, the duplicate policy,
            // and that the iPhone is only read, in plain words (T55, I2).
            Assert.StartsWith("1 item", confirmation.LastMessage);
            Assert.Contains($"To {LibraryShellViewModel.ShortenPathMiddle(destination, 60)} · Pearl adds this folder to your library", confirmation.LastMessage);
            Assert.Contains("Already in your library — copied again, as separate items", confirmation.LastMessage);
            Assert.Equal(("Import 1 item", ConfirmationKind.Normal), confirmation.Verbs[^1]);
            Assert.Contains("Your iPhone is only read, never changed", confirmation.LastMessage);

            confirmation.ConfirmResult = true;
            await viewModel.ImportIPhoneAsync();

            Assert.True(viewModel.CanImportIPhone);
            Assert.Equal(1, executor.ExecuteCallCount);
            Assert.Equal(sessionId, executor.LastSessionId);
            Assert.NotNull(executor.LastOptions);
            Assert.False(executor.LastOptions!.SkipExactDuplicates);
            Assert.Equal(destination, executor.LastOptions.DestinationFolderPath);
            Assert.Contains("Imported 1", viewModel.IPhoneImportSummary);
            Assert.Equal(1, viewModel.IPhoneImportImportedCount);
            Assert.Equal(0, viewModel.IPhoneImportFailedCount);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Jobs_view_model_runs_pending_thumbnail_jobs_and_refreshes_catalog()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "job1.png"));
            TestImageFactory.CreateJpeg(Path.Combine(source, "job2.jpg"));

            var viewModel = new LibraryShellViewModel(confirmationService: new FakeConfirmationService(confirm: true));
            await viewModel.OpenLibraryAsync(root);
            viewModel.ImportSourcePath = source;
            await viewModel.ScanImportFolderPreviewAsync();
            await viewModel.ImportFolderAsync();

            Assert.Equal(ExpectedPendingAfterRun(), viewModel.PendingJobCount);
            Assert.Equal(ExpectedCompletedAfterRun(), viewModel.CompletedJobCount);
            Assert.Equal(ExpectedPendingAfterRun(), viewModel.PendingJobCount);
            Assert.Equal(ExpectedCompletedAfterRun(), viewModel.CompletedJobCount);
            Assert.All(
                viewModel.TimelineGroups.SelectMany(group => group.Items),
                item => Assert.True(item.HasThumbnail, item.OriginalFilename));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Trash_view_model_moves_restores_and_permanently_deletes_with_confirmation()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "trash-view.png"));
            var confirmation = new FakeConfirmationService(confirm: true);

            var viewModel = new LibraryShellViewModel(confirmationService: confirmation);
            await viewModel.OpenLibraryAsync(root);
            viewModel.ImportSourcePath = source;
            await viewModel.ScanImportFolderPreviewAsync();
            await viewModel.ImportFolderAsync();
            await viewModel.RunJobsAsync();

            var item = viewModel.TimelineGroups.SelectMany(group => group.Items).Single();
            await viewModel.SelectAssetAsync(item);
            await viewModel.MoveSelectedToTrashAsync();

            Assert.Equal(2, confirmation.CallCount);
            // Pearl dialogs (T66): the copy, then the move to Trash with the danger button.
            Assert.Equal(("Copy 1 item", ConfirmationKind.Normal), confirmation.Verbs[0]);
            // One photo is named in the question (T91).
            Assert.Equal($"Move “{item.OriginalFilename}” to Trash?", confirmation.LastTitle);
            Assert.Equal(("Move to trash", ConfirmationKind.Destructive), confirmation.Verbs[1]);
            Assert.Empty(viewModel.TimelineGroups.SelectMany(group => group.Items));
            Assert.Equal(1, viewModel.TrashCount);
            Assert.Single(viewModel.TrashItems);
            Assert.True(viewModel.HasTrashItems);
            Assert.False(viewModel.HasNoTrashItems);
            Assert.False(viewModel.CanLoadMoreTrash);
            Assert.Equal("1 item", viewModel.TrashPageSummary);
            Assert.Equal("trash-view.png", viewModel.TrashItems[0].OriginalFilename);

            viewModel.SelectedTrashItem = viewModel.TrashItems[0];
            await viewModel.RestoreSelectedTrashItemAsync();

            Assert.Single(viewModel.TimelineGroups.SelectMany(group => group.Items));
            Assert.Equal(0, viewModel.TrashCount);
            Assert.Empty(viewModel.TrashItems);
            Assert.False(viewModel.HasTrashItems);
            Assert.True(viewModel.HasNoTrashItems);
            Assert.Equal("0 items", viewModel.TrashPageSummary);

            await viewModel.SelectAssetAsync(viewModel.TimelineGroups.SelectMany(group => group.Items).Single());
            await viewModel.MoveSelectedToTrashAsync();
            viewModel.SelectedTrashItem = viewModel.TrashItems[0];
            confirmation.ConfirmResult = false;
            await viewModel.PermanentlyDeleteSelectedTrashItemAsync();

            Assert.Equal(4, confirmation.CallCount);
            Assert.Equal(1, viewModel.TrashCount);
            Assert.Contains("cancelled", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);

            confirmation.ConfirmResult = true;
            viewModel.SelectedTrashItem = viewModel.TrashItems[0];
            await viewModel.PermanentlyDeleteSelectedTrashItemAsync();

            Assert.Equal(5, confirmation.CallCount);
            Assert.Equal("Delete this item permanently?", confirmation.LastTitle);
            Assert.Equal(("Delete permanently", ConfirmationKind.Destructive), confirmation.Verbs[^1]);
            // A copied original lives in Pearl's Originals folder, so the confirmation says it is deleted there.
            Assert.Contains("Originals folder", confirmation.LastMessage, StringComparison.Ordinal);
            Assert.Contains("never touched", confirmation.LastMessage, StringComparison.Ordinal);
            Assert.Equal(0, viewModel.TrashCount);
            Assert.Empty(viewModel.TimelineGroups.SelectMany(group => group.Items));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Trash_view_model_handles_missing_thumbnail_without_crashing()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "trash-no-thumb.png"));
            var viewModel = new LibraryShellViewModel(confirmationService: new FakeConfirmationService(confirm: true));
            await viewModel.OpenLibraryAsync(root);
            viewModel.ImportSourcePath = source;
            await viewModel.ScanImportFolderPreviewAsync();
            await viewModel.ImportFolderAsync();

            var item = viewModel.TimelineGroups.SelectMany(group => group.Items).Single();
            await viewModel.SelectAssetAsync(item);
            await viewModel.MoveSelectedToTrashAsync();

            Assert.Single(viewModel.TrashItems);
            Assert.True(viewModel.TrashItems[0].HasThumbnail);
            Assert.Equal("trash-no-thumb.png", viewModel.TrashItems[0].OriginalFilename);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Opening_another_library_clears_old_trash_rows_and_selection()
    {
        var firstRoot = TestLibraryFactory.CreateTempLibraryPath();
        var secondRoot = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "old-library-trash.png"));
            var viewModel = new LibraryShellViewModel(confirmationService: new FakeConfirmationService(confirm: true));
            await viewModel.OpenLibraryAsync(firstRoot);
            viewModel.ImportSourcePath = source;
            await viewModel.ScanImportFolderPreviewAsync();
            await viewModel.ImportFolderAsync();
            await viewModel.RunJobsAsync();

            var asset = viewModel.TimelineGroups.SelectMany(group => group.Items).Single();
            await viewModel.SelectAssetAsync(asset);
            await viewModel.MoveSelectedToTrashAsync();
            viewModel.SelectedTrashItem = viewModel.TrashItems.Single();
            Assert.True(viewModel.PermanentlyDeleteTrashItemCommand.CanExecute(null));

            await viewModel.OpenLibraryAsync(secondRoot);

            Assert.Empty(viewModel.TrashItems);
            Assert.Null(viewModel.SelectedTrashItem);
            Assert.Equal(0, viewModel.TrashCount);
            Assert.True(viewModel.HasNoTrashItems);
            Assert.False(viewModel.PermanentlyDeleteTrashItemCommand.CanExecute(null));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(firstRoot);
            TestLibraryFactory.DeleteTempLibrary(secondRoot);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Diagnostics_view_model_loads_filters_and_exports_report()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "desktop-diagnostics.png"));

            var viewModel = new LibraryShellViewModel(confirmationService: new FakeConfirmationService(confirm: true));
            await viewModel.OpenLibraryAsync(root);
            viewModel.ImportSourcePath = source;
            await viewModel.ScanImportFolderPreviewAsync();
            await viewModel.ImportFolderAsync();
            await viewModel.ImportFolderAsync();

            var item = viewModel.TimelineGroups.SelectMany(group => group.Items).Single();
            await viewModel.SelectAssetAsync(item);
            await viewModel.MoveSelectedToTrashAsync();
            viewModel.SelectedTrashItem = viewModel.TrashItems[0];
            await viewModel.PermanentlyDeleteSelectedTrashItemAsync();

            await viewModel.RefreshDiagnosticsAsync();
            Assert.True(viewModel.DiagnosticInfoCount > 0);
            Assert.True(viewModel.DiagnosticEvents.Count > 0);

            viewModel.SelectedDiagnosticFilter = "Warnings";
            Assert.All(viewModel.DiagnosticEvents, row => Assert.Equal("Warning", row.Severity));
            Assert.Contains("latest 200 events", viewModel.DiagnosticListSummary, StringComparison.OrdinalIgnoreCase);

            viewModel.SelectedDiagnosticFilter = "Errors";
            Assert.All(viewModel.DiagnosticEvents, row => Assert.Equal("Error", row.Severity));
            Assert.Contains("latest 200 errors", viewModel.DiagnosticListSummary, StringComparison.OrdinalIgnoreCase);

            viewModel.SelectedDiagnosticFilter = "All";
            Assert.True(viewModel.DiagnosticEvents.Count > 0);

            await viewModel.ExportDiagnosticsAsync();
            Assert.True(File.Exists(viewModel.DiagnosticExportPath));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Settings_view_model_loads_paths_runs_backup_exports_manifest_and_checks_health()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "settings-backup.png"));

            var viewModel = new LibraryShellViewModel(confirmationService: new FakeConfirmationService(confirm: true));
            await viewModel.OpenLibraryAsync(root);
            viewModel.ImportSourcePath = source;
            await viewModel.ScanImportFolderPreviewAsync();
            await viewModel.ImportFolderAsync();
            await viewModel.RunJobsAsync();

            Assert.Equal(root, viewModel.SettingsRootPath);
            Assert.Contains("Database", viewModel.SettingsDatabasePath);
            Assert.NotEqual("—", viewModel.StorageMediaText);
            Assert.NotEqual("0 B", viewModel.StorageMediaText);
            Assert.True(viewModel.BackupRecommended);

            await viewModel.BackupDatabaseAsync();
            Assert.Equal(1, viewModel.BackupCount);
            Assert.False(viewModel.BackupRecommended);
            Assert.Single(viewModel.DatabaseBackups);
            Assert.True(File.Exists(viewModel.DatabaseBackups[0].BackupFilePath));
            Assert.Contains("Catalog copy created:", viewModel.BackupResult);

            await viewModel.ExportManifestAsync();
            Assert.True(File.Exists(viewModel.ManifestExportPath));

            // The one Library Health check (Settings links to it; it has no button of its own there, T26).
            await viewModel.RunLibraryHealthCheckAsync(HealthCheckDepth.Quick);
            Assert.Equal(LibraryHealthState.Healthy, viewModel.LibraryHealth.State);
            Assert.Equal("Healthy", viewModel.LibraryHealthOverall);
            Assert.StartsWith("Checked today ", viewModel.LibraryHealthLastChecked, StringComparison.Ordinal);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Viewer_command_opens_selected_asset_and_exposes_photo_zoom_state()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "viewer.png"));
            var viewerService = new FakeViewerWindowService();
            var viewModel = new LibraryShellViewModel(
                viewerWindowService: viewerService,
                confirmationService: new FakeConfirmationService(confirm: true));
            await viewModel.OpenLibraryAsync(root);
            viewModel.ImportSourcePath = source;
            await viewModel.ScanImportFolderPreviewAsync();
            await viewModel.ImportFolderAsync();
            await viewModel.RunJobsAsync();

            var asset = viewModel.TimelineGroups.SelectMany(group => group.Items).Single();
            await viewModel.SelectAssetAsync(asset);
            await viewModel.OpenSelectedViewerAsync();

            Assert.Equal(1, viewerService.ShowCount);
            Assert.NotNull(viewerService.LastViewModel);
            Assert.Equal(ViewerMode.Photo, viewerService.LastViewModel.Asset?.ViewerMode);
            Assert.True(viewerService.LastViewModel.ShowImage);
            // Fitted to the window: "Fit" (T44).
            Assert.Equal("Fit", viewerService.LastViewModel.ZoomLabel);
            Assert.Single(viewerService.LastViewModel.FilmstripItems);
            Assert.True(viewerService.LastViewModel.FilmstripItems[0].IsCurrent);

            viewerService.LastViewModel.SetViewportSize(320, 240);
            viewerService.LastViewModel.FitToWindowCommand.Execute(null);
            var imageWidth = viewerService.LastViewModel.Asset?.Width ?? 1024;
            var imageHeight = viewerService.LastViewModel.Asset?.Height ?? 640;
            var fitScale = Math.Min(1.0, Math.Min(320d / imageWidth, 240d / imageHeight));
            Assert.True(fitScale < 1);
            Assert.Equal("Fit", viewerService.LastViewModel.ZoomLabel);
            viewerService.LastViewModel.ActualSizeCommand.Execute(null);
            Assert.Equal("100%", viewerService.LastViewModel.ZoomLabel);

            viewerService.LastViewModel.ZoomInCommand.Execute(null);
            Assert.Equal("125%", viewerService.LastViewModel.ZoomLabel);
            Assert.Contains("Viewer opened", viewModel.StatusMessage);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Search_filter_favorite_and_viewer_context_use_current_catalog_query()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "alpha-search.png"));
            TestImageFactory.CreateJpeg(Path.Combine(source, "beta.jpg"));
            var viewerService = new FakeViewerWindowService();
            var viewModel = new LibraryShellViewModel(
                viewerWindowService: viewerService,
                confirmationService: new FakeConfirmationService(confirm: true));
            await viewModel.OpenLibraryAsync(root);
            viewModel.ImportSourcePath = source;
            await viewModel.ScanImportFolderPreviewAsync();
            await viewModel.ImportFolderAsync();
            await viewModel.RunJobsAsync();

            viewModel.SearchText = "alpha";
            await viewModel.RefreshCatalogAsync();

            var searched = Assert.Single(viewModel.TimelineGroups.SelectMany(group => group.Items));
            Assert.Equal("alpha-search.png", searched.OriginalFilename);
            Assert.True(viewModel.HasActiveCatalogFilters);
            await viewModel.SelectAssetAsync(searched);
            await viewModel.ToggleSelectedFavoriteAsync();

            Assert.True(viewModel.AssetDetails.IsFavorite);
            Assert.Equal("Unfavorite", viewModel.AssetDetails.FavoriteLabel);

            viewModel.SearchText = "";
            viewModel.FavoriteOnly = true;
            await viewModel.RefreshCatalogAsync();
            var favorite = Assert.Single(viewModel.TimelineGroups.SelectMany(group => group.Items));
            Assert.True(favorite.IsFavorite);

            await viewModel.SelectAssetAsync(favorite);
            await viewModel.OpenSelectedViewerAsync();

            Assert.NotNull(viewerService.LastViewModel);
            Assert.True(viewerService.LastViewModel.IsFavorite);
            Assert.Equal(1, viewerService.LastViewModel.Navigation?.TotalCount);

            await viewModel.ClearFiltersAsync();
            Assert.False(viewModel.HasActiveCatalogFilters);
            Assert.Equal(2, viewModel.TimelineGroups.SelectMany(group => group.Items).Count());

            var firstAsset = viewModel.TimelineGroups.SelectMany(group => group.Items).First();
            await viewModel.SelectAssetAsync(firstAsset);
            await viewModel.OpenSelectedViewerAsync();
            Assert.Equal(2, viewerService.LastViewModel?.FilmstripItems.Count);
            Assert.Single(viewerService.LastViewModel!.FilmstripItems, item => item.IsCurrent);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    private static int ExpectedPendingAfterRun() => 0;

    // Two metadata jobs, the Live Photo pass queued when a library opens and the one queued by the import.
    // Thumbnails are not jobs (they used to add four "superseded" rows here).
    private static int ExpectedCompletedAfterRun() => 4;

    private static async Task<string> CreateIPhoneSessionAsync(
        LibraryPaths paths,
        string filename,
        string sourcePath,
        string? itemId = null)
    {
        var session = new ImportSession(
            Id: AssetId.New().Value,
            SourceType: ImportSourceType.IPhone.ToString(),
            Status: ImportSessionStatus.Pending,
            StartedAtUtc: DateTimeOffset.UtcNow,
            SourceName: "Test iPhone",
            SourcePath: "redacted-test-device",
            TotalFound: 1,
            ScanStatus: IPhoneMediaScanStatuses.Completed,
            ScanTerminationReason: IPhoneScanTerminationReasons.Exhausted,
            ScanBackend: "FakeWPD",
            IsActionable: true);
        await new ImportSessionRepository(paths).AddAsync(session);
        await new ImportSessionItemRepository(paths).AddAsync(new ImportSessionItem(
            Id: itemId ?? AssetId.New().Value,
            SessionId: session.Id,
            SourceName: filename,
            Status: ImportItemStatus.Pending,
            SourcePath: sourcePath,
            IsSelected: false,
            PlanningStatus: IPhoneMediaPlanningStatus.New.ToString(),
            MediaType: MediaType.Photo.ToString(),
            FileSize: 1024,
            ModifiedAtUtc: DateTimeOffset.UtcNow,
            AccessStatus: IPhoneMediaAccessStatus.Readable.ToString()));
        return session.Id;
    }

    private sealed class FakeConfirmationService : IUserConfirmationService
    {
        public FakeConfirmationService(bool confirm)
        {
            ConfirmResult = confirm;
        }

        public bool ConfirmResult { get; set; }

        public int CallCount { get; private set; }

        public string LastTitle { get; private set; } = "";

        public string LastMessage { get; private set; } = "";

        public List<(string Text, ConfirmationKind Kind)> Verbs { get; } = [];

        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null)
        {
            message = TestConfirmation.Text(message, lines);
            Verbs.Add((confirmText, kind));
            LastTitle = title;
            LastMessage = message;
            CallCount++;
            return ConfirmResult;
        }
    }

    private sealed class FakeViewerWindowService : IViewerWindowService
    {
        public int ShowCount { get; private set; }

        public ViewerViewModel? LastViewModel { get; private set; }

        public void ShowViewer(ViewerViewModel viewModel)
        {
            LastViewModel = viewModel;
            ShowCount++;
        }
    }

    private sealed class FakeFolderPickerService : IFolderPickerService
    {
        private readonly string? selectedPath;

        public FakeFolderPickerService(string? selectedPath)
        {
            this.selectedPath = selectedPath;
        }

        public int CallCount { get; private set; }

        public string? PickFolder(string? initialPath = null, string? title = null)
        {
            _ = initialPath;
            _ = title;
            CallCount++;
            return selectedPath;
        }
    }

    private sealed class FakeIPhoneDeviceDetector : IIPhoneDeviceDetector
    {
        private readonly IPhoneDetectionResult result;

        public FakeIPhoneDeviceDetector(IPhoneDetectionResult result)
        {
            this.result = result;
        }

        public int CallCount { get; private set; }

        public Task<IPhoneDetectionResult> DetectAsync(CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(result);
        }
    }

    private sealed class FakeIPhoneMediaScanner : IIPhoneMediaScanner
    {
        private readonly IPhoneMediaScanResult result;

        public FakeIPhoneMediaScanner(IPhoneMediaScanResult result)
        {
            this.result = result;
        }

        public int CallCount { get; private set; }

        public Task<IPhoneMediaScanResult> ScanAsync(
            LibraryPaths libraryPaths,
            IPhoneDeviceView device,
            CancellationToken cancellationToken = default)
        {
            _ = libraryPaths;
            _ = device;
            CallCount++;
            return Task.FromResult(result);
        }

        public Task<IPhoneMediaScanResult> ScanFirstAvailableAsync(
            LibraryPaths libraryPaths,
            CancellationToken cancellationToken = default)
        {
            _ = libraryPaths;
            CallCount++;
            return Task.FromResult(result);
        }
    }

    private sealed class HangingIPhoneMediaScanner : IIPhoneMediaScanner
    {
        public int CallCount { get; private set; }

        public async Task<IPhoneMediaScanResult> ScanAsync(
            LibraryPaths libraryPaths,
            IPhoneDeviceView device,
            CancellationToken cancellationToken = default)
        {
            _ = libraryPaths;
            _ = device;
            CallCount++;
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("Unreachable.");
        }

        public async Task<IPhoneMediaScanResult> ScanFirstAvailableAsync(
            LibraryPaths libraryPaths,
            CancellationToken cancellationToken = default)
        {
            _ = libraryPaths;
            CallCount++;
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("Unreachable.");
        }
    }

    private sealed class FakeIPhoneImportExecutor : IIPhoneImportExecutor
    {
        private readonly IPhoneImportExecutionResult result;

        public FakeIPhoneImportExecutor(IPhoneImportExecutionResult result)
        {
            this.result = result;
        }

        public int ExecuteCallCount { get; private set; }

        public string? LastSessionId { get; private set; }

        public ImportOptions? LastOptions { get; private set; }

        public IReadOnlyList<string> LastSelectedItemIds { get; private set; } = [];

        public Task<IPhoneImportExecutionResult> ExecuteAsync(
            LibraryPaths libraryPaths,
            IPhoneImportRequest request,
            CancellationToken cancellationToken = default)
        {
            LastSelectedItemIds = request.SelectedItemIds;
            return ExecuteAsync(libraryPaths, request.SessionId, request.Options, cancellationToken);
        }

        public Task<IPhoneImportExecutionResult> ExecuteAsync(
            LibraryPaths libraryPaths,
            string importSessionId,
            ImportOptions options,
            CancellationToken cancellationToken = default)
        {
            _ = libraryPaths;
            LastSessionId = importSessionId;
            LastOptions = options;
            ExecuteCallCount++;
            return Task.FromResult(result);
        }

        public Task<IPhoneImportExecutionResult> ScanPlanAndExecuteAsync(
            LibraryPaths libraryPaths,
            ImportOptions options,
            int? limit = null,
            CancellationToken cancellationToken = default)
        {
            _ = libraryPaths;
            _ = limit;
            LastOptions = options;
            ExecuteCallCount++;
            return Task.FromResult(result);
        }
    }
}
