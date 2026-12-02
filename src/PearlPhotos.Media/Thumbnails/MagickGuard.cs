using ImageMagick;
using ImageMagick.Configuration;
using PearlPhotos.Core;

namespace PearlPhotos.Media;

/// <summary>
/// How Pearl lets ImageMagick read files (T85 review, T88). ImageMagick picks its decoder from a file's first bytes, so a
/// file named ".jpg" that holds SVG or plain text was drawn by that decoder (checked in T88), and PostScript or PDF would
/// go to Ghostscript where it is installed. Now:
/// <list type="number">
/// <item>Pearl names the decoder itself from the file's signature (<see cref="FormatFor"/>); content it does not show as
/// a photo is never handed to ImageMagick.</item>
/// <item>A security policy set once at start (<see cref="EnsureInitialized"/>, before any other ImageMagick call) refuses
/// the document, vector, script, text and network coders and every delegate, even when asked for by name.</item>
/// <item>Limits on size, memory and disk make a huge image a failure of that one file, never memory or the disk used up.</item>
/// </list>
/// </summary>
public static class MagickGuard
{
    /// <summary>Widest or tallest image decoded (after JPEG's own scaling); larger ones fail as too large.</summary>
    public const uint MaxDimension = 30_000;

    /// <summary>Coders the policy refuses: documents, vector and script formats, plain text and anything fetched by URL.</summary>
    public const string ForbiddenCoders =
        "{PS,PS2,PS3,EPS,EPSI,EPSF,EPT,EPI,PDF,PDFA,EPDF,AI,XPS,PCL,SVG,SVGZ,MSVG,RSVG,MVG,MSL,TEXT,TXT,LABEL,CAPTION,PANGO,URL,HTTP,HTTPS,FTP,SHOW,WIN,X,VID}";

    private static readonly object Gate = new();
    private static bool initialized;

    /// <summary>True when the security policy is in force in this process (it is not when ImageMagick was used first).</summary>
    public static bool PolicyActive { get; private set; }

    /// <summary>
    /// Sets the security policy and the resource limits, once per process. Must run before any other use of ImageMagick:
    /// a policy given later is ignored by it. Pearl's programs call it first thing; the Media classes that use ImageMagick
    /// call it too, so a host that forgets still gets the limits.
    /// </summary>
    public static void EnsureInitialized()
    {
        lock (Gate)
        {
            if (initialized)
            {
                return;
            }

            initialized = true;
            try
            {
                var files = ConfigurationFiles.Default;
                files.Policy.Data =
                    $"""
                     <policymap>
                       <policy domain="coder" rights="none" pattern="{ForbiddenCoders}" />
                       <policy domain="delegate" rights="none" pattern="*" />
                       <policy domain="path" rights="none" pattern="@*" />
                     </policymap>
                     """;
                // One folder for every Pearl process instead of a new one in Temp for each start.
                var folder = Path.Combine(Path.GetTempPath(), "PearlPhotos", "magick-" + typeof(MagickImage).Assembly.GetName().Version);
                Directory.CreateDirectory(folder);
                MagickNET.Initialize(files, folder);
                PolicyActive = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MagickException)
            {
                // The files could not be written: the decoders are still chosen by Pearl (FormatFor) and the limits apply.
                PolicyActive = false;
            }

            ResourceLimits.Width = MaxDimension;
            ResourceLimits.Height = MaxDimension;
            // Pixels beyond 256 MP per image or 3 GB in all go to a disk cache, and that is held to 2 GB: an image larger
            // than that fails as too large (a 900 MP "bomb" needs 3.6 GB) instead of filling the memory or the disk.
            ResourceLimits.Area = 256UL * 1000 * 1000;
            ResourceLimits.Memory = Math.Min(ResourceLimits.Memory, 3UL * 1024 * 1024 * 1024);
            ResourceLimits.Disk = 2UL * 1024 * 1024 * 1024;
            ResourceLimits.ListLength = 64;
        }
    }

    /// <summary>
    /// The decoder for a still, from its first bytes (<see cref="MediaContentSniffer.HeaderLength"/> are enough); null for
    /// content Pearl does not show as a photo. A TIFF signature is a DNG only when the file is named so.
    /// </summary>
    public static MagickFormat? FormatFor(ReadOnlySpan<byte> header, string extension)
    {
        var normalized = extension.Trim().TrimStart('.').ToLowerInvariant();
        switch (MediaContentSniffer.Sniff(header))
        {
            case SniffedContent.Jpeg:
                return MagickFormat.Jpeg;
            case SniffedContent.Png:
                return MagickFormat.Png;
            case SniffedContent.Heif:
                return MagickFormat.Heic;
            case SniffedContent.Avif:
                return MagickFormat.Avif;
            case SniffedContent.Webp:
                return MagickFormat.WebP;
            case SniffedContent.Tiff:
                // Camera RAW files are TIFFs inside; read as a plain TIFF they fail or show the small first image.
                return normalized switch { "dng" => MagickFormat.Dng, "arw" => MagickFormat.Arw, _ => MagickFormat.Tiff };
        }

        if (header.Length >= 6 && header[..6].SequenceEqual("GIF87a"u8) || header.Length >= 6 && header[..6].SequenceEqual("GIF89a"u8))
        {
            return MagickFormat.Gif;
        }

        return header.Length >= 2 && header[0] == 'B' && header[1] == 'M' ? MagickFormat.Bmp : null;
    }

    /// <summary>Bytes from the start of a file that <see cref="FormatFor"/> and <see cref="IsTooLarge"/> look at.</summary>
    public const int HeaderLength = 32;

    /// <summary>
    /// True when the header already says the image is wider or taller than <see cref="MaxDimension"/>. Needed for PNG: its
    /// decoder rejects such a file as "invalid IHDR", the same words as for a damaged one, so the reason would be lost.
    /// Other decoders report the limit themselves.
    /// </summary>
    public static bool IsTooLarge(ReadOnlySpan<byte> header)
        => MediaContentSniffer.Sniff(header) == SniffedContent.Png
            && header.Length >= 24
            && header.Slice(12, 4).SequenceEqual("IHDR"u8)
            && (System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header[16..]) > MaxDimension
                || System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header[20..]) > MaxDimension);

    /// <summary>The first <see cref="HeaderLength"/> bytes of a file (fewer for a shorter file).</summary>
    public static byte[] ReadHeader(string path)
    {
        var header = new byte[HeaderLength];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
        var read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        return header[..read];
    }

    /// <summary>Read settings naming the decoder for these bytes; null when the content is not a photo Pearl shows.</summary>
    public static MagickReadSettings? SettingsFor(byte[] bytes, string extension)
        => FormatFor(bytes.AsSpan(0, Math.Min(bytes.Length, MediaContentSniffer.HeaderLength)), extension) is { } format
            ? new MagickReadSettings { Format = format }
            : null;

    /// <summary>Read settings naming the decoder for this file (its first bytes are read); null when it is not a photo.</summary>
    public static MagickReadSettings? SettingsForFile(string path)
        => SettingsFor(ReadHeader(path), Path.GetExtension(path));
}
