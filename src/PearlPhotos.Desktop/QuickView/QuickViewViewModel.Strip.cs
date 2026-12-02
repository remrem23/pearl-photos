using System.Windows.Media;

namespace PearlPhotos.Desktop.QuickView;

/// <summary>
/// The folder's thumbnails at the bottom (T57b, D21): they come and go with the panel. The strip is virtualized, as the
/// viewer's (T56): a thumbnail is decoded, small and in memory only, when it first comes into view, two at a time in
/// the background; at most <see cref="KeptThumbnails"/> are held, the oldest let go. No thumbnail file is ever written.
/// </summary>
public sealed partial class QuickViewViewModel
{
    /// <summary>The thumbnails held in memory at once.</summary>
    public const int KeptThumbnails = 300;

    private readonly QuickViewThumbnails thumbnails = new();
    private IReadOnlyList<QuickViewStripItem> stripItems = [];
    private QuickViewStripItem? currentStripItem;

    public IReadOnlyList<QuickViewStripItem> StripItems => stripItems;

    private void BuildStrip()
    {
        var built = new QuickViewStripItem[items.Count];
        for (var position = 0; position < built.Length; position++)
        {
            built[position] = new QuickViewStripItem(items[position], position, thumbnails);
        }

        stripItems = built;
        currentStripItem = null;
        OnPropertyChanged(nameof(StripItems));
        OnPropertyChanged(nameof(HasNeighbours));
        MarkCurrentInStrip();
    }

    private void MarkCurrentInStrip()
    {
        if (currentStripItem is not null)
        {
            currentStripItem.IsCurrent = false;
        }

        currentStripItem = index >= 0 && index < stripItems.Count ? stripItems[index] : null;
        if (currentStripItem is not null)
        {
            currentStripItem.IsCurrent = true;
        }
    }
}

/// <summary>One thumbnail of the strip: the file, where it is in the folder, and its small picture once decoded.</summary>
public sealed class QuickViewStripItem : ObservableObject
{
    private readonly QuickViewThumbnails thumbnails;
    private ImageSource? thumbnail;
    private bool isCurrent;
    private bool isRequested;

    internal QuickViewStripItem(QuickViewItem item, int index, QuickViewThumbnails thumbnails)
    {
        Item = item;
        Index = index;
        this.thumbnails = thumbnails;
    }

    public QuickViewItem Item { get; }

    public int Index { get; }

    public string Name => Item.Name;

    public bool IsVideo => Item.Kind == QuickViewKind.Video;

    public bool IsCurrent
    {
        get => isCurrent;
        set => SetProperty(ref isCurrent, value);
    }

    /// <summary>The small picture: asked for the first time the strip shows this item, decoded in the background.</summary>
    public ImageSource? Thumbnail
    {
        get
        {
            if (thumbnail is null && !isRequested && !IsVideo)
            {
                isRequested = true;
                thumbnails.Request(this);
            }

            return thumbnail;
        }
    }

    /// <summary>The decode is ready (null: let go to keep memory low; asked again when shown again).</summary>
    internal void SetThumbnail(ImageSource? value)
    {
        thumbnail = value;
        isRequested = value is not null;
        OnPropertyChanged(nameof(Thumbnail));
        OnPropertyChanged(nameof(HasThumbnail));
    }

    public bool HasThumbnail => thumbnail is not null;
}

/// <summary>Decodes the strip's thumbnails two at a time and holds the latest <see cref="QuickViewViewModel.KeptThumbnails"/>.</summary>
internal sealed class QuickViewThumbnails
{
    /// <summary>The longest side of a thumbnail, in pixels (the strip shows them at 46 DIP, up to 200 % scale).</summary>
    public const int PixelSize = 112;

    private readonly SemaphoreSlim gate = new(2);
    private readonly LinkedList<QuickViewStripItem> held = new();

    public int DecodedCount { get; private set; }

    public void Request(QuickViewStripItem item)
    {
        _ = LoadAsync(item);
    }

    private async Task LoadAsync(QuickViewStripItem item)
    {
        ImageSource? image = null;
        await gate.WaitAsync().ConfigureAwait(true);
        try
        {
            image = await Task.Run(() => QuickViewImageLoader.Load(item.Item.Path, PixelSize).Image).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or NotSupportedException or System.IO.FileFormatException
                                       or ArgumentException or InvalidOperationException or OverflowException
                                       or System.Runtime.InteropServices.COMException or ImageMagick.MagickException)
        {
            // An unreadable file keeps an empty tile; the photo itself says why when it is opened.
        }
        finally
        {
            gate.Release();
        }

        if (image is null)
        {
            return;
        }

        DecodedCount++;
        item.SetThumbnail(image);
        held.AddLast(item);
        while (held.Count > QuickViewViewModel.KeptThumbnails && held.First is { } oldest)
        {
            held.RemoveFirst();
            oldest.Value.SetThumbnail(null);
        }
    }
}
