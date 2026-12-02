using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

public sealed class HomeUxH53Tests
{
    [Fact]
    public void Metadata_panel_maps_full_consumer_metadata_in_priority_order()
    {
        var paths = LibraryPaths.FromRoot(TestLibraryFactory.CreateTempLibraryPath());
        try
        {
            var viewModel = AssetDetailsPanelViewModel.From(CreateDetails(
                cameraMake: "Apple",
                cameraModel: "iPhone 15 Pro",
                lens: "Main Camera 24mm",
                width: 4032,
                height: 3024,
                iso: "50",
                aperture: "1.78",
                shutter: "1/1200",
                focal: "6.86 mm",
                latitude: 51.05,
                longitude: 13.74), paths);

            Assert.StartsWith("20 June 2026 · ", viewModel.DateLabel, StringComparison.Ordinal);
            Assert.Equal(
                ["Camera", "Lens", "Resolution", "File type", "File size", "ISO", "Aperture", "Shutter speed", "Focal length", "Location"],
                viewModel.PrimaryMetadataRows.Select(row => row.Label));
            Assert.Contains(viewModel.PrimaryMetadataRows, row => row.Label == "Camera" && row.Value == "Apple iPhone 15 Pro");
            Assert.Contains(viewModel.PrimaryMetadataRows, row => row.Label == "Aperture" && row.Value == "f/1.78");
            Assert.False(viewModel.ShowCameraMetadataFallback);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public void Metadata_panel_hides_missing_low_value_rows_and_uses_one_graceful_fallback()
    {
        var paths = LibraryPaths.FromRoot(TestLibraryFactory.CreateTempLibraryPath());
        try
        {
            var viewModel = AssetDetailsPanelViewModel.From(CreateDetails(includeTakenAt: false), paths);

            Assert.Equal(["File type", "File size"], viewModel.PrimaryMetadataRows.Select(row => row.Label));
            Assert.DoesNotContain(viewModel.PrimaryMetadataRows, row => row.Value.Contains("unavailable", StringComparison.OrdinalIgnoreCase));
            Assert.True(viewModel.ShowCameraMetadataFallback);
            Assert.StartsWith("Imported ", viewModel.DateLabel, StringComparison.Ordinal);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public void Live_photo_keeps_consumer_copy_primary_and_pairing_details_secondary()
    {
        var paths = LibraryPaths.FromRoot(TestLibraryFactory.CreateTempLibraryPath());
        try
        {
            var viewModel = AssetDetailsPanelViewModel.From(CreateDetails(
                isLivePhoto: true,
                liveStatus: LivePhotoPairingStatus.Complete,
                liveMethod: LivePhotoPairingMethod.FilenameAndTimestamp,
                liveConfidence: 85), paths);

            Assert.Equal("Live Photo", viewModel.LivePhotoSummary);
            Assert.Contains("preserved together", viewModel.LivePhotoDescription, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("Complete / FilenameAndTimestamp / 85%", viewModel.LivePhotoTechnicalSummary);
            Assert.DoesNotContain("85%", viewModel.LivePhotoSummary, StringComparison.Ordinal);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public void Album_picker_has_unambiguous_existing_and_create_modes()
    {
        var album = new AlbumSummary("album-1", "Summer", 3, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var viewModel = new AlbumPickerViewModel([album]);

        Assert.True(viewModel.IsExistingMode);
        Assert.Equal("Summer", viewModel.SelectedAlbum?.ToString());
        Assert.Equal("Add to album", viewModel.SubmitLabel);
        Assert.Equal("album-1", viewModel.CreateSelection().ExistingAlbumId);

        viewModel.IsCreateMode = true;
        viewModel.NewAlbumName = "Summer";
        Assert.True(viewModel.IsDuplicateName);
        Assert.False(viewModel.CanSubmit);

        viewModel.NewAlbumName = "Road trip";
        Assert.True(viewModel.CanSubmit);
        Assert.Equal("Create and add", viewModel.SubmitLabel);
        Assert.Equal("Road trip", viewModel.CreateSelection().NewAlbumName);
        Assert.Null(viewModel.SelectedAlbum);
    }

    [Fact]
    public async Task Albums_navigation_lists_created_album_and_opens_its_asset()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var asset = CreateAsset("album-photo");
            await new AssetRepository(paths).AddAsync(asset);
            var repository = new AlbumRepository(paths);
            var album = await repository.CreateAsync("Summer");
            await repository.AddAssetAsync(album.AlbumId, asset.Id);

            var viewModel = new LibraryShellViewModel();
            await viewModel.OpenLibraryAsync(paths.Root);
            viewModel.NavigateToPage(LibraryShellViewModel.AlbumsNavigation);
            await viewModel.RefreshAlbumsAsync();

            var card = Assert.Single(viewModel.Albums);
            Assert.Equal("Summer", card.Name);
            Assert.Equal(1, viewModel.AlbumCount);
            Assert.True(viewModel.IsAlbumsPage);

            await viewModel.OpenAlbumAsync(card);
            Assert.Equal("Summer", viewModel.AlbumsPageTitle);
            Assert.Equal("album-photo", Assert.Single(viewModel.AlbumAssets).AssetId);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Tile_favorite_updates_asset_details_and_sidebar_count()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await new AssetRepository(paths).AddAsync(CreateAsset("favorite-photo"));
            var viewModel = new LibraryShellViewModel();
            await viewModel.OpenLibraryAsync(paths.Root);
            var tile = Assert.Single(viewModel.TimelineGroups.SelectMany(group => group.Items));
            await viewModel.SelectAssetAsync(tile);

            await viewModel.ToggleAssetFavoriteAsync(tile);

            Assert.True(tile.IsFavorite);
            Assert.True(viewModel.AssetDetails.IsFavorite);
            Assert.Equal(1, viewModel.FavoriteCount);
            Assert.Equal("Remove from favorites", tile.FavoriteToolTip);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public void Maximized_window_placement_respects_monitor_work_area_on_every_taskbar_edge()
    {
        var monitor = new NativePixelRect(0, 0, 1920, 1080);

        Assert.Equal(new MaximizedWindowPlacement(0, 0, 1920, 1040),
            WindowWorkAreaCalculator.Calculate(monitor, new NativePixelRect(0, 0, 1920, 1040)));
        Assert.Equal(new MaximizedWindowPlacement(40, 0, 1880, 1080),
            WindowWorkAreaCalculator.Calculate(monitor, new NativePixelRect(40, 0, 1920, 1080)));
        Assert.Equal(new MaximizedWindowPlacement(0, 32, 1920, 1048),
            WindowWorkAreaCalculator.Calculate(monitor, new NativePixelRect(0, 32, 1920, 1080)));
    }

    [Fact]
    public void Home_xaml_wires_albums_hearts_metadata_and_unclipped_actions()
    {
        var root = FindRepositoryRoot();
        var xaml = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        var picker = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "AlbumPickerWindow.xaml"));

        Assert.Contains("LibraryShellViewModel.AlbumsNavigation", xaml);
        Assert.Contains("ItemsSource=\"{Binding Albums}\"", xaml);
        // An open album is shown by the library's virtualized grid (filtered to the album), with its own header.
        Assert.Contains("Visibility=\"{Binding IsAlbumSurfaceActive, Converter={StaticResource BoolToVisibility}}\"", xaml);
        Assert.Contains("ToolTip=\"{Binding AssetDetails.FavoriteToolTip}\"", xaml);
        Assert.Contains("ToolTip=\"{Binding FavoriteToolTip}\"", xaml);
        // Metadata rows and the favorite heart are Pearl icons (T23).
        Assert.Contains("<desktop:PearlIcon Kind=\"{Binding Icon}\"", xaml);
        Assert.Contains("Variant=\"{Binding AssetDetails.IsFavorite, Converter={StaticResource FillWhenTrue}}\"", xaml);
        Assert.Contains("Text=\"In Explorer\"", xaml);
        Assert.Contains("Text=\"Add to album\"", xaml);
        Assert.Contains("Style=\"{StaticResource PearlActionTileButtonStyle}\"", xaml);
        Assert.Contains("IsChecked=\"{Binding IsExistingMode, Mode=TwoWay}\"", picker);
        Assert.Contains("IsChecked=\"{Binding IsCreateMode, Mode=TwoWay}\"", picker);
        Assert.Contains("Content=\"{Binding SubmitLabel}\"", picker);
    }

    private static Asset CreateAsset(string id) => new(
        Id: id,
        MediaType: MediaType.Photo,
        LibraryPath: $"Originals/2026/06/{id}.jpg",
        OriginalFilename: $"{id}.jpg",
        LibraryFilename: $"{id}.jpg",
        Extension: ".jpg",
        FileSize: 1024,
        ImportedAtUtc: new DateTimeOffset(2026, 6, 20, 12, 0, 0, TimeSpan.Zero));

    private static AssetDetailsView CreateDetails(
        string? cameraMake = null,
        string? cameraModel = null,
        string? lens = null,
        int? width = null,
        int? height = null,
        string? iso = null,
        string? aperture = null,
        string? shutter = null,
        string? focal = null,
        double? latitude = null,
        double? longitude = null,
        bool includeTakenAt = true,
        bool isLivePhoto = false,
        LivePhotoPairingStatus? liveStatus = null,
        LivePhotoPairingMethod? liveMethod = null,
        int? liveConfidence = null)
    {
        var imported = new DateTimeOffset(2026, 6, 20, 13, 0, 0, TimeSpan.Zero);
        DateTimeOffset? captured = includeTakenAt
            ? new DateTimeOffset(2026, 6, 20, 12, 30, 0, TimeSpan.Zero)
            : null;
        return new AssetDetailsView(
            AssetId: "details-photo",
            MediaType: MediaType.Photo,
            OriginalFilename: "IMG_0001.HEIC",
            LibraryFilename: "IMG_0001.HEIC",
            RelativeLibraryPath: "Originals/2026/06/IMG_0001.HEIC",
            AbsoluteLibraryPath: null,
            FileSize: 3_145_728,
            ImportedAtUtc: imported,
            TakenAtUtc: captured,
            ModifiedAtUtc: imported,
            Width: width,
            Height: height,
            DurationMs: null,
            CameraMake: cameraMake,
            CameraModel: cameraModel,
            LensModel: lens,
            GpsLat: latitude,
            GpsLon: longitude,
            Orientation: null,
            Format: "HEIC",
            MetadataSource: cameraModel is null ? null : "fixture",
            MetadataConfidence: cameraModel is null ? null : "High",
            Sha256: "abc123",
            SmallThumbnailPath: null,
            SmallThumbnailStatus: ThumbnailStatus.Pending,
            MediumThumbnailPath: null,
            MediumThumbnailStatus: ThumbnailStatus.Pending,
            ImportSessionId: "session-1",
            ImportSessionSource: "fixture",
            SidecarPath: null,
            IsDeleted: false,
            IsHidden: false,
            IsFavorite: false,
            IsLivePhoto: isLivePhoto,
            LivePhotoStatus: liveStatus,
            LivePhotoConfidenceScore: liveConfidence,
            LivePhotoPairingMethod: liveMethod,
            LivePhotoMotionAssetId: isLivePhoto ? "motion-1" : null,
            IsLivePhotoStillComponent: isLivePhoto,
            Iso: iso,
            Aperture: aperture,
            ShutterSpeed: shutter,
            FocalLength: focal);
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "PearlPhotos.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new InvalidOperationException("Could not locate PearlPhotos.sln.");
    }
}
