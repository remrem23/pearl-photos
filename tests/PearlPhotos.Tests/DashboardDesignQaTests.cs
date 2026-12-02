using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PearlPhotos.Core;
using PearlPhotos.Desktop;

namespace PearlPhotos.Tests;

[Collection("WPF design captures")]
public sealed class DashboardDesignQaTests
{
    [Fact]
    public void Synthetic_dashboard_design_QA_captures_are_opt_in()
    {
        if (!string.Equals(
                Environment.GetEnvironmentVariable("PEARLPHOTOS_CAPTURE_DASHBOARD"),
                "1",
                StringComparison.Ordinal))
        {
            return;
        }

        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                CaptureDashboardStates();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
    }

    private static void CaptureDashboardStates()
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        EnsureApplicationResources(app);

        var root = FindRepositoryRoot();
        var output = Path.Combine(root, "artifacts", "design-qa-dashboard");
        Directory.CreateDirectory(output);
        var thumbnails = CreateSyntheticThumbnails(
            Path.Combine(root, "Pages", "design.png"),
            output);

        Capture(output, "dashboard-populated-synthetic.png", new SyntheticDashboardState(thumbnails), 1600, 930);
        Capture(output, "dashboard-compact-synthetic.png", new SyntheticDashboardState(thumbnails), 1120, 780);
    }

    private static string[] CreateSyntheticThumbnails(string referencePath, string output)
    {
        var reference = BitmapFrame.Create(new Uri(referencePath, UriKind.Absolute));
        var regions = new[]
        {
            new Int32Rect(309, 469, 222, 127),
            new Int32Rect(557, 469, 224, 127),
            new Int32Rect(806, 469, 224, 127),
            new Int32Rect(1060, 469, 240, 127),
            new Int32Rect(309, 619, 222, 118),
            new Int32Rect(557, 619, 224, 118),
            new Int32Rect(806, 619, 224, 118),
            new Int32Rect(1060, 619, 240, 118),
            new Int32Rect(309, 761, 222, 125),
            new Int32Rect(557, 761, 224, 125),
            new Int32Rect(806, 761, 224, 125),
            new Int32Rect(1060, 761, 240, 125)
        };

        var paths = new string[regions.Length];
        for (var index = 0; index < regions.Length; index++)
        {
            var crop = new CroppedBitmap(reference, regions[index]);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(crop));
            paths[index] = Path.Combine(output, $"synthetic-photo-{index + 1:00}.png");
            using var stream = File.Create(paths[index]);
            encoder.Save(stream);
        }

        return paths;
    }

    private static void Capture(string output, string filename, SyntheticDashboardState state, int width, int height)
    {
        var window = new MainWindow
        {
            DataContext = state,
            Width = width,
            Height = height,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20_000,
            Top = -20_000,
            ShowActivated = false,
            ShowInTaskbar = false
        };
        window.Show();
        window.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

        Assert.True(window.ActualWidth >= width - 1);
        Assert.True(window.ActualHeight >= height - 1);
        Assert.Equal(Visibility.Visible, window.FindName("HeroClipRoot") is FrameworkElement hero ? hero.Visibility : Visibility.Collapsed);
        Assert.IsAssignableFrom<ScrollViewer>(window.FindName("LibraryScrollViewer"));
        // Home is the top of the library page (T41): under the hero, the gallery's toolbar ("All photos", the count, the
        // tile sizes, the sort and Filters) and the grid of the whole library; no Recent Photos section.
        Assert.Null(window.FindName("DashboardRecentPhotosControl"));
        var toolbar = Assert.IsAssignableFrom<FrameworkElement>(window.FindName("GalleryToolbarHost"));
        Assert.Equal(Visibility.Visible, toolbar.Visibility);
        Assert.Equal("All photos", Assert.IsType<TextBlock>(window.FindName("GalleryTitle")).Text);
        var heroActions = Assert.IsType<StackPanel>(window.FindName("LibraryHeroActionsPanel"));
        Assert.Equal(width < 1400 ? Visibility.Collapsed : Visibility.Visible, heroActions.Visibility);
        var filters = Assert.IsType<ToggleButton>(window.FindName("GalleryFiltersButton"));
        Assert.True(filters.IsVisible);

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(Path.Combine(output, filename)))
        {
            encoder.Save(stream);
        }

        window.Close();
    }

    private static void EnsureApplicationResources(Application app)
    {
        if (app.TryFindResource("HighTextBrush") is null)
        {
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/PearlPhotos.Desktop;component/Themes/PearlGlassBrushes.xaml", UriKind.Relative)
            });
        }

        if (app.TryFindResource("PearlFontFamily") is null)
        {
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/PearlPhotos.Desktop;component/Themes/PearlTypography.xaml", UriKind.Relative)
            });
        }

        if (app.TryFindResource("PearlLightCardStyle") is null)
        {
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/PearlPhotos.Desktop;component/Themes/PearlComponents.xaml", UriKind.Relative)
            });
        }

        app.Resources["BoolToVisibility"] = app.TryFindResource("BoolToVisibility") ?? new BooleanToVisibilityConverter();
        app.Resources["PageEqualsConverter"] = app.TryFindResource("PageEqualsConverter") ?? new PageEqualsConverter();
        app.Resources["PhotoTileWidthConverter"] = app.TryFindResource("PhotoTileWidthConverter") ?? new PhotoTileWidthConverter();
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var descendant in FindVisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "PearlPhotos.sln")))
        {
            current = current.Parent;
        }

        return current?.FullName ?? throw new InvalidOperationException("Could not locate PearlPhotos.sln.");
    }

    private sealed class SyntheticDashboardState
    {
        private static readonly ICommand NoOp = new SyntheticCommand();

        public SyntheticDashboardState(IReadOnlyList<string> thumbnails)
        {
            var filenames = new[]
            {
                "IMG_2024_0501_172342.JPG", "IMG_2024_0428_091532.JPG", "IMG_2024_0420_120104.JPG", "IMG_2024_0412_083212.JPG",
                "IMG_2024_0408_101004.JPG", "IMG_2024_0402_191522.MOV", "IMG_2024_0329_100342.JPG", "IMG_2024_0322_160517.JPG",
                "IMG_2024_0319_081407.JPG", "IMG_2024_0310_121144.JPG", "IMG_2024_0306_142310.JPG", "IMG_2024_0228_174455.JPG"
            };
            var dates = new[]
            {
                "May 1, 2024", "April 28, 2024", "April 20, 2024", "April 12, 2024", "April 8, 2024", "April 2, 2024",
                "March 29, 2024", "March 22, 2024", "March 19, 2024", "March 10, 2024", "March 6, 2024", "February 28, 2024"
            };
            var cameras = new[]
            {
                "iPhone 15 Pro", "", "", "", "Portrait photo", "Video", "iPhone 15 Pro", "", "", "", "", ""
            };
            var items = filenames.Select((filename, index) => new SyntheticAsset(
                filename,
                dates[index],
                cameras[index],
                thumbnails[index],
                index == 0 ? "LIVE" : index == 5 ? "VIDEO" : "PHOTO",
                isSelected: index == 0,
                isFavorite: index is 3 or 6)).ToArray();

            TimelineGroups.Add(new SyntheticTimelineGroup("2024", items));
            AssetDetails = AssetDetailsViewState.Create(thumbnails[0]);
        }

        public string CurrentPage => LibraryShellViewModel.LibraryPage;
        public string ActiveNavigation => LibraryShellViewModel.HomeNavigation;
        public bool WelcomeVisible => false;
        public bool IsOnboardingVisible => false;
        public bool IsLibraryPage => true;
        public bool IsLibraryHeroVisible => true;
        public bool IsHomePage => true;
        public bool IsCatalogViewVisible => true;
        public bool IsCatalogFilterBarVisible => true;
        public string LibraryGridTitle => "All photos";
        public string GalleryCountText => "18,342 items";
        public bool IsSettingsPage => false;
        public bool IsSettingsGeneralSection => false;
        public bool IsSettingsLibrarySection => false;
        public bool IsSettingsImportSection => false;
        public bool IsSettingsViewingSection => false;
        public bool IsSettingsPerformanceSection => false;
        public bool IsSettingsPrivacySection => false;
        public bool IsSettingsBackupSection => false;
        public bool IsSettingsAdvancedSection => false;
        public bool IsImportPage => false;
        public bool IsImportIPhonePage => false;
        public bool IsImportFolderPage => false;
        public bool IsRecentImportsPage => false;
        public bool IsJobsPage => false;
        public bool IsLibraryHealthPage => false;
        public bool IsTrashPage => false;
        public bool IsAlbumsPage => false;
        public bool IsViewerOpen => false;
        public bool IsAlbumContentsVisible => false;
        public bool HasLibrary => true;
        public bool IsBusy => false;
        public string CurrentLibraryPath => "C:\\Pearl Demo Library";
        public string DashboardLibrarySize => "742.3 GB";
        public int AssetCount => 18_342;
        public int PhotoCount => 16_208;
        public int VideoCount => 2_134;
        public int FavoriteCount => 1_298;
        public int AlbumCount => 124;
        public int TrashCount => 342;
        public string SearchText { get; set; } = "";
        public bool IsSearchPlaceholderVisible => string.IsNullOrWhiteSpace(SearchText);
        public string StatusMessage => "Library dashboard ready.";
        public string CatalogPageStatus => "Showing 12 recent photos";
        public bool CanLoadMoreAssets => false;
        public bool IsFilterEmptyStateVisible => false;
        public bool IsAssetSelectionMode => false;
        public string AssetSelectionSummary => "1 selected";
        public bool FavoriteOnly { get; set; }
        public bool HasGpsOnly { get; set; }
        public string CameraFilterText { get; set; } = "";
        public bool IsLargeGridDisplayMode => true;
        public bool IsCompactGridDisplayMode => false;
        public bool IsListDisplayMode => false;
        public bool IsGridDisplayMode => true;
        public double PhotoGridMinItemWidth => 220;
        public double PhotoGridMaxItemWidth => 360;
        public double PhotoGridAspectRatio => 0.67;
        public double PhotoGridItemSpacing => 14;
        public bool HasPhotoYearTimeline => false;
        public double PhotoTimelineMaximum => 0;
        public string SettingsPrivacyStatus => "Diagnostics are off by default.";
        public ObservableCollection<SyntheticTimelineGroup> TimelineGroups { get; } = [];
        public ObservableCollection<SortFilterOption> SortFilters { get; } = new(SortFilterOption.Defaults);
        public ObservableCollection<MediaFilterOption> MediaFilters { get; } = new(MediaFilterOption.Defaults);
        public ObservableCollection<DateFilterOption> DateFilters { get; } = new(DateFilterOption.Defaults);
        public ObservableCollection<ImportSessionFilterOption> ImportSessionFilters { get; } = [ImportSessionFilterOption.All];
        public SortFilterOption SelectedSortFilter { get; set; } = SortFilterOption.Defaults[0];
        public MediaFilterOption SelectedMediaFilter { get; set; } = MediaFilterOption.Defaults[0];
        public DateFilterOption SelectedDateFilter { get; set; } = DateFilterOption.Defaults[0];
        public ImportSessionFilterOption SelectedImportSessionFilter { get; set; } = ImportSessionFilterOption.All;
        public ThumbnailCornerStyle SelectedThumbnailCornerStyle { get; set; } = ThumbnailCornerStyle.Rounded;
        public AssetDetailsViewState AssetDetails { get; }

        public ICommand NavigateCommand => NoOp;
        public ICommand ToggleSelectedFavoriteCommand => NoOp;
        public ICommand ExportSelectedAssetCommand => NoOp;
        public ICommand AddSelectedToAlbumCommand => NoOp;
        public ICommand MoveSelectedToTrashCommand => NoOp;
        public ICommand RefreshSelectedMetadataCommand => NoOp;
        public ICommand ToggleAssetFavoriteCommand => NoOp;
        public ICommand SetLibraryDisplayModeCommand => NoOp;
        public ICommand RefreshCommand => NoOp;
        public ICommand ClearFiltersCommand => NoOp;
        public ICommand ClearAssetSelectionCommand => NoOp;
        public ICommand LoadMoreAssetsCommand => NoOp;
        public ICommand OpenSelectedInExplorerCommand => NoOp;
        public ICommand OpenSelectedViewerCommand => NoOp;

        private sealed class SyntheticCommand : ICommand
        {
            public event EventHandler? CanExecuteChanged
            {
                add { }
                remove { }
            }

            public bool CanExecute(object? parameter) => true;

            public void Execute(object? parameter)
            {
            }
        }
    }

    private sealed record SyntheticTimelineGroup(string DisplayLabel, IReadOnlyList<SyntheticAsset> Items)
    {
        public int Count => Items.Count;
    }

    private sealed class SyntheticAsset
    {
        public SyntheticAsset(
            string originalFilename,
            string displayDate,
            string cameraSummary,
            string thumbnailPath,
            string mediaTypeLabel,
            bool isSelected,
            bool isFavorite)
        {
            OriginalFilename = originalFilename;
            DisplayDate = displayDate;
            CameraSummary = string.IsNullOrWhiteSpace(cameraSummary) ? "PHOTO" : cameraSummary;
            ThumbnailPath = thumbnailPath;
            MediaTypeLabel = mediaTypeLabel;
            IsSelected = isSelected;
            IsFavorite = isFavorite;
        }

        public string OriginalFilename { get; }
        public string DisplayDate { get; }
        public string CameraSummary { get; }
        public string FileSizeDisplay => "3.1 MB";
        public string? ThumbnailPath { get; }
        public bool IsSelected { get; }
        public bool IsMultiSelected => false;
        public bool IsFavorite { get; }
        public string FavoriteToolTip => IsFavorite ? "Remove from favorites" : "Add to favorites";
        public string MediaTypeLabel { get; }
        public string MediaTypeText => MediaTypeLabel;
        public PearlPhotos.Desktop.PearlIconKind MediaBadgeIcon => PearlPhotos.Desktop.PearlIconKind.Live;
        public bool HasMediaBadgeIcon => false;
        // The thumbnail crops come from the supplied reference and already contain these badges.
        public bool ShowMediaBadge => false;
        public string ThumbnailStatusText => "Local preview";
    }

    private sealed class AssetDetailsViewState
    {
        private AssetDetailsViewState(string thumbnailPath)
        {
            PreviewThumbnailPath = thumbnailPath;
        }

        public string Title => "IMG_2024_0501_172342.JPG";
        public string DateLabel => "May 1, 2024 · 5:23 PM";
        public string MediaBadge => "LIVE";
        public bool HasSelection => true;
        public string? PreviewThumbnailPath { get; }
        public bool IsFavorite => false;
        public string FavoriteToolTip => "Add to favorites";
        public string MetadataProviderHint => "Metadata read from the local photo file.";
        public bool ShowCameraMetadataFallback => false;
        public string CameraMetadataFallback => "";
        public bool ShowLivePhotoSection => false;
        public string LivePhotoSummary => "";
        public string LivePhotoDescription => "";
        public string LivePhotoResourceSummary => "";
        public string LivePhotoPlaybackStatus => "";
        public string LivePhotoTechnicalSummary => "";
        public string Sha256Short => "1A2B3C4D5E6F7788";
        public string ImportSession => "iphone-import / iPhone USB";
        public string LibraryPath => "Originals/2024/05/IMG_2024_0501_172342.JPG";
        public string SidecarPath => "Metadata/IMG_2024_0501_172342.json";
        public IReadOnlyList<PearlPhotos.Desktop.MetadataRowViewModel> PrimaryMetadataRows { get; } =
        [
            new("Camera", "iPhone 15 Pro", "camera"),
            new("Lens", "24 mm f/1.78", "lens"),
            new("Resolution", "4032 × 3024 (12.2 MP)", "resolution"),
            new("File type", "JPEG", "filetype"),
            new("File size", "3.1 MB", "filesize"),
            new("ISO", "50", "iso"),
            new("Aperture", "f/1.78", "aperture"),
            new("Shutter speed", "1/1200 s", "shutter"),
            new("Location", "Banff, Alberta, Canada", "location")
        ];

        public static AssetDetailsViewState Create(string thumbnailPath) => new(thumbnailPath);
    }
}
