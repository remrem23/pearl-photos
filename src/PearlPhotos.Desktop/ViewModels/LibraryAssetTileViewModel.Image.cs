using System.Windows.Media;

namespace PearlPhotos.Desktop;

/// <summary>The tile's picture comes from the bounded in-memory cache; the tile never reads the file itself.</summary>
public sealed partial class LibraryAssetTileViewModel : IThumbnailImageConsumer
{
    /// <summary>The picture shown while the thumbnail that replaces it is decoded (held only for that moment).</summary>
    private ThumbnailPixels? replacedPixels;

    /// <summary>
    /// The tile's picture as pixels, for the grid's tile brush (<see cref="ThumbnailBrush"/>, T98). Read by the grid
    /// binding only while the tile is on screen; loads in the background when missing. While a new thumbnail of the same
    /// photo is decoded (T88: one made from the full photo after one from its embedded preview), the old picture stays,
    /// so the tile never blinks empty.
    /// </summary>
    public ThumbnailPixels? ThumbnailPixels
    {
        get
        {
            var pixels = ThumbnailPath is { } path ? ThumbnailImageCache.Shared.GetPixels(path, this) : null;
            if (pixels is not null || ThumbnailPath is null)
            {
                replacedPixels = null;
            }

            return pixels ?? replacedPixels;
        }
    }

    /// <summary>The same picture as a frozen bitmap, for places that show the tile outside the grid.</summary>
    public ImageSource? ThumbnailImage => ThumbnailPixels is { } pixels ? ThumbnailImageCache.Shared.ToBitmap(pixels) : null;

    void IThumbnailImageConsumer.OnThumbnailImageReady()
    {
        OnPropertyChanged(nameof(ThumbnailPixels));
        OnPropertyChanged(nameof(ThumbnailImage));
    }

    void IThumbnailImageConsumer.OnThumbnailImageFailed()
    {
        replacedPixels = null;
        MarkThumbnailMissing();
    }

    partial void OnThumbnailPathChanging(string? oldPath, string? newPath)
        => replacedPixels = oldPath is not null && newPath is not null ? ThumbnailImageCache.Shared.PeekPixels(oldPath) : null;

    partial void OnThumbnailFileReplaced(string path) => ThumbnailImageCache.Shared.Invalidate(path);
}
