using PearlPhotos.Core;

namespace PearlPhotos.Import;

public sealed class SupportedMediaTypePolicy : ISupportedMediaTypePolicy
{
    internal static readonly SupportedMediaTypePolicy Shared = new();

    private static readonly HashSet<string> PhotoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "jpg",
        "jpeg",
        "png",
        "heic",
        "heif",
        "tif",
        "tiff",
        "webp",
        "avif",
        // T99 (D26): a GIF's tile is its first frame that shows something.
        "gif"
    };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "mov",
        "mp4",
        "m4v",
        // T99 (D26): older video. 3GP is of the MOV/MP4 family (header and key frames, T96); the others are read by
        // Windows' own decoders, and a format Windows cannot decode gets a quiet placeholder, not an error.
        "3gp",
        "vob",
        "mpg",
        "mpeg",
        "avi",
        "wmv",
        "mkv",
        "webm"
    };

    private static readonly HashSet<string> RawExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "dng",
        // T99 (D26): Sony RAW, a TIFF inside; never read as a plain TIFF (its first image is a 160×120 thumbnail).
        "arw"
    };

    public bool IsSupported(string filenameOrExtension)
    {
        var extension = NormalizeExtension(filenameOrExtension);
        return PhotoExtensions.Contains(extension) || VideoExtensions.Contains(extension) || RawExtensions.Contains(extension);
    }

    public string NormalizeExtension(string filenameOrExtension)
    {
        if (string.IsNullOrWhiteSpace(filenameOrExtension))
        {
            return string.Empty;
        }

        var extension = Path.GetExtension(filenameOrExtension);
        if (string.IsNullOrWhiteSpace(extension))
        {
            extension = filenameOrExtension;
        }

        return extension.Trim().TrimStart('.').ToLowerInvariant();
    }

    public MediaType GetMediaTypeGuess(string filenameOrExtension)
    {
        var extension = NormalizeExtension(filenameOrExtension);

        if (PhotoExtensions.Contains(extension))
        {
            return MediaType.Photo;
        }

        if (VideoExtensions.Contains(extension))
        {
            return MediaType.Video;
        }

        if (RawExtensions.Contains(extension))
        {
            return MediaType.Raw;
        }

        return MediaType.Unknown;
    }

    public MediaType GetMediaType(string filePath, string fileName)
    {
        var guess = GetMediaTypeGuess(fileName);

        // A mislabelled image under a movie extension is a photo (T106); a QuickTime movie under ".HEIC" or ".JPG" (a Live
        // Photo's movie as some transfer programs save it, T130) is a video. Other files keep the extension's type.
        if (guess == MediaType.Video && MediaContentSniffer.IsImage(MediaContentSniffer.SniffFile(filePath)))
        {
            return MediaType.Photo;
        }

        return guess == MediaType.Photo && MediaContentSniffer.IsMovieDisguiseExtension(Path.GetExtension(fileName))
            && MediaContentSniffer.SniffFile(filePath) == SniffedContent.Movie
            ? MediaType.Video
            : guess;
    }
}
