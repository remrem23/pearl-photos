namespace PearlPhotos.Tests;

/// <summary>
/// T103: GIFs written by the tests themselves (never the owner's): any size, delays, disposal, transparency, interlacing,
/// loop block. 256-colour palettes; the picture data is valid LZW of plain codes (a clear code every 250).
/// </summary>
internal sealed class TestGif
{
    public const int Red = 0xFF0000;
    public const int Green = 0x00FF00;
    public const int Blue = 0x0000FF;

    public TestGif(int width, int height, params int[] palette)
    {
        Width = width;
        Height = height;
        Palette = palette;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>RGB colours by index (padded with black to 256).</summary>
    public int[] Palette { get; }

    /// <summary>NETSCAPE2.0's loop count; null writes no loop block.</summary>
    public int? Loop { get; set; }

    public List<Frame> Frames { get; } = [];

    public sealed record Frame(int Left, int Top, int Width, int Height, byte[] Indices, int DelayHundredths = 10, int Disposal = 0, int Transparent = -1, bool Interlaced = false);

    public TestGif Add(int left, int top, int width, int height, byte fill, int delay = 10, int disposal = 0, int transparent = -1)
    {
        var indices = new byte[width * height];
        Array.Fill(indices, fill);
        Frames.Add(new Frame(left, top, width, height, indices, delay, disposal, transparent));
        return this;
    }

    public TestGif Add(Frame frame)
    {
        Frames.Add(frame);
        return this;
    }

    public byte[] ToBytes()
    {
        using var output = new MemoryStream();
        Write(output);
        return output.ToArray();
    }

    public void Write(Stream output)
    {
        void U16(int value)
        {
            output.WriteByte((byte)(value & 0xFF));
            output.WriteByte((byte)(value >> 8));
        }

        output.Write("GIF89a"u8);
        U16(Width);
        U16(Height);
        output.WriteByte(0xF7); // global palette, 256 entries
        output.WriteByte(0);
        output.WriteByte(0);
        WritePalette(output);
        if (Loop is { } loop)
        {
            output.WriteByte(0x21);
            output.WriteByte(0xFF);
            output.WriteByte(11);
            output.Write("NETSCAPE2.0"u8);
            output.WriteByte(3);
            output.WriteByte(1);
            U16(loop);
            output.WriteByte(0);
        }

        foreach (var frame in Frames)
        {
            output.WriteByte(0x21);
            output.WriteByte(0xF9);
            output.WriteByte(4);
            output.WriteByte((byte)((frame.Disposal << 2) | (frame.Transparent >= 0 ? 1 : 0)));
            U16(frame.DelayHundredths);
            output.WriteByte((byte)Math.Max(0, frame.Transparent));
            output.WriteByte(0);

            output.WriteByte(0x2C);
            U16(frame.Left);
            U16(frame.Top);
            U16(frame.Width);
            U16(frame.Height);
            output.WriteByte((byte)(frame.Interlaced ? 0x40 : 0));
            output.WriteByte(8);
            var data = Lzw(frame.Interlaced ? Interlace(frame) : frame.Indices);
            for (var offset = 0; offset < data.Length; offset += 255)
            {
                var size = Math.Min(255, data.Length - offset);
                output.WriteByte((byte)size);
                output.Write(data, offset, size);
            }

            output.WriteByte(0);
        }

        output.WriteByte(0x3B);
    }

    private void WritePalette(Stream output)
    {
        for (var index = 0; index < 256; index++)
        {
            var rgb = index < Palette.Length ? Palette[index] : 0;
            output.WriteByte((byte)(rgb >> 16));
            output.WriteByte((byte)(rgb >> 8));
            output.WriteByte((byte)rgb);
        }
    }

    private static byte[] Interlace(Frame frame)
    {
        var rows = new List<byte>(frame.Indices.Length);
        foreach (var (start, step) in new[] { (0, 8), (4, 8), (2, 4), (1, 2) })
        {
            for (var y = start; y < frame.Height; y += step)
            {
                rows.AddRange(frame.Indices.AsSpan(y * frame.Width, frame.Width).ToArray());
            }
        }

        return [.. rows];
    }

    /// <summary>Code size 8 (9-bit codes): every index as its own code, a clear code before the table would grow.</summary>
    private static byte[] Lzw(byte[] indices)
    {
        var output = new List<byte>(indices.Length * 9 / 8 + 16);
        var bits = 0;
        var buffer = 0;

        void Code(int code)
        {
            buffer |= code << bits;
            bits += 9;
            while (bits >= 8)
            {
                output.Add((byte)(buffer & 0xFF));
                buffer >>= 8;
                bits -= 8;
            }
        }

        for (var index = 0; index < indices.Length; index++)
        {
            if (index % 250 == 0)
            {
                Code(256);
            }

            Code(indices[index]);
        }

        Code(257);
        if (bits > 0)
        {
            output.Add((byte)(buffer & 0xFF));
        }

        return [.. output];
    }
}
