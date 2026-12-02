using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PearlPhotos.Desktop;

/// <summary>
/// A picture read into memory with its file closed at once (T52, T62): an Image shown from a file path keeps the file
/// open for as long as it is on screen, so the file could not be deleted, replaced or moved meanwhile (Trash's delete,
/// a thumbnail made again, a library folder renamed). Null when the file is missing or can't be read.
/// </summary>
public static class FileFreeImage
{
    public static ImageSource? Load(string? path, int decodePixelWidth = 0)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(path);
            if (decodePixelWidth > 0)
            {
                image.DecodePixelWidth = decodePixelWidth;
            }

            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or UriFormatException or FileFormatException or InvalidOperationException)
        {
            return null;
        }
    }
}
