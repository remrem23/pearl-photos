namespace PearlPhotos.Media.Gif;

/// <summary>
/// GIF's variable-length LZW, decoding one frame's data sub-block by sub-block. Damaged or cut-short data ends the frame
/// where it goes wrong: what was decoded until then stays.
/// </summary>
internal sealed class LzwDecoder(int minimumCodeSize, Func<byte[], int> readSubBlock)
{
    private const int MaxCodes = 4096;

    /// <summary>Decodes up to <paramref name="count"/> palette indices into <paramref name="output"/>; returns how many it got.</summary>
    public int Decode(byte[] output, int count)
    {
        var clear = 1 << minimumCodeSize;
        var end = clear + 1;
        var codeSize = minimumCodeSize + 1;
        var codeMask = (1 << codeSize) - 1;
        var next = clear + 2;
        var prefix = new short[MaxCodes];
        var suffix = new byte[MaxCodes];
        var stack = new byte[MaxCodes + 1];
        for (var code = 0; code < clear; code++)
        {
            prefix[code] = -1;
            suffix[code] = (byte)code;
        }

        var block = new byte[256];
        int blockLength = 0, blockPosition = 0;
        int datum = 0, bits = 0;
        var old = -1;
        byte first = 0;
        var written = 0;
        while (written < count)
        {
            while (bits < codeSize)
            {
                if (blockPosition == blockLength)
                {
                    blockLength = readSubBlock(block);
                    blockPosition = 0;
                    if (blockLength == 0)
                    {
                        return written;
                    }
                }

                datum |= block[blockPosition++] << bits;
                bits += 8;
            }

            var current = datum & codeMask;
            datum >>= codeSize;
            bits -= codeSize;
            if (current == clear)
            {
                codeSize = minimumCodeSize + 1;
                codeMask = (1 << codeSize) - 1;
                next = clear + 2;
                old = -1;
                continue;
            }

            if (current == end)
            {
                break;
            }

            if (old == -1)
            {
                if (current >= clear)
                {
                    break;
                }

                output[written++] = (byte)current;
                old = current;
                first = (byte)current;
                continue;
            }

            var code = current;
            var depth = 0;
            if (code >= next)
            {
                if (code > next)
                {
                    // Not a code the table has: damaged data.
                    break;
                }

                stack[depth++] = first;
                code = old;
            }

            while (code >= clear)
            {
                if (code >= MaxCodes || depth >= MaxCodes)
                {
                    return written;
                }

                stack[depth++] = suffix[code];
                code = prefix[code];
            }

            first = suffix[code];
            stack[depth++] = first;
            if (next < MaxCodes)
            {
                prefix[next] = (short)old;
                suffix[next] = first;
                next++;
                if (next == codeMask + 1 && codeSize < 12)
                {
                    codeSize++;
                    codeMask = (1 << codeSize) - 1;
                }
            }

            old = current;
            while (depth > 0 && written < count)
            {
                output[written++] = stack[--depth];
            }
        }

        return written;
    }
}
