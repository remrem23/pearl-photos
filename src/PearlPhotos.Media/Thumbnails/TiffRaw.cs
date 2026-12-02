using System.Buffers.Binary;
using ImageMagick;

namespace PearlPhotos.Media;

/// <summary>
/// T99: what a TIFF-based camera RAW (Sony ARW) carries besides its sensor data, read from its first bytes: the largest
/// embedded JPEG preview, the size of the full image, and its EXIF. ImageMagick's RAW decoder gives neither the EXIF
/// (no date, no camera) nor the preview, and decoding the sensor data takes about 1.5 s for 24 MP.
/// </summary>
public static class TiffRaw
{
    /// <summary>An embedded JPEG preview: where it lies, its size, and the size of the full image it shows.</summary>
    public sealed record JpegPreview(int Offset, int Length, int Width, int Height, int ImageWidth, int ImageHeight);

    /// <summary>
    /// The largest JPEG preview in <paramref name="data"/> (the file from its start) and the full image's size (the
    /// largest image that is not a JPEG); null when there is none or the file is not a TIFF.
    /// </summary>
    public static JpegPreview? FindPreview(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8 || !(data[..4].SequenceEqual("II*\0"u8) || data[..4].SequenceEqual("MM\0*"u8)))
        {
            return null;
        }

        var little = data[0] == (byte)'I';
        uint U32(ReadOnlySpan<byte> d, long at) => at + 4 > d.Length ? 0 : little ? BinaryPrimitives.ReadUInt32LittleEndian(d[(int)at..]) : BinaryPrimitives.ReadUInt32BigEndian(d[(int)at..]);
        ushort U16(ReadOnlySpan<byte> d, long at) => at + 2 > d.Length ? (ushort)0 : little ? BinaryPrimitives.ReadUInt16LittleEndian(d[(int)at..]) : BinaryPrimitives.ReadUInt16BigEndian(d[(int)at..]);

        var queue = new Queue<uint>([U32(data, 4)]);
        var seen = new HashSet<uint>();
        JpegPreview? best = null;
        var (imageWidth, imageHeight) = (0, 0);
        var candidates = new List<(int Offset, int Length)>();
        while (queue.Count > 0 && seen.Count < 64)
        {
            var ifd = queue.Dequeue();
            if (ifd == 0 || !seen.Add(ifd) || ifd + 2 > data.Length)
            {
                continue;
            }

            var count = Math.Min(U16(data, ifd), (ushort)512);
            uint width = 0, height = 0, compression = 0, jpegOffset = 0, jpegLength = 0, stripOffset = 0, stripLength = 0, strips = 0;
            for (var entry = 0; entry < count; entry++)
            {
                var at = ifd + 2 + (12L * entry);
                var tag = U16(data, at);
                var type = U16(data, at + 2);
                var items = U32(data, at + 4);
                var value = type == 3 ? U16(data, at + 8) : U32(data, at + 8);
                switch (tag)
                {
                    case 0x100: width = value; break;
                    case 0x101: height = value; break;
                    case 0x103: compression = value; break;
                    case 0x111: stripOffset = value; strips = items; break;
                    case 0x117: stripLength = value; break;
                    case 0x201: jpegOffset = value; break;
                    case 0x202: jpegLength = value; break;
                    case 0x14A:
                        for (var sub = 0; sub < Math.Min(items, 16u); sub++)
                        {
                            queue.Enqueue(items == 1 ? value : U32(data, value + (4L * sub)));
                        }

                        break;
                }
            }

            if (jpegOffset > 0 && jpegLength > 0)
            {
                candidates.Add(((int)jpegOffset, (int)jpegLength));
            }
            else if (compression is 6 or 7 && strips == 1 && stripLength > 0)
            {
                candidates.Add(((int)stripOffset, (int)stripLength));
            }
            else if ((long)width * height > (long)imageWidth * imageHeight)
            {
                (imageWidth, imageHeight) = ((int)width, (int)height);
            }

            queue.Enqueue(U32(data, ifd + 2 + (12L * count)));
        }

        foreach (var (offset, length) in candidates)
        {
            if (offset < 0 || length <= 0 || (long)offset + length > data.Length || JpegSize(data.Slice(offset, length)) is not { } size)
            {
                continue;
            }

            if (best is null || (long)size.Width * size.Height > (long)best.Width * best.Height)
            {
                best = new JpegPreview(offset, length, size.Width, size.Height, imageWidth, imageHeight);
            }
        }

        return best;
    }

    /// <summary>The EXIF of a TIFF-based file from its first bytes (the TIFF structure is the EXIF block); null when none.</summary>
    public static IExifProfile? ReadExif(byte[] head)
    {
        try
        {
            var profile = new ExifProfile([.. "Exif\0\0"u8, .. head]);
            return profile.Values.Any() ? profile : null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IndexOutOfRangeException or MagickException)
        {
            return null;
        }
    }

    /// <summary>Width and height from a JPEG's first frame header.</summary>
    private static (int Width, int Height)? JpegSize(ReadOnlySpan<byte> jpeg)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
        {
            return null;
        }

        var position = 2;
        while (position + 9 < jpeg.Length && jpeg[position] == 0xFF)
        {
            var marker = jpeg[position + 1];
            var length = (jpeg[position + 2] << 8) | jpeg[position + 3];
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                return ((jpeg[position + 7] << 8) | jpeg[position + 8], (jpeg[position + 5] << 8) | jpeg[position + 6]);
            }

            position += 2 + length;
        }

        return null;
    }
}
