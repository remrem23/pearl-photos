using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PearlPhotos.Desktop;

/// <summary>
/// Small previews of files that are not in the library yet (a folder's samples, the files an import has just
/// processed): decoded at 160 px on the long side, upright (the photo's orientation is applied once, by the viewer's
/// loader), one at a time off the UI thread, and kept in a small cache. Files are only read. Formats without a quick
/// decoder (videos, RAW) get no picture; the page shows a neutral placeholder.
/// </summary>
public static class ImportPreviewImages
{
    public const int DecodeSize = 160;
    private const int Capacity = 48;

    private static readonly HashSet<string> PictureExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".heic", ".heif", ".webp", ".avif"
    };

    private static readonly object Gate = new();
    private static readonly Dictionary<string, LinkedListNode<(string Path, ImageSource? Image)>> Entries = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<(string Path, ImageSource? Image)> Order = new();
    private static readonly SemaphoreSlim DecodeGate = new(1, 1);

    public static bool CanPreview(string path) => PictureExtensions.Contains(Path.GetExtension(path));

    /// <summary>The preview, or null when the file has none (not a picture, unreadable).</summary>
    public static async Task<ImageSource?> LoadAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !CanPreview(path))
        {
            return null;
        }

        if (TryGet(path, out var cached))
        {
            return cached;
        }

        await DecodeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (TryGet(path, out cached))
            {
                return cached;
            }

            var image = await Task.Run(() => Decode(path)).ConfigureAwait(false);
            lock (Gate)
            {
                Entries[path] = Order.AddFirst((path, image));
                while (Order.Count > Capacity)
                {
                    Entries.Remove(Order.Last!.Value.Path);
                    Order.RemoveLast();
                }
            }

            return image;
        }
        finally
        {
            DecodeGate.Release();
        }
    }

    private static bool TryGet(string path, out ImageSource? image)
    {
        lock (Gate)
        {
            if (Entries.TryGetValue(path, out var node))
            {
                Order.Remove(node);
                Order.AddFirst(node);
                image = node.Value.Image;
                return true;
            }
        }

        image = null;
        return false;
    }

    private static BitmapSource? Decode(string path)
    {
        try
        {
            // The viewer's loader: reads the EXIF orientation with the thumbnails' reader and turns the pixels once.
            return OrientedImageLoader.LoadForDisplay(path, DecodeSize).Image;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Unreadable, damaged or an unsupported format: the placeholder stays.
            return null;
        }
    }
}
