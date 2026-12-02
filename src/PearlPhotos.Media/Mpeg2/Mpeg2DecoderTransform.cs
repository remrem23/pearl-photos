using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using static PearlPhotos.Media.Mpeg2.MediaFoundation;

namespace PearlPhotos.Media.Mpeg2;

/// <summary>
/// T100 (D28): <see cref="Mpeg2VideoDecoder"/> as a Media Foundation decoder (a synchronous MFT: MPEG-2 video in, NV12
/// out). Registered for this process only (<see cref="Mpeg2DecoderRegistration"/>), so Windows' own pipeline (the MPEG
/// program stream source, the Source Reader of thumbnails, the Media Engine of the viewer) uses it for DVD and MPG video
/// on a Windows without the MPEG-2 Video Extension. Nothing is written to the registry.
/// </summary>
[SupportedOSPlatform("windows")]
[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
internal sealed class Mpeg2DecoderTransform : IMFTransform
{
    private const int TestOnly = 1;
    private const int InputAcceptData = 1;
    private const int OutputSampleReady = 1;
    private const int OutputFormatChange = 0x100;
    private const int OutputWholeSamples = 1;
    private const int OutputSingleSamplePerBuffer = 2;
    private const int OutputFixedSampleSize = 4;
    private const int OutputProvidesSamples = 0x100;
    private const int MessageFlush = 0;
    private const int MessageDrain = 1;
    private const int MessageSetD3DManager = 2;

    private readonly object gate = new();
    private readonly Mpeg2VideoDecoder decoder = new();
    private IMFMediaType? inputType;
    private IMFMediaType? outputType;
    private Mpeg2Sequence? outputSequence;
    private byte[] input = new byte[64 * 1024];
    private byte[] copy = [];
    private bool discontinuity = true;
    private long nextTime;

    /// <summary>Frames this process's transforms gave out (a check that Pearl's decoder, not another, is playing).</summary>
    public static long FramesDecoded;

    public int GetStreamLimits(out int inputMinimum, out int inputMaximum, out int outputMinimum, out int outputMaximum)
    {
        inputMinimum = inputMaximum = outputMinimum = outputMaximum = 1;
        return 0;
    }

    public int GetStreamCount(out int inputStreams, out int outputStreams)
    {
        inputStreams = outputStreams = 1;
        return 0;
    }

    public int GetStreamIDs(int inputSize, IntPtr inputIds, int outputSize, IntPtr outputIds) => ENotImplemented;

    public int GetInputStreamInfo(int streamId, out MftInputStreamInfo info)
    {
        info = default;
        return streamId == 0 ? 0 : InvalidStreamNumber;
    }

    public int GetOutputStreamInfo(int streamId, out MftOutputStreamInfo info)
    {
        info = default;
        if (streamId != 0)
        {
            return InvalidStreamNumber;
        }

        lock (gate)
        {
            info.Flags = OutputWholeSamples | OutputSingleSamplePerBuffer | OutputFixedSampleSize | OutputProvidesSamples;
            info.Size = outputSequence is { } sequence ? FrameBytes(sequence) : 0;
            info.Alignment = 0;
        }

        return 0;
    }

    public int GetAttributes(out IMFAttributes? attributes)
    {
        attributes = null;
        return ENotImplemented;
    }

    public int GetInputStreamAttributes(int streamId, out IMFAttributes? attributes)
    {
        attributes = null;
        return ENotImplemented;
    }

    public int GetOutputStreamAttributes(int streamId, out IMFAttributes? attributes)
    {
        attributes = null;
        return ENotImplemented;
    }

    public int DeleteInputStream(int streamId) => ENotImplemented;

    public int AddInputStreams(int count, IntPtr ids) => ENotImplemented;

    public int GetInputAvailableType(int streamId, int index, out IMFMediaType? type)
    {
        type = null;
        if (streamId != 0)
        {
            return InvalidStreamNumber;
        }

        if (index != 0)
        {
            return NoMoreTypes;
        }

        var hr = MFCreateMediaType(out var created);
        if (hr < 0)
        {
            return hr;
        }

        created.SetGUID(MajorType, MediaTypeVideo);
        created.SetGUID(Subtype, VideoFormatMpeg2);
        type = created;
        return 0;
    }

    public int GetOutputAvailableType(int streamId, int index, out IMFMediaType? type)
    {
        type = null;
        if (streamId != 0)
        {
            return InvalidStreamNumber;
        }

        lock (gate)
        {
            if (inputType is null)
            {
                return TypeNotSet;
            }

            if (index != 0)
            {
                return NoMoreTypes;
            }

            var sequence = decoder.Sequence ?? outputSequence ?? SequenceOf(inputType);
            if (sequence is null)
            {
                return TypeNotSet;
            }

            try
            {
                type = CreateOutputType(sequence);
                return 0;
            }
            catch (COMException ex)
            {
                return ex.HResult;
            }
        }
    }

    public int SetInputType(int streamId, IMFMediaType? type, int flags)
    {
        if (streamId != 0)
        {
            return InvalidStreamNumber;
        }

        lock (gate)
        {
            if (type is null)
            {
                if ((flags & TestOnly) == 0)
                {
                    inputType = null;
                    outputType = null;
                }

                return 0;
            }

            if (type.GetGUID(MajorType, out var major) < 0 || major != MediaTypeVideo
                || type.GetGUID(Subtype, out var subtype) < 0 || subtype != VideoFormatMpeg2)
            {
                return InvalidMediaType;
            }

            var header = SequenceHeaderOf(type);
            if (header is not null && !IsSupportedSequence(header))
            {
                // 4:2:2 profile (studio cameras) or MPEG-1 inside: left to another decoder.
                return InvalidMediaType;
            }

            if ((flags & TestOnly) != 0)
            {
                return 0;
            }

            inputType = type;
            outputType = null;
            decoder.Flush();
            if (header is not null)
            {
                decoder.Push(header);
            }

            outputSequence = decoder.Sequence ?? SequenceOf(type);
            discontinuity = true;
            return 0;
        }
    }

    public int SetOutputType(int streamId, IMFMediaType? type, int flags)
    {
        if (streamId != 0)
        {
            return InvalidStreamNumber;
        }

        lock (gate)
        {
            if (type is null)
            {
                if ((flags & TestOnly) == 0)
                {
                    outputType = null;
                }

                return 0;
            }

            if (inputType is null)
            {
                return TypeNotSet;
            }

            if (type.GetGUID(Subtype, out var subtype) < 0 || subtype != VideoFormatNv12)
            {
                return InvalidMediaType;
            }

            var sequence = decoder.Sequence ?? outputSequence ?? SequenceOf(inputType);
            if (sequence is null || type.GetUINT64(FrameSize, out var size) < 0 || size != PackSize(sequence))
            {
                return InvalidMediaType;
            }

            if ((flags & TestOnly) == 0)
            {
                outputType = type;
                outputSequence = sequence;
            }

            return 0;
        }
    }

    public int GetInputCurrentType(int streamId, out IMFMediaType? type)
    {
        lock (gate)
        {
            type = inputType;
            return streamId != 0 ? InvalidStreamNumber : type is null ? TypeNotSet : 0;
        }
    }

    public int GetOutputCurrentType(int streamId, out IMFMediaType? type)
    {
        lock (gate)
        {
            type = outputType;
            return streamId != 0 ? InvalidStreamNumber : type is null ? TypeNotSet : 0;
        }
    }

    public int GetInputStatus(int streamId, out int flags)
    {
        lock (gate)
        {
            flags = decoder.HasFrame ? 0 : InputAcceptData;
            return streamId != 0 ? InvalidStreamNumber : 0;
        }
    }

    public int GetOutputStatus(out int flags)
    {
        lock (gate)
        {
            flags = decoder.HasFrame ? OutputSampleReady : 0;
            return 0;
        }
    }

    public int SetOutputBounds(long lower, long upper) => ENotImplemented;

    public int ProcessEvent(int streamId, IntPtr mediaEvent) => ENotImplemented;

    public int ProcessMessage(int message, IntPtr parameter)
    {
        lock (gate)
        {
            switch (message)
            {
                case MessageFlush:
                    decoder.Flush();
                    discontinuity = true;
                    return 0;
                case MessageDrain:
                    decoder.Drain();
                    return 0;
                case MessageSetD3DManager:
                    // Frames are made in memory; the pipeline copies them to the video card.
                    return parameter == IntPtr.Zero ? 0 : ENotImplemented;
                default:
                    return 0;
            }
        }
    }

    public int ProcessInput(int streamId, IMFSample? sample, int flags)
    {
        if (streamId != 0)
        {
            return InvalidStreamNumber;
        }

        if (sample is null)
        {
            return unchecked((int)0x80004003);
        }

        try
        {
            lock (gate)
            {
                if (inputType is null)
                {
                    return TypeNotSet;
                }

                if (decoder.HasFrame)
                {
                    return NotAccepting;
                }

                long? time = sample.GetSampleTime(out var sampleTime) >= 0 ? sampleTime : null;
                Check(sample.ConvertToContiguousBuffer(out var buffer));
                try
                {
                    Check(buffer.Lock(out var data, out _, out var length));
                    try
                    {
                        if (input.Length < length)
                        {
                            input = new byte[Math.Max(length, input.Length * 2)];
                        }

                        Marshal.Copy(data, input, 0, length);
                    }
                    finally
                    {
                        buffer.Unlock();
                    }

                    decoder.Push(input.AsSpan(0, length), time);
                }
                finally
                {
                    Marshal.ReleaseComObject(buffer);
                }

                return 0;
            }
        }
        catch (COMException ex)
        {
            return ex.HResult;
        }
        finally
        {
            Marshal.ReleaseComObject(sample);
        }
    }

    public int ProcessOutput(int flags, int count, IntPtr buffers, out int status)
    {
        status = 0;
        if (count != 1 || buffers == IntPtr.Zero)
        {
            return unchecked((int)0x80070057);
        }

        lock (gate)
        {
            var slot = Marshal.PtrToStructure<MftOutputDataBuffer>(buffers);
            slot.Status = 0;
            slot.Sample = IntPtr.Zero;
            if (outputType is null)
            {
                return TypeNotSet;
            }

            if (decoder.Sequence is { } sequence && PackSize(sequence) != PackSize(outputSequence!))
            {
                // A new picture size: the pipeline asks for the output type again.
                outputSequence = sequence;
                outputType = null;
                slot.Status = OutputFormatChange;
                Marshal.StructureToPtr(slot, buffers, false);
                return StreamChange;
            }

            if (!decoder.TryGetFrame(out var frame))
            {
                return NeedMoreInput;
            }

            try
            {
                slot.Sample = CreateSample(frame, outputSequence!);
            }
            catch (COMException ex)
            {
                return ex.HResult;
            }

            Marshal.StructureToPtr(slot, buffers, false);
            Interlocked.Increment(ref FramesDecoded);
            return 0;
        }
    }

    private IntPtr CreateSample(Mpeg2Frame frame, Mpeg2Sequence sequence)
    {
        var (width, height) = OutputSize(sequence);
        var bytes = FrameBytes(sequence);
        var period = 10_000_000L * sequence.FrameRateDenominator / Math.Max(1, sequence.FrameRateNumerator);
        Check(MFCreateMemoryBuffer(bytes, out var buffer));
        Check(MFCreateSample(out var sample));
        try
        {
            Check(buffer.Lock(out var data, out _, out _));
            try
            {
                if (copy.Length < bytes)
                {
                    copy = new byte[bytes];
                }

                frame.CopyToNv12(copy, width, width, height);
                Marshal.Copy(copy, 0, data, bytes);
            }
            finally
            {
                buffer.Unlock();
            }

            Check(buffer.SetCurrentLength(bytes));
            Check(sample.AddBuffer(buffer));
            var time = frame.Timestamp ?? nextTime;
            var duration = frame.RepeatFirstField ? period * 3 / 2 : period;
            nextTime = time + duration;
            Check(sample.SetSampleTime(time));
            Check(sample.SetSampleDuration(duration));
            sample.SetUINT32(SampleCleanPoint, 1);
            sample.SetUINT32(SampleInterlaced, frame.Progressive ? 0u : 1u);
            sample.SetUINT32(SampleBottomFieldFirst, frame.TopFieldFirst ? 0u : 1u);
            sample.SetUINT32(SampleRepeatFirstField, frame.RepeatFirstField ? 1u : 0u);
            if (discontinuity)
            {
                sample.SetUINT32(SampleDiscontinuity, 1);
                discontinuity = false;
            }

            return Marshal.GetComInterfaceForObject(sample, typeof(IMFSample));
        }
        finally
        {
            Marshal.ReleaseComObject(sample);
            Marshal.ReleaseComObject(buffer);
        }
    }

    private static IMFMediaType CreateOutputType(Mpeg2Sequence sequence)
    {
        var (width, height) = OutputSize(sequence);
        var aspect = sequence.PixelAspect;
        Check(MFCreateMediaType(out var type));
        Check(type.SetGUID(MajorType, MediaTypeVideo));
        Check(type.SetGUID(Subtype, VideoFormatNv12));
        Check(type.SetUINT64(FrameSize, PackSize(sequence)));
        Check(type.SetUINT64(FrameRate, ((ulong)(uint)sequence.FrameRateNumerator << 32) | (uint)sequence.FrameRateDenominator));
        Check(type.SetUINT64(PixelAspectRatio, ((ulong)(uint)aspect.Width << 32) | (uint)aspect.Height));
        // 2 progressive; 7 mixed: each sample says whether it holds two fields.
        Check(type.SetUINT32(InterlaceMode, sequence.Progressive ? 2u : 7u));
        Check(type.SetUINT32(DefaultStride, (uint)width));
        Check(type.SetUINT32(AllSamplesIndependent, 1));
        Check(type.SetUINT32(FixedSizeSamples, 1));
        Check(type.SetUINT32(SampleSize, (uint)FrameBytes(sequence)));
        // Standard definition video: BT.601, 16..235.
        Check(type.SetUINT32(YuvMatrix, height > 576 ? 1u : 2u));
        Check(type.SetUINT32(NominalRange, 2));
        return type;
    }

    private static (int Width, int Height) OutputSize(Mpeg2Sequence sequence)
        => ((sequence.Width + 1) & ~1, (sequence.Height + 1) & ~1);

    private static ulong PackSize(Mpeg2Sequence sequence)
    {
        var (width, height) = OutputSize(sequence);
        return ((ulong)(uint)width << 32) | (uint)height;
    }

    private static int FrameBytes(Mpeg2Sequence sequence)
    {
        var (width, height) = OutputSize(sequence);
        return width * height * 3 / 2;
    }

    private static byte[]? SequenceHeaderOf(IMFMediaType type)
    {
        if (type.GetBlobSize(MpegSequenceHeader, out var size) < 0 || size < 12)
        {
            return null;
        }

        var header = new byte[size];
        return type.GetBlob(MpegSequenceHeader, header, size, out _) >= 0 ? header : null;
    }

    /// <summary>The sequence a header blob describes is one this decoder takes: MPEG-2 4:2:0 (an MPEG-1 header has no extension).</summary>
    private static bool IsSupportedSequence(byte[] header)
    {
        var probe = new Mpeg2VideoDecoder();
        probe.Push(header);
        probe.Push([0, 0, 1, 0xB7]); // sequence end: the header is read
        return probe.SequenceSupported != false;
    }

    /// <summary>The picture size from the container's type, before the decoder has read a sequence header.</summary>
    private static Mpeg2Sequence? SequenceOf(IMFMediaType type)
    {
        if (type.GetUINT64(FrameSize, out var size) < 0)
        {
            return null;
        }

        var width = (int)(size >> 32);
        var height = (int)(size & 0xFFFFFFFF);
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        var (numerator, denominator) = type.GetUINT64(FrameRate, out var rate) >= 0 && (rate >> 32) > 0 && (uint)rate > 0
            ? ((int)(rate >> 32), (int)(uint)rate)
            : (25, 1);
        var aspectCode = 1;
        if (type.GetUINT64(PixelAspectRatio, out var pixel) >= 0 && (pixel >> 32) > 0 && (uint)pixel > 0)
        {
            var display = width * (double)(pixel >> 32) / ((uint)pixel * height);
            aspectCode = Math.Abs(display - (4.0 / 3)) < 0.05 ? 2 : Math.Abs(display - (16.0 / 9)) < 0.05 ? 3 : 1;
        }

        var interlaced = type.GetUINT32(InterlaceMode, out var mode) >= 0 && mode != 2;
        return new Mpeg2Sequence(width, height, (width + 15) & ~15, (height + 15) & ~15, aspectCode, numerator, denominator, !interlaced);
    }
}

/// <summary>Registers <see cref="Mpeg2DecoderTransform"/> with Media Foundation for this process (once).</summary>
[SupportedOSPlatform("windows")]
public static class Mpeg2DecoderRegistration
{
    private static readonly Lazy<bool> Registered = new(Register);

    /// <summary>True when Pearl's MPEG-2 decoder is available to Media Foundation in this process.</summary>
    public static bool EnsureRegistered() => !Skip && Registered.Value;

    /// <summary>Measurements only: Windows' own decoders are used (Pearl's is never registered in this process).</summary>
    internal static bool Skip;

    /// <summary>Frames Pearl's MPEG-2 decoder has given out in this process.</summary>
    public static long FramesDecoded => Interlocked.Read(ref Mpeg2DecoderTransform.FramesDecoded);

    private static bool Register()
    {
        try
        {
            if (MFStartup(MediaFoundation.Version, MediaFoundation.StartupLite) < 0)
            {
                return false;
            }

            MftRegisterTypeInfo[] inputs = [new() { Major = MediaTypeVideo, Subtype = VideoFormatMpeg2 }];
            MftRegisterTypeInfo[] outputs = [new() { Major = MediaTypeVideo, Subtype = VideoFormatNv12 }];
            // MFT_ENUM_FLAG_SYNCMFT
            return MFTRegisterLocal(new Factory(), VideoDecoderCategory, "Pearl Photos MPEG-2 video decoder", 1, 1, inputs, 1, outputs) >= 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or COMException)
        {
            return false;
        }
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class Factory : IClassFactory
    {
        public int CreateInstance(IntPtr outer, ref Guid iid, out IntPtr instance)
        {
            instance = IntPtr.Zero;
            if (outer != IntPtr.Zero)
            {
                return MediaFoundation.ENoAggregation;
            }

            var unknown = Marshal.GetIUnknownForObject(new Mpeg2DecoderTransform());
            try
            {
                return Marshal.QueryInterface(unknown, in iid, out instance);
            }
            finally
            {
                Marshal.Release(unknown);
            }
        }

        public int LockServer(bool locked) => 0;
    }
}
