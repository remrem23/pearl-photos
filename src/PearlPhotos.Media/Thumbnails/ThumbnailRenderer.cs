using ImageMagick;
using PearlPhotos.Core;

namespace PearlPhotos.Media;

public enum ThumbnailRenderStatus
{
    Ready,
    Unsupported,
    Failed,

    /// <summary>A retry may succeed later (source locked, briefly missing, timed out).</summary>
    TransientFailure
}

/// <summary>Short, user-safe reasons stored with a failed or unsupported thumbnail. Never stack traces.</summary>
public static class ThumbnailErrorCategories
{
    public const string SourceMissing = "SourceMissing";
    public const string SourceLocked = "SourceLocked";
    public const string DecodeFailed = "DecodeFailed";
    public const string UnsupportedFormat = "UnsupportedFormat";
    public const string DecoderUnavailable = "DecoderUnavailable";
    public const string Timeout = "Timeout";
    public const string WriteFailed = "WriteFailed";

    /// <summary>Wider or taller than <see cref="MagickGuard.MaxDimension"/>, or more pixels than memory and disk allow (T88).</summary>
    public const string TooLarge = "TooLarge";

    /// <summary>T130: the photo would not decode and its file is empty or cut short (<see cref="FileIntegrity"/>).</summary>
    public const string Damaged = "Damaged";

    /// <summary>
    /// Something other than decoding went wrong around the attempt (T87). Before, such errors were stored as
    /// <see cref="DecodeFailed"/>, and people were told that good photos "may be damaged".
    /// </summary>
    public const string Unexpected = "Unexpected";

    /// <summary>A short sentence for the UI and logs; never contains paths or exception details.</summary>
    public static string Describe(string? category) => category switch
    {
        SourceMissing => "Original file was not found.",
        SourceLocked => "Original file could not be read (locked or access denied).",
        DecodeFailed => "The file could not be decoded; it may be damaged.",
        UnsupportedFormat => "Previews are not available for this file type.",
        DecoderUnavailable => "No decoder for this format is available on this computer.",
        Timeout => "Preview generation took too long.",
        WriteFailed => "The preview could not be written to the cache.",
        TooLarge => "The image is too large to preview.",
        Damaged => "The file is damaged: it is empty or cut short.",
        _ => "Preview could not be generated."
    };
}

/// <param name="AllowEmbeddedPreview">
/// A small thumbnail may come from the preview a HEIC carries when that preview is at least the thumbnail's size (T88).
/// Only the import pass allows it, and never where a full thumbnail was made before.
/// </param>
public sealed record ThumbnailRenderRequest(
    string SourcePath,
    MediaType MediaType,
    string Extension,
    ThumbnailSize Size,
    string OutputPath,
    bool AllowEmbeddedPreview = false);

/// <param name="Provisional">
/// Made from a photo's embedded preview: as large as the thumbnail, but made again from the full photo when the
/// computer is idle (T88).
/// </param>
public sealed record ThumbnailRenderResult(
    ThumbnailRenderStatus Status,
    string? ErrorCategory = null,
    int Width = 0,
    int Height = 0,
    long? DurationMs = null,
    bool Provisional = false)
{
    public static ThumbnailRenderResult Unsupported(string category) => new(ThumbnailRenderStatus.Unsupported, category);

    public static ThumbnailRenderResult Failed(string category) => new(ThumbnailRenderStatus.Failed, category);

    public static ThumbnailRenderResult Transient(string category) => new(ThumbnailRenderStatus.TransientFailure, category);
}

/// <summary>Raw 32-bit BGRA pixels produced by a platform decoder (video frame grabber, WIC fallback).</summary>
public sealed record DecodedFrame(byte[] Bgra, int Width, int Height, long? DurationMs = null, int RotationDegrees = 0);

/// <summary>T205: an upright photo's pixels, 3 bytes each (blue, green, red), row after row.</summary>
public sealed record StillPixels(byte[] Bgr, int Width, int Height);

/// <summary>Optional decoder tried when Magick.NET cannot read a still image (for example HEIC via Windows codecs).</summary>
public interface IFallbackImageDecoder
{
    DecodedFrame? TryDecode(string sourcePath, int maxDimension);
}

/// <summary>Grabs one representative frame from a video file.</summary>
public interface IVideoFrameSource
{
    bool IsAvailable { get; }

    VideoFrameResult GrabFrame(string sourcePath, int maxDimension, CancellationToken cancellationToken);

    /// <summary>
    /// T96: a frame from a key frame movie already in memory (<see cref="QuickTimeKeyFrames"/>). A source that cannot
    /// take one says so, and the file is read instead.
    /// </summary>
    VideoFrameResult GrabKeyFrames(byte[] keyFrameMovie, int? rotationDegrees, CancellationToken cancellationToken)
        => new(null, ThumbnailErrorCategories.DecoderUnavailable);
}

public sealed record VideoFrameResult(DecodedFrame? Frame, string? ErrorCategory, long? DurationMs = null);

/// <summary>
/// Turns one original into one cached JPEG thumbnail. Reads the source only; writes only to the
/// output path (through a temporary file that is moved into place, so readers never see a partial file).
/// </summary>
public sealed class ThumbnailRenderer
{
    /// <summary>
    /// Bumped when the rendering output changes so old cache entries are regenerated. 3: video frames are turned
    /// by the container's track matrix and HEIF stills are never turned twice.
    /// </summary>
    public const int CacheVersion = 3;

    private const uint JpegQuality = 82;
    /// <summary>T106: how many RAW photos may have their sensor data decoded at once (about 450 MB each).</summary>
    public const int MaxRawSensorDecodes = 2;

    internal sealed class RawSensorSlot : IDisposable
    {
        private static readonly SemaphoreSlim Slots = new(MaxRawSensorDecodes, MaxRawSensorDecodes);
        private RawSensorSlot()
        {
        }

        public static RawSensorSlot Enter(CancellationToken cancellationToken)
        {
            Slots.Wait(cancellationToken);
            return new RawSensorSlot();
        }

        public void Dispose() => Slots.Release();
    }

    private static readonly HashSet<string> MagickStillExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "jpg", "jpeg", "png", "tif", "tiff", "heic", "heif", "webp", "avif", "gif", "bmp", "dng", "arw"
    };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "mov", "mp4", "m4v", "3gp", "avi", "wmv", "mkv", "webm", "vob", "mpg", "mpeg"
    };

    private readonly IVideoFrameSource? videoFrameSource;
    private readonly IFallbackImageDecoder? fallbackImageDecoder;

    static ThumbnailRenderer()
    {
        MagickGuard.EnsureInitialized();
        // The thumbnail service parallelises across files; keep each decode single-threaded so a few
        // workers do not multiply into dozens of busy OpenMP threads.
        ResourceLimits.Thread = 1;
    }

    public ThumbnailRenderer(IVideoFrameSource? videoFrameSource = null, IFallbackImageDecoder? fallbackImageDecoder = null)
    {
        this.videoFrameSource = videoFrameSource ?? DefaultVideoFrameSource.Create();
        this.fallbackImageDecoder = fallbackImageDecoder;
    }

    public bool CanRenderVideo => videoFrameSource?.IsAvailable == true;

    /// <summary>
    /// A video by its catalog type, or by its extension when the type says nothing. A photo stays a photo whatever
    /// its extension: an image saved as ".MOV" is cataloged as a photo by its content.
    /// </summary>
    public static bool IsVideo(MediaType mediaType, string extension)
        => mediaType is MediaType.Video or MediaType.LivePhotoMotion
            || (mediaType is not (MediaType.Photo or MediaType.LivePhotoStill or MediaType.Raw) && VideoExtensions.Contains(Normalize(extension)));

    public ThumbnailRenderResult Render(ThumbnailRenderRequest request, CancellationToken cancellationToken = default)
        => Render(request, sourceBytes: null, cancellationToken);

    /// <param name="sourceBytes">
    /// The whole original, already read by the import pass (T88): a still is decoded from memory and the file is not
    /// opened again. Videos are always read by path.
    /// </param>
    public ThumbnailRenderResult Render(ThumbnailRenderRequest request, byte[]? sourceBytes, CancellationToken cancellationToken = default)
        => Render(request, sourceBytes, ThumbnailDimensions.GetMaxDimension(request.Size), cancellationToken);

    /// <summary>
    /// T205: a photo's pixels (3 bytes a pixel, blue, green, red; turned upright, in sRGB, longest side at most
    /// <paramref name="maxDimension"/>), decoded the way its thumbnail is (HEIC, RAW previews, a GIF's first frame, the
    /// Windows decoder as the fallback), for People's face search. Nothing is written. Null for a video or a photo that
    /// cannot be decoded (<paramref name="errorCategory"/> says why).
    /// </summary>
    public StillPixels? DecodeStillPixels(string sourcePath, MediaType mediaType, string extension, int maxDimension, CancellationToken cancellationToken, out string? errorCategory)
    {
        errorCategory = null;
        if (IsVideo(mediaType, extension))
        {
            errorCategory = ThumbnailErrorCategories.UnsupportedFormat;
            return null;
        }

        var box = new System.Runtime.CompilerServices.StrongBox<StillPixels?>();
        capture = box;
        try
        {
            var result = Render(new ThumbnailRenderRequest(sourcePath, mediaType, extension, ThumbnailSize.Medium, OutputPath: string.Empty), null, maxDimension, cancellationToken);
            errorCategory = result.Status == ThumbnailRenderStatus.Ready ? null : result.ErrorCategory ?? ThumbnailErrorCategories.Unexpected;
            return result.Status == ThumbnailRenderStatus.Ready ? box.Value : null;
        }
        finally
        {
            capture = null;
        }
    }

    /// <summary>T205: set while <see cref="DecodeStillPixels"/> runs on this thread: the image goes here, not to a file.</summary>
    [ThreadStatic]
    private static System.Runtime.CompilerServices.StrongBox<StillPixels?>? capture;

    private ThumbnailRenderResult Render(ThumbnailRenderRequest request, byte[]? sourceBytes, int maxDimension, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (sourceBytes is null && !File.Exists(request.SourcePath))
        {
            return ThumbnailRenderResult.Transient(ThumbnailErrorCategories.SourceMissing);
        }

        try
        {
            if (IsVideo(request.MediaType, request.Extension))
            {
                return RenderVideo(request, maxDimension, sourceBytes, cancellationToken);
            }

            var stillExtension = StillExtension(request, sourceBytes);
            if (!MagickStillExtensions.Contains(stillExtension))
            {
                return ThumbnailRenderResult.Unsupported(ThumbnailErrorCategories.UnsupportedFormat);
            }

            return RenderStill(request, stillExtension, maxDimension, sourceBytes, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (IOException ex) when (IsSharingViolation(ex))
        {
            return ThumbnailRenderResult.Transient(ThumbnailErrorCategories.SourceLocked);
        }
        catch (FileNotFoundException)
        {
            return ThumbnailRenderResult.Transient(ThumbnailErrorCategories.SourceMissing);
        }
        catch (DirectoryNotFoundException)
        {
            return ThumbnailRenderResult.Transient(ThumbnailErrorCategories.SourceMissing);
        }
        catch (UnauthorizedAccessException)
        {
            return ThumbnailRenderResult.Failed(ThumbnailErrorCategories.SourceLocked);
        }
        catch (IOException)
        {
            return ThumbnailRenderResult.Transient(ThumbnailErrorCategories.WriteFailed);
        }
    }

    /// <summary>
    /// The extension that names the still's real format: its own, or for a photo saved under another extension
    /// (a JPEG or HEIC named ".MOV") the one its first bytes indicate, so HEIF orientation and JPEG scaling apply.
    /// </summary>
    private static string StillExtension(ThumbnailRenderRequest request, byte[]? sourceBytes)
    {
        var extension = Normalize(request.Extension);
        if (MagickStillExtensions.Contains(extension) || request.MediaType is not (MediaType.Photo or MediaType.LivePhotoStill))
        {
            return extension;
        }

        var content = sourceBytes is null
            ? MediaContentSniffer.SniffFile(request.SourcePath)
            : MediaContentSniffer.Sniff(sourceBytes.AsSpan(0, Math.Min(sourceBytes.Length, MediaContentSniffer.HeaderLength)));
        return MediaContentSniffer.ImageExtension(content) is { } real ? Normalize(real) : extension;
    }

    private ThumbnailRenderResult RenderStill(ThumbnailRenderRequest request, string extension, int maxDimension, byte[]? sourceBytes, CancellationToken cancellationToken)
    {
        try
        {
            if (sourceBytes is not null && request.AllowEmbeddedPreview && extension is "heic" or "heif"
                && TryRenderEmbeddedPreview(sourceBytes, request.OutputPath, maxDimension) is { } fromPreview)
            {
                return fromPreview;
            }

            if (extension == "arw")
            {
                // T99: a Sony RAW is decoded from memory (its preview, or its sensor data when the preview will not do).
                sourceBytes ??= new FileInfo(request.SourcePath).Length <= SourceFileReader.MaxBytes ? File.ReadAllBytes(request.SourcePath) : null;
                if (sourceBytes is not null && TryRenderRawPreview(sourceBytes, request.OutputPath, maxDimension) is { } fromRawPreview)
                {
                    return fromRawPreview;
                }
            }

            if (extension == "gif")
            {
                return RenderGif(request, sourceBytes, maxDimension);
            }

            // T85: the decoder is named from the file's signature; content that is not a photo never reaches ImageMagick.
            var header = sourceBytes ?? MagickGuard.ReadHeader(request.SourcePath);
            var settings = MagickGuard.SettingsFor(header, extension);
            if (settings is null)
            {
                // Named as a photo, but its content is no photo Pearl reads: for the user it is a photo that cannot be
                // decoded (an empty file: damaged); for ImageMagick it is nothing at all.
                return ThumbnailRenderResult.Failed(header.Length == 0 ? ThumbnailErrorCategories.Damaged : ThumbnailErrorCategories.DecodeFailed);
            }

            if (MagickGuard.IsTooLarge(header.AsSpan(0, Math.Min(header.Length, MagickGuard.HeaderLength))))
            {
                return ThumbnailRenderResult.Failed(ThumbnailErrorCategories.TooLarge);
            }

            if (settings.Format == MagickFormat.Jpeg)
            {
                // Lets libjpeg decode at 1/2, 1/4 or 1/8 scale instead of full resolution: the main speed-up
                // for camera photos. The hint is twice the target box in the photo's own aspect ratio, and only
                // for large photos: libjpeg also scales up when the hint exceeds the stored size.
                var info = sourceBytes is null ? new MagickImageInfo(request.SourcePath, settings) : new MagickImageInfo(sourceBytes, settings);
                var longest = Math.Max(info.Width, info.Height);
                var box = (uint)maxDimension * 2;
                if (longest > box)
                {
                    var hintWidth = Math.Max(1, (uint)Math.Ceiling(info.Width * (double)box / longest));
                    var hintHeight = Math.Max(1, (uint)Math.Ceiling(info.Height * (double)box / longest));
                    settings.SetDefine(MagickFormat.Jpeg, "size", $"{hintWidth}x{hintHeight}");
                }
            }

            // T106: decoding a RAW's sensor data holds about 450 MB outside .NET (24 MP ARW). With every thumbnail slot
            // on one at once (T89: 306 ARW in a row) Pearl reached 6 GB; at most two are decoded at a time now. The slot
            // is let go after the full image (declared after it) is freed.
            using var rawSlot = extension is "arw" or "dng" ? RawSensorSlot.Enter(cancellationToken) : null;
            using var image = new MagickImage();
            if (sourceBytes is null)
            {
                image.Read(request.SourcePath, settings);
            }
            else
            {
                image.Read(sourceBytes, settings);
            }

            if (extension is "heic" or "heif" or "avif")
            {
                // HEIF orientation lives in the container (irot/imir), which the decoder has already applied; an
                // EXIF Orientation inside a HEIF file is informational and must not turn the pixels again.
                image.Orientation = OrientationType.TopLeft;
            }

            cancellationToken.ThrowIfCancellationRequested();
            return WriteThumbnail(image, request.OutputPath, maxDimension, durationMs: null);
        }
        catch (MagickResourceLimitErrorException)
        {
            // A huge image is a clear failure of this one file (T88), not memory or the disk used up.
            return ThumbnailRenderResult.Failed(ThumbnailErrorCategories.TooLarge);
        }
        catch (MagickException) when (fallbackImageDecoder is not null && sourceBytes is null)
        {
            var frame = fallbackImageDecoder.TryDecode(request.SourcePath, maxDimension);
            if (frame is null)
            {
                return DecodeFailure(extension, request, sourceBytes);
            }

            return WriteFrame(frame, request.OutputPath, maxDimension);
        }
        catch (MagickMissingDelegateErrorException)
        {
            return ThumbnailRenderResult.Unsupported(ThumbnailErrorCategories.DecoderUnavailable);
        }
        catch (MagickException)
        {
            return DecodeFailure(extension, request, sourceBytes);
        }
    }

    /// <summary>
    /// A photo that would not decode: damaged when its file is empty or cut short (T130: the tile then says so, with its
    /// size); otherwise as before: no decoder for HEIF here, or a file that could not be decoded.
    /// </summary>
    private static ThumbnailRenderResult DecodeFailure(string extension, ThumbnailRenderRequest request, byte[]? sourceBytes)
    {
        if (sourceBytes is not null ? FileIntegrity.LooksCutShort(sourceBytes) : FileIntegrity.LooksCutShort(request.SourcePath))
        {
            return ThumbnailRenderResult.Failed(ThumbnailErrorCategories.Damaged);
        }

        return extension is "heic" or "heif" or "avif"
            ? ThumbnailRenderResult.Unsupported(ThumbnailErrorCategories.DecoderUnavailable)
            : ThumbnailRenderResult.Failed(ThumbnailErrorCategories.DecodeFailed);
    }

    /// <summary>
    /// The thumbnail from the preview a HEIC carries, when that preview is at least as large as the thumbnail and has the
    /// photo's proportions; otherwise null and the photo is decoded. The photo's colour profile (Display P3 on iPhones) is
    /// applied to the preview, so its colours match the full thumbnail's. Marked provisional unless the preview is twice the
    /// thumbnail's size, so an idle pass replaces it with one made from the full photo.
    /// </summary>
    private static ThumbnailRenderResult? TryRenderEmbeddedPreview(byte[] sourceBytes, string outputPath, int maxDimension)
    {
        if (EmbeddedPreviewReader.TryRead(sourceBytes) is not { } read)
        {
            return null;
        }

        var (preview, imageWidth, imageHeight) = read;
        var longest = Math.Max(preview.Width, preview.Height);
        if (longest < maxDimension || imageWidth <= 0 || imageHeight <= 0
            || Math.Abs(((double)preview.Width / preview.Height) / ((double)imageWidth / imageHeight) - 1d) > 0.02)
        {
            return null;
        }

        using var image = new MagickImage(preview.Bgra, new PixelReadSettings((uint)preview.Width, (uint)preview.Height, StorageType.Char, PixelMapping.BGRA));
        image.Alpha(AlphaOption.Off);
        using (var header = new MagickImage())
        {
            header.Ping(sourceBytes, new MagickReadSettings { Format = MagickFormat.Heic });
            if (header.GetColorProfile() is { } profile)
            {
                image.SetProfile(profile);
            }
        }

        return WriteThumbnail(image, outputPath, maxDimension, durationMs: null) with { Provisional = longest < maxDimension * 2 };
    }

    /// <param name="keyFrameMovie">
    /// T96: the movie's key frames, read by the import pass (<see cref="QuickTimeKeyFrames"/>): the frame comes from memory
    /// and the file is not opened. Without them, or when they cannot be decoded, the decoder reads the file as before.
    /// </param>
    /// <summary>
    /// T99: the thumbnail of a TIFF-based RAW (Sony ARW) from its largest embedded JPEG preview, when that preview is at
    /// least the thumbnail's size and shows the whole photo (the same proportions as the full image, within 2%). Some
    /// cameras store a 16:9 cut of a 3:2 photo there (the ILCE-6300's 1920×1080): that would show another picture than
    /// the photo, so the sensor data is decoded instead (about 1.5 s for 24 MP). The EXIF orientation is applied.
    /// </summary>
    private static ThumbnailRenderResult? TryRenderRawPreview(byte[] sourceBytes, string outputPath, int maxDimension)
    {
        if (TiffRaw.FindPreview(sourceBytes) is not { } preview || preview.ImageWidth <= 0 || preview.ImageHeight <= 0
            || Math.Max(preview.Width, preview.Height) < maxDimension
            || Math.Abs(((double)preview.Width / preview.Height) / ((double)preview.ImageWidth / preview.ImageHeight) - 1d) > 0.02)
        {
            return null;
        }

        var settings = new MagickReadSettings { Format = MagickFormat.Jpeg };
        var longest = Math.Max(preview.Width, preview.Height);
        var box = (uint)maxDimension * 2;
        if (longest > box)
        {
            settings.SetDefine(MagickFormat.Jpeg, "size", $"{Math.Max(1, (uint)Math.Ceiling(preview.Width * (double)box / longest))}x{Math.Max(1, (uint)Math.Ceiling(preview.Height * (double)box / longest))}");
        }

        using var image = new MagickImage(sourceBytes.AsSpan(preview.Offset, preview.Length).ToArray(), settings);
        if (TiffRaw.ReadExif(sourceBytes.AsSpan(0, Math.Min(sourceBytes.Length, preview.Offset)).ToArray())?.GetValue(ExifTag.Orientation)?.Value is { } orientation)
        {
            image.Orientation = (OrientationType)orientation;
        }

        return WriteThumbnail(image, outputPath, maxDimension, durationMs: null) with { Provisional = longest < maxDimension * 2 };
    }

    /// <summary>
    /// T99: a GIF's thumbnail is its first frame that shows something; an animation often opens on an empty or fully
    /// transparent frame. Frames are composed the way a viewer shows them (each over the ones before).
    /// </summary>
    private static ThumbnailRenderResult RenderGif(ThumbnailRenderRequest request, byte[]? sourceBytes, int maxDimension)
    {
        var settings = new MagickReadSettings { Format = MagickFormat.Gif };
        using var frames = new MagickImageCollection();
        if (sourceBytes is null)
        {
            frames.Read(request.SourcePath, settings);
        }
        else
        {
            frames.Read(sourceBytes, settings);
        }

        frames.Coalesce();
        var chosen = frames.FirstOrDefault(frame => !IsBlank(frame)) ?? frames.First();
        using var image = (MagickImage)chosen.Clone();
        return WriteThumbnail(image, request.OutputPath, maxDimension, durationMs: null);
    }

    /// <summary>Fully transparent, or all black or all white (an animation's empty opening frame).</summary>
    private static bool IsBlank(IMagickImage<byte> frame)
    {
        using var probe = frame.Clone();
        probe.Resize(16, 16);
        var statistics = probe.Statistics();
        var alpha = probe.HasAlpha ? statistics.GetChannel(PixelChannel.Alpha) : null;
        if (alpha is not null && alpha.Maximum == 0)
        {
            return true;
        }

        var channels = new[] { PixelChannel.Red, PixelChannel.Green, PixelChannel.Blue }.Select(statistics.GetChannel).OfType<IChannelStatistics>().ToList();
        return channels.Count > 0
            && (channels.All(values => values.Maximum <= 8) || channels.All(values => values.Minimum >= 247));
    }

    private ThumbnailRenderResult RenderVideo(ThumbnailRenderRequest request, int maxDimension, byte[]? keyFrameMovie, CancellationToken cancellationToken)
    {
        if (videoFrameSource is null || !videoFrameSource.IsAvailable)
        {
            return ThumbnailRenderResult.Unsupported(ThumbnailErrorCategories.DecoderUnavailable);
        }

        // Without the pass's key frames (a tile on screen asked first, the backlog), they are read here: one open, the
        // header and two key frames, instead of the 20–30 MB Windows' decoder reads ahead in the file.
        // T130: a QuickTime movie saved under a photo name (".HEIC", ".JPG") is cut the same way.
        var quickTime = QuickTimeKeyFrames.AppliesTo(request.Extension)
            || (MediaContentSniffer.IsMovieDisguiseExtension(request.Extension) && MediaContentSniffer.SniffFile(request.SourcePath) == SniffedContent.Movie);
        if (quickTime)
        {
            keyFrameMovie ??= ReadKeyFrames(request.SourcePath, QuickTimeKeyFrames.FirstLook);
        }

        var result = keyFrameMovie is null ? null : videoFrameSource.GrabKeyFrames(keyFrameMovie, QuickTimeKeyFrames.RotationOf(keyFrameMovie), cancellationToken);
        if (keyFrameMovie is not null && result?.Frame is null && ReadKeyFrames(request.SourcePath, QuickTimeKeyFrames.SecondLook) is { } later)
        {
            // T99: the key frame near 1/10 is almost black (or would not decode): the one near the middle, a short read.
            result = videoFrameSource.GrabKeyFrames(later, QuickTimeKeyFrames.RotationOf(later), cancellationToken);
        }

        if (result?.Frame is null)
        {
            result = videoFrameSource.GrabFrame(request.SourcePath, maxDimension, cancellationToken);
        }

        if (result.Frame is null)
        {
            return result.ErrorCategory == ThumbnailErrorCategories.DecodeFailed
                ? ThumbnailRenderResult.Failed(ThumbnailErrorCategories.DecodeFailed) with { DurationMs = result.DurationMs }
                : ThumbnailRenderResult.Unsupported(result.ErrorCategory ?? ThumbnailErrorCategories.DecoderUnavailable) with { DurationMs = result.DurationMs };
        }

        return WriteFrame(result.Frame, request.OutputPath, maxDimension) with { DurationMs = result.DurationMs ?? result.Frame.DurationMs };
    }

    private static byte[]? ReadKeyFrames(string path, double position)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096);
        return QuickTimeKeyFrames.TryRead(stream, position)?.Movie;
    }

    private static ThumbnailRenderResult WriteFrame(DecodedFrame frame, string outputPath, int maxDimension)
    {
        var settings = new PixelReadSettings((uint)frame.Width, (uint)frame.Height, StorageType.Char, PixelMapping.BGRA);
        using var image = new MagickImage(frame.Bgra, settings);
        if (frame.RotationDegrees is 90 or 180 or 270)
        {
            image.Rotate(frame.RotationDegrees);
        }

        return WriteThumbnail(image, outputPath, maxDimension, frame.DurationMs);
    }

    /// <summary>
    /// Orientation contract: stills are read with their stored pixels and turned upright here, once, from their
    /// EXIF Orientation (AutoOrient). Decoded video frames arrive raw and are turned by <see cref="DecodedFrame.RotationDegrees"/>
    /// in <see cref="WriteFrame"/>; they carry no EXIF, so AutoOrient leaves them alone. Every thumbnail is upright.
    /// </summary>
    private static ThumbnailRenderResult WriteThumbnail(MagickImage image, string outputPath, int maxDimension, long? durationMs)
    {
        image.AutoOrient();
        if (image.HasAlpha)
        {
            image.BackgroundColor = MagickColors.White;
            image.Alpha(AlphaOption.Remove);
        }

        if (image.GetColorProfile() is { } profile && profile.ColorSpace == ColorSpace.sRGB && !IsSrgbDescription(profile.Description))
        {
            // Wide-gamut photos (Display P3 from iPhones, Adobe RGB) are converted so thumbnails keep their colors.
            image.TransformColorSpace(ColorProfiles.SRGB);
        }

        image.Thumbnail(new MagickGeometry((uint)maxDimension, (uint)maxDimension) { Greater = true });
        image.Strip();
        if (capture is { } box)
        {
            // T205: the pixels for People, not a file.
            using var pixels = image.GetPixels();
            var bgr = pixels.ToByteArray(PixelMapping.BGR) ?? throw new MagickCorruptImageErrorException("No pixels.");
            box.Value = new StillPixels(bgr, (int)image.Width, (int)image.Height);
            return new ThumbnailRenderResult(ThumbnailRenderStatus.Ready, null, (int)image.Width, (int)image.Height, durationMs);
        }

        image.Format = MagickFormat.Jpeg;
        image.Quality = JpegQuality;

        var directory = Path.GetDirectoryName(outputPath)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileName(outputPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            image.Write(temporary);
            File.Move(temporary, outputPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }

        return new ThumbnailRenderResult(ThumbnailRenderStatus.Ready, null, (int)image.Width, (int)image.Height, durationMs);
    }

    private static bool IsSrgbDescription(string? description)
        => description is not null && description.Contains("sRGB", StringComparison.OrdinalIgnoreCase);

    private static bool IsSharingViolation(IOException exception)
        => (exception.HResult & 0xFFFF) is 32 or 33;

    private static string Normalize(string extension)
        => extension.Trim().TrimStart('.').ToLowerInvariant();
}
