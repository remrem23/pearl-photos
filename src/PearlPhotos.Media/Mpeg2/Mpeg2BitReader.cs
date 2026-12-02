using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace PearlPhotos.Media.Mpeg2;

/// <summary>Reads an MPEG-2 video elementary stream bit by bit, most significant bit first.</summary>
internal sealed class Mpeg2BitReader
{
    private byte[] data = [];
    private int end;
    private long position; // in bits

    public void Reset(byte[] buffer, int start, int length)
    {
        data = buffer;
        end = start + length;
        position = (long)start * 8;
    }

    public int BytePosition => (int)((position + 7) >> 3);

    public bool HasBits(int count) => position + count <= (long)end * 8;

    /// <summary>The next <paramref name="count"/> bits (up to 24), zeros past the end.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Peek(int count)
    {
        var bytePosition = (int)(position >> 3);
        uint word;
        if (bytePosition + 4 <= end)
        {
            word = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(bytePosition));
        }
        else
        {
            word = 0;
            for (var index = 0; index < 4; index++)
            {
                word = (word << 8) | (bytePosition + index < end ? data[bytePosition + index] : 0u);
            }
        }

        return (int)((word << (int)(position & 7)) >> (32 - count));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Skip(int count) => position += count;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Read(int count)
    {
        if (count == 0)
        {
            return 0;
        }

        var value = Peek(count);
        position += count;
        return value;
    }

    public bool ReadBit() => Read(1) == 1;

    public void AlignToByte() => position = (position + 7) & ~7L;

    /// <summary>A code of <paramref name="table"/> (indexed by <paramref name="bits"/> bits); throws on an invalid code.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadVlc(Mpeg2Tables.Vlc[] table, int bits)
    {
        var code = table[Peek(bits)];
        if (code.Length == 0)
        {
            throw new InvalidDataException("Invalid MPEG-2 code.");
        }

        position += code.Length;
        return code.Value;
    }

    /// <summary>True when the next bits are a start code prefix (23 zeros and a one), byte-aligned or not.</summary>
    public bool AtStartCode() => Peek(24) == 1 && (position & 7) == 0;

    /// <summary>The next 23 bits are all zero: the slice ends here (padding before the next start code).</summary>
    public bool NextIsZeros23() => Peek(23) == 0;
}
