using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

public sealed class TrashItemRowViewModel
{
    public TrashItemRowViewModel(TrashItemView trashItem, LibraryPaths paths)
    {
        TrashItem = trashItem ?? throw new ArgumentNullException(nameof(trashItem));
        ThumbnailPath = ResolveThumbnailPath(paths, trashItem.MediumThumbnailPath, trashItem.MediumThumbnailStatus)
            ?? ResolveThumbnailPath(paths, trashItem.SmallThumbnailPath, trashItem.SmallThumbnailStatus);
    }

    public TrashItemView TrashItem { get; }

    public string TrashItemId => TrashItem.TrashItemId;

    public string AssetId => TrashItem.AssetId;

    public string ShortAssetId => AssetId[..Math.Min(8, AssetId.Length)];

    public string OriginalFilename => TrashItem.OriginalFilename;

    public string MediaTypeLabel => TrashItem.MediaType.ToString();

    public string FileSize => DesktopMetadataFormatter.FormatFileSize(TrashItem.FileSize);

    public string DeletedAt => DesktopMetadataFormatter.FormatDate(TrashItem.DeletedAtUtc);

    public string RelativeLibraryPath => TrashItem.RelativeLibraryPath;

    /// <summary>The kind of the file, one field for the badge and the words (T52): "Photo", "Video", "Live Photo", "RAW".</summary>
    public string MediaKind => TrashItem.MediaType switch
    {
        MediaType.Video or MediaType.LivePhotoMotion => Strings.Trash_KindVideo,
        MediaType.LivePhotoStill => "Live Photo",
        MediaType.Raw => "RAW",
        _ => Strings.Trash_KindPhoto
    };

    /// <summary>The badge: the kind in capitals ("VIDEO", "LIVE").</summary>
    public string MediaBadge => TrashItem.MediaType == MediaType.LivePhotoStill ? "LIVE" : MediaKind.ToUpperInvariant();

    /// <summary>The format, from the file's extension: "JPEG" (one name for one format, T51), "MOV", "HEIC".</summary>
    public string FileTypeLabel
    {
        get
        {
            var extension = Path.GetExtension(TrashItem.OriginalFilename).TrimStart('.').ToUpperInvariant();
            return string.IsNullOrWhiteSpace(extension) ? MediaKind : extension is "JPG" or "JPE" ? "JPEG" : extension;
        }
    }

    /// <summary>The details' file type: the kind and the format ("Video · MOV").</summary>
    public string KindAndFormat => FileTypeLabel == MediaKind ? MediaKind : $"{MediaKind} · {FileTypeLabel}";

    /// <summary>After "Deleted": "today · 14:03", "1 May 2024 · 14:03".</summary>
    public string DeletedDisplay => DesktopMetadataFormatter.FormatDateInSentence(TrashItem.DeletedAtUtc, DateTimeOffset.Now);

    /// <summary>How long the item has been in Trash. Pearl never empties Trash on its own.</summary>
    public string InTrashForText
    {
        get
        {
            var days = (int)Math.Floor((DateTimeOffset.UtcNow - TrashItem.DeletedAtUtc).TotalDays);
            return days <= 0 ? Strings.Trash_MovedToday : PearlText.Plural(Strings.Trash_InTrashForDays, days);
        }
    }

    /// <summary>
    /// Where the item was, in words (T52): "Pearl Originals" for a copy Pearl made, otherwise the name of the folder it was in;
    /// the whole path is <see cref="OriginalLocationPath"/> (the tooltip).
    /// </summary>
    public string OriginalLocationDisplay
    {
        get
        {
            var relative = (string.IsNullOrWhiteSpace(TrashItem.OriginalLocation) ? RelativeLibraryPath : TrashItem.OriginalLocation).Replace('\\', '/');
            if (relative.StartsWith("Originals/", StringComparison.OrdinalIgnoreCase))
            {
                return Strings.Duplicates_PearlOriginals;
            }

            var folder = Path.GetFileName(Path.GetDirectoryName(OriginalLocationPath) ?? "");
            return string.IsNullOrWhiteSpace(folder) ? OriginalLocationPath : folder;
        }
    }

    /// <summary>The whole path of the original (where it is, or was).</summary>
    public string OriginalLocationPath => string.IsNullOrWhiteSpace(TrashItem.AbsoluteLibraryPath)
        ? (string.IsNullOrWhiteSpace(TrashItem.OriginalLocation) ? RelativeLibraryPath : TrashItem.OriginalLocation)
        : TrashItem.AbsoluteLibraryPath;

    public string? ThumbnailPath { get; }

    /// <summary>
    /// The thumbnail, read into memory and the file closed at once (T52): an image shown from its path keeps the file
    /// open, and Delete permanently / Empty trash delete that very file.
    /// </summary>
    public ImageSource? ThumbnailImage => thumbnailImage ??= FileFreeImage.Load(ThumbnailPath, decodePixelWidth: 640);

    private ImageSource? thumbnailImage;

    public bool HasThumbnail => !string.IsNullOrWhiteSpace(ThumbnailPath);

    private static string? ResolveThumbnailPath(
        LibraryPaths paths,
        string? relativeThumbnailPath,
        ThumbnailStatus status)
    {
        if (status != ThumbnailStatus.Completed || string.IsNullOrWhiteSpace(relativeThumbnailPath))
        {
            return null;
        }

        var fullPath = LibraryPathSafety.ResolveLibraryPath(paths, relativeThumbnailPath);
        return File.Exists(fullPath) ? fullPath : null;
    }
}
