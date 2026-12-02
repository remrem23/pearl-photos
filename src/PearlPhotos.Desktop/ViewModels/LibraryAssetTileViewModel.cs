using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Media;

namespace PearlPhotos.Desktop;

public sealed partial class LibraryAssetTileViewModel : INotifyPropertyChanged
{
    private bool isFavorite;
    private bool isSelected;
    private bool isMultiSelected;
    private bool isFocusRingVisible;
    private string? thumbnailPath;
    private ThumbnailStatus thumbnailStatus;
    private string? thumbnailError;
    private long? durationMs;

    public LibraryAssetTileViewModel(LibraryAssetView asset, LibraryPaths paths)
    {
        Asset = asset ?? throw new ArgumentNullException(nameof(asset));
        isFavorite = asset.IsFavorite;
        // No file check here (this runs for every loaded tile on the UI thread): the background decoder finds a
        // missing cache file and the tile then asks for the thumbnail to be made again.
        thumbnailPath = ResolveThumbnailPath(paths, asset.SmallThumbnailPath, asset.SmallThumbnailStatus);
        thumbnailStatus = asset.SmallThumbnailStatus == ThumbnailStatus.Completed && thumbnailPath is null
            ? ThumbnailStatus.Pending
            : asset.SmallThumbnailStatus;
        durationMs = asset.DurationMs;
        thumbnailError = asset.SmallThumbnailError;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public LibraryAssetView Asset { get; }

    public string AssetId => Asset.AssetId;

    public string? AbsoluteLibraryPath => Asset.AbsoluteLibraryPath;

    public DateTimeOffset DisplayDateUtc => Asset.DisplayDateUtc;

    public string OriginalFilename => Asset.OriginalFilename;

    /// <summary>The kind as code compares it ("LIVE", "Video", the enum's name); <see cref="MediaTypeText"/> is what the badge shows.</summary>
    public string MediaTypeLabel => Asset.IsLivePhoto && Asset.IsLivePhotoStillComponent
        ? "LIVE"
        : Asset.MediaType.ToString();

    /// <summary>The badge's word in Pearl's language: "LIVE", "Video" / "Видео", "Raw" / "RAW".</summary>
    public string MediaTypeText => Asset.IsLivePhoto && Asset.IsLivePhotoStillComponent
        ? Strings.Media_BadgeLive
        // T100 stage C: a DVD recording, and whether a part of it is gone.
        : Asset.IsDvdMovie ? (Asset.IsDvdIncomplete ? Strings.Media_BadgeDvdIncomplete : Strings.Media_BadgeDvd)
        : KindText(Asset.MediaType);

    /// <summary>A kind of file as a word (title case, the tiles' badge): "Photo", "Video", "Raw".</summary>
    internal static string KindText(MediaType kind) => kind switch
    {
        MediaType.Photo => Strings.Media_KindPhoto,
        MediaType.Video => Strings.Media_KindVideo,
        MediaType.Raw => Strings.Media_KindRaw,
        MediaType.Unknown => Strings.Media_KindUnknown,
        MediaType.Other => Strings.Media_KindOther,
        _ => kind.ToString()
    };

    /// <summary>A kind of file as a badge (capitals, the details panel): "VIDEO", "RAW"; <paramref name="fallback"/> for the rest.</summary>
    internal static string BadgeText(MediaType? kind, string fallback) => kind switch
    {
        MediaType.Photo => Strings.Media_BadgePhoto,
        MediaType.Video => Strings.Media_BadgeVideo,
        MediaType.Raw => Strings.Media_BadgeRaw,
        MediaType.Unknown => Strings.Media_BadgeUnknown,
        MediaType.Other => Strings.Media_BadgeOther,
        _ => fallback.ToUpperInvariant()
    };

    public string DisplayDate => DesktopMetadataFormatter.FormatDateOnly(Asset.DisplayDateUtc);

    public string FileSizeDisplay => DesktopMetadataFormatter.FormatFileSize(Asset.FileSize);

    public string CameraSummary => CameraName.Format(Asset.CameraMake, Asset.CameraModel) ?? MediaTypeText;

    public string? ThumbnailPath => thumbnailPath;

    public bool HasThumbnail => !string.IsNullOrWhiteSpace(ThumbnailPath);

    public ThumbnailStatus ThumbnailState => thumbnailStatus;

    /// <summary>Still waiting for a preview: the tile shows a quiet skeleton instead of an error.</summary>
    public bool IsThumbnailLoading => !HasThumbnail && thumbnailStatus is ThumbnailStatus.Pending or ThumbnailStatus.Running;

    /// <summary>A preview may still be produced (requested by the grid when the tile is on screen).</summary>
    public bool NeedsThumbnail => !HasThumbnail && thumbnailStatus is not (ThumbnailStatus.Failed or ThumbnailStatus.Unsupported);

    public bool CanRetryThumbnail => !HasThumbnail && thumbnailStatus == ThumbnailStatus.Failed;

    public bool IsVideo => Asset.MediaType is MediaType.Video or MediaType.LivePhotoMotion;

    /// <summary>T100 stage C: a DVD movie's tile (one recording of a disc, its other VOBs behind it).</summary>
    public bool IsDvdMovie => Asset.IsDvdMovie;

    public bool HasDuration => IsVideo && durationMs is > 0;

    public string DurationDisplay => durationMs is > 0 ? DesktopMetadataFormatter.FormatDuration(durationMs.Value) : "";

    public bool IsFavorite
    {
        get => isFavorite;
        set
        {
            if (isFavorite != value)
            {
                isFavorite = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(FavoriteToolTip));
            }
        }
    }

    public bool IsSelected
    {
        get => isSelected;
        set
        {
            if (isSelected != value)
            {
                isSelected = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>The keyboard focus of the grid is on this photo and the user is moving with the keyboard.</summary>
    public bool IsFocusRingVisible
    {
        get => isFocusRingVisible;
        set
        {
            if (isFocusRingVisible != value)
            {
                isFocusRingVisible = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsMultiSelected
    {
        get => isMultiSelected;
        set
        {
            if (isMultiSelected != value)
            {
                isMultiSelected = value;
                OnPropertyChanged();
            }
        }
    }

    public string FavoriteToolTip => IsFavorite ? Strings.Media_RemoveFromFavorites : Strings.Media_AddToFavorites;

    /// <summary>
    /// Words on a tile without a picture: only when there will be none (failed, no preview for the format). A tile still
    /// waiting is the quiet placeholder tone alone: tens of thousands of them say nothing while a folder is added (T95).
    /// </summary>
    public string ThumbnailStatusText => thumbnailStatus switch
    {
        ThumbnailStatus.Pending or ThumbnailStatus.Running => "",
        // T130: an empty or cut-short file says so, with its size, instead of a vague "preview failed".
        ThumbnailStatus.Failed when thumbnailError == ThumbnailErrorCategories.Damaged => DamagedText(Asset.FileSize),
        ThumbnailStatus.Failed when IsVideo => Strings.Media_VideoPreviewUnavailable,
        ThumbnailStatus.Failed => Strings.Media_PreviewFailed,
        // T99: a quiet placeholder that names the format (WEBM, VOB...), never an error.
        ThumbnailStatus.Unsupported when IsVideo => PearlText.Format(Strings.Media_TileVideoNoPreview, VideoFormats.Name(OriginalFilename), Environment.NewLine),
        ThumbnailStatus.Unsupported => Strings.Media_NoPreviewForFormat,
        _ when !HasThumbnail => "",
        _ => ""
    };

    /// <summary>
    /// The catalog's row of this photo says nothing new beyond what the tile follows by itself (its thumbnail, favorite and
    /// video length): the grid keeps this tile when it reads its window again (T95).
    /// </summary>
    internal bool IsUpToDateWith(LibraryAssetView asset)
        => Asset == asset with
        {
            SmallThumbnailPath = Asset.SmallThumbnailPath,
            SmallThumbnailStatus = Asset.SmallThumbnailStatus,
            MediumThumbnailPath = Asset.MediumThumbnailPath,
            MediumThumbnailStatus = Asset.MediumThumbnailStatus,
            IsFavorite = Asset.IsFavorite,
            DurationMs = Asset.DurationMs
        };

    /// <summary>Applies a result from the thumbnail service (called on the UI thread).</summary>
    /// <param name="fileWritten">False when the service found the thumbnail file already there (T98): nothing to read again.</param>
    public void ApplyThumbnail(ThumbnailStatus status, string? absolutePath, long? videoDurationMs = null, bool fileWritten = true, string? errorCategory = null)
    {
        if (status is ThumbnailStatus.Failed or ThumbnailStatus.Unsupported && errorCategory is not null && errorCategory != thumbnailError)
        {
            thumbnailError = errorCategory;
            PropertyChanged?.Invoke(this, AllPropertiesChanged);
        }

        var path = status == ThumbnailStatus.Completed && !string.IsNullOrWhiteSpace(absolutePath) ? absolutePath : thumbnailPath;
        if (status == ThumbnailStatus.Pending && thumbnailStatus is ThumbnailStatus.Pending or ThumbnailStatus.Running
            && path == thumbnailPath && videoDurationMs is null)
        {
            return;
        }

        if (!fileWritten && status == ThumbnailStatus.Completed && thumbnailStatus == ThumbnailStatus.Completed
            && string.Equals(path, thumbnailPath, StringComparison.OrdinalIgnoreCase) && videoDurationMs is null)
        {
            // The tile on screen asked again and the file it shows is still the one: nothing changes. This used to throw
            // away the decoded picture of every tile on screen several times a second while scrolling (T98).
            return;
        }

        if (status == ThumbnailStatus.Completed && path is not null && fileWritten)
        {
            // A regenerated thumbnail can reuse the same file name: the decoded copy in memory is stale.
            OnThumbnailFileReplaced(path);
        }

        if (!string.Equals(path, thumbnailPath, StringComparison.OrdinalIgnoreCase))
        {
            OnThumbnailPathChanging(thumbnailPath, path);
        }

        thumbnailPath = path;
        thumbnailStatus = status;
        if (videoDurationMs is > 0)
        {
            durationMs = videoDurationMs;
        }

        // One notification refreshes the tile's bindings once instead of nine separate change events.
        PropertyChanged?.Invoke(this, AllPropertiesChanged);
    }

    /// <summary>"File is damaged (12 KB)": the size in whole kilobytes, rounded up (an empty file is 0 KB).</summary>
    public static string DamagedText(long fileSize)
        => PearlText.Format(Strings.Media_PreviewFileDamaged, PearlFormat.Number((fileSize + 1023) / 1024));

    /// <summary>The cache file of a "ready" thumbnail is gone or unreadable: show it as loading and make it again.</summary>
    public void MarkThumbnailMissing()
    {
        if (thumbnailPath is null)
        {
            return;
        }

        thumbnailPath = null;
        thumbnailStatus = ThumbnailStatus.Pending;
        PropertyChanged?.Invoke(this, AllPropertiesChanged);
        ThumbnailNeeded?.Invoke(AssetId);
    }

    /// <summary>
    /// Raised with the photo's id when a tile found out its thumbnail must be generated again (the grid then asks the
    /// service for it, and reports its viewport).
    /// </summary>
    public static event Action<string>? ThumbnailNeeded;

    public string ToolTipText => $"{OriginalFilename}{Environment.NewLine}{DisplayDate}";

    partial void OnThumbnailFileReplaced(string path);

    partial void OnThumbnailPathChanging(string? oldPath, string? newPath);

    private static readonly PropertyChangedEventArgs AllPropertiesChanged = new(string.Empty);

    /// <summary>The icon in front of the media badge: Live Photo or video (other badges are text only).</summary>
    public PearlIconKind MediaBadgeIcon => Asset.IsLivePhoto && Asset.IsLivePhotoStillComponent ? PearlIconKind.Live : PearlIconKind.Video;

    public bool HasMediaBadgeIcon => (Asset.IsLivePhoto && Asset.IsLivePhotoStillComponent) || Asset.MediaType is MediaType.Video;

    public bool ShowMediaBadge
        => (Asset.IsLivePhoto && Asset.IsLivePhotoStillComponent)
            || Asset.MediaType is MediaType.Video or MediaType.Raw or MediaType.Unknown or MediaType.Other;

    internal static string? ResolveThumbnailPath(
        LibraryPaths paths,
        string? relativeThumbnailPath,
        ThumbnailStatus status)
    {
        if (status != ThumbnailStatus.Completed || string.IsNullOrWhiteSpace(relativeThumbnailPath))
        {
            return null;
        }

        var fullPath = Path.GetFullPath(Path.Combine(
            paths.Root,
            relativeThumbnailPath.Replace('/', Path.DirectorySeparatorChar)));
        var root = Path.GetFullPath(paths.Root);
        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;

        return fullPath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase)
            ? fullPath
            : null;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
