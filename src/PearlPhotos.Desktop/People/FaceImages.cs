using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop.People;

/// <summary>
/// T206: a face cut out of its photo's thumbnail by its box (fractions of the upright photo, T205): a square around the
/// face with some room, scaled to the size asked. The thumbnail is decoded off the UI thread; recent thumbnails and faces
/// are kept (a page of cards scrolled back and forth decodes nothing again).
/// </summary>
public static class FaceImages
{
    private const int ThumbnailsKept = 48;
    private const int FacesKept = 3000;

    private static readonly object Gate = new();
    private static readonly LinkedList<(string Path, BitmapSource Image)> Thumbnails = new();
    private static readonly Dictionary<string, LinkedListNode<(string Key, BitmapSource Image)>> FaceIndex = new(StringComparer.Ordinal);
    private static readonly LinkedList<(string Key, BitmapSource Image)> Faces = new();

    /// <summary>The square around a face: its box with room on every side (the hair, the chin), kept inside the photo.</summary>
    public static Rect Square(FaceBox box, double photoWidth, double photoHeight, double room = 0.45)
    {
        var centerX = (box.X + box.Width / 2) * photoWidth;
        var centerY = (box.Y + box.Height / 2) * photoHeight;
        var side = Math.Max(box.Width * photoWidth, box.Height * photoHeight) * (1 + room);
        side = Math.Min(side, Math.Min(photoWidth, photoHeight));
        var left = Math.Clamp(centerX - side / 2, 0, Math.Max(0, photoWidth - side));
        var top = Math.Clamp(centerY - side / 2, 0, Math.Max(0, photoHeight - side));
        return new Rect(left, top, Math.Max(1, side), Math.Max(1, side));
    }

    /// <summary>The face as a frozen bitmap (null when the thumbnail is missing or unreadable).</summary>
    public static Task<BitmapSource?> GetAsync(string? thumbnailPath, FaceBox box, int size)
    {
        if (string.IsNullOrWhiteSpace(thumbnailPath))
        {
            return Task.FromResult<BitmapSource?>(null);
        }

        var key = FormattableString.Invariant($"{thumbnailPath}|{box.X:0.####}|{box.Y:0.####}|{box.Width:0.####}|{box.Height:0.####}|{size}");
        lock (Gate)
        {
            if (FaceIndex.TryGetValue(key, out var node))
            {
                Faces.Remove(node);
                Faces.AddFirst(node);
                return Task.FromResult<BitmapSource?>(node.Value.Image);
            }
        }

        return Task.Run(() =>
        {
            try
            {
                var photo = Thumbnail(thumbnailPath);
                if (photo is null)
                {
                    return null;
                }

                var square = Square(box, photo.PixelWidth, photo.PixelHeight);
                var crop = new Int32Rect((int)square.X, (int)square.Y,
                    Math.Max(1, Math.Min((int)Math.Round(square.Width), photo.PixelWidth - (int)square.X)),
                    Math.Max(1, Math.Min((int)Math.Round(square.Height), photo.PixelHeight - (int)square.Y)));
                BitmapSource face = new CroppedBitmap(photo, crop);
                if (face.PixelWidth > size * 1.5)
                {
                    var scale = (double)size / face.PixelWidth;
                    face = new TransformedBitmap(face, new ScaleTransform(scale, scale));
                }

                // Drawn once into its own pixels: the crop no longer holds the whole thumbnail.
                var pixels = new WriteableBitmap(face);
                pixels.Freeze();
                lock (Gate)
                {
                    if (!FaceIndex.ContainsKey(key))
                    {
                        FaceIndex[key] = Faces.AddFirst((key, pixels));
                        while (Faces.Count > FacesKept && Faces.Last is { } last)
                        {
                            FaceIndex.Remove(last.Value.Key);
                            Faces.RemoveLast();
                        }
                    }
                }

                return (BitmapSource?)pixels;
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or FileFormatException)
            {
                return null;
            }
        });
    }

    private static BitmapSource? Thumbnail(string path)
    {
        lock (Gate)
        {
            for (var node = Thumbnails.First; node is not null; node = node.Next)
            {
                if (string.Equals(node.Value.Path, path, StringComparison.OrdinalIgnoreCase))
                {
                    Thumbnails.Remove(node);
                    Thumbnails.AddFirst(node);
                    return node.Value.Image;
                }
            }
        }

        if (!File.Exists(path))
        {
            return null;
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        BitmapSource image = decoder.Frames[0];
        image.Freeze();
        lock (Gate)
        {
            Thumbnails.AddFirst((path, image));
            while (Thumbnails.Count > ThumbnailsKept)
            {
                Thumbnails.RemoveLast();
            }
        }

        return image;
    }

    /// <summary>Tests: forget what is kept (a library closed, the files changed).</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            Thumbnails.Clear();
            Faces.Clear();
            FaceIndex.Clear();
        }
    }
}

/// <summary>
/// T206: a face for a binding: its picture loads in the background the first time the screen asks for it (a virtualized
/// list asks only for the faces on screen).
/// </summary>
public sealed class FaceThumb : ObservableObject
{
    private readonly string? path;
    private readonly FaceBox? box;
    private readonly int size;
    private ImageSource? image;
    private bool started;

    public FaceThumb(string? path, FaceBox? box, int size = 160)
    {
        this.path = path;
        this.box = box;
        this.size = size;
    }

    public static FaceThumb Of(PersonCover? cover, int size = 160) => new(cover?.ThumbnailPath, cover?.Box, size);

    public static FaceThumb Of(PhotoFace? face, int size = 160) => new(face?.ThumbnailPath, face?.Box, size);

    public bool HasFace => path is not null && box is not null;

    public ImageSource? Image
    {
        get
        {
            if (!started && HasFace)
            {
                started = true;
                _ = LoadAsync();
            }

            return image;
        }
    }

    private async Task LoadAsync()
    {
        var loaded = await FaceImages.GetAsync(path, box!, size).ConfigureAwait(true);
        if (loaded is not null)
        {
            image = loaded;
            OnPropertyChanged(nameof(Image));
        }
    }
}
