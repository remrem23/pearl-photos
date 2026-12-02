using System.Globalization;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop.QuickView;
using PearlPhotos.Diagnostics;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

public sealed partial class ViewerViewModel : ObservableObject
{
    private readonly DesktopLibraryCoordinator coordinator;
    private readonly LibraryPaths paths;
    private readonly LibraryCatalogQuery query;
    private ViewerAssetView? asset;
    private ViewerAssetView? liveMotionAsset;
    private ViewerNavigationContext? navigation;
    private string statusMessage = "Loading viewer...";
    private double zoomLevel = 1.0;
    private double zoomGoal = 1.0;
    private TimeSpan? liveMotionLimit;
    private int manualRotationDegrees;
    private bool isPlaying;
    private bool imageDecodeFailed;
    private string? imageDecodeFailureMessage;
    private bool isDetailsTabSelected;
    private double viewportWidth;
    private double viewportHeight;
    private double imageNaturalWidth;
    private double imageNaturalHeight;
    private bool isActualSize;
    private int videoRotationDegrees;
    private int motionRotationDegrees;
    private System.Windows.Media.ImageSource? displayImageSource;
    private bool isInfoPanelVisible = true;
    private int loadVersion;
    private string? requestedAssetId;
    private bool isLoading;
    private string? navigationAssetId;
    private bool videoFileExists;
    private bool motionFileExists;
    private string? playableVideoPath;
    private string? playableMotionPath;
    private PearlPhotos.Media.Dvd.DvdMovie? dvdMovie;
    private ViewerImage? shownImage;
    private bool isFinalImageShown;
    private readonly Dictionary<string, Task<ViewerImage?>> decodedImages = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> decodedOrder = new();

    /// <summary>Tests: decodes instead of the real decoders (to hold the photo back and see its first picture).</summary>
    internal Func<string, int, ViewerImage?>? DecodeForTests { get; set; }

    /// <summary>Longest side, in pixels, that photos are decoded at for fit-to-window (the screen size).</summary>
    public static int DisplayPixelLimit { get; set; } = 3840;

    /// <param name="infoPanelVisible">Whether the details panel shows when the viewer opens (the last choice, T44).</param>
    public ViewerViewModel(
        DesktopLibraryCoordinator coordinator,
        LibraryPaths paths,
        LibraryCatalogQuery query,
        bool infoPanelVisible = true)
    {
        this.coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        this.paths = paths ?? throw new ArgumentNullException(nameof(paths));
        this.query = query;
        isInfoPanelVisible = infoPanelVisible;

        // Not AsyncRelayCommand: a press while the previous photo is still decoding moves on at once (latest wins)
        // instead of being ignored until the decode finishes.
        PreviousCommand = new RelayCommand(() => { InteractionGovernor.NotifyInteraction(); ObserveLoad(PreviousAsync()); }, () => CanNavigatePrevious);
        NextCommand = new RelayCommand(() => { InteractionGovernor.NotifyInteraction(); ObserveLoad(NextAsync()); }, () => CanNavigateNext);
        CloseCommand = new RelayCommand(() => CloseRequested?.Invoke(this, EventArgs.Empty));
        FirstCommand = new RelayCommand(() => { InteractionGovernor.NotifyInteraction(); ObserveLoad(NavigateToEdgeAsync(last: false)); }, () => CanNavigatePrevious);
        LastCommand = new RelayCommand(() => { InteractionGovernor.NotifyInteraction(); ObserveLoad(NavigateToEdgeAsync(last: true)); }, () => CanNavigateNext);
        ZoomInCommand = new RelayCommand(ZoomIn, () => IsPhotoLike);
        ZoomOutCommand = new RelayCommand(ZoomOut, () => IsPhotoLike);
        FitToWindowCommand = new RelayCommand(FitToWindow, () => IsPhotoLike);
        ActualSizeCommand = new RelayCommand(ActualSize, () => IsPhotoLike);
        RotateLeftCommand = new RelayCommand(RotateLeft, () => IsPhotoLike);
        RotateRightCommand = new RelayCommand(RotateRight, () => IsPhotoLike);
        TogglePlaybackCommand = new RelayCommand(TogglePlayback, () => IsVideoMode || IsLivePhotoMode);
        ToggleFavoriteCommand = new AsyncRelayCommand(ToggleFavoriteAsync, () => Asset is not null);
        NavigateToAssetCommand = new RelayCommand(
            parameter =>
            {
                if (parameter is string assetId && !string.Equals(assetId, Asset?.AssetId, StringComparison.Ordinal))
                {
                    _ = LoadAsync(assetId);
                }
            },
            () => Asset is not null);
        SelectInfoTabCommand = new RelayCommand(() => SetDetailsTab(false));
        SelectDetailsTabCommand = new RelayCommand(() => SetDetailsTab(true));
        ToggleInfoPanelCommand = new RelayCommand(() => IsInfoPanelVisible = !IsInfoPanelVisible);
        FilmstripItems = [];
    }

    public event EventHandler? CloseRequested;

    /// <summary>The viewer window has closed (the grid then focuses <see cref="CurrentAssetId"/>).</summary>
    public event EventHandler? Closed;

    /// <summary>The photo on screen (or being opened).</summary>
    public string? CurrentAssetId => requestedAssetId ?? Asset?.AssetId;

    /// <summary>Zero-based position of the photo on screen in the list the viewer walks, or -1 while unknown.</summary>
    public long CurrentCatalogIndex => Navigation is { CurrentIndex: > 0 } navigation ? navigation.CurrentIndex - 1 : -1;

    public ICommand FirstCommand { get; }

    public ICommand LastCommand { get; }

    public void NotifyClosed() => Closed?.Invoke(this, EventArgs.Empty);

    public ICommand PreviousCommand { get; }

    public ICommand NextCommand { get; }

    public ICommand CloseCommand { get; }

    public ICommand ZoomInCommand { get; }

    public ICommand ZoomOutCommand { get; }

    public ICommand FitToWindowCommand { get; }

    public ICommand ActualSizeCommand { get; }

    public ICommand RotateLeftCommand { get; }

    public ICommand RotateRightCommand { get; }

    public ICommand TogglePlaybackCommand { get; }

    public ICommand ToggleFavoriteCommand { get; }

    public ICommand NavigateToAssetCommand { get; }

    public ICommand SelectInfoTabCommand { get; }

    public ICommand ToggleInfoPanelCommand { get; }

    /// <summary>Whether the right-hand info panel is shown; toggled from the viewer toolbar.</summary>
    public bool IsInfoPanelVisible
    {
        get => isInfoPanelVisible;
        set
        {
            if (isInfoPanelVisible == value)
            {
                return;
            }

            isInfoPanelVisible = value;
            OnPropertyChanged();
        }
    }

    public ICommand SelectDetailsTabCommand { get; }

    public ObservableCollection<ViewerFilmstripItemViewModel> FilmstripItems { get; }

    public ViewerAssetView? Asset
    {
        get => asset;
        private set
        {
            var assetChanged = !string.Equals(asset?.AssetId, value?.AssetId, StringComparison.Ordinal);
            if (SetProperty(ref asset, value))
            {
                if (assetChanged)
                {
                    imageNaturalWidth = value?.Width ?? 0;
                    imageNaturalHeight = value?.Height ?? 0;
                }

                RaiseAssetProperties();
            }
        }
    }

    public ViewerAssetView? LiveMotionAsset
    {
        get => liveMotionAsset;
        private set
        {
            if (SetProperty(ref liveMotionAsset, value))
            {
                OnPropertyChanged(nameof(LiveMotionSummary));
        OnPropertyChanged(nameof(LiveBadgeToolTip));
                OnPropertyChanged(nameof(LiveHint));
                OnPropertyChanged(nameof(MotionVideoPath));
                OnPropertyChanged(nameof(CanPlayLiveMotion));
                OnPropertyChanged(nameof(ShowLiveMotionUnavailable));
            }
        }
    }

    public ViewerNavigationContext? Navigation
    {
        get => navigation;
        private set
        {
            if (SetProperty(ref navigation, value))
            {
                OnPropertyChanged(nameof(CanNavigatePrevious));
                OnPropertyChanged(nameof(CanNavigateNext));
                OnPropertyChanged(nameof(NavigationLabel));
                RaiseCommandState();
            }
        }
    }

    public string StatusMessage
    {
        get => statusMessage;
        private set => SetProperty(ref statusMessage, value);
    }

    /// <summary>Fit, the furthest out the photo goes.</summary>
    public const double MinZoom = 1.0;

    public const double MaxZoom = 20.0;

    /// <summary>One notch of the wheel, one press of + or −.</summary>
    public const double ZoomStep = 1.25;

    /// <summary>The window takes the zoom to this goal over a moment, setting <see cref="ZoomLevel"/> on the way; without it the zoom is set at once.</summary>
    public Action<double>? ZoomGlide { get; set; }

    /// <summary>The zoom was set at once (another photo, the window's size at 100 %): a glide on its way ends.</summary>
    public event EventHandler? ZoomGlideCancelled;

    public double ZoomLevel
    {
        get => zoomLevel;
        internal set
        {
            if (SetProperty(ref zoomLevel, Math.Clamp(value, MinZoom, MaxZoom)))
            {
                OnPropertyChanged(nameof(ZoomLabel));
                OnPropertyChanged(nameof(IsZoomedBeyondFit));
            }
        }
    }

    /// <summary>
    /// The image is larger than the window (zoomed in past Fit): only then can it be scrolled, and only then does the
    /// viewer show scrollbars. At Fit (1.0) or below the whole image is in view.
    /// </summary>
    public bool IsZoomedBeyondFit => ZoomLevel > 1.0 + 1e-6;

    public bool IsPlaying
    {
        get => isPlaying;
        private set
        {
            if (SetProperty(ref isPlaying, value))
            {
                OnPropertyChanged(nameof(PlayPauseLabel));
                OnPropertyChanged(nameof(LiveBadgeToolTip));
                OnPropertyChanged(nameof(ShowLiveMotionPlayer));
                OnPropertyChanged(nameof(ShowImage));
        OnPropertyChanged(nameof(ShowPhotoStage));
                OnPropertyChanged(nameof(ShowPhotoStage));
                OnPropertyChanged(nameof(ShowFallback));
                RaiseVideoState();
            }
        }
    }

    public string Title => Asset?.OriginalFilename ?? Strings.Viewer_WindowTitle;

    public string MediaBadge => Asset?.ViewerMode switch
    {
        ViewerMode.LivePhoto => "LIVE",
        ViewerMode.Photo => "PHOTO",
        ViewerMode.Video => "VIDEO",
        ViewerMode.Missing => "MISSING",
        ViewerMode.Unsupported => "UNSUPPORTED",
        _ => "VIEWER"
    };

    public string? DisplayImagePath => Asset is null
        ? null
        : ResolveDisplayImagePath(Asset);

    // File existence is checked once per photo off the UI thread (LoadAsync), not on every binding read.
    private Uri? VideoFileUri => Asset?.ViewerMode == ViewerMode.Video && videoFileExists
        ? new Uri(playableVideoPath ?? Asset.AbsoluteLibraryPath!)
        : null;

    /// <summary>The video for WPF's player (MediaElement); null when Media Foundation's player plays it (T100).</summary>
    public Uri? VideoUri => UsesEnginePlayer ? null : VideoFileUri;

    /// <summary>
    /// T100: DVD, VOB, MPG and WEBM are played by Windows' Media Foundation player (<see cref="EngineVideoView"/>), which
    /// opens them where WPF's cannot, MPEG-2 with Pearl's own decoder (D28).
    /// </summary>
    public bool UsesEnginePlayer => VideoFileUri is not null && Asset?.AbsoluteLibraryPath is { } path && PearlPhotos.Media.Video.MediaEnginePlayer.IsPreferredFor(path);

    /// <summary>The file Media Foundation's player opens; null for every other item and for a DVD movie (<see cref="EngineDvdMovie"/>).</summary>
    public string? EngineVideoPath => UsesEnginePlayer && dvdMovie is null ? Asset?.AbsoluteLibraryPath : null;

    /// <summary>T100 stage C: a DVD movie's whole recording (all its VOBs as one), played from its first part to its last.</summary>
    public PearlPhotos.Media.Dvd.DvdMovie? EngineDvdMovie => UsesEnginePlayer ? dvdMovie : null;

    /// <summary>T100 stage C: the open item is a DVD movie (the catalog's tile of a disc's recording).</summary>
    public bool IsDvdMovie => dvdMovie is not null;

    public Uri? MotionVideoUri => MotionVideoPath is null ? null : new Uri(MotionVideoPath);

    /// <summary>The image on screen, already upright (see <see cref="OrientedImageLoader"/>).</summary>
    public System.Windows.Media.ImageSource? DisplayImageSource
    {
        get => displayImageSource;
        private set
        {
            if (!ReferenceEquals(displayImageSource, value))
            {
                displayImageSource = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShowVideoPoster));
            }
        }
    }

    /// <summary>Rotation stored in the video's track header; the player does not apply it on its own.</summary>
    public int VideoRotationDegrees
    {
        get => videoRotationDegrees;
        private set
        {
            if (videoRotationDegrees != value)
            {
                videoRotationDegrees = value;
                OnPropertyChanged();
            }
        }
    }

    public int MotionRotationDegrees
    {
        get => motionRotationDegrees;
        private set
        {
            if (motionRotationDegrees != value)
            {
                motionRotationDegrees = value;
                OnPropertyChanged();
            }
        }
    }

    public string? MotionVideoPath
        => LiveMotionAsset?.ViewerMode == ViewerMode.Video && motionFileExists
            ? playableMotionPath ?? LiveMotionAsset.AbsoluteLibraryPath
            : null;

    public bool IsPhotoLike => Asset?.ViewerMode is ViewerMode.Photo or ViewerMode.LivePhoto;

    public bool IsPhotoMode => Asset?.ViewerMode == ViewerMode.Photo;

    public bool IsVideoMode => Asset?.ViewerMode == ViewerMode.Video;

    public bool ShowDuration => IsVideoMode || (IsLivePhotoMode && Asset?.DurationMs is > 0);

    public bool IsLivePhotoMode => Asset?.ViewerMode == ViewerMode.LivePhoto;

    public bool IsMissingMode => Asset?.ViewerMode == ViewerMode.Missing;

    public bool IsUnsupportedMode => Asset?.ViewerMode == ViewerMode.Unsupported;

    // While a Live Photo plays, its movie covers the still completely; the still is not left showing around it.
    public bool ShowImage => !imageDecodeFailed && IsPhotoLike && !string.IsNullOrWhiteSpace(DisplayImagePath) && !ShowLiveMotionPlayer;

    public bool ShowVideo => IsVideoMode && VideoFileUri is not null;

    /// <summary>The photo's stage: the still, and a Live Photo's motion playing in the still's frame over it (T44).</summary>
    public bool ShowPhotoStage => ShowImage || ShowLiveMotionPlayer;

    public bool ShowFallback => imageDecodeFailed || IsMissingMode || IsUnsupportedMode || (!ShowImage && !ShowVideo && !ShowLiveMotionPlayer);

    public bool CanPlayLiveMotion => IsLivePhotoMode && MotionVideoPath is not null;

    public bool ShowLiveMotionPlayer => CanPlayLiveMotion && IsPlaying;

    public bool ShowLiveMotionUnavailable => IsLivePhotoMode && !CanPlayLiveMotion;

    public string FallbackTitle => imageDecodeFailed
        ? Strings.Viewer_PreviewUnavailable
        : Asset?.ViewerMode switch
        {
            ViewerMode.Missing => Strings.Viewer_OriginalMissing,
            ViewerMode.Unsupported => Strings.Viewer_UnsupportedTitle,
            ViewerMode.Video => Strings.Media_VideoPreviewUnavailable,
            ViewerMode.LivePhoto => Strings.Viewer_LiveStillUnavailable,
            _ => Strings.Viewer_PreviewUnavailable
        };

    public string FallbackMessage => imageDecodeFailed
        ? imageDecodeFailureMessage
            ?? Strings.Viewer_WindowsCannotRender
        : Asset?.UnsupportedReason
            ?? Strings.Viewer_CannotPreview;

    /// <summary>The details panel's one line about a Live Photo: "Live Photo · 2.1 s of motion" (T44).</summary>
    public string LiveMotionSummary
    {
        get
        {
            if (!IsLivePhotoMode)
            {
                return "";
            }

            if (!CanPlayLiveMotion)
            {
                return Strings.Viewer_LiveMotionCannotPlay;
            }

            var milliseconds = LiveMotionAsset?.DurationMs is > 0 ? LiveMotionAsset.DurationMs : Asset?.DurationMs;
            return milliseconds is > 0
                ? PearlText.Format(Strings.Media_LiveMotionSeconds, DesktopMetadataFormatter.FormatMotionSeconds(milliseconds.Value))
                : Strings.Viewer_LiveWithMotion;
        }
    }

    /// <summary>The one hint under the Live Photo line (G13): how to see it move.</summary>
    public string LiveHint => CanPlayLiveMotion ? Strings.Viewer_LiveHint : "";

    /// <summary>The LIVE badge on the photo (T44): every click or Space plays the motion from its start (T70).</summary>
    public string LiveBadgeToolTip => !CanPlayLiveMotion
        ? Strings.Viewer_LiveBadgeCannotPlay
        : Strings.Viewer_LiveBadgeTip;

    public string Dimensions => Asset is null
        ? "-"
        : DesktopMetadataFormatter.FormatDimensions(Asset.Width, Asset.Height);

    public string CameraLabel
    {
        get
        {
            return CameraName.Format(Asset?.CameraMake, Asset?.CameraModel) ?? Strings.Viewer_CameraDetailsUnavailable;
        }
    }

    public string LensLabel => string.IsNullOrWhiteSpace(Asset?.LensModel) ? "-" : Asset.LensModel;

    public string FormatLabel
    {
        get
        {
            var format = Asset?.Format;
            if (string.IsNullOrWhiteSpace(format))
            {
                format = Path.GetExtension(Asset?.OriginalFilename);
            }

            return string.IsNullOrWhiteSpace(format)
                ? Asset?.MediaType.ToString() ?? "-"
                : format.TrimStart('.').ToUpperInvariant();
        }
    }

    public string ImportedLabel => Asset is null
        ? "-"
        : DesktopMetadataFormatter.FormatDate(Asset.ImportedAtUtc);

    public string LibraryPathLabel => Asset?.RelativeLibraryPath ?? "-";

    /// <summary>"Location in library": the folder the file is in, Pearl's own folder by its name (C13).</summary>
    public string LocationInLibraryLabel
    {
        get
        {
            var relative = Asset?.RelativeLibraryPath;
            if (string.IsNullOrWhiteSpace(relative))
            {
                return "-";
            }

            var folders = relative.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).SkipLast(1).ToList();
            if (folders.Count > 0 && folders[0].Equals("Originals", StringComparison.OrdinalIgnoreCase))
            {
                folders[0] = "Pearl Originals";
            }

            return folders.Count == 0 ? Strings.Viewer_LibraryFolder : string.Join(" › ", folders);
        }
    }

    /// <summary>The full path, on hover over the location.</summary>
    public string? LocationInLibraryPath => Asset?.AbsoluteLibraryPath;

    /// <summary>T201: the photo has a usable place (the same rule as the map's, T200).</summary>
    public bool HasPlace => Asset is { } asset && PhotoPlaceRules.IsUsable(asset.GpsLat, asset.GpsLon);

    /// <summary>T201: the place in words: "50.0874° N, 14.4213° E".</summary>
    public string PlaceText => Asset is { GpsLat: { } lat, GpsLon: { } lon } && HasPlace ? PlacesPageViewModel.Coordinates(lat, lon) : "";

    private ICommand? showOnMapCommand;

    /// <summary>T201 (D56): "Show on the map": Places, at this photo's place.</summary>
    public ICommand ShowOnMapCommand => showOnMapCommand ??= new RelayCommand(() =>
    {
        if (Asset is { GpsLat: { } lat, GpsLon: { } lon } asset && HasPlace)
        {
            ShowOnMapRequested?.Invoke(this, new ViewerPlace(asset.AssetId, lat, lon));
        }
    });

    /// <summary>T201: the person asked to see this photo on the map (the shell opens Places).</summary>
    public event EventHandler<ViewerPlace>? ShowOnMapRequested;

    public string DurationLabel
    {
        get
        {
            if (Asset?.DurationMs is not long durationMs || durationMs < 0)
            {
                return "-";
            }

            var duration = TimeSpan.FromMilliseconds(durationMs);
            return duration.TotalHours >= 1
                ? duration.ToString(@"h\:mm\:ss")
                : duration.ToString(@"m\:ss");
        }
    }

    public string IsoLabel => Asset?.Iso ?? "-";

    public string ApertureLabel => Asset?.Aperture ?? "-";

    public string ShutterSpeedLabel => Asset?.ShutterSpeed ?? "-";

    public string FocalLengthLabel => Asset?.FocalLength ?? "-";

    public string MetadataConfidenceLabel => Asset?.MetadataConfidence ?? "-";

    public bool IsInfoTabSelected => !isDetailsTabSelected;

    public bool IsDetailsTabSelected => isDetailsTabSelected;

    public string FileSize => Asset is null
        ? "-"
        : DesktopMetadataFormatter.FormatFileSize(Asset.FileSize);

    public string DateLabel => Asset?.TakenAtUtc is null
        ? PearlText.Format(Strings.Details_ImportedOn, DesktopMetadataFormatter.FormatDate(Asset?.ImportedAtUtc ?? DateTimeOffset.MinValue))
        : PearlText.Format(Strings.Details_TakenOn, DesktopMetadataFormatter.FormatDate(Asset.TakenAtUtc.Value));

    /// <summary>Design-style capture date, e.g. "May 1, 2024 · 5:23:42 PM".</summary>
    public string DisplayDateLabel => Asset is null
        ? "-"
        : Asset.TakenAtUtc is null
            ? PearlText.Format(Strings.Details_ImportedOn, DesktopMetadataFormatter.FormatDateInSentence(Asset.ImportedAtUtc, DateTimeOffset.Now))
            : DesktopMetadataFormatter.FormatDisplayDateTime(Asset.TakenAtUtc);

    public IReadOnlyList<MetadataRowViewModel> PrimaryMetadataRows
    {
        get
        {
            var rows = new List<MetadataRowViewModel>();
            if (Asset is null)
            {
                return rows;
            }

            void Add(string label, string? value, string iconKey)
            {
                if (!string.IsNullOrWhiteSpace(value) && value != "-")
                {
                    rows.Add(new MetadataRowViewModel(label, value, iconKey));
                }
            }

            Add(Strings.Details_Camera, CameraName.Format(Asset.CameraMake, Asset.CameraModel), "camera");
            Add(Strings.Details_Lens, Asset.LensModel, "lens");
            Add(Strings.Details_Resolution, Asset.Width is null || Asset.Height is null ? null : Dimensions, "resolution");
            Add(Strings.Details_FileType, FormatLabel, "filetype");
            Add(Strings.Details_FileSize, FileSize, "filesize");
            Add(Strings.Details_Duration, ShowDuration ? DurationLabel : null, "shutter");
            Add("ISO", Asset.Iso, "iso");
            Add(Strings.Details_Aperture, string.IsNullOrWhiteSpace(Asset.Aperture) || Asset.Aperture.StartsWith("f/", StringComparison.OrdinalIgnoreCase)
                ? Asset.Aperture
                : $"f/{Asset.Aperture}", "aperture");
            Add(Strings.Details_ShutterSpeed, Asset.ShutterSpeed, "shutter");
            Add(Strings.Details_FocalLength, Asset.FocalLength, "focal");
            return rows;
        }
    }

    /// <summary>"Fit" while the photo is fitted to the window, otherwise its scale ("100%", "250%").</summary>
    public string ZoomLabel => Math.Abs(ZoomLevel - 1.0) < 1e-6 ? Strings.Viewer_ZoomFit : $"{Math.Round(ZoomLevel * FitScale * 100):0}%";

    /// <summary>
    /// Only the user's own turns: the displayed image is already upright, since the loader applies the file's
    /// orientation once. Nothing here depends on catalog metadata, which may be missing or not yet extracted.
    /// </summary>
    public int VisualRotationDegrees => NormalizeDegrees(manualRotationDegrees);

    public string RotationLabel => VisualRotationDegrees == 0 ? "0 deg" : $"{VisualRotationDegrees} deg";

    public string PlayPauseLabel => IsPlaying ? "Pause" : "Play";

    public bool IsFavorite => Asset?.IsFavorite == true;

    public string FavoriteLabel => IsFavorite ? Strings.Media_RemoveFromFavorites : Strings.Media_AddToFavorites;

    public bool CanNavigatePrevious => !string.IsNullOrWhiteSpace(Navigation?.PreviousAssetId);

    public bool CanNavigateNext => !string.IsNullOrWhiteSpace(Navigation?.NextAssetId);

    public string NavigationLabel => Navigation is null || Navigation.TotalCount == 0
        ? "-"
        : PearlText.Format(Strings.Viewer_Position, Navigation.CurrentIndex, Navigation.TotalCount);

    private double FitScale
    {
        get
        {
            var width = imageNaturalWidth;
            var height = imageNaturalHeight;
            if (VisualRotationDegrees is 90 or 270)
            {
                (width, height) = (height, width);
            }

            if (viewportWidth <= 0 || viewportHeight <= 0 || width <= 0 || height <= 0)
            {
                return 1.0;
            }

            return Math.Min(1.0, Math.Min(viewportWidth / width, viewportHeight / height));
        }
    }

    /// <summary>True once the photo on screen is the final picture (not the quick thumbnail preview).</summary>
    public bool IsFinalImageShown
    {
        get => isFinalImageShown;
        private set => SetProperty(ref isFinalImageShown, value);
    }

    public async Task LoadAsync(string assetId, CancellationToken cancellationToken = default)
    {
        // Latest request wins: a load that was overtaken (fast next/previous) stops at its next step.
        var version = ++loadVersion;
        // T103: the GIF that was playing stops at once; a fast walk past GIFs never waits for one.
        StopGif();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        requestedAssetId = assetId;
        // The previous photo's "final picture" state must not be read as this photo's.
        IsFinalImageShown = false;
        IsLoading = true;
        try
        {
            await LoadCoreAsync(assetId, version, stopwatch, cancellationToken).ConfigureAwait(true);
        }
        finally
        {
            if (version == loadVersion)
            {
                IsLoading = false;
            }
        }
    }

    /// <summary>True from a navigation until its photo, neighbours and picture are in place (the latest one only).</summary>
    public bool IsLoading
    {
        get => isLoading;
        private set => SetProperty(ref isLoading, value);
    }

    /// <summary>The whole recording of the DVD movie whose tile is <paramref name="assetId"/>; null for any other video.</summary>
    private async Task<PearlPhotos.Media.Dvd.DvdMovie?> LoadDvdMovieAsync(string assetId, CancellationToken cancellationToken)
    {
        try
        {
            return await new PearlPhotos.Storage.DvdMovieStore(paths).FindAsync(assetId, cancellationToken).ConfigureAwait(false) is { } row
                ? PearlPhotos.Media.Dvd.DvdDisc.ReadTitleSet(row.FolderPath, row.TitleSet)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            return null;
        }
    }

    private async Task LoadCoreAsync(string assetId, int version, System.Diagnostics.Stopwatch stopwatch, CancellationToken cancellationToken)
    {
        IsPlaying = false;
        SetImageDecodeFailure(null);
        var view = await coordinator.GetViewerAssetAsync(paths, assetId, cancellationToken).ConfigureAwait(true);
        var motion = view is { IsLivePhoto: true, LivePhotoMotionAssetId: { Length: > 0 } motionId }
            ? await coordinator.GetViewerAssetAsync(paths, motionId, cancellationToken).ConfigureAwait(true)
            : null;
        var videoPath = view?.ViewerMode == ViewerMode.Video ? view.AbsoluteLibraryPath : null;
        var motionPath = motion?.ViewerMode == ViewerMode.Video ? motion.AbsoluteLibraryPath : null;
        var (videoExists, motionExists, videoRotation, motionRotation, videoPlayable, motionPlayable) = await Task.Run(() =>
        {
            var videoOk = videoPath is not null && File.Exists(videoPath);
            var motionOk = motionPath is not null && File.Exists(motionPath);
            return (
                videoOk,
                motionOk,
                videoOk ? global::PearlPhotos.Media.QuickTimeVideoRotation.ReadRotationDegrees(videoPath!) : 0,
                motionOk ? global::PearlPhotos.Media.QuickTimeVideoRotation.ReadRotationDegrees(motionPath!) : 0,
                // T130: a movie saved under a photo name plays from a ".mov" copy (players go by the extension).
                videoOk ? global::PearlPhotos.Media.PlayableMoviePath.For(videoPath!) : null,
                motionOk ? global::PearlPhotos.Media.PlayableMoviePath.For(motionPath!) : null);
        }, cancellationToken).ConfigureAwait(true);
        if (version != loadVersion)
        {
            return;
        }

        // T100 stage C: a DVD movie plays as the whole recording, its parts one after another.
        var movie = videoExists && videoPath is not null && string.Equals(Path.GetExtension(videoPath), ".vob", StringComparison.OrdinalIgnoreCase)
            ? await Task.Run(() => LoadDvdMovieAsync(assetId, cancellationToken), cancellationToken).ConfigureAwait(true)
            : null;
        if (version != loadVersion)
        {
            return;
        }

        dvdMovie = movie;
        videoFileExists = videoExists;
        motionFileExists = motionExists;
        playableVideoPath = videoPlayable;
        playableMotionPath = motionPlayable;
        Asset = view;
        if (Asset is null)
        {
            StatusMessage = "Viewer asset was not found.";
            return;
        }

        LiveMotionAsset = motion;
        VideoRotationDegrees = videoRotation;
        MotionRotationDegrees = motionRotation;
        ResetVideoState(view);
        isActualSize = false;
        SetZoomAtOnce(1.0);
        manualRotationDegrees = 0;
        OnPropertyChanged(nameof(VisualRotationDegrees));
        OnPropertyChanged(nameof(CanShowFaces));
        OnPropertyChanged(nameof(IsMarkFaceAvailable));
        OnPropertyChanged(nameof(RotationLabel));
        OnPropertyChanged(nameof(ZoomLabel));
        StatusMessage = BuildStatusMessage(Asset);

        // Where next/previous lead is known before the picture is decoded, so the arrows work at once.
        var loadedNavigation = await coordinator.GetViewerNavigationContextAsync(paths, query, Asset.AssetId, cancellationToken)
            .ConfigureAwait(true);
        if (version != loadVersion)
        {
            return;
        }

        Navigation = loadedNavigation;
        navigationAssetId = assetId;
        var shown = Asset;
        if (!TryMoveFilmstripCurrent(shown.AssetId, loadedNavigation))
        {
            // Filmstrip items check their preview files: built off the UI thread.
            var filmstrip = await Task.Run(() => BuildFilmstripItems(loadedNavigation, shown), cancellationToken).ConfigureAwait(true);
            if (version != loadVersion)
            {
                return;
            }

            ApplyFilmstrip(filmstrip);
        }

        await LoadDisplayImageAsync(version, cancellationToken).ConfigureAwait(true);
        if (version != loadVersion)
        {
            return;
        }

        PerformanceCounters.ViewerImageShown(stopwatch.Elapsed);
        PrefetchNeighbours();
        WriteOpenDiagnostics(Asset);
    }

    /// <summary>Diagnostics rows are written in the background: they must never hold the next photo back.</summary>
    private void WriteOpenDiagnostics(ViewerAssetView shown)
    {
        ObserveLoad(WriteViewerDiagnosticAsync(
            DiagnosticEventCodes.ViewerOpened,
            $"Viewer opened {shown.ViewerMode} asset {shown.AssetId}.",
            DiagnosticSeverity.Info,
            CancellationToken.None));
        if (shown.MissingOriginal)
        {
            ObserveLoad(WriteViewerDiagnosticAsync(
                DiagnosticEventCodes.ViewerOriginalMissing,
                $"Viewer original missing for asset {shown.AssetId}.",
                DiagnosticSeverity.Warning,
                CancellationToken.None));
        }
        else if (shown.ViewerMode == ViewerMode.Unsupported)
        {
            ObserveLoad(WriteViewerDiagnosticAsync(
                DiagnosticEventCodes.ViewerUnsupportedCodec,
                $"Viewer unsupported format for asset {shown.AssetId}: {shown.UnsupportedReason}",
                DiagnosticSeverity.Warning,
                CancellationToken.None));
        }

        if (ShowLiveMotionUnavailable)
        {
            ObserveLoad(WriteViewerDiagnosticAsync(
                DiagnosticEventCodes.ViewerLivePhotoMotionUnavailable,
                $"Live Photo motion unavailable for asset {shown.AssetId}.",
                DiagnosticSeverity.Warning,
                CancellationToken.None));
        }
    }

    /// <summary>
    /// Shows the photo progressively: the cached medium thumbnail at once (when the final picture is not already
    /// decoded), then the photo decoded at screen resolution off the UI thread.
    /// </summary>
    private async Task LoadDisplayImageAsync(int version, CancellationToken cancellationToken)
    {
        var current = Asset;
        var path = DisplayImagePath;
        shownImage = null;
        IsFinalImageShown = false;
        if (current is null || path is null)
        {
            DisplayImageSource = null;
            return;
        }

        var decode = GetOrStartDecode(path, reduced: true);
        if (!decode.IsCompleted)
        {
            DisplayImageSource = null;
            var preview = current.MediumThumbnailPath;
            if (preview is not null && !string.Equals(preview, path, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var quick = await Task.Run(() => OrientedImageLoader.LoadPreview(preview), cancellationToken).ConfigureAwait(true);
                    if (version == loadVersion && !decode.IsCompleted)
                    {
                        DisplayImageSource = quick;
                    }
                }
                catch (Exception ex) when (QuickView.QuickViewViewModel.IsDecodeFailure(ex))
                {
                    // No usable preview: the final picture follows.
                }
            }
        }

        ViewerImage? image;
        Exception? failure = null;
        try
        {
            image = await decode.ConfigureAwait(true);
        }
        catch (Exception ex) when (QuickView.QuickViewViewModel.IsDecodeFailure(ex))
        {
            image = null;
            failure = ex;
            ForgetDecode(path);
        }

        if (version != loadVersion)
        {
            return;
        }

        if (image is null && !string.Equals(path, current.MediumThumbnailPath, StringComparison.OrdinalIgnoreCase)
            && current.MediumThumbnailPath is { } thumbnail)
        {
            // The photo couldn't be decoded here: its thumbnail stays, as the most this PC can show of it.
            try
            {
                image = await Task.Run(() => OrientedImageLoader.LoadForDisplay(thumbnail, 0), cancellationToken).ConfigureAwait(true);
            }
            catch (Exception ex) when (QuickView.QuickViewViewModel.IsDecodeFailure(ex))
            {
                image = null;
            }

            if (version != loadVersion)
            {
                return;
            }
        }

        if (image is null)
        {
            DisplayImageSource = null;
            if (IsPhotoLike)
            {
                await NotifyDecodeFailedAsync(failure?.Message ?? "The image could not be decoded.", cancellationToken).ConfigureAwait(true);
            }

            return;
        }

        shownImage = image;
        DisplayImageSource = image.Image;
        SetImageNaturalSize(image.NaturalWidth, image.NaturalHeight);
        IsFinalImageShown = true;
        if (IsGif(path))
        {
            // T103: its first frame is on screen; the animation takes its place when it is ready.
            ObserveLoad(StartGifAsync(path, version));
        }
    }

    /// <summary>Decodes the neighbours in the background so next/previous show their photo at once.</summary>
    private void PrefetchNeighbours()
    {
        foreach (var id in new[] { Navigation?.NextAssetId, Navigation?.PreviousAssetId })
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            ObserveLoad(PrefetchAsync(id));
        }
    }

    private async Task PrefetchAsync(string assetId)
    {
        // Waits for scrolling or key repeat to pause, so prefetching never slows the photo being shown.
        await InteractionGovernor.WaitForQuietAsync(CancellationToken.None, TimeSpan.FromSeconds(2)).ConfigureAwait(true);
        var view = await coordinator.GetViewerAssetAsync(paths, assetId).ConfigureAwait(true);
        if (view is not null && view.ViewerMode is ViewerMode.Photo or ViewerMode.LivePhoto && ResolveDisplayImagePath(view) is { } path)
        {
            await GetOrStartDecode(path, reduced: true).ConfigureAwait(true);
        }
    }

    /// <summary>Decoded pictures are kept for the current photo and its two neighbours only.</summary>
    private Task<ViewerImage?> GetOrStartDecode(string path, bool reduced)
    {
        lock (decodedImages)
        {
            var key = reduced ? path : "full|" + path;
            if (decodedImages.TryGetValue(key, out var existing))
            {
                decodedOrder.Remove(key);
                decodedOrder.AddFirst(key);
                return existing;
            }

            var limit = reduced ? DisplayPixelLimit : 0;
            var decodeForTests = DecodeForTests;
            var task = Task.Run<ViewerImage?>(() => decodeForTests is not null
                ? decodeForTests(path, limit)
                : DecodePhoto(path, limit));
            decodedImages[key] = task;
            decodedOrder.AddFirst(key);
            while (decodedOrder.Count > 3)
            {
                decodedImages.Remove(decodedOrder.Last!.Value);
                decodedOrder.RemoveLast();
            }

            return task;
        }
    }

    private void ForgetDecode(string path)
    {
        lock (decodedImages)
        {
            if (decodedImages.Remove(path))
            {
                decodedOrder.Remove(path);
            }
        }
    }

    /// <summary>Zooming past fit-to-window shows the full-resolution photo (decoded once, in the background).</summary>
    /// <summary>A file Magick can't read fails like one WPF can't: the thumbnail or the placeholder, never an error (T70).</summary>
    private static ViewerImage DecodePhoto(string path, int limit)
    {
        try
        {
            return QuickViewImageLoader.Load(path, limit);
        }
        catch (ImageMagick.MagickException ex)
        {
            throw new FileFormatException(ex.Message, ex);
        }
    }

    private void EnsureFullResolution()
    {
        if (shownImage is not { IsReduced: true } || DisplayImagePath is not { } path)
        {
            return;
        }

        var version = loadVersion;
        ObserveLoad(ShowFullResolutionAsync(path, version));
    }

    private async Task ShowFullResolutionAsync(string path, int version)
    {
        var full = await GetOrStartDecode(path, reduced: false).ConfigureAwait(true);
        if (version == loadVersion && full is not null && shownImage is { IsReduced: true })
        {
            shownImage = full;
            DisplayImageSource = full.Image;
            SetImageNaturalSize(full.NaturalWidth, full.NaturalHeight);
        }
    }

    private static void ObserveLoad(Task task)
        => _ = task.ContinueWith(completed => _ = completed.Exception, TaskContinuationOptions.OnlyOnFaulted);

    public async Task NotifyDecodeFailedAsync(string message, CancellationToken cancellationToken = default)
    {
        SetImageDecodeFailure(Strings.Viewer_DecodeFailedPreserved);
        await WriteViewerDiagnosticAsync(
                DiagnosticEventCodes.ViewerDecodeFailed,
                $"Viewer decode failed for asset {Asset?.AssetId ?? "-"}: {message}",
                DiagnosticSeverity.Warning,
                cancellationToken)
            .ConfigureAwait(true);
    }

    public Task NotifyVideoPlaybackFailedAsync(string message, CancellationToken cancellationToken = default)
    {
        if (IsVideoMode)
        {
            IsPlaying = false;
            IsVideoFailed = true;
        }
        else if (IsLivePhotoMode)
        {
            // The motion can't play: the still comes back, and LIVE can be tried again.
            IsPlaying = false;
        }

        return WriteViewerDiagnosticAsync(
            DiagnosticEventCodes.ViewerVideoPlaybackFailed,
            $"Viewer video playback failed for asset {Asset?.AssetId ?? "-"}: {message}",
            DiagnosticSeverity.Warning,
            cancellationToken);
    }

    // Until the requested photo's neighbours are known (a few milliseconds), the arrows would lead from the previous
    // photo and load the requested one again: such a press is ignored.
    private Task PreviousAsync()
        => string.IsNullOrWhiteSpace(Navigation?.PreviousAssetId) || !IsNavigationCurrent
            ? Task.CompletedTask
            : LoadAsync(Navigation.PreviousAssetId);

    private Task NextAsync()
        => string.IsNullOrWhiteSpace(Navigation?.NextAssetId) || !IsNavigationCurrent
            ? Task.CompletedTask
            : LoadAsync(Navigation.NextAssetId);

    private bool IsNavigationCurrent => string.Equals(navigationAssetId, requestedAssetId, StringComparison.Ordinal);

    /// <summary>Home / End: the first or last photo of the list the viewer walks (one id read, like next/previous).</summary>
    public async Task NavigateToEdgeAsync(bool last, CancellationToken cancellationToken = default)
    {
        if (Navigation is not { TotalCount: > 0 } navigation || !IsNavigationCurrent)
        {
            return;
        }

        var offset = last ? navigation.TotalCount - 1 : 0;
        if (navigation.CurrentIndex - 1 == offset)
        {
            return;
        }

        var groups = await coordinator.GetTimelineAsync(paths, query with { Offset = offset, Limit = 1 }, cancellationToken).ConfigureAwait(true);
        var edgeId = groups.SelectMany(group => group.Items).FirstOrDefault()?.AssetId;
        if (edgeId is not null && !string.Equals(edgeId, Asset?.AssetId, StringComparison.Ordinal))
        {
            await LoadAsync(edgeId, cancellationToken).ConfigureAwait(true);
        }
    }

    private void SetImageDecodeFailure(string? message)
    {
        imageDecodeFailed = !string.IsNullOrWhiteSpace(message);
        imageDecodeFailureMessage = message;
        OnPropertyChanged(nameof(ShowImage));
        OnPropertyChanged(nameof(ShowPhotoStage));
        OnPropertyChanged(nameof(ShowFallback));
        OnPropertyChanged(nameof(FallbackTitle));
        OnPropertyChanged(nameof(FallbackMessage));
    }

    private void ZoomIn() => ZoomByFactor(ZoomStep);

    private void ZoomOut() => ZoomByFactor(1 / ZoomStep);

    /// <summary>
    /// Each step multiplies from where the last one was going, so it is the same size at every zoom, and quick steps add
    /// up without speeding up (T37). Fit is as far out as it goes (T70): the photo never gets smaller than the window.
    /// </summary>
    private void ZoomByFactor(double factor)
    {
        isActualSize = false;
        GoToZoom(zoomGoal * factor);
    }

    private void FitToWindow()
    {
        isActualSize = false;
        GoToZoom(MinZoom);
    }

    private void ActualSize()
    {
        isActualSize = true;
        GoToZoom(1.0 / FitScale);
    }

    /// <summary>A double-click on the photo (T122): Fit goes to 100 % (when the photo is larger than the window), anything else back to Fit.</summary>
    public void ToggleFitActual()
    {
        if (!IsPhotoLike)
        {
            return;
        }

        if (IsZoomedBeyondFit || FitScale >= 1.0 - 1e-6)
        {
            FitToWindow();
        }
        else
        {
            ActualSize();
        }
    }

    private void RefreshActualSizeZoom()
    {
        if (isActualSize)
        {
            SetZoomAtOnce(1.0 / FitScale);
        }
    }

    /// <summary>The zoom goes there: over a moment with a window (<see cref="ZoomGlide"/>), at once without one.</summary>
    private void GoToZoom(double goal)
    {
        zoomGoal = Math.Clamp(goal, MinZoom, MaxZoom);
        if (zoomGoal > MinZoom + 1e-6)
        {
            EnsureFullResolution();
        }

        if (ZoomGlide is { } glide)
        {
            glide(zoomGoal);
        }
        else
        {
            ZoomLevel = zoomGoal;
        }
    }

    private void SetZoomAtOnce(double level)
    {
        zoomGoal = Math.Clamp(level, MinZoom, MaxZoom);
        ZoomGlideCancelled?.Invoke(this, EventArgs.Empty);
        ZoomLevel = zoomGoal;
    }

    /// <summary>A notch is one step; a precise wheel's small movements are small steps. Towards the pointer: the window keeps it there.</summary>
    public void ZoomByWheel(int delta)
    {
        if (IsPhotoLike && delta != 0)
        {
            ZoomByFactor(Math.Pow(ZoomStep, delta / 120d));
        }
    }

    public void SetViewportSize(double width, double height)
    {
        viewportWidth = Math.Max(0, width);
        viewportHeight = Math.Max(0, height);
        RefreshActualSizeZoom();
        OnPropertyChanged(nameof(ZoomLabel));
        RaiseVideoFrame();
    }

    public void SetImageNaturalSize(double width, double height)
    {
        if (shownImage is { } image && (width != image.NaturalWidth || height != image.NaturalHeight))
        {
            // The picture on screen may be decoded smaller than the photo; zoom works with the photo's real size.
            (width, height) = (image.NaturalWidth, image.NaturalHeight);
        }

        imageNaturalWidth = Math.Max(0, width);
        imageNaturalHeight = Math.Max(0, height);
        RefreshActualSizeZoom();
        OnPropertyChanged(nameof(ZoomLabel));
        RaiseVideoFrame();
    }

    private void RotateLeft()
    {
        manualRotationDegrees = NormalizeDegrees(manualRotationDegrees - 90);
        OnPropertyChanged(nameof(VisualRotationDegrees));
        OnPropertyChanged(nameof(CanShowFaces));
        OnPropertyChanged(nameof(IsMarkFaceAvailable));
        OnPropertyChanged(nameof(RotationLabel));
        RefreshActualSizeZoom();
        OnPropertyChanged(nameof(ZoomLabel));
    }

    private void RotateRight()
    {
        manualRotationDegrees = NormalizeDegrees(manualRotationDegrees + 90);
        OnPropertyChanged(nameof(VisualRotationDegrees));
        OnPropertyChanged(nameof(CanShowFaces));
        OnPropertyChanged(nameof(IsMarkFaceAvailable));
        OnPropertyChanged(nameof(RotationLabel));
        RefreshActualSizeZoom();
        OnPropertyChanged(nameof(ZoomLabel));
    }

    private void SetDetailsTab(bool showDetails)
    {
        if (isDetailsTabSelected == showDetails)
        {
            return;
        }

        isDetailsTabSelected = showDetails;
        OnPropertyChanged(nameof(IsInfoTabSelected));
        OnPropertyChanged(nameof(IsDetailsTabSelected));
    }

    private List<ViewerFilmstripItemViewModel> BuildFilmstripItems(ViewerNavigationContext? context, ViewerAssetView? current)
    {
        var visibleItems = context?.VisibleItems ?? Array.Empty<LibraryAssetView>();
        var items = visibleItems
            .Select(item => ViewerFilmstripItemViewModel.From(item, current?.AssetId ?? string.Empty, paths))
            .ToList();
        if (current is not null && items.All(item => !string.Equals(item.AssetId, current.AssetId, StringComparison.Ordinal)))
        {
            items.Add(ViewerFilmstripItemViewModel.From(current, paths));
        }

        return items;
    }

    /// <summary>
    /// The strip holds the item and enough on both sides (or reaches the collection's ends): only the old and the new
    /// current item change, so the strip does not flicker or rebuild while stepping through.
    /// </summary>
    private bool TryMoveFilmstripCurrent(string assetId, ViewerNavigationContext? context)
    {
        var index = -1;
        for (var i = 0; i < FilmstripItems.Count; i++)
        {
            if (string.Equals(FilmstripItems[i].AssetId, assetId, StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }

        if (index < 0 || context is not { TotalCount: > 0 })
        {
            return false;
        }

        const int margin = 10;
        var reachesStart = context.CurrentIndex - 1 - index <= 0;
        var reachesEnd = context.CurrentIndex - 1 + (FilmstripItems.Count - 1 - index) >= context.TotalCount - 1;
        if ((index < margin && !reachesStart) || (FilmstripItems.Count - 1 - index < margin && !reachesEnd))
        {
            return false;
        }

        for (var i = 0; i < FilmstripItems.Count; i++)
        {
            var current = i == index;
            if (FilmstripItems[i].IsCurrent != current)
            {
                FilmstripItems[i] = FilmstripItems[i] with { IsCurrent = current };
            }
        }

        FilmstripCurrentChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>The strip's current item moved (the window scrolls it into view).</summary>
    public event EventHandler? FilmstripCurrentChanged;

    private void ApplyFilmstrip(IReadOnlyList<ViewerFilmstripItemViewModel> items)
    {
        FilmstripItems.Clear();
        foreach (var item in items)
        {
            FilmstripItems.Add(item);
        }

        OnPropertyChanged(nameof(FilmstripItems));
        FilmstripCurrentChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A press on LIVE: the window plays the motion from its start, also when it is playing (T70).</summary>
    public event EventHandler? LiveMotionRestartRequested;

    /// <summary>How long a motion can take; past this the window gives the still back, whatever Windows' player did or didn't say.</summary>
    public TimeSpan LiveMotionLimit
    {
        get => liveMotionLimit ?? TimeSpan.FromMilliseconds(LiveMotionAsset?.DurationMs is > 0 ? LiveMotionAsset.DurationMs.Value : 5000) + TimeSpan.FromSeconds(2);
        internal set => liveMotionLimit = value;
    }

    private void PlayLiveMotion()
    {
        if (CanPlayLiveMotion)
        {
            IsPlaying = true;
            LiveMotionRestartRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>A Live Photo's motion played to its end: the still comes back and the badge rests (T44).</summary>
    public void LiveMotionEnded()
    {
        if (IsLivePhotoMode && IsPlaying)
        {
            IsPlaying = false;
        }
    }

    private async Task ToggleFavoriteAsync()
    {
        if (Asset is null)
        {
            return;
        }

        var nextValue = !Asset.IsFavorite;
        await coordinator.SetFavoriteAsync(paths, Asset.AssetId, nextValue).ConfigureAwait(true);
        Asset = Asset with { IsFavorite = nextValue };
        StatusMessage = nextValue ? "Marked as favorite." : "Removed from favorites.";
    }

    private void RaiseAssetProperties()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(MediaBadge));
        OnPropertyChanged(nameof(DisplayImagePath));
        OnPropertyChanged(nameof(VideoUri));
        OnPropertyChanged(nameof(UsesEnginePlayer));
        OnPropertyChanged(nameof(EngineVideoPath));
        OnPropertyChanged(nameof(EngineDvdMovie));
        OnPropertyChanged(nameof(IsDvdMovie));
        OnPropertyChanged(nameof(IsPhotoLike));
        OnPropertyChanged(nameof(IsPhotoMode));
        OnPropertyChanged(nameof(IsVideoMode));
        OnPropertyChanged(nameof(ShowDuration));
        OnPropertyChanged(nameof(IsLivePhotoMode));
        OnPropertyChanged(nameof(IsMissingMode));
        OnPropertyChanged(nameof(IsUnsupportedMode));
        OnPropertyChanged(nameof(ShowImage));
        OnPropertyChanged(nameof(ShowPhotoStage));
        OnPropertyChanged(nameof(ShowVideo));
        OnPropertyChanged(nameof(ShowFallback));
                OnPropertyChanged(nameof(CanPlayLiveMotion));
        OnPropertyChanged(nameof(ShowLiveMotionPlayer));
        OnPropertyChanged(nameof(ShowLiveMotionUnavailable));
        OnPropertyChanged(nameof(FallbackTitle));
        OnPropertyChanged(nameof(FallbackMessage));
        OnPropertyChanged(nameof(LiveMotionSummary));
        OnPropertyChanged(nameof(LiveBadgeToolTip));
        OnPropertyChanged(nameof(LiveHint));
        OnPropertyChanged(nameof(Dimensions));
        OnPropertyChanged(nameof(FileSize));
        OnPropertyChanged(nameof(DateLabel));
        OnPropertyChanged(nameof(DisplayDateLabel));
        OnPropertyChanged(nameof(PrimaryMetadataRows));
        OnPropertyChanged(nameof(CameraLabel));
        OnPropertyChanged(nameof(LensLabel));
        OnPropertyChanged(nameof(FormatLabel));
        OnPropertyChanged(nameof(ImportedLabel));
        OnPropertyChanged(nameof(LibraryPathLabel));
        OnPropertyChanged(nameof(LocationInLibraryLabel));
        OnPropertyChanged(nameof(LocationInLibraryPath));
        OnPropertyChanged(nameof(HasPlace));
        // T206: the faces of this photo (none while People is off).
        _ = LoadFacesAsync();
        OnPropertyChanged(nameof(PlaceText));
        OnPropertyChanged(nameof(DurationLabel));
        OnPropertyChanged(nameof(IsoLabel));
        OnPropertyChanged(nameof(ApertureLabel));
        OnPropertyChanged(nameof(ShutterSpeedLabel));
        OnPropertyChanged(nameof(FocalLengthLabel));
        OnPropertyChanged(nameof(MetadataConfidenceLabel));
        OnPropertyChanged(nameof(ZoomLabel));
        OnPropertyChanged(nameof(VisualRotationDegrees));
        OnPropertyChanged(nameof(CanShowFaces));
        OnPropertyChanged(nameof(IsMarkFaceAvailable));
        OnPropertyChanged(nameof(RotationLabel));
        OnPropertyChanged(nameof(IsFavorite));
        OnPropertyChanged(nameof(FavoriteLabel));
        RaiseCommandState();
    }

    private void RaiseCommandState()
    {
        foreach (var command in new[]
                 {
                     PreviousCommand,
                     NextCommand,
                     ToggleFavoriteCommand
                 }.OfType<AsyncRelayCommand>())
        {
            command.RaiseCanExecuteChanged();
        }

        foreach (var command in new[]
                 {
                     ZoomInCommand,
                     ZoomOutCommand,
                     FitToWindowCommand,
                     ActualSizeCommand,
                     RotateLeftCommand,
                     RotateRightCommand,
                     TogglePlaybackCommand,
                     NavigateToAssetCommand,
                     FirstCommand,
                     LastCommand,
                     SelectInfoTabCommand,
                     SelectDetailsTabCommand
                 }.OfType<RelayCommand>())
        {
            command.RaiseCanExecuteChanged();
        }
    }

    private static string? ResolveDisplayImagePath(ViewerAssetView asset)
    {
        if (asset.ViewerMode is ViewerMode.Missing or ViewerMode.Unsupported)
        {
            return asset.MediumThumbnailPath ?? asset.SmallThumbnailPath;
        }

        if (asset.ViewerMode == ViewerMode.Video)
        {
            return asset.MediumThumbnailPath ?? asset.SmallThumbnailPath;
        }

        // The photo itself; its thumbnail is only the first picture (and all there is of a photo saved as ".MOV").
        if (CanWpfDecodeDirectly(asset.AbsoluteLibraryPath) || IsDecodedWithMagick(asset.AbsoluteLibraryPath))
        {
            return asset.AbsoluteLibraryPath;
        }

        return asset.MediumThumbnailPath ?? asset.SmallThumbnailPath ?? asset.AbsoluteLibraryPath;
    }

    /// <summary>What WPF can't open without a Windows codec the PC may not have: decoded as the thumbnails and the quick viewer do (T70).</summary>
    private static bool IsDecodedWithMagick(string? path)
    {
        var extension = Path.GetExtension(path);
        return extension is not null
               && (extension.Equals(".heic", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".heif", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".avif", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".webp", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".arw", StringComparison.OrdinalIgnoreCase));
    }

    private static bool CanWpfDecodeDirectly(string? path)
    {
        var extension = Path.GetExtension(path);
        return extension is not null
               && (extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".tif", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".tiff", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".gif", StringComparison.OrdinalIgnoreCase));
    }

    private static int NormalizeDegrees(int degrees)
        => ((degrees % 360) + 360) % 360;

    private static string BuildStatusMessage(ViewerAssetView asset)
    {
        if (asset.MissingOriginal)
        {
            return "Original file is missing. The library record and thumbnails were not modified.";
        }

        return asset.ViewerMode switch
        {
            ViewerMode.LivePhoto => "Live Photo is displayed as one logical item. Motion resource is preserved.",
            ViewerMode.Video => "Video playback uses built-in Windows media support only.",
            ViewerMode.Unsupported => asset.UnsupportedReason ?? "This file is preserved but not supported by the basic viewer.",
            ViewerMode.Photo when !CanWpfDecodeDirectly(asset.AbsoluteLibraryPath) =>
                "Original preview may not be available on this system. Showing thumbnail fallback when needed.",
            _ => "Read-only viewer. Originals are never modified."
        };
    }

    private async Task WriteViewerDiagnosticAsync(
        string eventCode,
        string message,
        DiagnosticSeverity severity,
        CancellationToken cancellationToken)
    {
        try
        {
            await new DiagnosticEventRepository(paths).AddAsync(
                    new DiagnosticEvent(
                        Id: AssetId.New().Value,
                        Severity: severity,
                        Module: DiagnosticModules.Viewer,
                        EventCode: eventCode,
                        Message: message,
                        CreatedAtUtc: DateTimeOffset.UtcNow),
                    cancellationToken)
                .ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Viewer diagnostics should never block opening local media.
        }
    }

    private static string ShortId(string? value)
        => string.IsNullOrWhiteSpace(value) ? "-" : value[..Math.Min(8, value.Length)];
}

/// <summary>T201: a photo and its place, for "Show on the map".</summary>
public sealed record ViewerPlace(string AssetId, double Latitude, double Longitude);
