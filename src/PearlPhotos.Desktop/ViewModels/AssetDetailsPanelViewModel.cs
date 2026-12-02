using System.IO;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Media;

namespace PearlPhotos.Desktop;

public sealed class AssetDetailsPanelViewModel
{
    private AssetDetailsPanelViewModel()
    {
        AssetId = "";
        Title = Strings.Details_SelectPhoto;
        MediaType = "";
        FileSize = "";
        DateLabel = "";
        Dimensions = "";
        Duration = "";
        Camera = "";
        Lens = "";
        Gps = "";
        Format = "";
        Sha256Short = "";
        ImportSession = "";
        LibraryPath = "";
        SidecarPath = "";
        MetadataStatus = "";
        Orientation = "";
        AbsoluteLibraryPath = null;
        PrimaryMetadataRows = [];
        IsLivePhoto = false;
        LivePhotoSummary = "";
        LivePhotoTechnicalSummary = "";
        LivePhotoDescription = "";
        LivePhotoResourceSummary = "";
        LivePhotoPlaybackStatus = "";
        IsFavorite = false;
        MetadataProviderHint = MetadataExtractorFactory.DescribeAvailability();
    }

    private AssetDetailsPanelViewModel(AssetDetailsView details, LibraryPaths paths)
    {
        AssetId = details.AssetId;
        Title = details.OriginalFilename;
        MediaType = details.IsLivePhoto && details.IsLivePhotoStillComponent ? "Live Photo" : details.MediaType.ToString();
        mediaKind = details.MediaType;
        FileSize = DesktopMetadataFormatter.FormatFileSize(details.FileSize);
        DateLabel = details.TakenAtUtc is null
            ? PearlText.Format(Strings.Details_ImportedOn, DesktopMetadataFormatter.FormatDateInSentence(details.ImportedAtUtc, DateTimeOffset.Now))
            : DesktopMetadataFormatter.FormatDisplayDateTime(details.TakenAtUtc);
        Dimensions = DesktopMetadataFormatter.FormatDimensions(details.Width, details.Height);
        Duration = details.DurationMs is null ? "-" : DesktopMetadataFormatter.FormatDuration(details.DurationMs);
        Camera = DesktopMetadataFormatter.FormatCamera(details.CameraMake, details.CameraModel);
        Lens = DesktopMetadataFormatter.FormatLens(details.LensModel);
        Gps = DesktopMetadataFormatter.FormatGps(details.GpsLat, details.GpsLon);
        Format = string.IsNullOrWhiteSpace(details.Format) ? details.MediaType.ToString() : details.Format;
        Sha256Short = string.IsNullOrWhiteSpace(details.Sha256)
            ? "-"
            : details.Sha256.Length <= 16 ? details.Sha256 : details.Sha256[..16];
        ImportSession = string.IsNullOrWhiteSpace(details.ImportSessionId)
            ? Strings.Details_UnknownImport
            : $"{details.ImportSessionId[..Math.Min(8, details.ImportSessionId.Length)]} / {details.ImportSessionSource ?? Strings.Details_UnknownSource}";
        LibraryPath = details.RelativeLibraryPath;
        SidecarPath = details.SidecarPath ?? "-";
        MetadataStatus = DesktopMetadataFormatter.FormatMetadataStatus(details.MetadataSource, details.MetadataConfidence);
        Orientation = string.IsNullOrWhiteSpace(details.Orientation) ? "-" : details.Orientation;
        AbsoluteLibraryPath = details.AbsoluteLibraryPath;
        PreviewThumbnailPath = ResolvePreviewThumbnailPath(paths, details);
        PrimaryMetadataRows = BuildPrimaryMetadataRows(details);
        IsLivePhoto = details.IsLivePhoto;
        LivePhotoSummary = details.IsLivePhoto
            ? details.LivePhotoMotionDurationMs is > 0
                ? PearlText.Format(Strings.Media_LiveMotionSeconds, DesktopMetadataFormatter.FormatMotionSeconds(details.LivePhotoMotionDurationMs.Value))
                : "Live Photo"
            : "";
        LivePhotoDescription = details.IsLivePhotoMotionComponent
            ? "This motion clip is preserved with its paired still photo."
            : "The still image and motion clip are preserved together.";
        LivePhotoTechnicalSummary = details.IsLivePhoto
            ? $"{details.LivePhotoStatus?.ToString() ?? "Unknown"} / {details.LivePhotoPairingMethod?.ToString() ?? "Unknown"} / {details.LivePhotoConfidenceScore?.ToString() ?? "?"}%"
            : "";
        LivePhotoResourceSummary = details.IsLivePhotoMotionComponent
            ? "Paired still photo available"
            : string.IsNullOrWhiteSpace(details.LivePhotoMotionAssetId)
                ? "Paired motion unavailable"
                : "Paired motion available";
        LivePhotoPlaybackStatus = details.IsLivePhoto ? Strings.Details_LivePlaybackHint : "";
        IsFavorite = details.IsFavorite;
        MetadataProviderHint = MetadataExtractorFactory.DescribeAvailability();
    }

    public static AssetDetailsPanelViewModel Empty { get; } = new();

    public static AssetDetailsPanelViewModel From(AssetDetailsView details, LibraryPaths paths)
        => new(details, paths);

    public string AssetId { get; }

    public string Title { get; }

    public string MediaType { get; }

    public string FileSize { get; }

    public string DateLabel { get; }

    public string Dimensions { get; }

    public string Duration { get; }

    public string Camera { get; }

    public string Lens { get; }

    public string Gps { get; }

    public string Format { get; }

    public string Sha256Short { get; }

    public string ImportSession { get; }

    public string LibraryPath { get; }

    public string SidecarPath { get; }

    public string MetadataStatus { get; }

    public string Orientation { get; }

    public string? AbsoluteLibraryPath { get; }

    public IReadOnlyList<MetadataRowViewModel> PrimaryMetadataRows { get; }

    public string? PreviewThumbnailPath { get; }

    public bool IsLivePhoto { get; }

    public bool IsFavorite { get; }

    public string MetadataProviderHint { get; }

    public string FavoriteLabel => IsFavorite ? "Unfavorite" : "Favorite";

    public string FavoriteStatus => IsFavorite ? "Favorite" : "Not favorite";

    public string FavoriteToolTip => IsFavorite ? Strings.Media_RemoveFromFavorites : Strings.Media_AddToFavorites;

    public string HumanStateSummary
        => string.Join(" / ", new[]
        {
            MediaType,
            FavoriteStatus,
            IsLivePhoto ? "Live Photo" : null
        }.Where(part => !string.IsNullOrWhiteSpace(part)));

    public string LivePhotoSummary { get; }

    public string LivePhotoDescription { get; }

    public string LivePhotoTechnicalSummary { get; }

    public string LivePhotoResourceSummary { get; }

    public string LivePhotoPlaybackStatus { get; }

    public bool HasPreviewThumbnail => !string.IsNullOrWhiteSpace(PreviewThumbnailPath);

    /// <summary>The preview, read into memory (T62): the panel never holds the thumbnail file open.</summary>
    public System.Windows.Media.ImageSource? PreviewImage => previewImage ??= FileFreeImage.Load(PreviewThumbnailPath, decodePixelWidth: 640);

    private System.Windows.Media.ImageSource? previewImage;

    public bool HasSelection => !string.IsNullOrWhiteSpace(AssetId);

    public bool HasNoSelection => !HasSelection;

    public bool ShowLivePhotoSection => HasSelection && IsLivePhoto;

    public bool HasPrimaryMetadata => PrimaryMetadataRows.Count > 0;

    public bool ShowCameraMetadataFallback => HasSelection
        && PrimaryMetadataRows.All(row => row.IconKey is not "camera" and not "lens" and not "iso" and not "aperture" and not "shutter" and not "focal");

    public string CameraMetadataFallback => Strings.Details_CameraMetadataFallback;

    /// <summary>The kind beside the date ("VIDEO", "RAW"), in Pearl's language; <see cref="MediaType"/> stays the enum's name.</summary>
    public string MediaBadge => IsLivePhoto ? Strings.Media_BadgeLive : LibraryAssetTileViewModel.BadgeText(mediaKind, MediaType);

    private readonly PearlPhotos.Core.MediaType? mediaKind;

    /// <summary>
    /// The kind beside the date, as on the tiles: a video or RAW says so; a photo says nothing, and a Live Photo has its
    /// one line below instead (T54, G13).
    /// </summary>
    public bool ShowMediaBadge => HasSelection && !IsLivePhoto && MediaType is not "Photo" and not "LivePhotoStill";

    private static IReadOnlyList<MetadataRowViewModel> BuildPrimaryMetadataRows(AssetDetailsView details)
    {
        var rows = new List<MetadataRowViewModel>();
        Add(rows, Strings.Details_Camera, JoinCamera(details.CameraMake, details.CameraModel), "camera");
        Add(rows, Strings.Details_Lens, details.LensModel, "lens");
        Add(rows, Strings.Details_Resolution, details.Width is null || details.Height is null ? null : $"{details.Width} × {details.Height}", "resolution");
        Add(rows, Strings.Details_FileType, ResolveFileType(details), "filetype");
        Add(rows, Strings.Details_FileSize, DesktopMetadataFormatter.FormatFileSize(details.FileSize), "filesize");
        Add(rows, "ISO", details.Iso, "iso");
        Add(rows, Strings.Details_Aperture, NormalizeAperture(details.Aperture), "aperture");
        Add(rows, Strings.Details_ShutterSpeed, details.ShutterSpeed, "shutter");
        Add(rows, Strings.Details_FocalLength, details.FocalLength, "focal");
        Add(rows, Strings.Details_Location, details.GpsLat is null || details.GpsLon is null
            ? null
            : DesktopMetadataFormatter.FormatGps(details.GpsLat, details.GpsLon), "location");
        return rows;
    }

    private static void Add(List<MetadataRowViewModel> rows, string label, string? value, string iconKey)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            rows.Add(new MetadataRowViewModel(label, value, iconKey));
        }
    }

    private static string? JoinCamera(string? make, string? model) => CameraName.Format(make, model);

    private static string ResolveFileType(AssetDetailsView details)
    {
        if (!string.IsNullOrWhiteSpace(details.Format))
        {
            return details.Format;
        }

        var extension = Path.GetExtension(details.OriginalFilename).TrimStart('.');
        return string.IsNullOrWhiteSpace(extension) ? details.MediaType.ToString() : extension.ToUpperInvariant();
    }

    private static string? NormalizeAperture(string? aperture)
    {
        if (string.IsNullOrWhiteSpace(aperture))
        {
            return null;
        }

        return aperture.StartsWith("f/", StringComparison.OrdinalIgnoreCase) ? aperture : $"f/{aperture}";
    }

    private static string? ResolvePreviewThumbnailPath(LibraryPaths paths, AssetDetailsView details)
    {
        return ResolveThumbnailPath(paths, details.MediumThumbnailPath, details.MediumThumbnailStatus)
            ?? ResolveThumbnailPath(paths, details.SmallThumbnailPath, details.SmallThumbnailStatus);
    }

    private static string? ResolveThumbnailPath(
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

        return fullPath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase) && File.Exists(fullPath)
            ? fullPath
            : null;
    }

    private static string ShortId(string? value)
        => string.IsNullOrWhiteSpace(value) ? "-" : value[..Math.Min(8, value.Length)];
}
