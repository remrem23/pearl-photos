using System.Buffers.Binary;
using System.Text;

namespace PearlPhotos.App;

/// <summary>
/// T07: a small but real DNG (Adobe DNG 1.4, LinearRaw, 8-bit RGB, uncompressed) with camera make, model and the
/// capture date in its EXIF, so the RAW decoder Pearl uses reads it like a camera's file. Synthetic pixels only.
/// </summary>
internal static class MinimalDngWriter
{
    private const ushort Byte = 1;
    private const ushort Ascii = 2;
    private const ushort Short = 3;
    private const ushort Long = 4;
    private const ushort SRational = 10;

    public static void Write(string path, byte[] rgb, int width, int height, string make, string model, DateTime takenLocal, string offset, ushort orientation)
    {
        var dateText = takenLocal.ToString("yyyy:MM:dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        var main = new List<(ushort Tag, ushort Type, uint Count, byte[] Value)>
        {
            (254, Long, 1, U32(0)),
            (256, Long, 1, U32((uint)width)),
            (257, Long, 1, U32((uint)height)),
            (258, Short, 3, U16s(8, 8, 8)),
            (259, Short, 1, U16s(1)),
            (262, Short, 1, U16s(34892)),
            (271, Ascii, 0, Text(make)),
            (272, Ascii, 0, Text(model)),
            (273, Long, 1, U32(0)),
            (274, Short, 1, U16s(orientation)),
            (277, Short, 1, U16s(3)),
            (278, Long, 1, U32((uint)height)),
            (279, Long, 1, U32((uint)rgb.Length)),
            (284, Short, 1, U16s(1)),
            (306, Ascii, 0, Text(dateText)),
            (34665, Long, 1, U32(0)),
            (50706, Byte, 4, [1, 4, 0, 0]),
            (50707, Byte, 4, [1, 1, 0, 0]),
            (50708, Ascii, 0, Text($"{make} {model}")),
            // sRGB primaries as the camera's colour matrix (XYZ to camera), D65.
            (50721, SRational, 9, SRationals(32404, -15371, -4985, -9692, 18760, 415, 556, -2040, 10572)),
            (50728, SRational, 3, SRationals(10000, 10000, 10000)),
            (50778, Short, 1, U16s(21))
        };
        var exif = new List<(ushort Tag, ushort Type, uint Count, byte[] Value)>
        {
            (36867, Ascii, 0, Text(dateText)),
            (36868, Ascii, 0, Text(dateText)),
            (36881, Ascii, 0, Text(offset))
        };

        using var stream = new MemoryStream();
        stream.Write("II*\0"u8);
        stream.Write(U32(8));
        var mainOffset = 8u;
        var mainSize = IfdSize(main);
        var exifOffset = mainOffset + mainSize;
        var exifSize = IfdSize(exif);
        var dataOffset = exifOffset + exifSize;
        Patch(main, 273, U32(dataOffset));
        Patch(main, 34665, U32(exifOffset));
        WriteIfd(stream, main, mainOffset);
        WriteIfd(stream, exif, exifOffset);
        stream.Write(rgb);
        File.WriteAllBytes(path, stream.ToArray());
    }

    private static uint IfdSize(List<(ushort Tag, ushort Type, uint Count, byte[] Value)> entries)
        => 2u + (uint)entries.Count * 12u + 4u + (uint)entries.Where(entry => entry.Value.Length > 4).Sum(entry => (entry.Value.Length + 1) & ~1);

    private static void WriteIfd(Stream stream, List<(ushort Tag, ushort Type, uint Count, byte[] Value)> entries, uint offset)
    {
        entries.Sort((left, right) => left.Tag.CompareTo(right.Tag));
        var extra = offset + 2u + (uint)entries.Count * 12u + 4u;
        var overflow = new MemoryStream();
        stream.Write(U16s((ushort)entries.Count));
        foreach (var (tag, type, count, value) in entries)
        {
            stream.Write(U16s(tag));
            stream.Write(U16s(type));
            stream.Write(U32(type == Ascii ? (uint)value.Length : count));
            if (value.Length <= 4)
            {
                var padded = new byte[4];
                value.CopyTo(padded, 0);
                stream.Write(padded);
            }
            else
            {
                stream.Write(U32(extra + (uint)overflow.Length));
                overflow.Write(value);
                if (value.Length % 2 == 1)
                {
                    overflow.WriteByte(0);
                }
            }
        }

        stream.Write(U32(0));
        overflow.WriteTo(stream);
    }

    private static void Patch(List<(ushort Tag, ushort Type, uint Count, byte[] Value)> entries, ushort tag, byte[] value)
    {
        var index = entries.FindIndex(entry => entry.Tag == tag);
        entries[index] = entries[index] with { Value = value };
    }

    private static byte[] U32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }

    private static byte[] U16s(params ushort[] values)
    {
        var bytes = new byte[values.Length * 2];
        for (var index = 0; index < values.Length; index++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(index * 2), values[index]);
        }

        return bytes;
    }

    private static byte[] SRationals(params int[] numerators)
    {
        var bytes = new byte[numerators.Length * 8];
        for (var index = 0; index < numerators.Length; index++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(index * 8), numerators[index]);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(index * 8 + 4), 10000);
        }

        return bytes;
    }

    private static byte[] Text(string value) => Encoding.ASCII.GetBytes(value + "\0");
}
