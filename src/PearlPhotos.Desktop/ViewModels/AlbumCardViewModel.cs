using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// One album card. A card is updated in place when its album changes (rename, items added or removed), so the album
/// list never rebuilds or flickers and an open album keeps its card.
/// </summary>
public sealed class AlbumCardViewModel : ObservableObject
{
    private AlbumSummary album;
    private string? coverThumbnailPath;

    public AlbumCardViewModel(AlbumSummary album, string? coverThumbnailPath = null)
    {
        this.album = album;
        this.coverThumbnailPath = coverThumbnailPath;
    }

    public AlbumSummary Album => album;

    public string AlbumId => album.AlbumId;

    public string Name => album.Name;

    public int AssetCount => album.AssetCount;

    public string ItemCountLabel => PearlText.Plural(Strings.Count_Items, AssetCount);

    public string? CoverThumbnailPath => coverThumbnailPath;

    public bool HasCover => !string.IsNullOrWhiteSpace(CoverThumbnailPath);

    /// <summary>The cover, read into memory (T62): the card never holds the thumbnail file open.</summary>
    public System.Windows.Media.ImageSource? CoverImage => coverImage ??= FileFreeImage.Load(coverThumbnailPath, decodePixelWidth: 480);

    private System.Windows.Media.ImageSource? coverImage;

    public void Update(AlbumSummary summary, string? cover)
    {
        ArgumentNullException.ThrowIfNull(summary);
        if (!string.Equals(summary.AlbumId, album.AlbumId, StringComparison.Ordinal))
        {
            throw new ArgumentException("A card can only be updated with its own album.", nameof(summary));
        }

        var previous = album;
        album = summary;
        if (previous != summary)
        {
            OnPropertyChanged(nameof(Album));
        }

        if (!string.Equals(previous.Name, summary.Name, StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(Name));
        }

        if (previous.AssetCount != summary.AssetCount)
        {
            OnPropertyChanged(nameof(AssetCount));
            OnPropertyChanged(nameof(ItemCountLabel));
        }

        if (!string.Equals(coverThumbnailPath, cover, StringComparison.Ordinal))
        {
            coverThumbnailPath = cover;
            coverImage = null;
            OnPropertyChanged(nameof(CoverThumbnailPath));
            OnPropertyChanged(nameof(CoverImage));
            OnPropertyChanged(nameof(HasCover));
        }
    }
}
