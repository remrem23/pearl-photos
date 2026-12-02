using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

/// <summary>
/// Viewer side of the orientation contract. WPF decodes the stored pixels and ignores EXIF Orientation, so the
/// loader reads the orientation from the file itself (never from possibly missing catalog metadata), with the
/// same reader the thumbnails use, and returns an upright, frozen bitmap. Cached thumbnails are already upright and carry no orientation, so they pass through
/// unchanged: the transform is applied exactly once whichever file is shown.
/// </summary>
public static class OrientedImageLoader
{
    public static BitmapSource Load(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        // Same reader as the thumbnails, so the viewer and the grid always agree; WIC's metadata is the fallback.
        var orientation = global::PearlPhotos.Media.ImageOrientationReader.Read(path);
        if (orientation.IsUpright)
        {
            orientation = ReadOrientation(frame);
        }

        BitmapSource result = frame;
        if (!orientation.IsUpright)
        {
            // Mirror first, then turn clockwise: the order DisplayOrientation defines.
            var transform = new TransformGroup();
            if (orientation.Mirror)
            {
                transform.Children.Add(new ScaleTransform(-1, 1));
            }

            if (orientation.RotationDegrees != 0)
            {
                transform.Children.Add(new RotateTransform(orientation.RotationDegrees));
            }

            result = new TransformedBitmap(frame, transform);
        }

        result.Freeze();
        return result;
    }

    /// <summary>
    /// Loads a photo for the viewer at no more than <paramref name="maxPixelSize"/> pixels on its long side (the
    /// screen size): a 48 MP photo shown on a 4K screen is decoded at screen resolution, which WIC does several times
    /// faster and in a fraction of the memory, and looks the same at fit-to-window. The pixels are made upright and
    /// materialized here (off the UI thread), so rendering never runs the rotation. The file is only read.
    /// </summary>
    public static ViewerImage LoadForDisplay(string path, int maxPixelSize)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536);
        var header = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
        var headerFrame = header.Frames[0];
        var pixelWidth = headerFrame.PixelWidth;
        var pixelHeight = headerFrame.PixelHeight;
        var dpiX = headerFrame.DpiX > 1 ? headerFrame.DpiX : 96d;
        var dpiY = headerFrame.DpiY > 1 ? headerFrame.DpiY : 96d;
        var orientation = global::PearlPhotos.Media.ImageOrientationReader.Read(path);
        if (orientation.IsUpright)
        {
            orientation = ReadOrientation(headerFrame);
        }

        var quarterTurn = orientation.RotationDegrees is 90 or 270;
        // The size the photo has on screen at 100 % (device-independent units, as WPF measures a full decode).
        var naturalWidth = (quarterTurn ? pixelHeight * 96d / dpiY : pixelWidth * 96d / dpiX);
        var naturalHeight = (quarterTurn ? pixelWidth * 96d / dpiX : pixelHeight * 96d / dpiY);
        var reduced = maxPixelSize > 0 && Math.Max(pixelWidth, pixelHeight) > maxPixelSize;

        stream.Position = 0;
        BitmapSource source;
        if (reduced)
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            if (pixelWidth >= pixelHeight)
            {
                image.DecodePixelWidth = maxPixelSize;
            }
            else
            {
                image.DecodePixelHeight = maxPixelSize;
            }

            image.EndInit();
            source = image;
        }
        else
        {
            source = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        }

        if (!orientation.IsUpright)
        {
            var transform = new TransformGroup();
            if (orientation.Mirror)
            {
                transform.Children.Add(new ScaleTransform(-1, 1));
            }

            if (orientation.RotationDegrees != 0)
            {
                transform.Children.Add(new RotateTransform(orientation.RotationDegrees));
            }

            // Materialize the turned pixels now instead of on every render.
            source = new CachedBitmap(new TransformedBitmap(source, transform), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        }

        source.Freeze();
        return new ViewerImage(source, naturalWidth, naturalHeight, reduced);
    }

    /// <summary>A cached thumbnail (already upright) decoded for a quick first picture in the viewer.</summary>
    public static BitmapSource LoadPreview(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    public static DisplayOrientation ReadOrientation(BitmapFrame frame)
    {
        try
        {
            if (frame.Metadata is BitmapMetadata metadata && metadata.GetQuery("System.Photo.Orientation") is ushort value)
            {
                return DisplayOrientation.FromExif(value);
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            // No readable metadata: the pixels are shown as stored.
        }

        return DisplayOrientation.Upright;
    }
}

/// <summary>A decoded, upright viewer picture and the size the full photo has at 100 %.</summary>
public sealed record ViewerImage(BitmapSource Image, double NaturalWidth, double NaturalHeight, bool IsReduced);
