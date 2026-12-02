using System.Runtime.InteropServices;

namespace PearlPhotos.Media;

/// <summary>
/// Reads a whole original into memory once, so its details and its thumbnail come from the same bytes (T88). The read
/// runs at background I/O priority: anything else on the disk (a tile on screen, the user's own programs) goes first.
/// Originals are only read.
/// </summary>
public static class SourceFileReader
{
    /// <summary>Larger files (long videos, huge panoramas) are not held in memory; they are read by path as before.</summary>
    public const long MaxBytes = 64L * 1024 * 1024;

    /// <summary>The whole file, or null when it is larger than <see cref="MaxBytes"/>. I/O errors are thrown.</summary>
    public static byte[]? ReadAll(string path, bool backgroundPriority = true)
    {
        var background = backgroundPriority && OperatingSystem.IsWindows() && BeginBackground();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.SequentialScan);
            var length = stream.Length;
            if (length > MaxBytes)
            {
                return null;
            }

            var bytes = new byte[length];
            stream.ReadExactly(bytes);
            return bytes;
        }
        finally
        {
            if (background)
            {
                SetThreadPriority(GetCurrentThread(), ThreadModeBackgroundEnd);
            }
        }
    }

    /// <summary>What one open of a movie gave (T96).</summary>
    /// <param name="ImageBytes">The whole file, when its first bytes say it is really an image saved under a movie name.</param>
    /// <param name="Moov">The movie header (moov body); null when there is none or it could not be read.</param>
    /// <param name="KeyFrames">The key frames for its thumbnail; null when the movie cannot be cut so.</param>
    public sealed record MovieRead(byte[]? ImageBytes, byte[]? Moov, QuickTimeKeyFrames.KeyFrameMovie? KeyFrames);

    /// <summary>
    /// A movie read once, at background priority (T96): its first bytes, then its header (the media data is skipped by
    /// its size), then the two key frames its thumbnail needs. On a hard disk that is two or three short reads instead of
    /// the 20–30 MB Windows' movie decoder reads ahead; the media data is never read. A file whose first bytes are an
    /// image's is read whole instead and returned as <see cref="MovieRead.ImageBytes"/>. I/O errors are thrown.
    /// </summary>
    public static MovieRead ReadMovie(string path, bool backgroundPriority = true)
    {
        var background = backgroundPriority && OperatingSystem.IsWindows() && BeginBackground();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096);
            var head = new byte[Core.MediaContentSniffer.HeaderLength];
            var read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            if (Core.MediaContentSniffer.IsImage(Core.MediaContentSniffer.Sniff(head.AsSpan(0, read))))
            {
                if (stream.Length > MaxBytes)
                {
                    return new MovieRead(null, null, null);
                }

                var image = new byte[stream.Length];
                stream.Position = 0;
                stream.ReadExactly(image);
                return new MovieRead(image, null, null);
            }

            byte[]? moov;
            try
            {
                moov = AppleLivePhotoMetadataReader.ReadTopLevelAtom(stream, "moov");
            }
            catch (InvalidDataException)
            {
                moov = null;
            }

            return new MovieRead(null, moov, moov is null ? null : QuickTimeKeyFrames.TryRead(stream, moov));
        }
        finally
        {
            if (background)
            {
                SetThreadPriority(GetCurrentThread(), ThreadModeBackgroundEnd);
            }
        }
    }

    /// <summary>
    /// Background mode lowers this thread's I/O (and CPU) priority until it is ended on the same thread, which the
    /// synchronous read above guarantees. False when it could not be started (already on, or not available).
    /// </summary>
    private static bool BeginBackground()
    {
        try
        {
            return SetThreadPriority(GetCurrentThread(), ThreadModeBackgroundBegin);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    private const int ThreadModeBackgroundBegin = 0x00010000;
    private const int ThreadModeBackgroundEnd = 0x00020000;

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetThreadPriority(IntPtr thread, int priority);
}
