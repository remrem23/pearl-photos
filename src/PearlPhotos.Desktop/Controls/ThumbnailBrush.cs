using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PearlPhotos.Desktop;

/// <summary>
/// A grid tile's picture (T98). The tile's <see cref="ImageBrush"/> keeps one bitmap of its own for as long as the tile
/// lives (the grid recycles tiles while it scrolls), and the pixels of whatever photo the tile shows now are copied into
/// it. No new WPF bitmap per photo means no new memory pressure, and no full garbage collections while scrolling.
/// The brush shows only the photo's part of the bitmap (its viewbox), stretched as the brush says.
/// </summary>
public static class ThumbnailBrush
{
    /// <summary>The photo's pixels from the thumbnail cache (bound to the tile's <c>ThumbnailPixels</c>); null shows nothing.</summary>
    public static readonly DependencyProperty PixelsProperty = DependencyProperty.RegisterAttached(
        "Pixels",
        typeof(ThumbnailPixels),
        typeof(ThumbnailBrush),
        new PropertyMetadata(null, OnPixelsChanged));

    /// <summary>The brush's own bitmap, made once and written again for every photo.</summary>
    private static readonly DependencyProperty BitmapProperty = DependencyProperty.RegisterAttached(
        "Bitmap",
        typeof(WriteableBitmap),
        typeof(ThumbnailBrush),
        new PropertyMetadata(null));

    /// <summary>The bitmap's size: the longer side of a small thumbnail.</summary>
    internal const int Capacity = 256;

    /// <summary>How many bitmaps the brushes made (tests: a recycled tile makes none).</summary>
    internal static int BitmapsMade;

    public static ThumbnailPixels? GetPixels(ImageBrush brush) => (ThumbnailPixels?)brush.GetValue(PixelsProperty);

    public static void SetPixels(ImageBrush brush, ThumbnailPixels? value) => brush.SetValue(PixelsProperty, value);

    private static void OnPixelsChanged(DependencyObject owner, DependencyPropertyChangedEventArgs e)
    {
        var brush = (ImageBrush)owner;
        if (e.NewValue is not ThumbnailPixels pixels)
        {
            brush.ImageSource = null;
            return;
        }

        var bitmap = (WriteableBitmap?)brush.GetValue(BitmapProperty);
        if (bitmap is null || bitmap.PixelWidth < pixels.PixelWidth || bitmap.PixelHeight < pixels.PixelHeight)
        {
            bitmap = new WriteableBitmap(
                Math.Max(Capacity, pixels.PixelWidth),
                Math.Max(Capacity, pixels.PixelHeight),
                96,
                96,
                PixelFormats.Pbgra32,
                null);
            brush.SetValue(BitmapProperty, bitmap);
            BitmapsMade++;
        }

        if (pixels.Owner?.TryCopy(pixels, bitmap) != true)
        {
            // The photo left the cache before its tile showed it: its placeholder shows until it is decoded again.
            brush.ImageSource = null;
            return;
        }

        brush.ViewboxUnits = BrushMappingMode.Absolute;
        brush.Viewbox = new Rect(0, 0, pixels.PixelWidth, pixels.PixelHeight);
        if (!ReferenceEquals(brush.ImageSource, bitmap))
        {
            brush.ImageSource = bitmap;
        }
    }
}
