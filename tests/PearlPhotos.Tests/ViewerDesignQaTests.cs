using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PearlPhotos.Desktop;

namespace PearlPhotos.Tests;

[Collection("WPF design captures")]
public sealed class ViewerDesignQaTests
{
    [Fact]
    public void Synthetic_photo_viewer_design_QA_capture_is_opt_in_and_hardware_neutral()
    {
        if (!string.Equals(
                Environment.GetEnvironmentVariable("PEARLPHOTOS_CAPTURE_VIEWER"),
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
                CaptureViewerStates();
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

    private static void CaptureViewerStates()
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        EnsureApplicationResources(app);

        var root = FindRepositoryRoot();
        var output = Path.Combine(root, "artifacts", "design-qa-viewer");
        Directory.CreateDirectory(output);
        var referencePath = Path.Combine(root, "Pages", "designPhotoViewer.png");
        var reference = BitmapFrame.Create(new Uri(referencePath, UriKind.Absolute));
        var crop = new CroppedBitmap(
            reference,
            new Int32Rect(
                (int)(reference.PixelWidth * 0.052),
                (int)(reference.PixelHeight * 0.124),
                (int)(reference.PixelWidth * 0.684),
                (int)(reference.PixelHeight * 0.70)));
        var previewPath = Path.Combine(output, "synthetic-viewer-preview.png");
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(crop));
        using (var stream = File.Create(previewPath))
        {
            encoder.Save(stream);
        }

        Capture(output, "viewer-photo-synthetic.png", SyntheticViewerState.Photo(previewPath), 1600, 900);
        Capture(output, "viewer-details-synthetic.png", SyntheticViewerState.Photo(previewPath, showDetails: true), 1600, 900);
        Capture(output, "viewer-live-photo-synthetic.png", SyntheticViewerState.LivePhoto(previewPath), 1120, 760);
        Capture(output, "viewer-compact-synthetic.png", SyntheticViewerState.Photo(previewPath), 1120, 760);
        Capture(output, "viewer-minimum-synthetic.png", SyntheticViewerState.Photo(previewPath), 860, 560);
        Capture(output, "viewer-missing-synthetic.png", SyntheticViewerState.Missing(), 1600, 900);

    }

    private static void Capture(string output, string filename, SyntheticViewerState state, int width, int height)
    {
        var window = new ViewerWindow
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

        Assert.True(window.ActualWidth >= 860);
        Assert.True(window.ActualHeight >= 560);
        Assert.Contains(FindVisualChildren<ScrollViewer>(window), viewer => viewer.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled);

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

        if (app.TryFindResource("BoolToVisibility") is null)
        {
            app.Resources["BoolToVisibility"] = new BooleanToVisibilityConverter();
        }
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

    private sealed class SyntheticViewerState
    {
        private static readonly ICommand NoOp = new RelayCommand(() => { });

        private SyntheticViewerState(string? previewPath, string badge, bool showImage, bool showDetails)
        {
            DisplayImagePath = previewPath;
            DisplayImageSource = previewPath is null ? null : OrientedImageLoader.Load(previewPath);
            MediaBadge = badge;
            ShowImage = showImage;
            ShowFallback = !showImage;
            IsInfoTabSelected = !showDetails;
            IsDetailsTabSelected = showDetails;
            FilmstripItems =
            [
                new ViewerFilmstripItemViewModel("1", "IMG_2024_0501_172342.JPG", previewPath, badge, IsCurrent: true),
                new ViewerFilmstripItemViewModel("2", "IMG_2024_0428_091532.JPG", previewPath, "PHOTO", IsCurrent: false),
                new ViewerFilmstripItemViewModel("3", "IMG_2024_0420_120104.MOV", previewPath, "VIDEO", IsCurrent: false),
                new ViewerFilmstripItemViewModel("4", "IMG_2024_0412_083212.JPG", previewPath, "PHOTO", IsCurrent: false),
                new ViewerFilmstripItemViewModel("5", "IMG_2024_0408_101004.JPG", previewPath, "PHOTO", IsCurrent: false)
            ];
        }

        public string Title => "IMG_2024_0501_172342.JPG";
        public string DateLabel => "Taken May 1, 2024 · 5:23 PM";
        public string MediaBadge { get; }
        public string NavigationLabel => "2 of 18";
        public string FavoriteLabel => "Favorite";
        public bool IsFavorite => false;
        public string ZoomLabel => "43%";
        public double ZoomLevel => 1.0;
        public int VisualRotationDegrees => 0;
        public int VideoRotationDegrees => 0;
        public int MotionRotationDegrees => 0;
        public string? DisplayImagePath { get; }
        public System.Windows.Media.ImageSource? DisplayImageSource { get; }
        public bool ShowImage { get; }
        public bool ShowVideo => false;
        public Uri? VideoUri => null;
        public Uri? MotionVideoUri => null;
        public bool ShowLiveMotionPlayer => false;
        public bool ShowFallback { get; }
        public string FallbackTitle => "Original file missing";
        public string FallbackMessage => "Pearl Photos could not find the local library file. The library record and other media remain untouched.";
        public bool CanNavigatePrevious => true;
        public bool CanNavigateNext => true;
        public bool IsInfoTabSelected { get; }
        public bool IsDetailsTabSelected { get; }
        public bool IsLivePhotoMode => MediaBadge == "LIVE";
        public bool CanPlayLiveMotion => IsLivePhotoMode;
        public bool ShowLiveMotionUnavailable => IsLivePhotoMode && !CanPlayLiveMotion;
        public string LiveMotionSummary => "Motion playback is available on this system.";
        public string Dimensions => "4032 × 3024";
        public string CameraLabel => "Apple iPhone 15 Pro";
        public string LensLabel => "24 mm f/1.78";
        public string FormatLabel => "JPEG";
        public string FileSize => "3.1 MB";
        public string DurationLabel => "-";
        public bool ShowDuration => false;
        public string LibraryPathLabel => "Originals/2024/05/IMG_2024_0501_172342.JPG";
        public string ImportedLabel => "May 2, 2024 · 10:18 AM";
        public string IsoLabel => "50";
        public string ApertureLabel => "f/1.78";
        public string ShutterSpeedLabel => "1/1200 s";
        public string FocalLengthLabel => "24 mm";
        public string MetadataConfidenceLabel => "High";
        public string PlayPauseLabel => "Play";
        public ObservableCollection<ViewerFilmstripItemViewModel> FilmstripItems { get; }
        public ICommand CloseCommand => NoOp;
        public ICommand ZoomOutCommand => NoOp;
        public ICommand FitToWindowCommand => NoOp;
        public ICommand ActualSizeCommand => NoOp;
        public ICommand ZoomInCommand => NoOp;
        public ICommand RotateLeftCommand => NoOp;
        public ICommand RotateRightCommand => NoOp;
        public ICommand ToggleFavoriteCommand => NoOp;
        public ICommand PreviousCommand => NoOp;
        public ICommand NextCommand => NoOp;
        public ICommand TogglePlaybackCommand => NoOp;
        public ICommand NavigateToAssetCommand => NoOp;
        public ICommand SelectInfoTabCommand => NoOp;
        public ICommand SelectDetailsTabCommand => NoOp;
        public static SyntheticViewerState Photo(string previewPath, bool showDetails = false)
            => new(previewPath, "PHOTO", showImage: true, showDetails);

        public static SyntheticViewerState LivePhoto(string previewPath)
            => new(previewPath, "LIVE", showImage: true, showDetails: false);

        public static SyntheticViewerState Missing()
            => new(null, "MISSING", showImage: false, showDetails: false);
    }
}
