using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageMagick;

namespace PearlPhotos.Desktop.QuickView;

/// <summary>
/// Decodes a photo for the quick viewer straight from the file, in memory only: no thumbnail, no cache, nothing written.
/// JPEG, PNG, TIFF, BMP and GIF go through WPF at screen size (<see cref="OrientedImageLoader.LoadForDisplay"/>, the
/// library viewer's own loader); HEIC, WebP and DNG through Magick.NET, as the library's thumbnails do, made upright
/// and scaled to the screen before they reach WPF.
/// </summary>
public static class QuickViewImageLoader
{
    public static ViewerImage Load(string path, int maxPixelSize)
    {
        if (QuickViewFormats.IsDecodedByWpf(path) && !IsMagickContent(path))
        {
            try
            {
                return OrientedImageLoader.LoadForDisplay(path, maxPixelSize);
            }
            catch (Exception ex) when (ex is FileFormatException or NotSupportedException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                // T130: a photo Windows' own decoders cannot read (no codec for it on this PC) is read the way its
                // thumbnail was.
                return LoadWithMagick(path, maxPixelSize);
            }
        }

        return LoadWithMagick(path, maxPixelSize);
    }

    /// <summary>
    /// T130: a HEIC, AVIF or WebP saved under a name Windows' decoders would take (".JPG"): read as its thumbnail was, by
    /// Pearl's own decoders, so it opens also on a PC without the HEIF and HEVC extensions.
    /// </summary>
    private static bool IsMagickContent(string path)
        => PearlPhotos.Core.MediaContentSniffer.SniffFile(path) is PearlPhotos.Core.SniffedContent.Heif or PearlPhotos.Core.SniffedContent.Avif or PearlPhotos.Core.SniffedContent.Webp;

    /// <summary>
    /// The photo decoded for the screen, with its own size in pixels (upright): 100 % in the quick viewer is one photo
    /// pixel to one screen pixel, whatever DPI the file declares and however small the screen-size decode is (T57b).
    /// </summary>
    public static QuickViewPicture LoadPicture(string path, int maxPixelSize) => Measure(path, Load(path, maxPixelSize));

    /// <summary>Adds the photo's size in pixels to a decode made by <see cref="Load"/>.</summary>
    public static QuickViewPicture Measure(string path, ViewerImage image)
    {
        if (!image.IsReduced)
        {
            return new QuickViewPicture(image, image.Image.PixelWidth, image.Image.PixelHeight);
        }

        if (!QuickViewFormats.IsDecodedByWpf(path) || IsMagickContent(path))
        {
            // Magick reports the upright size in pixels before it scales.
            return new QuickViewPicture(image, (int)Math.Round(image.NaturalWidth), (int)Math.Round(image.NaturalHeight));
        }

        // The file's own size, read from its header (no pixels), turned the way the decoded picture is.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
        var (width, height) = (frame.PixelWidth, frame.PixelHeight);
        var decodedLandscape = image.Image.PixelWidth >= image.Image.PixelHeight;
        return decodedLandscape == (width >= height)
            ? new QuickViewPicture(image, width, height)
            : new QuickViewPicture(image, height, width);
    }

    private static ViewerImage LoadWithMagick(string path, int maxPixelSize)
    {
        PearlPhotos.Media.MagickGuard.EnsureInitialized();
        var extension = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536);
        // T85: the decoder is named from the file's signature; content that is not a photo is not decoded at all.
        var header = new byte[PearlPhotos.Core.MediaContentSniffer.HeaderLength];
        var headerLength = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        stream.Position = 0;
        var format = PearlPhotos.Media.MagickGuard.FormatFor(header.AsSpan(0, headerLength), extension)
            ?? throw new MagickCorruptImageErrorException("The file's content is not a photo Pearl shows.");
        using var image = new MagickImage(stream, new MagickReadSettings { Format = format });
        var content = PearlPhotos.Core.MediaContentSniffer.Sniff(header.AsSpan(0, headerLength));
        if (extension is "heic" or "heif" or "avif" || content is PearlPhotos.Core.SniffedContent.Heif or PearlPhotos.Core.SniffedContent.Avif)
        {
            // HEIF orientation lives in the container and is already applied; its EXIF Orientation must not turn it twice.
            image.Orientation = OrientationType.TopLeft;
        }

        image.AutoOrient();
        var naturalWidth = (double)image.Width;
        var naturalHeight = (double)image.Height;
        // Only a photo at least twice the screen is made smaller here, with Scale (a box average, several times faster
        // than Resize on this single-threaded Magick build: about 0.1 s against 0.5 s for 12 MP); WPF scales the rest
        // on the graphics card. Measured for T57a: the first picture of a 12 MP HEIC must be on screen within a second.
        var reduced = maxPixelSize > 0 && Math.Max(image.Width, image.Height) >= maxPixelSize * 2;
        if (reduced)
        {
            image.Scale(new MagickGeometry((uint)maxPixelSize, (uint)maxPixelSize) { Greater = true });
        }

        if (image.GetColorProfile() is { } profile && profile.ColorSpace == ColorSpace.sRGB
            && profile.Description?.Contains("sRGB", StringComparison.OrdinalIgnoreCase) != true)
        {
            // Display P3 (iPhone) and Adobe RGB photos keep their colours on an sRGB screen (after the scale: fewer pixels).
            image.TransformColorSpace(ColorProfiles.SRGB);
        }

        var width = (int)image.Width;
        var height = (int)image.Height;
        var pixels = image.GetPixels().ToByteArray(PixelMapping.BGRA) ?? throw new InvalidOperationException("The image has no pixels.");
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze();
        return new ViewerImage(bitmap, naturalWidth, naturalHeight, reduced);
    }
}

/// <summary>A decoded photo and its own size in pixels, upright (T57b).</summary>
public sealed record QuickViewPicture(ViewerImage Decoded, int PixelWidth, int PixelHeight)
{
    /// <summary>The decode holds fewer pixels than the photo (it was made for the screen).</summary>
    public bool IsReduced => Decoded.Image.PixelWidth < PixelWidth || Decoded.Image.PixelHeight < PixelHeight;
}
