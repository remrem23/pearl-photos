using System.IO;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

public sealed record ViewerFilmstripItemViewModel(
    string AssetId,
    string Filename,
    string? PreviewPath,
    string MediaBadge,
    bool IsCurrent)
{
    private System.Windows.Media.ImageSource? previewImage;

    /// <summary>The thumbnail, read into memory when the strip first shows it (the file is not held open, T62).</summary>
    public System.Windows.Media.ImageSource? PreviewImage => previewImage ??= FileFreeImage.Load(PreviewPath, decodePixelWidth: 240);

    /// <summary>Only a video, a Live Photo or a RAW file says what it is, as on the tiles; a photo says nothing.</summary>
    public bool ShowBadge => MediaBadge != "PHOTO";

    /// <summary>
    /// The badge as shown, in Pearl's language and in the words of the grid's tiles (T186: "Video", not "VIDEO";
    /// <see cref="MediaBadge"/> stays the kind code compares).
    /// </summary>
    public string BadgeText => MediaBadge switch
    {
        "LIVE" => Strings.Media_BadgeLive,
        "DVD" => Strings.Media_BadgeDvd,
        "DVD-INCOMPLETE" => Strings.Media_BadgeDvdIncomplete,
        "VIDEO" => LibraryAssetTileViewModel.KindText(MediaType.Video),
        "RAW" => LibraryAssetTileViewModel.KindText(MediaType.Raw),
        "FILE" => LibraryAssetTileViewModel.KindText(MediaType.Other),
        "PHOTO" => LibraryAssetTileViewModel.KindText(MediaType.Photo),
        _ => MediaBadge
    };

    public static ViewerFilmstripItemViewModel From(LibraryAssetView asset, string currentAssetId, LibraryPaths? paths = null)
    {
        var previewPath = ResolveLibraryFile(paths, asset.SmallThumbnailPath)
            ?? ResolveLibraryFile(paths, asset.MediumThumbnailPath)
            ?? (asset.MediaType is MediaType.Photo or MediaType.LivePhotoStill
                ? asset.AbsoluteLibraryPath
                : null);
        var badge = asset.IsLivePhoto && asset.IsLivePhotoStillComponent
            ? "LIVE"
            // T100 stage C: a DVD movie says so, as its tile does.
            : asset.IsDvdMovie ? (asset.IsDvdIncomplete ? "DVD-INCOMPLETE" : "DVD")
            : asset.MediaType switch
            {
                MediaType.Video or MediaType.LivePhotoMotion => "VIDEO",
                MediaType.Raw => "RAW",
                _ => "PHOTO"
            };

        return new ViewerFilmstripItemViewModel(
            asset.AssetId,
            asset.OriginalFilename,
            previewPath,
            badge,
            string.Equals(asset.AssetId, currentAssetId, StringComparison.Ordinal));
    }

    public static ViewerFilmstripItemViewModel From(ViewerAssetView asset, LibraryPaths? paths = null)
    {
        var previewPath = ResolveLibraryFile(paths, asset.SmallThumbnailPath)
            ?? ResolveLibraryFile(paths, asset.MediumThumbnailPath)
            ?? (asset.ViewerMode is ViewerMode.Photo or ViewerMode.LivePhoto
                ? asset.AbsoluteLibraryPath
                : null);
        var badge = asset.ViewerMode switch
        {
            ViewerMode.LivePhoto => "LIVE",
            ViewerMode.Video => "VIDEO",
            ViewerMode.Unsupported or ViewerMode.Missing => "FILE",
            _ => "PHOTO"
        };

        return new ViewerFilmstripItemViewModel(asset.AssetId, asset.OriginalFilename, previewPath, badge, IsCurrent: true);
    }

    /// <summary>
    /// Catalog thumbnail paths are stored relative to the library root; resolve them to an existing
    /// file inside the library. Without library paths, only already-absolute existing paths are kept.
    /// </summary>
    private static string? ResolveLibraryFile(LibraryPaths? paths, string? storedPath)
    {
        if (string.IsNullOrWhiteSpace(storedPath))
        {
            return null;
        }

        if (Path.IsPathRooted(storedPath))
        {
            return File.Exists(storedPath) ? storedPath : null;
        }

        if (paths is null)
        {
            return null;
        }

        var root = Path.GetFullPath(paths.Root);
        var fullPath = Path.GetFullPath(Path.Combine(root, storedPath.Replace('/', Path.DirectorySeparatorChar)));
        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase) && File.Exists(fullPath)
            ? fullPath
            : null;
    }
}
