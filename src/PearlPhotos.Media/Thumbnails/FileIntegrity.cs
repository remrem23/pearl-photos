using System.Buffers.Binary;

namespace PearlPhotos.Media;

/// <summary>
/// T130: whether a photo that would not decode is cut short or empty, from its own structure: an empty file; a JPEG
/// without its end marker near the end; a HEIF/ISO file whose boxes run past its end. Then Pearl says "the file is
/// damaged" with its size, instead of a vague "preview unavailable". Only reads the file.
/// </summary>
public static class FileIntegrity
{
    private const int TailLength = 4096;

    public static bool LooksCutShort(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
            return LooksCutShort(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static bool LooksCutShort(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        return LooksCutShort(stream);
    }

    public static bool LooksCutShort(Stream stream)
    {
        var length = stream.Length;
        if (length == 0)
        {
            return true;
        }

        var head = new byte[16];
        stream.Position = 0;
        var read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        if (read >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF)
        {
            // A whole JPEG ends with FF D9 (some cameras add a few bytes after it).
            var tail = new byte[(int)Math.Min(TailLength, length)];
            stream.Position = length - tail.Length;
            stream.ReadExactly(tail);
            return tail.AsSpan().IndexOf(new byte[] { 0xFF, 0xD9 }) < 0;
        }

        if (read >= 8 && head[4] == (byte)'f' && head[5] == (byte)'t' && head[6] == (byte)'y' && head[7] == (byte)'p')
        {
            // ISO boxes (HEIC, AVIF, MOV): each top-level box must end inside the file.
            long position = 0;
            var box = new byte[16];
            while (position + 8 <= length)
            {
                stream.Position = position;
                stream.ReadExactly(box, 0, 8);
                long size = BinaryPrimitives.ReadUInt32BigEndian(box);
                if (size == 1)
                {
                    if (position + 16 > length)
                    {
                        return true;
                    }

                    stream.ReadExactly(box, 8, 8);
                    size = (long)BinaryPrimitives.ReadUInt64BigEndian(box.AsSpan(8));
                }
                else if (size == 0)
                {
                    return false; // the last box runs to the end of the file
                }

                if (size < 8 || position + size > length)
                {
                    return true;
                }

                position += size;
            }

            return position != length;
        }

        return false;
    }
}
