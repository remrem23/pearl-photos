using System.Runtime.CompilerServices;
using static PearlPhotos.Media.Mpeg2.Mpeg2Tables;

namespace PearlPhotos.Media.Mpeg2;

/// <summary>What the sequence header says about the pictures.</summary>
/// <param name="Width">The picture's width in pixels (horizontal_size).</param>
/// <param name="Height">The picture's height in pixels (vertical_size).</param>
/// <param name="CodedWidth">The width of the decoded planes (whole macroblocks).</param>
/// <param name="CodedHeight">The height of the decoded planes (whole macroblocks).</param>
/// <param name="AspectRatioCode">1 square pixels, 2 a 4:3 picture, 3 16:9, 4 2.21:1.</param>
/// <param name="FrameRateNumerator">Frames per second, as a fraction.</param>
/// <param name="Progressive">progressive_sequence: every picture is a whole frame (no fields).</param>
public sealed record Mpeg2Sequence(
    int Width,
    int Height,
    int CodedWidth,
    int CodedHeight,
    int AspectRatioCode,
    int FrameRateNumerator,
    int FrameRateDenominator,
    bool Progressive)
{
    /// <summary>The pixel's own proportions (width : height), from the picture's display aspect ratio.</summary>
    public (int Width, int Height) PixelAspect => AspectRatioCode switch
    {
        2 => Reduce(4 * Height, 3 * Width),
        3 => Reduce(16 * Height, 9 * Width),
        4 => Reduce(221 * Height, 100 * Width),
        _ => (1, 1),
    };

    private static (int, int) Reduce(int a, int b)
    {
        var gcd = (int)System.Numerics.BigInteger.GreatestCommonDivisor(a, b);
        return (a / gcd, b / gcd);
    }
}

/// <summary>A decoded picture in display order: planar 4:2:0 at the coded size.</summary>
public sealed class Mpeg2Frame
{
    internal Mpeg2Frame(int width, int height)
    {
        Stride = width;
        Height = height;
        Y = new byte[width * height];
        Cb = new byte[width / 2 * (height / 2)];
        Cr = new byte[width / 2 * (height / 2)];
    }

    public byte[] Y { get; }

    public byte[] Cb { get; }

    public byte[] Cr { get; }

    public int Stride { get; }

    public int Height { get; }

    /// <summary>The time the container gave this picture (100 ns units), when it gave one.</summary>
    public long? Timestamp { get; internal set; }

    public bool Progressive { get; internal set; }

    public bool TopFieldFirst { get; internal set; }

    public bool RepeatFirstField { get; internal set; }

    /// <summary>I, P or B.</summary>
    public char Type { get; internal set; }

    internal bool Referenced { get; set; }

    internal bool Pending { get; set; }

    /// <summary>The frame as NV12 (Y plane, then interleaved Cb Cr), <paramref name="pitch"/> bytes a row.</summary>
    public void CopyToNv12(Span<byte> target, int pitch) => CopyToNv12(target, pitch, Stride, Height);

    /// <summary>The top left <paramref name="width"/> x <paramref name="height"/> of the frame (even sizes) as NV12.</summary>
    public void CopyToNv12(Span<byte> target, int pitch, int width, int height)
    {
        width = Math.Min(width, Stride);
        height = Math.Min(height, Height);
        for (var row = 0; row < height; row++)
        {
            Y.AsSpan(row * Stride, width).CopyTo(target.Slice(row * pitch, width));
        }

        var chroma = target[(pitch * height)..];
        var half = Stride / 2;
        for (var row = 0; row < height / 2; row++)
        {
            var line = chroma.Slice(row * pitch, width);
            var cb = Cb.AsSpan(row * half, width / 2);
            var cr = Cr.AsSpan(row * half, width / 2);
            for (var x = 0; x < cb.Length; x++)
            {
                line[2 * x] = cb[x];
                line[(2 * x) + 1] = cr[x];
            }
        }
    }
}

/// <summary>
/// T100 (D28): Pearl's own MPEG-2 video decoder, for DVD video on a Windows without the MPEG-2 Video Extension from the
/// Store (Windows' own MPEG-2 decoder cannot be created there: 0xC004F011). Main profile at main level: I, P and B
/// pictures, frames and fields, frame and field motion, field DCT, both coefficient tables and both scans: what DVD
/// players decode. Not supported: MPEG-1 video, 4:2:2 and 4:4:4, dual-prime motion and scalable streams; their pictures
/// are dropped and the stream goes on. Feed it the elementary stream in any pieces (with the container's time of the
/// piece when known) and take the pictures it gives back, in display order.
/// </summary>
public sealed class Mpeg2VideoDecoder
{
    private const int SequenceHeaderCode = 0xB3;
    private const int ExtensionCode = 0xB5;
    private const int SequenceEndCode = 0xB7;
    private const int GroupCode = 0xB8;
    private const int PictureCode = 0x00;

    private readonly Mpeg2BitReader bits = new();
    private readonly Queue<Mpeg2Frame> output = new();
    private readonly List<(long Offset, long Timestamp)> timestamps = [];
    private byte[] buffer = new byte[1 << 20];
    private int buffered;
    private long consumed; // stream offset of buffer[0]
    private int scanFrom;

    // Sequence.
    private Mpeg2Sequence? sequence;
    private int horizontalSize;
    private int verticalSize;
    private int aspectCode;
    private int frameRateCode;
    private bool sawSequenceExtension;
    private bool progressiveSequence;
    private int chromaFormat = 1;
    private int frameRateExtensionN;
    private int frameRateExtensionD;
    private readonly int[] intraMatrix = new int[64];
    private readonly int[] nonIntraMatrix = new int[64];
    private readonly int[] chromaIntraMatrix = new int[64];
    private readonly int[] chromaNonIntraMatrix = new int[64];
    private int mbWidth;
    private int mbHeight;
    private int codedWidth;
    private int codedHeight;
    private readonly List<Mpeg2Frame> pool = [];

    // Picture.
    private int codingType; // 1 I, 2 P, 3 B
    private readonly int[,] fCode = new int[2, 2];
    private int intraDcPrecision;
    private int pictureStructure = 3; // 1 top field, 2 bottom field, 3 frame
    private bool topFieldFirst;
    private bool framePredFrameDct = true;
    private bool concealmentVectors;
    private bool qScaleType;
    private bool intraVlcFormat;
    private bool alternateScan;
    private bool repeatFirstField;
    private bool progressiveFrame = true;
    private bool inPicture;
    private bool pictureUsable;
    private bool secondField;
    private long? pictureTimestamp;
    private Mpeg2Frame? current;
    private Mpeg2Frame? referenceOld;
    private Mpeg2Frame? referenceNew;
    private Mpeg2Frame? heldReference;
    private long? lastOutputTimestamp;

    // Slice and macroblock state.
    private int quantiserScale;
    private readonly int[] dcPredictor = new int[3];
    private readonly int[,,] motionPredictor = new int[2, 2, 2]; // [r, s, t]
    private readonly int[,,] vectors = new int[2, 2, 2];
    private readonly int[,] fieldSelect = new int[2, 2];
    private int previousType;
    private readonly short[] block = new short[64];
    private readonly byte[] predictionY = new byte[256];
    private readonly byte[] predictionCb = new byte[64];
    private readonly byte[] predictionCr = new byte[64];
    private readonly byte[] scratchY = new byte[256];
    private readonly byte[] scratchCb = new byte[64];
    private readonly byte[] scratchCr = new byte[64];

    public Mpeg2VideoDecoder()
    {
        DefaultMatrices();
    }

    /// <summary>The sequence of the last header read; null until one was.</summary>
    public Mpeg2Sequence? Sequence => sequence;

    /// <summary>A picture is ready for <see cref="TryGetFrame"/>.</summary>
    public bool HasFrame => output.Count > 0;

    /// <summary>Null until a sequence header was read; false for MPEG-1 and for 4:2:2 or 4:4:4 video, which are not decoded.</summary>
    public bool? SequenceSupported => sequence is null ? null : sawSequenceExtension && chromaFormat == 1;

    /// <summary>Pictures dropped because a part of them could not be decoded (a damaged or unsupported stream).</summary>
    public int DamagedPictures { get; private set; }

    /// <summary>
    /// The next bytes of the elementary stream; <paramref name="timestamp"/> (100 ns) is the container's time of the first
    /// picture that starts in them.
    /// </summary>
    public void Push(ReadOnlySpan<byte> data, long? timestamp = null)
    {
        if (timestamp is { } time)
        {
            timestamps.Add((consumed + buffered, time));
        }

        if (buffered + data.Length > buffer.Length)
        {
            Array.Resize(ref buffer, Math.Max(buffer.Length * 2, buffered + data.Length));
        }

        data.CopyTo(buffer.AsSpan(buffered));
        buffered += data.Length;
        Process(final: false);
    }

    /// <summary>The end of the stream (or a seek): the last pictures come out; the decoder then waits for a new sequence.</summary>
    public void Drain()
    {
        Process(final: true);
        FinishPicture();
        if (heldReference is { } held)
        {
            Emit(held);
            heldReference = null;
        }
    }

    /// <summary>Forgets everything after a seek: pictures waiting, references and bytes not decoded yet.</summary>
    public void Flush()
    {
        buffered = 0;
        scanFrom = 0;
        timestamps.Clear();
        output.Clear();
        inPicture = false;
        secondField = false;
        current = null;
        referenceOld = null;
        referenceNew = null;
        heldReference = null;
        lastOutputTimestamp = null;
        foreach (var frame in pool)
        {
            frame.Referenced = false;
            frame.Pending = false;
        }
    }

    /// <summary>The next picture in display order, when one is ready.</summary>
    public bool TryGetFrame(out Mpeg2Frame frame)
    {
        if (output.TryDequeue(out var next))
        {
            next.Pending = false;
            frame = next;
            return true;
        }

        frame = null!;
        return false;
    }

    /// <summary>Hands back a picture taken with <see cref="TryGetFrame"/> so its memory is used again.</summary>
    public void Release(Mpeg2Frame frame) => frame.Pending = false;

    private void Process(bool final)
    {
        // Each start code ends the unit before it: units are decoded when the next start code is in the buffer.
        var unitStart = FindStartCode(0);
        if (unitStart < 0)
        {
            Compact(Math.Max(0, buffered - 3));
            return;
        }

        while (true)
        {
            var next = FindStartCode(Math.Max(unitStart + 4, scanFrom));
            if (next < 0)
            {
                if (final)
                {
                    DecodeUnit(unitStart, buffered);
                    Compact(buffered);
                }
                else
                {
                    scanFrom = Math.Max(unitStart + 4, buffered - 3);
                    Compact(unitStart);
                }

                return;
            }

            scanFrom = 0;
            DecodeUnit(unitStart, next);
            unitStart = next;
        }
    }

    private int FindStartCode(int from)
    {
        var span = buffer.AsSpan(0, buffered);
        for (var index = Math.Max(0, from); index + 3 < span.Length; index++)
        {
            var found = span[index..].IndexOf((byte)0);
            if (found < 0)
            {
                return -1;
            }

            index += found;
            if (index + 3 < span.Length && span[index + 1] == 0 && span[index + 2] == 1)
            {
                return index;
            }
        }

        return -1;
    }

    private void Compact(int keepFrom)
    {
        if (keepFrom <= 0)
        {
            return;
        }

        Array.Copy(buffer, keepFrom, buffer, 0, buffered - keepFrom);
        buffered -= keepFrom;
        consumed += keepFrom;
        scanFrom = Math.Max(0, scanFrom - keepFrom);
    }

    private void DecodeUnit(int start, int end)
    {
        var code = buffer[start + 3];
        bits.Reset(buffer, start + 4, end - start - 4);
        try
        {
            if (code is >= 0x01 and <= 0xAF)
            {
                if (inPicture && pictureUsable)
                {
                    DecodeSlice(code);
                }

                return;
            }

            if (code is not (ExtensionCode or 0xB2))
            {
                FinishPicture();
            }

            switch (code)
            {
                case SequenceHeaderCode:
                    ReadSequenceHeader();
                    break;
                case ExtensionCode:
                    ReadExtension();
                    break;
                case PictureCode:
                    StartPicture(consumed + start);
                    break;
                case SequenceEndCode:
                    if (heldReference is { } held)
                    {
                        Emit(held);
                        heldReference = null;
                    }

                    break;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException or NotSupportedException)
        {
            // A damaged or unsupported part: this slice (or header) is left; the picture keeps what decoded.
            if (inPicture)
            {
                pictureDamaged = true;
            }
        }
    }

    private bool pictureDamaged;

    private void ReadSequenceHeader()
    {
        horizontalSize = bits.Read(12);
        verticalSize = bits.Read(12);
        aspectCode = bits.Read(4);
        frameRateCode = bits.Read(4);
        bits.Skip(18 + 1 + 10 + 1); // bit rate, marker, vbv buffer size, constrained parameters
        DefaultMatrices();
        if (bits.ReadBit())
        {
            for (var index = 0; index < 64; index++)
            {
                intraMatrix[ZigZag[index]] = chromaIntraMatrix[ZigZag[index]] = bits.Read(8);
            }
        }

        if (bits.ReadBit())
        {
            for (var index = 0; index < 64; index++)
            {
                nonIntraMatrix[ZigZag[index]] = chromaNonIntraMatrix[ZigZag[index]] = bits.Read(8);
            }
        }

        sawSequenceExtension = false;
        UpdateSequence();
    }

    private void DefaultMatrices()
    {
        for (var index = 0; index < 64; index++)
        {
            intraMatrix[index] = chromaIntraMatrix[index] = DefaultIntraMatrix[index];
            nonIntraMatrix[index] = chromaNonIntraMatrix[index] = 16;
        }
    }

    private void ReadExtension()
    {
        switch (bits.Read(4))
        {
            case 1: // sequence extension
                bits.Skip(8); // profile and level
                progressiveSequence = bits.ReadBit();
                chromaFormat = bits.Read(2);
                horizontalSize = (horizontalSize & 0xFFF) | (bits.Read(2) << 12);
                verticalSize = (verticalSize & 0xFFF) | (bits.Read(2) << 12);
                bits.Skip(12 + 1 + 8 + 1); // bit rate extension, marker, vbv extension, low delay
                frameRateExtensionN = bits.Read(2);
                frameRateExtensionD = bits.Read(5);
                sawSequenceExtension = true;
                UpdateSequence();
                break;
            case 3: // quant matrix extension
                ReadMatrix(intraMatrix, chromaIntraMatrix);
                ReadMatrix(nonIntraMatrix, chromaNonIntraMatrix);
                if (bits.ReadBit())
                {
                    LoadMatrix(chromaIntraMatrix);
                }

                if (bits.ReadBit())
                {
                    LoadMatrix(chromaNonIntraMatrix);
                }

                break;
            case 8: // picture coding extension
                fCode[0, 0] = bits.Read(4);
                fCode[0, 1] = bits.Read(4);
                fCode[1, 0] = bits.Read(4);
                fCode[1, 1] = bits.Read(4);
                intraDcPrecision = bits.Read(2);
                pictureStructure = bits.Read(2);
                topFieldFirst = bits.ReadBit();
                framePredFrameDct = bits.ReadBit();
                concealmentVectors = bits.ReadBit();
                qScaleType = bits.ReadBit();
                intraVlcFormat = bits.ReadBit();
                alternateScan = bits.ReadBit();
                repeatFirstField = bits.ReadBit();
                bits.Skip(1); // chroma 420 type
                progressiveFrame = bits.ReadBit();
                PreparePicture();
                break;
        }

        void ReadMatrix(int[] luma, int[] chroma)
        {
            if (bits.ReadBit())
            {
                LoadMatrix(luma);
                Array.Copy(luma, chroma, 64);
            }
        }

        void LoadMatrix(int[] matrix)
        {
            for (var index = 0; index < 64; index++)
            {
                matrix[ZigZag[index]] = bits.Read(8);
            }
        }
    }

    private void UpdateSequence()
    {
        mbWidth = (horizontalSize + 15) / 16;
        mbHeight = progressiveSequence || !sawSequenceExtension ? (verticalSize + 15) / 16 : 2 * ((verticalSize + 31) / 32);
        var (numerator, denominator) = frameRateCode switch
        {
            1 => (24000, 1001),
            2 => (24, 1),
            3 => (25, 1),
            4 => (30000, 1001),
            5 => (30, 1),
            6 => (50, 1),
            7 => (60000, 1001),
            8 => (60, 1),
            _ => (25, 1),
        };
        numerator *= frameRateExtensionN + 1;
        denominator *= frameRateExtensionD + 1;
        if (mbWidth * 16 != codedWidth || mbHeight * 16 != codedHeight)
        {
            codedWidth = mbWidth * 16;
            codedHeight = mbHeight * 16;
            pool.Clear();
            referenceOld = referenceNew = heldReference = current = null;
        }

        sequence = new Mpeg2Sequence(horizontalSize, verticalSize, codedWidth, codedHeight, aspectCode, numerator, denominator, progressiveSequence && sawSequenceExtension);
    }

    private void StartPicture(long offset)
    {
        bits.Skip(10); // temporal reference
        codingType = bits.Read(3);
        bits.Skip(16); // vbv delay
        if (codingType is 2 or 3)
        {
            bits.Skip(1);
            fCode[0, 0] = fCode[0, 1] = bits.Read(3);
        }

        if (codingType == 3)
        {
            bits.Skip(1);
            fCode[1, 0] = fCode[1, 1] = bits.Read(3);
        }

        // The container's time of this picture: the time of the piece it starts in, used once.
        pictureTimestamp = null;
        for (var index = timestamps.Count - 1; index >= 0; index--)
        {
            if (timestamps[index].Offset <= offset)
            {
                pictureTimestamp = timestamps[index].Timestamp;
                timestamps.RemoveRange(0, index + 1);
                break;
            }
        }

        // MPEG-1 has no picture coding extension: these are its fixed values (and it is then refused below).
        pictureStructure = 3;
        framePredFrameDct = true;
        progressiveFrame = true;
        repeatFirstField = false;
        inPicture = true;
        pictureUsable = false;
        pictureDamaged = false;
    }

    /// <summary>After the picture coding extension: where this picture is decoded to.</summary>
    private void PreparePicture()
    {
        if (!inPicture || codedWidth == 0)
        {
            return;
        }

        if (!sawSequenceExtension || chromaFormat != 1)
        {
            throw new NotSupportedException("Only MPEG-2 video in 4:2:0 is decoded.");
        }

        // A P or B picture needs its references; the first pictures after a seek that do not have them are left out.
        if ((codingType == 2 && referenceNew is null && !secondField) || (codingType == 3 && (referenceOld is null || referenceNew is null)))
        {
            pictureUsable = false;
            if (pictureStructure != 3)
            {
                secondField = !secondField;
            }

            return;
        }

        if (pictureStructure == 3 || !secondField || current is null)
        {
            current = TakeFrame();
            current.Timestamp = pictureTimestamp;
            current.Type = codingType switch { 1 => 'I', 2 => 'P', _ => 'B' };
            current.TopFieldFirst = pictureStructure == 3 ? topFieldFirst : pictureStructure == 1;
            current.Progressive = progressiveFrame;
            current.RepeatFirstField = repeatFirstField;
            secondField = false;
        }

        pictureUsable = true;
    }

    private Mpeg2Frame TakeFrame()
    {
        foreach (var frame in pool)
        {
            if (!frame.Referenced && !frame.Pending && frame != current && frame != referenceOld && frame != referenceNew && frame != heldReference)
            {
                return frame;
            }
        }

        var created = new Mpeg2Frame(codedWidth, codedHeight);
        pool.Add(created);
        return created;
    }

    private void FinishPicture()
    {
        if (!inPicture)
        {
            return;
        }

        inPicture = false;
        if (!pictureUsable || current is null)
        {
            return;
        }

        if (pictureDamaged)
        {
            DamagedPictures++;
        }

        if (pictureStructure != 3 && !secondField)
        {
            // The first field: the frame is done after the second.
            secondField = true;
            return;
        }

        secondField = false;
        var frame = current;
        current = null;
        if (frame.Type == 'B')
        {
            Emit(frame);
            return;
        }

        if (heldReference is { } held)
        {
            Emit(held);
        }

        if (referenceOld is { } old)
        {
            old.Referenced = false;
        }

        referenceOld = referenceNew;
        referenceNew = frame;
        frame.Referenced = true;
        heldReference = frame;
    }

    private void Emit(Mpeg2Frame frame)
    {
        if (frame.Timestamp is null && lastOutputTimestamp is { } last && sequence is { } info)
        {
            frame.Timestamp = last + (10_000_000L * info.FrameRateDenominator / info.FrameRateNumerator);
        }

        lastOutputTimestamp = frame.Timestamp ?? lastOutputTimestamp;
        frame.Pending = true;
        output.Enqueue(frame);
    }

    // ---------------------------------------------------------------------------------------------------- slices

    private void DecodeSlice(int verticalPosition)
    {
        var frame = current!;
        var fieldPicture = pictureStructure != 3;
        var rows = fieldPicture ? mbHeight / 2 : mbHeight;
        var row = verticalPosition - 1;
        if (row >= rows)
        {
            return;
        }

        ReadQuantiser(bits.Read(5));
        if (bits.ReadBit())
        {
            bits.Skip(1 + 1 + 7); // intra slice flag, intra slice, reserved
            while (bits.ReadBit())
            {
                bits.Skip(8);
            }
        }

        ResetDc();
        Array.Clear(motionPredictor);
        previousType = 0;
        var address = (row * mbWidth) - 1;
        address += ReadAddressIncrement();
        var total = rows * mbWidth;
        while (true)
        {
            if (address >= total)
            {
                throw new InvalidDataException("Macroblock past the picture.");
            }

            DecodeMacroblock(frame, address);
            // The slice ends where 23 zero bits begin (the padding before the next start code; past the end of the data the
            // reader gives zeros too). The last macroblocks of a short slice may take less than 24 bits.
            if (bits.NextIsZeros23())
            {
                return;
            }

            var increment = ReadAddressIncrement();
            for (var skipped = 1; skipped < increment; skipped++)
            {
                SkipMacroblock(frame, address + skipped);
            }

            address += increment;
        }
    }

    private void ReadQuantiser(int code) => quantiserScale = qScaleType ? NonLinearQuantiserScale[code] : code * 2;

    private void ResetDc()
    {
        dcPredictor[0] = dcPredictor[1] = dcPredictor[2] = 1 << (intraDcPrecision + 7);
    }

    private int ReadAddressIncrement()
    {
        var increment = 0;
        while (true)
        {
            var code = bits.ReadVlc(AddressIncrement, 11);
            if (code == 34)
            {
                increment += 33;
            }
            else if (code != 35)
            {
                return increment + code;
            }
        }
    }

    private void SkipMacroblock(Mpeg2Frame frame, int address)
    {
        ResetDc();
        if (codingType == 2)
        {
            // P: a zero vector from the reference, field of the same parity in a field picture.
            Array.Clear(motionPredictor);
            Array.Clear(vectors);
            fieldSelect[0, 0] = pictureStructure == 2 ? 1 : 0;
            Predict(frame, address, Forward, pictureStructure == 3 ? 2 : 1);
        }
        else
        {
            // B: the directions of the macroblock before it with the motion vector predictors, as frame motion in a
            // frame picture and as field motion from the field of the same parity in a field picture (7.6.6).
            for (var s = 0; s < 2; s++)
            {
                vectors[0, s, 0] = motionPredictor[0, s, 0];
                vectors[0, s, 1] = motionPredictor[0, s, 1];
                fieldSelect[0, s] = pictureStructure == 2 ? 1 : 0;
            }

            Predict(frame, address, previousType, pictureStructure == 3 ? 2 : 1);
        }

        Store(frame, address, intra: false);
    }

    private void DecodeMacroblock(Mpeg2Frame frame, int address)
    {
        var type = bits.ReadVlc(codingType switch { 1 => MacroblockTypeI, 2 => MacroblockTypeP, _ => MacroblockTypeB }, codingType == 1 ? 2 : 6);
        var intra = (type & Intra) != 0;
        var motionType = pictureStructure == 3 ? 2 : 1; // frame or field motion
        if ((type & (Forward | Backward)) != 0)
        {
            if (pictureStructure == 3)
            {
                motionType = framePredFrameDct ? 2 : bits.Read(2);
            }
            else
            {
                motionType = bits.Read(2);
            }
        }

        var fieldDct = pictureStructure == 3 && !framePredFrameDct && (intra || (type & Pattern) != 0) && bits.ReadBit();
        if ((type & Quant) != 0)
        {
            ReadQuantiser(bits.Read(5));
        }

        if (motionType == 3)
        {
            throw new NotSupportedException("Dual-prime motion is not decoded.");
        }

        if (intra)
        {
            if (concealmentVectors)
            {
                ReadVectors(0, pictureStructure == 3 ? 2 : 1);
                bits.Skip(1);
            }
            else
            {
                Array.Clear(motionPredictor);
            }

            Array.Clear(predictionY);
            Array.Clear(predictionCb);
            Array.Clear(predictionCr);
        }
        else
        {
            ResetDc();
            if ((type & Forward) != 0)
            {
                ReadVectors(0, motionType);
            }

            if ((type & Backward) != 0)
            {
                ReadVectors(1, motionType);
            }

            if (codingType == 2 && (type & Forward) == 0)
            {
                // P without a vector: zero vector, frame motion (field of the same parity in a field picture).
                Array.Clear(motionPredictor);
                Array.Clear(vectors);
                fieldSelect[0, 0] = pictureStructure == 2 ? 1 : 0;
                type |= Forward;
                motionType = pictureStructure == 3 ? 2 : 1;
            }

            Predict(frame, address, type, motionType);
            previousType = type & (Forward | Backward);
        }

        var pattern = intra ? 0x3F : (type & Pattern) != 0 ? bits.ReadVlc(CodedBlockPattern, 9) : 0;
        for (var index = 0; index < 6; index++)
        {
            if ((pattern & (1 << (5 - index))) == 0)
            {
                continue;
            }

            DecodeBlock(index, intra);
            AddBlock(index, fieldDct);
        }

        Store(frame, address, intra);
    }

    // ---------------------------------------------------------------------------------------------------- vectors

    private void ReadVectors(int s, int motionType)
    {
        var fieldFormat = pictureStructure != 3 || motionType == 1;
        var count = pictureStructure == 3 ? (motionType == 1 ? 2 : 1) : (motionType == 2 ? 2 : 1);
        if (count == 1)
        {
            if (fieldFormat)
            {
                fieldSelect[0, s] = bits.Read(1);
            }

            ReadVector(0, s, fieldFormat && pictureStructure == 3);
            motionPredictor[1, s, 0] = motionPredictor[0, s, 0];
            motionPredictor[1, s, 1] = motionPredictor[0, s, 1];
        }
        else
        {
            fieldSelect[0, s] = bits.Read(1);
            ReadVector(0, s, pictureStructure == 3);
            fieldSelect[1, s] = bits.Read(1);
            ReadVector(1, s, pictureStructure == 3);
        }
    }

    private void ReadVector(int r, int s, bool fieldVectorInFrame)
    {
        for (var t = 0; t < 2; t++)
        {
            var code = bits.ReadVlc(MotionCode, 11);
            var rSize = fCode[s, t] - 1;
            if (rSize is < 0 or > 8)
            {
                throw new InvalidDataException("Bad f_code.");
            }

            var residual = rSize > 0 && code != 0 ? bits.Read(rSize) : 0;
            var f = 1 << rSize;
            var delta = f == 1 || code == 0 ? code : (((Math.Abs(code) - 1) * f) + residual + 1) * Math.Sign(code);
            var halve = fieldVectorInFrame && t == 1;
            var prediction = halve ? motionPredictor[r, s, t] >> 1 : motionPredictor[r, s, t];
            var vector = prediction + delta;
            var low = -16 * f;
            var high = (16 * f) - 1;
            if (vector < low)
            {
                vector += 32 * f;
            }
            else if (vector > high)
            {
                vector -= 32 * f;
            }

            vectors[r, s, t] = vector;
            motionPredictor[r, s, t] = halve ? vector * 2 : vector;
        }
    }

    // ---------------------------------------------------------------------------------------------------- prediction

    /// <summary>The macroblock's prediction into predictionY/Cb/Cr (16 x 16 and 8 x 8, rows in frame order).</summary>
    private void Predict(Mpeg2Frame frame, int address, int type, int motionType)
    {
        var mbX = address % mbWidth * 16;
        var mbY = address / mbWidth * 16;
        var first = true;
        foreach (var s in new[] { 0, 1 })
        {
            if ((type & (s == 0 ? Forward : Backward)) == 0)
            {
                continue;
            }

            if (pictureStructure == 3)
            {
                var reference = s == 0 ? (codingType == 3 ? referenceOld : referenceNew) : referenceNew;
                if (reference is null)
                {
                    continue;
                }

                if (motionType == 2)
                {
                    // Frame prediction: one 16 x 16 block.
                    PredictBlock(reference, false, 0, mbX, mbY, vectors[0, s, 0], vectors[0, s, 1], 0, 16, 16, !first);
                }
                else
                {
                    // Field prediction in a frame picture: each field of the macroblock from a field of the reference.
                    for (var field = 0; field < 2; field++)
                    {
                        PredictBlock(reference, true, fieldSelect[field, s], mbX, mbY / 2, vectors[field, s, 0], vectors[field, s, 1], field, 16, 8, !first);
                    }
                }
            }
            else
            {
                var parity = pictureStructure - 1;
                var halves = motionType == 2 ? 2 : 1;
                for (var half = 0; half < halves; half++)
                {
                    var select = fieldSelect[half, s];
                    Mpeg2Frame? reference = s == 1 ? referenceNew
                        : codingType == 3 ? referenceOld
                        : secondField && select != parity ? frame
                        : referenceNew;
                    if (reference is null)
                    {
                        continue;
                    }

                    var r = halves == 2 ? half : 0;
                    PredictBlock(reference, true, select, mbX, mbY + (half * 8), vectors[r, s, 0], vectors[r, s, 1], -1 - half, 16, halves == 2 ? 8 : 16, !first);
                }
            }

            first = false;
        }
    }

    /// <summary>
    /// One prediction from <paramref name="reference"/> (a field of it when <paramref name="fromField"/>) into the
    /// macroblock's buffers. <paramref name="lines"/> 0 and 1: the frame macroblock's field rows (frame picture, field
    /// motion); -1, -2: the upper and lower half of a field macroblock; 0 otherwise.
    /// </summary>
    private void PredictBlock(Mpeg2Frame reference, bool fromField, int field, int x, int y, int mvx, int mvy, int lines, int width, int height, bool average)
    {
        var stride = reference.Stride;
        var planeHeight = fromField ? reference.Height / 2 : reference.Height;
        var sourceOffset = fromField ? field * stride : 0;
        var sourceStride = fromField ? stride * 2 : stride;
        var (targetOffset, targetStride) = lines switch
        {
            0 or 1 when height == 8 && fromField && pictureStructure == 3 => (lines * 16, 32),
            -2 => (8 * 16, 16),
            _ => (0, 16),
        };

        Motion(reference.Y, sourceOffset, sourceStride, stride, planeHeight, x, y, mvx, mvy, average ? scratchY : predictionY, targetOffset, targetStride, width, height);
        var chromaX = mvx / 2;
        var chromaY = mvy / 2;
        var chromaStride = stride / 2;
        var chromaOffset = fromField ? field * chromaStride : 0;
        var chromaSourceStride = fromField ? chromaStride * 2 : chromaStride;
        var (chromaTargetOffset, chromaTargetStride) = lines switch
        {
            0 or 1 when height == 8 && fromField && pictureStructure == 3 => (lines * 8, 16),
            -2 => (4 * 8, 8),
            _ => (0, 8),
        };
        Motion(reference.Cb, chromaOffset, chromaSourceStride, chromaStride, planeHeight / 2, x / 2, y / 2, chromaX, chromaY, average ? scratchCb : predictionCb, chromaTargetOffset, chromaTargetStride, width / 2, height / 2);
        Motion(reference.Cr, chromaOffset, chromaSourceStride, chromaStride, planeHeight / 2, x / 2, y / 2, chromaX, chromaY, average ? scratchCr : predictionCr, chromaTargetOffset, chromaTargetStride, width / 2, height / 2);
        if (average)
        {
            Average(predictionY, scratchY, targetOffset, targetStride, width, height);
            Average(predictionCb, scratchCb, chromaTargetOffset, chromaTargetStride, width / 2, height / 2);
            Average(predictionCr, scratchCr, chromaTargetOffset, chromaTargetStride, width / 2, height / 2);
        }
    }

    private static void Average(byte[] into, byte[] other, int offset, int stride, int width, int height)
    {
        for (var row = 0; row < height; row++)
        {
            var line = offset + (row * stride);
            for (var column = 0; column < width; column++)
            {
                into[line + column] = (byte)((into[line + column] + other[line + column] + 1) >> 1);
            }
        }
    }

    /// <summary>Half-pel motion compensation of a <paramref name="width"/> x <paramref name="height"/> block.</summary>
    private static void Motion(
        byte[] source, int sourceOffset, int sourceStride, int planeWidth, int planeHeight,
        int x, int y, int mvx, int mvy,
        byte[] target, int targetOffset, int targetStride, int width, int height)
    {
        var left = x + (mvx >> 1);
        var top = y + (mvy >> 1);
        var halfX = mvx & 1;
        var halfY = mvy & 1;
        var inside = left >= 0 && top >= 0 && left + width + halfX <= planeWidth && top + height + halfY <= planeHeight;
        for (var row = 0; row < height; row++)
        {
            var targetLine = targetOffset + (row * targetStride);
            for (var column = 0; column < width; column++)
            {
                int value;
                if (inside)
                {
                    var at = sourceOffset + ((top + row) * sourceStride) + left + column;
                    value = (halfX, halfY) switch
                    {
                        (0, 0) => source[at],
                        (1, 0) => (source[at] + source[at + 1] + 1) >> 1,
                        (0, 1) => (source[at] + source[at + sourceStride] + 1) >> 1,
                        _ => (source[at] + source[at + 1] + source[at + sourceStride] + source[at + sourceStride + 1] + 2) >> 2,
                    };
                }
                else
                {
                    int Sample(int sx, int sy) => source[sourceOffset + (Math.Clamp(sy, 0, planeHeight - 1) * sourceStride) + Math.Clamp(sx, 0, planeWidth - 1)];
                    var sx0 = left + column;
                    var sy0 = top + row;
                    value = (halfX, halfY) switch
                    {
                        (0, 0) => Sample(sx0, sy0),
                        (1, 0) => (Sample(sx0, sy0) + Sample(sx0 + 1, sy0) + 1) >> 1,
                        (0, 1) => (Sample(sx0, sy0) + Sample(sx0, sy0 + 1) + 1) >> 1,
                        _ => (Sample(sx0, sy0) + Sample(sx0 + 1, sy0) + Sample(sx0, sy0 + 1) + Sample(sx0 + 1, sy0 + 1) + 2) >> 2,
                    };
                }

                target[targetLine + column] = (byte)value;
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------- blocks

    private void DecodeBlock(int index, bool intra)
    {
        Array.Clear(block);
        var chroma = index >= 4;
        var matrix = intra ? (chroma ? chromaIntraMatrix : intraMatrix) : (chroma ? chromaNonIntraMatrix : nonIntraMatrix);
        var scan = alternateScan ? AlternateScan : ZigZag;
        var position = 0;
        var sum = 0;
        if (intra)
        {
            var component = index < 4 ? 0 : index - 3;
            var size = bits.ReadVlc(component == 0 ? DcSizeLuminance : DcSizeChrominance, component == 0 ? 9 : 10);
            var difference = 0;
            if (size > 0)
            {
                var value = bits.Read(size);
                difference = value < 1 << (size - 1) ? value - (1 << size) + 1 : value;
            }

            dcPredictor[component] += difference;
            var dc = dcPredictor[component] << (3 - intraDcPrecision);
            block[0] = (short)dc;
            sum = dc;
            position = 0;
        }
        else
        {
            position = -1;
        }

        var table = intra && intraVlcFormat ? CoefficientsOne : CoefficientsZero;
        var firstOfNonIntra = !intra;
        while (true)
        {
            int run;
            int level;
            if (firstOfNonIntra && bits.Peek(1) == 1)
            {
                bits.Skip(1);
                run = 0;
                level = bits.ReadBit() ? -1 : 1;
            }
            else
            {
                var code = table[bits.Peek(16)];
                if (code.Length == 0)
                {
                    throw new InvalidDataException("Invalid DCT coefficient code.");
                }

                bits.Skip(code.Length);
                if (code.Run == EndOfBlock)
                {
                    break;
                }

                if (code.Run == Escape)
                {
                    run = bits.Read(6);
                    level = bits.Read(12);
                    if (level >= 2048)
                    {
                        level -= 4096;
                    }

                    if (level is 0 or -2048)
                    {
                        throw new InvalidDataException("Invalid escaped level.");
                    }
                }
                else
                {
                    run = code.Run;
                    level = bits.ReadBit() ? -code.Level : code.Level;
                }
            }

            firstOfNonIntra = false;
            position += run + 1;
            if (position > 63)
            {
                throw new InvalidDataException("Coefficient past the block.");
            }

            var at = scan[position];
            var value = intra
                ? level * matrix[at] * quantiserScale / 16
                : ((2 * level) + Math.Sign(level)) * matrix[at] * quantiserScale / 32;
            value = Math.Clamp(value, -2048, 2047);
            block[at] = (short)value;
            sum += value;
        }

        // Mismatch control.
        if ((sum & 1) == 0)
        {
            block[63] = (short)((block[63] & 1) != 0 ? block[63] - 1 : block[63] + 1);
        }

        Mpeg2Idct.Transform(block);
    }

    /// <summary>Adds the block's samples to the macroblock's prediction (rows of a field when <paramref name="fieldDct"/>).</summary>
    private void AddBlock(int index, bool fieldDct)
    {
        if (index < 4)
        {
            var column = (index & 1) * 8;
            int rowStart;
            int rowStep;
            if (fieldDct)
            {
                rowStart = index >> 1;
                rowStep = 2;
            }
            else
            {
                rowStart = (index >> 1) * 8;
                rowStep = 1;
            }

            for (var row = 0; row < 8; row++)
            {
                var line = ((rowStart + (row * rowStep)) * 16) + column;
                for (var x = 0; x < 8; x++)
                {
                    predictionY[line + x] = Clip(predictionY[line + x] + block[(row * 8) + x]);
                }
            }

            return;
        }

        var plane = index == 4 ? predictionCb : predictionCr;
        for (var i = 0; i < 64; i++)
        {
            plane[i] = Clip(plane[i] + block[i]);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte Clip(int value) => (byte)Math.Clamp(value, 0, 255);

    /// <summary>The macroblock's samples into the frame (into its field's rows for a field picture).</summary>
    private void Store(Mpeg2Frame frame, int address, bool intra)
    {
        var mbX = address % mbWidth * 16;
        var mbY = address / mbWidth * 16;
        var stride = frame.Stride;
        var field = pictureStructure != 3;
        var offset = field ? (pictureStructure - 1) * stride : 0;
        var lineStride = field ? stride * 2 : stride;
        for (var row = 0; row < 16; row++)
        {
            predictionY.AsSpan(row * 16, 16).CopyTo(frame.Y.AsSpan(offset + ((mbY + row) * lineStride) + mbX));
        }

        var chromaStride = stride / 2;
        var chromaOffset = field ? (pictureStructure - 1) * chromaStride : 0;
        var chromaLineStride = field ? chromaStride * 2 : chromaStride;
        for (var row = 0; row < 8; row++)
        {
            predictionCb.AsSpan(row * 8, 8).CopyTo(frame.Cb.AsSpan(chromaOffset + (((mbY / 2) + row) * chromaLineStride) + (mbX / 2)));
            predictionCr.AsSpan(row * 8, 8).CopyTo(frame.Cr.AsSpan(chromaOffset + (((mbY / 2) + row) * chromaLineStride) + (mbX / 2)));
        }
    }
}
