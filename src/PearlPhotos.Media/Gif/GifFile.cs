namespace PearlPhotos.Media.Gif;

/// <summary>What happens to a frame's area before the next frame is drawn (GIF89a's disposal method).</summary>
public enum GifDisposal
{
    /// <summary>0, 1 and the unassigned 4–7: the frame stays under the next one.</summary>
    None,

    /// <summary>2: its area is cleared to transparent (as browsers do; the background colour is not painted).</summary>
    Background,

    /// <summary>3: its area goes back to what was there before it was drawn.</summary>
    Previous
}

/// <summary>One frame as indexed: where it is, how long it shows, and where its picture data starts in the file.</summary>
public sealed record GifFrame(
    int Left,
    int Top,
    int Width,
    int Height,
    int DelayMilliseconds,
    GifDisposal Disposal,
    int TransparentIndex,
    bool Interlaced,
    uint[] Palette,
    long DataOffset,
    int MinimumCodeSize,
    bool IsCutShort);

/// <summary>
/// T103: an animated GIF read frame by frame. Opening only indexes the file (sizes, delays, disposal, palettes and where
/// each frame's data starts); a frame's pixels are decoded when it is drawn (<see cref="GifCompositor"/>), so a GIF of
/// hundreds of large frames never sits in memory whole. A file cut short keeps the frames it has, the last one as far
/// as its data goes. Thread: one reader at a time.
/// </summary>
public sealed class GifFile : IDisposable
{
    /// <summary>Delays of 0 or 1 hundredth play at 100 ms, as browsers do (they were made for a fast blink no screen shows).</summary>
    public const int ShortDelayMilliseconds = 100;

    private readonly Stream stream;
    private readonly bool ownsStream;

    private GifFile(Stream stream, bool ownsStream, int width, int height, IReadOnlyList<GifFrame> frames, int? loopCount, bool isCutShort)
    {
        this.stream = stream;
        this.ownsStream = ownsStream;
        Width = width;
        Height = height;
        Frames = frames;
        LoopCount = loopCount;
        IsCutShort = isCutShort;
    }

    /// <summary>The logical screen: the size every frame is drawn on.</summary>
    public int Width { get; }

    public int Height { get; }

    public IReadOnlyList<GifFrame> Frames { get; }

    /// <summary>NETSCAPE2.0's loop count: null without the block, 0 for ever, n for n more times after the first.</summary>
    public int? LoopCount { get; }

    /// <summary>How many times the animation plays: once without a loop block, for ever (null) at 0, n + 1 times at n (as browsers).</summary>
    public int? PlayCount => LoopCount switch
    {
        null => 1,
        0 => null,
        { } count => count + 1
    };

    /// <summary>The file ended before its trailer: what is there is shown.</summary>
    public bool IsCutShort { get; }

    public static GifFile Open(string path, CancellationToken cancellationToken = default)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.RandomAccess);
        try
        {
            return Open(stream, ownsStream: true, cancellationToken);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>Indexes a GIF. Throws <see cref="InvalidDataException"/> when it isn't one or has no frame at all.</summary>
    public static GifFile Open(Stream stream, bool ownsStream, CancellationToken cancellationToken = default)
    {
        var reader = new Reader(stream);
        var signature = reader.ReadBytes(6);
        if (signature is null || signature[0] != 'G' || signature[1] != 'I' || signature[2] != 'F')
        {
            throw new InvalidDataException("Not a GIF.");
        }

        var width = reader.ReadUInt16() ?? throw new InvalidDataException("The GIF ends in its header.");
        var height = reader.ReadUInt16() ?? throw new InvalidDataException("The GIF ends in its header.");
        var packed = reader.ReadByte() ?? throw new InvalidDataException("The GIF ends in its header.");
        if (reader.ReadBytes(2) is null)
        {
            throw new InvalidDataException("The GIF ends in its header.");
        }

        uint[] global = [];
        if ((packed & 0x80) != 0)
        {
            global = reader.ReadPalette(2 << (packed & 7)) ?? throw new InvalidDataException("The GIF ends in its palette.");
        }

        var frames = new List<GifFrame>();
        int? loopCount = null;
        var delay = 0;
        var disposal = GifDisposal.None;
        var transparent = -1;
        var cutShort = true;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var introducer = reader.ReadByte();
            if (introducer is null)
            {
                break;
            }

            if (introducer == 0x3B)
            {
                cutShort = false;
                break;
            }

            if (introducer == 0x21)
            {
                var label = reader.ReadByte();
                if (label is null)
                {
                    break;
                }

                if (label == 0xF9)
                {
                    var block = reader.ReadSubBlock();
                    if (block is null)
                    {
                        break;
                    }

                    if (block.Length >= 4)
                    {
                        disposal = ((block[0] >> 2) & 7) switch
                        {
                            2 => GifDisposal.Background,
                            3 => GifDisposal.Previous,
                            _ => GifDisposal.None
                        };
                        delay = block[1] | (block[2] << 8);
                        transparent = (block[0] & 1) != 0 ? block[3] : -1;
                    }

                    if (!reader.SkipSubBlocks())
                    {
                        break;
                    }
                }
                else if (label == 0xFF)
                {
                    var name = reader.ReadSubBlock();
                    if (name is null)
                    {
                        break;
                    }

                    var isLoop = name.Length == 11
                                 && (System.Text.Encoding.ASCII.GetString(name) is "NETSCAPE2.0" or "ANIMEXTS1.0");
                    while (true)
                    {
                        var sub = reader.ReadSubBlock();
                        if (sub is null || sub.Length == 0)
                        {
                            break;
                        }

                        if (isLoop && sub.Length >= 3 && sub[0] == 1)
                        {
                            loopCount = sub[1] | (sub[2] << 8);
                        }
                    }
                }
                else if (!reader.SkipSubBlocks())
                {
                    break;
                }

                continue;
            }

            if (introducer != 0x2C)
            {
                // Something that isn't a GIF block: what came before it is shown.
                break;
            }

            var left = reader.ReadUInt16();
            var top = reader.ReadUInt16();
            var frameWidth = reader.ReadUInt16();
            var frameHeight = reader.ReadUInt16();
            var framePacked = reader.ReadByte();
            if (left is null || top is null || frameWidth is null || frameHeight is null || framePacked is null)
            {
                break;
            }

            var palette = global;
            if ((framePacked & 0x80) != 0)
            {
                palette = reader.ReadPalette(2 << (framePacked.Value & 7)) ?? [];
                if (palette.Length == 0)
                {
                    break;
                }
            }

            var codeSize = reader.ReadByte();
            if (codeSize is null)
            {
                break;
            }

            var offset = stream.Position;
            var whole = reader.SkipSubBlocks();
            frames.Add(new GifFrame(
                left.Value, top.Value, frameWidth.Value, frameHeight.Value,
                delay <= 1 ? ShortDelayMilliseconds : delay * 10,
                disposal, transparent, (framePacked & 0x40) != 0, palette, offset, Math.Clamp((int)codeSize.Value, 2, 11), !whole));
            delay = 0;
            disposal = GifDisposal.None;
            transparent = -1;
            if (!whole)
            {
                break;
            }
        }

        if (frames.Count == 0)
        {
            throw new InvalidDataException("The GIF has no picture.");
        }

        // A logical screen of 0 (some writers): the frames' extent.
        if (width == 0 || height == 0)
        {
            width = (ushort)Math.Max(1, frames.Max(frame => frame.Left + frame.Width));
            height = (ushort)Math.Max(1, frames.Max(frame => frame.Top + frame.Height));
        }

        return new GifFile(stream, ownsStream, width, height, frames, loopCount, cutShort);
    }

    /// <summary>
    /// A frame's palette indices, row by row (interlacing undone), into <paramref name="indices"/> (Width × Height).
    /// Returns how many pixels its data held: fewer when the file is cut short or damaged; the rest are left as they were.
    /// </summary>
    public int DecodeIndices(GifFrame frame, byte[] indices)
    {
        var count = frame.Width * frame.Height;
        if (indices.Length < count)
        {
            throw new ArgumentException("The buffer is smaller than the frame.", nameof(indices));
        }

        stream.Position = frame.DataOffset;
        var lzw = new LzwDecoder(frame.MinimumCodeSize, ReadSubBlock);
        if (!frame.Interlaced)
        {
            return lzw.Decode(indices, count);
        }

        // Decoded in file order, then put in its rows: 0, 8, 16… then 4, 12… then 2, 6… then 1, 3…
        var linear = System.Buffers.ArrayPool<byte>.Shared.Rent(count);
        try
        {
            var decoded = lzw.Decode(linear, count);
            var row = 0;
            var source = 0;
            foreach (var (start, step) in new[] { (0, 8), (4, 8), (2, 4), (1, 2) })
            {
                for (var y = start; y < frame.Height; y += step)
                {
                    if (source + frame.Width > decoded)
                    {
                        return row * frame.Width;
                    }

                    Buffer.BlockCopy(linear, source, indices, y * frame.Width, frame.Width);
                    source += frame.Width;
                    row++;
                }
            }

            return decoded;
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(linear);
        }
    }

    private int ReadSubBlock(byte[] buffer)
    {
        var size = stream.ReadByte();
        if (size <= 0)
        {
            return 0;
        }

        var read = 0;
        while (read < size)
        {
            var got = stream.Read(buffer, read, size - read);
            if (got == 0)
            {
                break;
            }

            read += got;
        }

        return read;
    }

    public void Dispose()
    {
        if (ownsStream)
        {
            stream.Dispose();
        }
    }

    /// <summary>Reads what the index needs; null at the end of the data (a file cut short).</summary>
    private sealed class Reader(Stream stream)
    {
        private readonly byte[] block = new byte[256];

        public byte? ReadByte()
        {
            var value = stream.ReadByte();
            return value < 0 ? null : (byte)value;
        }

        public ushort? ReadUInt16()
        {
            var low = stream.ReadByte();
            var high = stream.ReadByte();
            return low < 0 || high < 0 ? null : (ushort)(low | (high << 8));
        }

        public byte[]? ReadBytes(int count)
        {
            var bytes = new byte[count];
            return ReadFully(bytes, count) ? bytes : null;
        }

        public uint[]? ReadPalette(int entries)
        {
            var bytes = ReadBytes(entries * 3);
            if (bytes is null)
            {
                return null;
            }

            var palette = new uint[256];
            for (var index = 0; index < entries; index++)
            {
                palette[index] = 0xFF000000u | ((uint)bytes[index * 3] << 16) | ((uint)bytes[index * 3 + 1] << 8) | bytes[index * 3 + 2];
            }

            // Indices past the palette show black, as browsers do.
            for (var index = entries; index < 256; index++)
            {
                palette[index] = 0xFF000000u;
            }

            return palette;
        }

        /// <summary>One data sub-block (empty at the terminator); null at the end of the file.</summary>
        public byte[]? ReadSubBlock()
        {
            var size = stream.ReadByte();
            if (size < 0)
            {
                return null;
            }

            if (size == 0)
            {
                return [];
            }

            return ReadFully(block, size) ? block[..size] : null;
        }

        /// <summary>Over sub-blocks to their terminator; false when the file ends first.</summary>
        public bool SkipSubBlocks()
        {
            while (true)
            {
                var size = stream.ReadByte();
                if (size < 0)
                {
                    return false;
                }

                if (size == 0)
                {
                    return true;
                }

                if (stream.CanSeek)
                {
                    if (stream.Position + size > stream.Length)
                    {
                        stream.Position = stream.Length;
                        return false;
                    }

                    stream.Seek(size, SeekOrigin.Current);
                }
                else if (!ReadFully(block, size))
                {
                    return false;
                }
            }
        }

        private bool ReadFully(byte[] buffer, int count)
        {
            var read = 0;
            while (read < count)
            {
                var got = stream.Read(buffer, read, count - read);
                if (got == 0)
                {
                    return false;
                }

                read += got;
            }

            return true;
        }
    }
}
