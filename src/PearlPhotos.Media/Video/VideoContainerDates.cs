using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace PearlPhotos.Media;

/// <summary>
/// T99: the capture date and length that older video containers write themselves, read from their headers only:
/// AVI (the IDIT chunk DV camcorders write, and the main header's frame count), ASF/WMV (the File Properties object)
/// and Matroska/WebM (Segment Info DateUTC and Duration). MPEG program streams (VOB, MPG) hold no date. Nothing is
/// guessed: a value that is not in the file stays empty, and the file's own date is used for it.
/// </summary>
public static class VideoContainerDates
{
    /// <summary>The most bytes of a header looked through (dates and lengths sit in the first kilobytes).</summary>
    private const int HeadBytes = 256 * 1024;

    public sealed record ContainerFacts(DateTimeOffset? CapturedUtc, long? DurationMs);

    public static ContainerFacts Read(string path, string extension)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096);
            var head = new byte[(int)Math.Min(HeadBytes, stream.Length)];
            stream.ReadExactly(head);
            return Read(head, extension);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new ContainerFacts(null, null);
        }
    }

    /// <summary>The facts in a file's first bytes (at least its header).</summary>
    public static ContainerFacts Read(byte[] head, string extension)
    {
        try
        {
            return extension.Trim().TrimStart('.').ToLowerInvariant() switch
            {
                "avi" => ReadAvi(head),
                "wmv" or "asf" or "wma" => ReadAsf(head),
                "mkv" or "webm" => ReadMatroska(head),
                _ => new ContainerFacts(null, null)
            };
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException or FormatException)
        {
            return new ContainerFacts(null, null);
        }
    }

    /// <summary>RIFF AVI: hdrl/avih (microseconds per frame × total frames) and an IDIT chunk anywhere in the header.</summary>
    private static ContainerFacts ReadAvi(byte[] data)
    {
        if (data.Length < 12 || Encoding.ASCII.GetString(data, 0, 4) != "RIFF" || Encoding.ASCII.GetString(data, 8, 4) != "AVI ")
        {
            return new ContainerFacts(null, null);
        }

        long? duration = null;
        DateTimeOffset? captured = null;
        void Walk(int start, int end, int depth)
        {
            var position = start;
            while (position + 8 <= end && depth < 4)
            {
                var id = Encoding.ASCII.GetString(data, position, 4);
                var size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position + 4)), (uint)(end - position - 8));
                var body = position + 8;
                if (id == "LIST" && size >= 4)
                {
                    if (Encoding.ASCII.GetString(data, body, 4) != "movi")
                    {
                        Walk(body + 4, body + size, depth + 1);
                    }
                }
                else if (id == "avih" && size >= 20)
                {
                    var microsecondsPerFrame = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(body));
                    var frames = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(body + 16));
                    duration = microsecondsPerFrame > 0 && frames > 0 ? (long)microsecondsPerFrame * frames / 1000 : null;
                }
                else if (id == "IDIT" && size > 0)
                {
                    captured ??= ParseIdit(Encoding.ASCII.GetString(data, body, size).Trim('\0', ' ', '\n', '\r'));
                }

                position = body + size + (size & 1);
            }
        }

        Walk(12, data.Length, 0);
        return new ContainerFacts(captured, duration);
    }

    /// <summary>"Mon Jul 15 10:20:30 2004" (the RIFF style) or "2004:07:15 10:20:30"; a camcorder's local time.</summary>
    internal static DateTimeOffset? ParseIdit(string text)
    {
        var compact = string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        string[] formats = ["ddd MMM d HH:mm:ss yyyy", "ddd MMM dd HH:mm:ss yyyy", "yyyy:MM:dd HH:mm:ss", "yyyy/MM/dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss"];
        return DateTime.TryParseExact(compact, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)
            ? CaptureDates.ToUtcInLocalZone(local)
            : null;
    }

    private static readonly Guid AsfHeader = new("75B22630-668E-11CF-A6D9-00AA0062CE6C");
    private static readonly Guid AsfFileProperties = new("8CABDCA1-A947-11CF-8EE4-00C00C205365");

    /// <summary>ASF (WMV): the File Properties object's creation date (UTC) and play duration less the preroll.</summary>
    private static ContainerFacts ReadAsf(byte[] data)
    {
        if (data.Length < 30 || new Guid(data.AsSpan(0, 16)) != AsfHeader)
        {
            return new ContainerFacts(null, null);
        }

        var count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(24));
        var position = 30L;
        for (var index = 0; index < Math.Min(count, 256u) && position + 24 <= data.Length; index++)
        {
            var size = (long)BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan((int)position + 16));
            if (size < 24)
            {
                break;
            }

            if (new Guid(data.AsSpan((int)position, 16)) == AsfFileProperties && position + 104 <= data.Length)
            {
                var body = (int)position + 24;
                var created = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(body + 24));
                var playDuration = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(body + 40));
                var preroll = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(body + 56));
                DateTimeOffset? captured = created > 0 && created < DateTime.MaxValue.ToFileTimeUtc()
                    ? DateTimeOffset.FromFileTime(created).ToUniversalTime()
                    : null;
                // A zero creation date (1601) or one set by a tool to the encoding moment is all a file may have; only
                // a plausible date is kept.
                captured = captured is { Year: >= 1980 } ? captured : null;
                var durationMs = playDuration > 0 ? (long)(playDuration / 10_000) - (long)preroll : (long?)null;
                return new ContainerFacts(captured, durationMs is > 0 ? durationMs : null);
            }

            position += size;
        }

        return new ContainerFacts(null, null);
    }

    /// <summary>Matroska/WebM: Segment → Info → DateUTC (ns since 2001-01-01 UTC), TimecodeScale and Duration.</summary>
    private static ContainerFacts ReadMatroska(byte[] data)
    {
        var position = 0;
        if (!TryElement(data, ref position, out var id, out var size) || id != 0x1A45DFA3)
        {
            return new ContainerFacts(null, null);
        }

        position += (int)size;
        if (!TryElement(data, ref position, out id, out size) || id != 0x18538067)
        {
            return new ContainerFacts(null, null);
        }

        var segmentEnd = (int)Math.Min(data.Length, position + size);
        while (position < segmentEnd && TryElement(data, ref position, out id, out size))
        {
            if (id != 0x1549A966)
            {
                if (id == 0x1F43B675)
                {
                    break; // the first cluster: the media data starts, no Info before it
                }

                position += (int)Math.Min(size, segmentEnd - position);
                continue;
            }

            var infoEnd = (int)Math.Min(segmentEnd, position + size);
            long scale = 1_000_000;
            double? duration = null;
            DateTimeOffset? captured = null;
            while (position < infoEnd && TryElement(data, ref position, out id, out size))
            {
                var length = (int)Math.Min(size, infoEnd - position);
                switch (id)
                {
                    case 0x2AD7B1:
                        scale = (long)ReadUnsigned(data, position, length);
                        break;
                    case 0x4489:
                        duration = length == 4 ? BinaryPrimitives.ReadSingleBigEndian(data.AsSpan(position)) : length == 8 ? BinaryPrimitives.ReadDoubleBigEndian(data.AsSpan(position)) : null;
                        break;
                    case 0x4461 when length == 8:
                        var nanoseconds = BinaryPrimitives.ReadInt64BigEndian(data.AsSpan(position));
                        captured = new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(nanoseconds / 100);
                        break;
                }

                position += length;
            }

            var durationMs = duration is > 0 ? (long?)(duration.Value * scale / 1_000_000) : null;
            return new ContainerFacts(captured, durationMs);
        }

        return new ContainerFacts(null, null);
    }

    /// <summary>An EBML element's id and data size; position moves to its data.</summary>
    private static bool TryElement(byte[] data, ref int position, out uint id, out long size)
    {
        id = 0;
        size = 0;
        if (position >= data.Length)
        {
            return false;
        }

        var idLength = LengthOf(data[position]);
        if (idLength is 0 or > 4 || position + idLength > data.Length)
        {
            return false;
        }

        for (var i = 0; i < idLength; i++)
        {
            id = (id << 8) | data[position + i];
        }

        position += idLength;
        if (position >= data.Length)
        {
            return false;
        }

        var sizeLength = LengthOf(data[position]);
        if (sizeLength == 0 || position + sizeLength > data.Length)
        {
            return false;
        }

        size = data[position] & (0xFF >> sizeLength);
        var unknown = size == (0xFF >> sizeLength);
        for (var i = 1; i < sizeLength; i++)
        {
            size = (size << 8) | data[position + i];
            unknown &= data[position + i] == 0xFF;
        }

        position += sizeLength;
        if (unknown)
        {
            size = data.Length - position; // "unknown size" (live streams): up to the end of what was read
        }

        return true;
    }

    private static int LengthOf(byte first)
    {
        for (var length = 1; length <= 8; length++)
        {
            if ((first & (0x80 >> (length - 1))) != 0)
            {
                return length;
            }
        }

        return 0;
    }

    private static ulong ReadUnsigned(byte[] data, int position, int length)
    {
        ulong value = 0;
        for (var i = 0; i < Math.Min(length, 8); i++)
        {
            value = (value << 8) | data[position + i];
        }

        return value;
    }
}
