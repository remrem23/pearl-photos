using System.Buffers.Binary;
using System.Text;

namespace PearlPhotos.Import;

/// <summary>
/// Whether a file copied from an iPhone is whole, judged by its own structure (T58). Needed when the size the iPhone
/// reported before the copy differs from what it delivered: with Transfer to Mac or PC set to Automatic, iOS converts
/// photos (HEIC to JPEG) while Windows reads them, so the reported size is the original's. A converted file is whole; a
/// copy that ended early is not. JPEG ends with its end-of-image marker, PNG with its IEND chunk, and QuickTime / MP4 /
/// HEIF are a chain of boxes that must reach exactly the end of the file. Anything else can't be judged.
/// </summary>
public static class StagedMediaIntegrity
{
    private static readonly byte[] PngEnd = [0, 0, 0, 0, (byte)'I', (byte)'E', (byte)'N', (byte)'D', 0xAE, 0x42, 0x60, 0x82];

    public static bool LooksComplete(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var length = stream.Length;
            if (length < 16)
            {
                return false;
            }

            var header = new byte[16];
            stream.ReadExactly(header);
            if (header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
            {
                return JpegEnds(stream, length);
            }

            if (header[0] == 0x89 && header[1] == (byte)'P' && header[2] == (byte)'N' && header[3] == (byte)'G')
            {
                var tail = new byte[PngEnd.Length];
                stream.Position = length - tail.Length;
                stream.ReadExactly(tail);
                return tail.AsSpan().SequenceEqual(PngEnd);
            }

            return IsBoxType(header.AsSpan(4, 4)) && BoxesReachTheEnd(stream, length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The last bytes, after any zero padding, are the end-of-image marker FF D9.</summary>
    private static bool JpegEnds(Stream stream, long length)
    {
        var size = (int)Math.Min(length, 4096);
        var tail = new byte[size];
        stream.Position = length - size;
        stream.ReadExactly(tail);
        var end = size - 1;
        while (end > 0 && tail[end] == 0)
        {
            end--;
        }

        return end >= 1 && tail[end - 1] == 0xFF && tail[end] == 0xD9;
    }

    private static bool BoxesReachTheEnd(Stream stream, long length)
    {
        var header = new byte[16];
        long position = 0;
        while (position < length)
        {
            if (position + 8 > length)
            {
                return false;
            }

            stream.Position = position;
            stream.ReadExactly(header, 0, 8);
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (!IsBoxType(header.AsSpan(4, 4)))
            {
                return false;
            }

            if (size == 1)
            {
                if (position + 16 > length)
                {
                    return false;
                }

                stream.ReadExactly(header, 8, 8);
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8));
            }
            else if (size == 0)
            {
                return true;
            }

            if (size < 8 || position + size > length)
            {
                return false;
            }

            position += size;
        }

        return position == length;
    }

    private static bool IsBoxType(ReadOnlySpan<byte> type)
    {
        foreach (var value in type)
        {
            if (value < 0x20 || value > 0x7E)
            {
                return false;
            }
        }

        return Encoding.ASCII.GetString(type).Trim().Length > 0;
    }
}
