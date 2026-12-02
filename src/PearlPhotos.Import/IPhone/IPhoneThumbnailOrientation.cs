using System.Buffers.Binary;
using System.Text;

namespace PearlPhotos.Import;

/// <summary>A photo's turn as its own file says it: the EXIF orientation (1 to 8), and its stored size when the file gives it.</summary>
public sealed record IPhoneFileOrientation(int Orientation, int? StoredWidth = null, int? StoredHeight = null);

/// <summary>
/// Upright thumbnails (T73c). The 15 Pro hands out the thumbnail of a photo as the sensor stored it, tagged "no turn needed",
/// while the turn is in the file itself (a HEIC's <c>irot</c>, a JPEG's EXIF). So for a tile on screen the start of its file
/// is read, and the turn is written into the thumbnail's own EXIF, where the display applies it once. A file that doesn't
/// say gives null, and the thumbnail is shown as it came.
/// </summary>
public static class IPhoneThumbnailOrientation
{
    /// <summary>How much of a file's start is read: enough for a HEIC's metadata box and a JPEG's EXIF.</summary>
    public const int HeadBytes = 128 * 1024;

    /// <summary>
    /// The turn is in the file's start, but the file is read to its end: a transfer cut off midway makes the iPhone fail the
    /// thumbnails after it. A larger file isn't read, and its tile stays as the iPhone gives it.
    /// </summary>
    public const long LargestFileRead = 48L * 1024 * 1024;

    /// <summary>Only these kinds carry a turn worth reading; a video's thumbnail comes upright.</summary>
    public static bool MayCarryTurn(string fileName)
        => Path.GetExtension(fileName).ToUpperInvariant() is ".HEIC" or ".HEIF" or ".AVIF" or ".JPG" or ".JPEG";

    /// <summary>The turn the start of a file says, or null when it doesn't say or can't be understood.</summary>
    public static IPhoneFileOrientation? FromFileHead(ReadOnlySpan<byte> head)
    {
        try
        {
            if (head.Length > 2 && head[0] == 0xFF && head[1] == 0xD8)
            {
                return FindJpegTag(head, out _) is { } tag ? new IPhoneFileOrientation(tag) : null;
            }

            return head.Length > 12 && Encoding.ASCII.GetString(head.Slice(4, 4)) == "ftyp" ? FromHeif(head) : null;
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>
    /// The thumbnail with the file's turn in its EXIF. One that already says a turn of its own, or that already has the
    /// shape the photo is seen in (stored upright by the iPhone), or isn't a JPEG, comes back as it was.
    /// </summary>
    public static byte[] Apply(byte[] thumbnail, IPhoneFileOrientation? file)
    {
        if (file is null || file.Orientation <= 1 || file.Orientation > 8 || thumbnail.Length < 4 || thumbnail[0] != 0xFF || thumbnail[1] != 0xD8)
        {
            return thumbnail;
        }

        var own = FindJpegTag(thumbnail, out var tagOffset);
        if (own is > 1)
        {
            return thumbnail;
        }

        if (file is { StoredWidth: { } width, StoredHeight: { } height } && width != height && JpegSize(thumbnail) is { } size && size.Width != size.Height)
        {
            // A thumbnail in the stored shape needs the turn; one already turned (on its side compared to the file) doesn't.
            if (width > height != size.Width > size.Height)
            {
                return thumbnail;
            }
        }

        // A file that says 8 (the phone held the other way up) has a thumbnail half a turn on already: 8 on it came out upside
        // down (T73c, iPhone XS: all 22 such files, front camera), and it needs what a file that says 6 needs.
        var turn = (ushort)(file.Orientation == 8 ? 6 : file.Orientation);
        if (tagOffset >= 0)
        {
            var copy = (byte[])thumbnail.Clone();
            var littleEndian = IsLittleEndian(copy, tagOffset);
            var value = copy.AsSpan(tagOffset + 8, 2);
            if (littleEndian)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(value, turn);
            }
            else
            {
                BinaryPrimitives.WriteUInt16BigEndian(value, turn);
            }

            return copy;
        }

        return Insert(thumbnail, turn);
    }

    /// <summary>Width and height from a JPEG's frame header.</summary>
    public static (int Width, int Height)? JpegSize(ReadOnlySpan<byte> jpeg)
    {
        var index = 2;
        while (index + 9 < jpeg.Length && jpeg[index] == 0xFF)
        {
            var marker = jpeg[index + 1];
            var length = BinaryPrimitives.ReadUInt16BigEndian(jpeg.Slice(index + 2, 2));
            if (marker is 0xC0 or 0xC1 or 0xC2)
            {
                return (BinaryPrimitives.ReadUInt16BigEndian(jpeg.Slice(index + 7, 2)), BinaryPrimitives.ReadUInt16BigEndian(jpeg.Slice(index + 5, 2)));
            }

            index += 2 + length;
        }

        return null;
    }

    private static byte[] Insert(byte[] jpeg, ushort orientation)
    {
        byte[] segment =
        [
            0xFF, 0xE1, 0x00, 0x22,
            (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
            (byte)'I', (byte)'I', 0x2A, 0, 8, 0, 0, 0,
            1, 0,
            0x12, 0x01, 3, 0, 1, 0, 0, 0, (byte)orientation, 0, 0, 0,
            0, 0, 0, 0
        ];
        var result = new byte[jpeg.Length + segment.Length];
        jpeg.AsSpan(0, 2).CopyTo(result);
        segment.CopyTo(result, 2);
        jpeg.AsSpan(2).CopyTo(result.AsSpan(2 + segment.Length));
        return result;
    }

    // The byte order of the TIFF block the tag at this offset is in.
    private static bool IsLittleEndian(byte[] jpeg, int tagOffset)
    {
        var index = 2;
        while (index + 4 < jpeg.Length && jpeg[index] == 0xFF)
        {
            var length = BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(index + 2, 2));
            if (tagOffset > index && tagOffset < index + 2 + length)
            {
                return jpeg[index + 10] == (byte)'I';
            }

            index += 2 + length;
        }

        return true;
    }

    /// <summary>The orientation tag of a JPEG's EXIF, and where its entry is (-1 when there is none).</summary>
    private static int? FindJpegTag(ReadOnlySpan<byte> jpeg, out int tagOffset)
    {
        tagOffset = -1;
        var index = 2;
        while (index + 4 < jpeg.Length && jpeg[index] == 0xFF)
        {
            var marker = jpeg[index + 1];
            if (marker is 0xDA or 0xD9)
            {
                return null;
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(jpeg.Slice(index + 2, 2));
            if (marker == 0xE1 && length > 16 && index + 10 < jpeg.Length && jpeg.Slice(index + 4, 6).SequenceEqual("Exif\0\0"u8))
            {
                var tiff = index + 10;
                var little = jpeg[tiff] == (byte)'I';
                var first = (int)Read32(jpeg.Slice(tiff + 4, 4), little);
                var entries = Read16(jpeg.Slice(tiff + first, 2), little);
                for (var entry = 0; entry < entries; entry++)
                {
                    var at = tiff + first + 2 + (12 * entry);
                    if (Read16(jpeg.Slice(at, 2), little) == 0x0112)
                    {
                        tagOffset = at;
                        return Read16(jpeg.Slice(at + 8, 2), little);
                    }
                }

                return null;
            }

            index += 2 + length;
        }

        return null;
    }

    private static IPhoneFileOrientation? FromHeif(ReadOnlySpan<byte> file)
    {
        var offset = 0;
        while (offset + 8 <= file.Length)
        {
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(file.Slice(offset, 4));
            var type = Encoding.ASCII.GetString(file.Slice(offset + 4, 4));
            if (size < 8)
            {
                return null;
            }

            if (type == "meta")
            {
                return FromMeta(file.Slice(offset + 12, Math.Min(size - 12, file.Length - offset - 12)));
            }

            offset += size;
        }

        return null;
    }

    private static IPhoneFileOrientation? FromMeta(ReadOnlySpan<byte> meta)
    {
        int? primary = null;
        var properties = new List<(string Type, int Angle, int Width, int Height)>();
        var associated = new Dictionary<int, List<int>>();
        var offset = 0;
        while (offset + 8 <= meta.Length)
        {
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(meta.Slice(offset, 4));
            if (size < 8 || offset + size > meta.Length)
            {
                break;
            }

            var type = Encoding.ASCII.GetString(meta.Slice(offset + 4, 4));
            var body = meta.Slice(offset + 8, size - 8);
            if (type == "pitm")
            {
                primary = body[0] == 0 ? BinaryPrimitives.ReadUInt16BigEndian(body.Slice(4, 2)) : (int)BinaryPrimitives.ReadUInt32BigEndian(body.Slice(4, 4));
            }
            else if (type == "iprp")
            {
                ReadProperties(body, properties, associated);
            }

            offset += size;
        }

        if (primary is not { } item || !associated.TryGetValue(item, out var indexes))
        {
            return null;
        }

        var angle = 0;
        int? width = null, height = null;
        foreach (var index in indexes.Where(index => index >= 1 && index <= properties.Count))
        {
            var property = properties[index - 1];
            if (property.Type == "irot")
            {
                angle = property.Angle;
            }
            else if (property.Type == "ispe")
            {
                (width, height) = (property.Width, property.Height);
            }
        }

        // irot turns anticlockwise in quarters; EXIF names the display's turn.
        return new IPhoneFileOrientation(angle switch { 1 => 8, 2 => 3, 3 => 6, _ => 1 }, width, height);
    }

    private static void ReadProperties(ReadOnlySpan<byte> iprp, List<(string Type, int Angle, int Width, int Height)> properties, Dictionary<int, List<int>> associated)
    {
        var offset = 0;
        while (offset + 8 <= iprp.Length)
        {
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(iprp.Slice(offset, 4));
            if (size < 8 || offset + size > iprp.Length)
            {
                return;
            }

            var type = Encoding.ASCII.GetString(iprp.Slice(offset + 4, 4));
            var body = iprp.Slice(offset + 8, size - 8);
            if (type == "ipco")
            {
                var inner = 0;
                while (inner + 8 <= body.Length)
                {
                    var length = (int)BinaryPrimitives.ReadUInt32BigEndian(body.Slice(inner, 4));
                    if (length < 8 || inner + length > body.Length)
                    {
                        break;
                    }

                    var kind = Encoding.ASCII.GetString(body.Slice(inner + 4, 4));
                    var angle = kind == "irot" ? body[inner + 8] & 3 : 0;
                    var width = kind == "ispe" ? (int)BinaryPrimitives.ReadUInt32BigEndian(body.Slice(inner + 12, 4)) : 0;
                    var height = kind == "ispe" ? (int)BinaryPrimitives.ReadUInt32BigEndian(body.Slice(inner + 16, 4)) : 0;
                    properties.Add((kind, angle, width, height));
                    inner += length;
                }
            }
            else if (type == "ipma")
            {
                var version = body[0];
                var flags = body[3] & 1;
                var count = (int)BinaryPrimitives.ReadUInt32BigEndian(body.Slice(4, 4));
                var at = 8;
                for (var entry = 0; entry < count; entry++)
                {
                    int item;
                    if (version < 1)
                    {
                        item = BinaryPrimitives.ReadUInt16BigEndian(body.Slice(at, 2));
                        at += 2;
                    }
                    else
                    {
                        item = (int)BinaryPrimitives.ReadUInt32BigEndian(body.Slice(at, 4));
                        at += 4;
                    }

                    int links = body[at++];
                    var list = new List<int>(links);
                    for (var link = 0; link < links; link++)
                    {
                        if (flags == 1)
                        {
                            list.Add(BinaryPrimitives.ReadUInt16BigEndian(body.Slice(at, 2)) & 0x7FFF);
                            at += 2;
                        }
                        else
                        {
                            list.Add(body[at++] & 0x7F);
                        }
                    }

                    associated[item] = list;
                }
            }

            offset += size;
        }
    }

    private static int Read16(ReadOnlySpan<byte> bytes, bool little)
        => little ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : BinaryPrimitives.ReadUInt16BigEndian(bytes);

    private static uint Read32(ReadOnlySpan<byte> bytes, bool little)
        => little ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : BinaryPrimitives.ReadUInt32BigEndian(bytes);
}
