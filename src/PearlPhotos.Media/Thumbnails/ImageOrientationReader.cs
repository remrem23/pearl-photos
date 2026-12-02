using ImageMagick;
using PearlPhotos.Core;

namespace PearlPhotos.Media;

/// <summary>
/// Reads a still's display orientation from the file itself with the same decoder the thumbnails use, so the
/// viewer and the thumbnails always agree. Read-only; unknown or unreadable files are upright.
/// </summary>
public static class ImageOrientationReader
{
    static ImageOrientationReader() => MagickGuard.EnsureInitialized();

    public static DisplayOrientation Read(string path)
    {
        try
        {
            var extension = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
            if (extension is "heic" or "heif" or "avif")
            {
                // HEIF (AVIF too) orientation is in the container and is applied by the decoder (see ORIENTATION.md).
                return DisplayOrientation.Upright;
            }

            if (MagickGuard.SettingsForFile(path) is not { } settings)
            {
                return DisplayOrientation.Upright;
            }

            var info = new MagickImageInfo(path, settings);
            return DisplayOrientation.FromExif((int)info.Orientation);
        }
        catch (Exception ex) when (ex is MagickException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return DisplayOrientation.Upright;
        }
    }
}
