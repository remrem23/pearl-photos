using System.Text;

namespace PearlPhotos.Core;

/// <summary>What the first bytes of a media file say it is, whatever its extension.</summary>
public enum SniffedContent
{
    Unknown,
    Jpeg,
    Png,
    Heif,
    Tiff,
    Webp,
    Avif,

    /// <summary>A QuickTime or ISO base media (MP4) movie.</summary>
    Movie
}

/// <summary>
/// Reads the signature at the start of a file (at most <see cref="HeaderLength"/> bytes, never the whole file) so a
/// file whose extension contradicts its content is handled by what it is: some exports save a JPEG or HEIC image
/// as ".MOV". Files are only read.
/// </summary>
public static class MediaContentSniffer
{
    public const int HeaderLength = 16;

    private static readonly HashSet<string> HeifBrands = new(StringComparer.Ordinal)
    {
        "heic", "heix", "heim", "heis", "hevc", "hevx", "mif1", "msf1"
    };

    private static readonly HashSet<string> AvifBrands = new(StringComparer.Ordinal) { "avif", "avis" };

    private static readonly HashSet<string> MovieAtoms = new(StringComparer.Ordinal)
    {
        "moov", "mdat", "wide", "free", "skip", "pnot"
    };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mov", ".mp4", ".m4v"
    };

    /// <summary>T130: photo extensions some transfer programs give a Live Photo's movie ("IMG_5055_01.HEIC").</summary>
    private static readonly HashSet<string> MovieDisguiseExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".heic", ".heif", ".jpg", ".jpeg"
    };

    /// <summary>The content of the file, or <see cref="SniffedContent.Unknown"/> when it cannot be read or recognized.</summary>
    public static SniffedContent SniffFile(string path)
    {
        try
        {
            var header = new byte[HeaderLength];
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
            var read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            return Sniff(header.AsSpan(0, read));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return SniffedContent.Unknown;
        }
    }

    public static SniffedContent Sniff(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
        {
            return SniffedContent.Jpeg;
        }

        if (header.Length >= 8 && header[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
        {
            return SniffedContent.Png;
        }

        if (header.Length >= 4 && ((header[0] == 'I' && header[1] == 'I' && header[2] == 42 && header[3] == 0)
            || (header[0] == 'M' && header[1] == 'M' && header[2] == 0 && header[3] == 42)))
        {
            return SniffedContent.Tiff;
        }

        if (header.Length >= 12 && Ascii(header, 0) == "RIFF" && Ascii(header, 8) == "WEBP")
        {
            return SniffedContent.Webp;
        }

        if (header.Length >= 12 && Ascii(header, 4) == "ftyp")
        {
            var brand = Ascii(header, 8);
            return HeifBrands.Contains(brand) ? SniffedContent.Heif
                : AvifBrands.Contains(brand) ? SniffedContent.Avif
                : SniffedContent.Movie;
        }

        return header.Length >= 8 && MovieAtoms.Contains(Ascii(header, 4)) ? SniffedContent.Movie : SniffedContent.Unknown;
    }

    /// <summary>True for content Pearl shows as a photo.</summary>
    public static bool IsImage(SniffedContent content)
        => content is SniffedContent.Jpeg or SniffedContent.Png or SniffedContent.Heif or SniffedContent.Tiff or SniffedContent.Webp or SniffedContent.Avif;

    /// <summary>The usual extension of an image (".jpg", ".heic", ...); null for anything else.</summary>
    public static string? ImageExtension(SniffedContent content) => content switch
    {
        SniffedContent.Jpeg => ".jpg",
        SniffedContent.Png => ".png",
        SniffedContent.Heif => ".heic",
        SniffedContent.Tiff => ".tif",
        SniffedContent.Webp => ".webp",
        SniffedContent.Avif => ".avif",
        _ => null
    };

    /// <summary>True for the movie extensions Pearl catalogs as video (".mov", ".mp4", ".m4v").</summary>
    public static bool IsVideoExtension(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
        {
            return false;
        }

        var normalized = extension.Trim();
        return VideoExtensions.Contains(normalized.StartsWith('.') ? normalized : "." + normalized);
    }

    /// <summary>
    /// T130: a photo extension a QuickTime movie may be saved under (".heic", ".heif", ".jpg", ".jpeg"): such a file is
    /// checked by its first bytes, and a movie there is a video (a Live Photo's movie, paired by its Apple identifier).
    /// </summary>
    public static bool IsMovieDisguiseExtension(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
        {
            return false;
        }

        var normalized = extension.Trim();
        return MovieDisguiseExtensions.Contains(normalized.StartsWith('.') ? normalized : "." + normalized);
    }

    private static string Ascii(ReadOnlySpan<byte> header, int offset) => Encoding.ASCII.GetString(header.Slice(offset, 4));
}
