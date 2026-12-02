using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PearlPhotos.Media;

public static class DefaultVideoFrameSource
{
    public static IVideoFrameSource? Create()
        => OperatingSystem.IsWindows() ? new MediaFoundationVideoFrameSource() : null;
}

/// <summary>
/// Video thumbnails through Windows Media Foundation's Source Reader. Uses the codecs already installed
/// in Windows (H.264 and, with the HEVC extension, iPhone HEVC video), and Pearl's own MPEG-2 decoder (T100).
/// Tries frames at 10%, 25% and 50% of the duration and keeps the first one that is not almost black.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MediaFoundationVideoFrameSource : IVideoFrameSource
{
    private const int MfVersion = 0x00020070;
    private const int MfStartupLite = 1;
    private const int FirstVideoStream = unchecked((int)0xFFFFFFFC);
    private const int MediaSource = unchecked((int)0xFFFFFFFF);
    private const int ReaderFlagEndOfStream = 0x2;
    private const int MaxSamplesPerSeek = 600;

    /// <summary>40 ms in Media Foundation time units (100 ns).</summary>
    private const long SeekTolerance = 400_000;
    private const double DarkFrameLuma = 18.0;

    private static readonly Guid MfMtMajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid MfMtSubtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid MfMtFrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid MfMtDefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    private static readonly Guid MfMtVideoRotation = new("c380465d-2271-428c-9b83-ecea3b4a85c1");
    private static readonly Guid MfMediaTypeVideo = new("73646976-0000-0010-8000-00aa00389b71");
    private static readonly Guid MfVideoFormatRgb32 = new("00000016-0000-0010-8000-00aa00389b71");
    private static readonly Guid MfPdDuration = new("6c990d33-bb8e-477a-8598-0d5d96fcd88a");
    private static readonly Guid MfByteStreamContentType = new("fc358289-3cb6-460c-a424-b6681260375a");
    private static readonly Guid MfByteStreamOriginName = new("fc358288-3cb6-460c-a424-b6681260375a");
    private static readonly Guid MfSourceReaderEnableVideoProcessing = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
    private static readonly Guid MfVideoFormatYuy2 = new("32595559-0000-0010-8000-00aa00389b71");
    private static readonly Guid MfVideoFormatY210 = new("30313259-0000-0010-8000-00aa00389b71");

    /// <summary>
    /// T106: a frame the decoder hands out packed 4:2:2 (Y0 U Y1 V), which Pearl turns into RGB itself. Windows' HEVC
    /// decoder gives 4:2:2 movies (Log from camera apps on the iPhone 15/16 Pro: HEVC 4:2:2 10-bit) as Y210 whatever
    /// output is asked for, and the Source Reader's converter then reads those bytes as 4:2:0: the thumbnail was coloured
    /// noise with stripes, from the whole file and from the key frame movie alike. Asked for Y210 directly, the picture
    /// is right (the viewer plays such movies through another path and was never affected).
    /// </summary>
    private sealed record PackedFourTwoTwo(Guid Subtype, bool TenBit, bool Bt2020)
    {
        public int BytesPerPixel => TenBit ? 4 : 2;

        public static PackedFourTwoTwo? For(QuickTimeKeyFrames.HevcFormat? format)
            => format is { ChromaFormat: 2 } f
                ? new PackedFourTwoTwo(f.BitDepth > 8 ? MfVideoFormatY210 : MfVideoFormatYuy2, f.BitDepth > 8, f.Matrix == 9)
                : null;
    }

    private static readonly Lazy<bool> Started = new(StartMediaFoundation);

    public bool IsAvailable => Started.Value;

    public VideoFrameResult GrabFrame(string sourcePath, int maxDimension, CancellationToken cancellationToken)
    {
        if (!IsAvailable)
        {
            return new VideoFrameResult(null, ThumbnailErrorCategories.DecoderUnavailable);
        }

        var packed = PackedFourTwoTwo.For(HevcFormatOfFile(sourcePath));
        IMFAttributes? attributes = null;
        IMFSourceReader? reader = null;
        try
        {
            Check(MFCreateAttributes(out attributes, 1));
            Check(attributes.SetUINT32(MfSourceReaderEnableVideoProcessing, packed is null ? 1u : 0u));
            var hr = MFCreateSourceReaderFromURL(sourcePath, attributes, out reader);
            if (hr < 0)
            {
                // No source or byte-stream handler: the container or codec is not installed on this PC.
                return new VideoFrameResult(null, ThumbnailErrorCategories.DecoderUnavailable);
            }

            // T100: a tape on DVD (VOB, MPG) often opens in black or noise; its thumbnail is an early frame, as a DVD movie's.
            var programStream = Path.GetExtension(sourcePath).ToLowerInvariant() is ".vob" or ".mpg" or ".mpeg";
            return GrabFromReader(reader, () => QuickTimeVideoRotation.TryReadRotationDegrees(sourcePath), inMemoryKeyFrames: false, packed, cancellationToken, fromStart: programStream);
        }
        catch (COMException)
        {
            return new VideoFrameResult(null, ThumbnailErrorCategories.DecodeFailed);
        }
        finally
        {
            if (reader is not null)
            {
                Marshal.ReleaseComObject(reader);
            }

            if (attributes is not null)
            {
                Marshal.ReleaseComObject(attributes);
            }
        }
    }

    /// <summary>
    /// T96: a frame from a small movie already in memory (<see cref="QuickTimeKeyFrames"/>: only a few key frames of the
    /// original), so the decoder reads nothing from the disk. Its frames are tried in order; the first that is not almost
    /// black is kept. <paramref name="rotationDegrees"/> comes from the original movie's header.
    /// </summary>
    public VideoFrameResult GrabKeyFrames(byte[] keyFrameMovie, int? rotationDegrees, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keyFrameMovie);
        if (!IsAvailable)
        {
            return new VideoFrameResult(null, ThumbnailErrorCategories.DecoderUnavailable);
        }

        PackedFourTwoTwo? packed;
        using (var header = new MemoryStream(keyFrameMovie, writable: false))
        {
            packed = PackedFourTwoTwo.For(QuickTimeKeyFrames.HevcFormatOf(header));
        }

        object? stream = null;
        object? byteStream = null;
        IMFAttributes? attributes = null;
        IMFSourceReader? reader = null;
        try
        {
            stream = SHCreateMemStream(keyFrameMovie, keyFrameMovie.Length);
            if (stream is null || MFCreateMFByteStreamOnStream(stream, out byteStream) < 0)
            {
                return new VideoFrameResult(null, ThumbnailErrorCategories.DecoderUnavailable);
            }

            // Without a file name the source resolver needs to be told the container.
            Check(((IMFAttributes)byteStream).SetString(MfByteStreamContentType, "video/mp4"));
            Check(MFCreateAttributes(out attributes, 1));
            Check(attributes.SetUINT32(MfSourceReaderEnableVideoProcessing, packed is null ? 1u : 0u));
            if (MFCreateSourceReaderFromByteStream(byteStream, attributes, out reader) < 0)
            {
                return new VideoFrameResult(null, ThumbnailErrorCategories.DecoderUnavailable);
            }

            return GrabFromReader(reader, () => rotationDegrees, inMemoryKeyFrames: true, packed, cancellationToken);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            return new VideoFrameResult(null, ThumbnailErrorCategories.DecodeFailed);
        }
        finally
        {
            foreach (var com in new[] { reader, attributes, byteStream, stream })
            {
                if (com is not null)
                {
                    Marshal.ReleaseComObject(com);
                }
            }
        }
    }

    /// <summary>
    /// T100: a frame of a movie read from a stream (a DVD movie: its VOB parts as one, <see cref="Dvd.DvdMovieStream"/>).
    /// The first frame near the start that is not almost black (tapes often open in black or noise): 2, 5, 10 and 30 s in,
    /// then a tenth of the way.
    /// </summary>
    public VideoFrameResult GrabStreamFrame(Stream source, string nameHint, int maxDimension, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!IsAvailable)
        {
            return new VideoFrameResult(null, ThumbnailErrorCategories.DecoderUnavailable);
        }

        object? byteStream = null;
        IMFAttributes? attributes = null;
        IMFSourceReader? reader = null;
        try
        {
            var comStream = Marshal.GetComInterfaceForObject(new Dvd.ReadOnlyComStream(source), typeof(System.Runtime.InteropServices.ComTypes.IStream));
            try
            {
                if (MFCreateMFByteStreamOnStreamPointer(comStream, out byteStream) < 0)
                {
                    return new VideoFrameResult(null, ThumbnailErrorCategories.DecoderUnavailable);
                }
            }
            finally
            {
                Marshal.Release(comStream);
            }

            // Without a file the source resolver goes by the name: VOB, MPG.
            Check(((IMFAttributes)byteStream).SetString(MfByteStreamOriginName, nameHint));
            Check(MFCreateAttributes(out attributes, 1));
            Check(attributes.SetUINT32(MfSourceReaderEnableVideoProcessing, 1u));
            if (MFCreateSourceReaderFromByteStream(byteStream, attributes, out reader) < 0)
            {
                return new VideoFrameResult(null, ThumbnailErrorCategories.DecoderUnavailable);
            }

            return GrabFromReader(reader, () => null, inMemoryKeyFrames: false, packed: null, cancellationToken, fromStart: true);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or IOException)
        {
            return new VideoFrameResult(null, ThumbnailErrorCategories.DecodeFailed);
        }
        finally
        {
            foreach (var com in new[] { reader, attributes, byteStream })
            {
                if (com is not null)
                {
                    Marshal.ReleaseComObject(com);
                }
            }
        }
    }

    private static QuickTimeKeyFrames.HevcFormat? HevcFormatOfFile(string sourcePath)
    {
        if (!QuickTimeKeyFrames.AppliesTo(Path.GetExtension(sourcePath)))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
            return QuickTimeKeyFrames.HevcFormatOf(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private VideoFrameResult GrabFromReader(IMFSourceReader reader, Func<int?> containerRotation, bool inMemoryKeyFrames, PackedFourTwoTwo? packed, CancellationToken cancellationToken, bool fromStart = false)
    {
        Check(reader.SetStreamSelection(unchecked((int)0xFFFFFFFE), false));
        Check(reader.SetStreamSelection(FirstVideoStream, true));

        Check(MFCreateMediaType(out var outputType));
        try
        {
            Check(outputType.SetGUID(MfMtMajorType, MfMediaTypeVideo));
            Check(outputType.SetGUID(MfMtSubtype, packed?.Subtype ?? MfVideoFormatRgb32));
            if (reader.SetCurrentMediaType(FirstVideoStream, IntPtr.Zero, outputType) < 0)
            {
                return new VideoFrameResult(null, ThumbnailErrorCategories.DecoderUnavailable);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(outputType);
        }

        Check(reader.GetCurrentMediaType(FirstVideoStream, out var currentType));
        // The container's track matrix is the display rotation (clockwise), the same value the viewer uses
        // for playback. Media Foundation's rotation attribute is only a fallback for other containers.
        var rotation = containerRotation() ?? ReadRotation(reader);
        int width;
        int height;
        int stride;
        try
        {
            Check(currentType.GetUINT64(MfMtFrameSize, out var frameSize));
            width = (int)(frameSize >> 32);
            height = (int)(frameSize & 0xFFFFFFFF);
            stride = currentType.GetUINT32(MfMtDefaultStride, out var rawStride) >= 0 ? unchecked((int)rawStride) : width * (packed?.BytesPerPixel ?? 4);
        }
        finally
        {
            Marshal.ReleaseComObject(currentType);
        }

        if (width <= 0 || height <= 0)
        {
            return new VideoFrameResult(null, ThumbnailErrorCategories.DecodeFailed);
        }

        var duration = ReadDuration(reader);
        long? durationMs = duration > 0 ? duration / 10_000 : null;
        // The key frame movie holds only the frames to try, in order: read them one after another.
        var positions = inMemoryKeyFrames ? [0L, -1L]
            : fromStart ? new[] { 20_000_000L, 50_000_000L, 100_000_000L, 300_000_000L, duration / 10, 0L }.Where(position => duration <= 0 || position < duration).Distinct().ToArray()
            : duration > 0 ? new[] { duration / 10, duration / 4, duration / 2, 0L }
            : new[] { 0L };

        DecodedFrame? best = null;
        var bestLuma = -1.0;
        foreach (var position in positions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var frame = position < 0
                ? ReadNextFrame(reader, width, height, stride, durationMs, packed, cancellationToken)
                : ReadFrameAt(reader, position, width, height, stride, durationMs, packed, cancellationToken);
            if (frame is null)
            {
                continue;
            }

            var luma = AverageLuma(frame);
            if (luma > bestLuma)
            {
                best = frame;
                bestLuma = luma;
            }

            if (luma >= DarkFrameLuma)
            {
                break;
            }
        }

        if (best is null)
        {
            return new VideoFrameResult(null, ThumbnailErrorCategories.DecodeFailed, durationMs);
        }

        if (inMemoryKeyFrames && bestLuma < DarkFrameLuma)
        {
            // Every key frame is almost black (a movie that opens in black and has few key frames): the file is read
            // instead, where frames between the key frames can be decoded.
            return new VideoFrameResult(null, ThumbnailErrorCategories.DecodeFailed, durationMs);
        }

        return new VideoFrameResult(best with { RotationDegrees = rotation }, null, durationMs);
    }

    /// <summary>The next decoded frame after the one read last (the key frame movie's second frame).</summary>
    private static DecodedFrame? ReadNextFrame(IMFSourceReader reader, int width, int height, int stride, long? durationMs, PackedFourTwoTwo? packed, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.ReadSample(FirstVideoStream, 0, out _, out var flags, out _, out var sample) < 0)
            {
                return null;
            }

            if (sample is null)
            {
                if ((flags & ReaderFlagEndOfStream) != 0)
                {
                    return null;
                }

                continue;
            }

            try
            {
                return CopySample(sample, width, height, stride, durationMs, packed);
            }
            finally
            {
                Marshal.ReleaseComObject(sample);
            }
        }

        return null;
    }

    private static DecodedFrame? CopySample(IMFSample sample, int width, int height, int stride, long? durationMs, PackedFourTwoTwo? packed)
    {
        if (sample.ConvertToContiguousBuffer(out var buffer) < 0)
        {
            return null;
        }

        try
        {
            if (buffer.Lock(out var data, out _, out var length) < 0)
            {
                return null;
            }

            try
            {
                return packed is null ? CopyFrame(data, length, width, height, stride, durationMs) : CopyPacked(data, length, width, height, stride, durationMs, packed);
            }
            finally
            {
                buffer.Unlock();
            }
        }
        finally
        {
            Marshal.ReleaseComObject(buffer);
        }
    }

    private static DecodedFrame? ReadFrameAt(
        IMFSourceReader reader,
        long position,
        int width,
        int height,
        int stride,
        long? durationMs,
        PackedFourTwoTwo? packed,
        CancellationToken cancellationToken)
    {
        var seek = new PropVariant { vt = 20, hVal = position };
        if (reader.SetCurrentPosition(Guid.Empty, ref seek) < 0 && position != 0)
        {
            return null;
        }

        for (var attempt = 0; attempt < MaxSamplesPerSeek; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.ReadSample(FirstVideoStream, 0, out _, out var flags, out var timestamp, out var sample) < 0)
            {
                return null;
            }

            if (sample is null)
            {
                if ((flags & ReaderFlagEndOfStream) != 0)
                {
                    return null;
                }

                continue;
            }

            try
            {
                // Seeking lands on the key frame before the target; decode forward to the requested time
                // (videos with one key frame every few seconds would otherwise always return the opening frame).
                if (timestamp < position - SeekTolerance && attempt < MaxSamplesPerSeek - 1)
                {
                    continue;
                }

                if (sample.ConvertToContiguousBuffer(out var buffer) < 0)
                {
                    return null;
                }

                try
                {
                    if (buffer.Lock(out var data, out _, out var length) < 0)
                    {
                        return null;
                    }

                    try
                    {
                        return packed is null ? CopyFrame(data, length, width, height, stride, durationMs) : CopyPacked(data, length, width, height, stride, durationMs, packed);
                    }
                    finally
                    {
                        buffer.Unlock();
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(buffer);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(sample);
            }
        }

        return null;
    }

    private static DecodedFrame? CopyFrame(IntPtr data, int length, int width, int height, int stride, long? durationMs)
    {
        var rowBytes = width * 4;
        var absoluteStride = Math.Abs(stride);
        if (absoluteStride < rowBytes || (long)absoluteStride * height > length)
        {
            return null;
        }

        var pixels = new byte[rowBytes * height];
        for (var row = 0; row < height; row++)
        {
            // A negative default stride means the frame is stored bottom-up.
            var sourceRow = stride >= 0 ? row : height - 1 - row;
            Marshal.Copy(data + (sourceRow * absoluteStride), pixels, row * rowBytes, rowBytes);
        }

        // RGB32 from Media Foundation leaves the alpha byte undefined; make the frame opaque.
        for (var index = 3; index < pixels.Length; index += 4)
        {
            pixels[index] = 255;
        }

        return new DecodedFrame(pixels, width, height, durationMs);
    }

    /// <summary>
    /// T106: a packed 4:2:2 frame (YUY2: 8-bit samples; Y210: 16-bit samples holding 10 bits at the top) to opaque BGRA,
    /// video range, with the BT.2020 matrix when the movie names it and BT.709 otherwise. A Log movie stays as flat as it
    /// was shot: no grading is applied.
    /// </summary>
    private static DecodedFrame? CopyPacked(IntPtr data, int length, int width, int height, int stride, long? durationMs, PackedFourTwoTwo packed)
    {
        var rowBytes = width * packed.BytesPerPixel;
        // For Y210 the media type gives the stride in pixels (1920 for a 1920-wide frame of 7,680 bytes a row); a stride
        // shorter than a row is taken from the buffer, which holds whole rows.
        var absoluteStride = Math.Abs(stride) >= rowBytes ? Math.Abs(stride) : length / Math.Max(1, height);
        if (width < 2 || absoluteStride < rowBytes || (long)absoluteStride * height > length)
        {
            return null;
        }

        var (kr, kb) = packed.Bt2020 ? (0.2627, 0.0593) : (0.2126, 0.0722);
        var crToRed = 2 * (1 - kr);
        var cbToBlue = 2 * (1 - kb);
        var cbToGreen = 2 * kb * (1 - kb) / (1 - kr - kb);
        var crToGreen = 2 * kr * (1 - kr) / (1 - kr - kb);
        // Video range: Y 16..235, Cb and Cr 16..240 around 128 (times 4 for 10 bits).
        var scale = packed.TenBit ? 4.0 : 1.0;
        var row = new byte[rowBytes];
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var sourceRow = stride >= 0 ? y : height - 1 - y;
            Marshal.Copy(data + (sourceRow * absoluteStride), row, 0, rowBytes);
            for (var x = 0; x + 1 < width; x += 2)
            {
                int Sample(int index) => packed.TenBit ? (row[(x * 4) + (index * 2)] | (row[(x * 4) + (index * 2) + 1] << 8)) >> 6 : row[(x * 2) + index];
                var cb = (Sample(1) - (128 * scale)) / (224 * scale);
                var cr = (Sample(3) - (128 * scale)) / (224 * scale);
                Put(pixels, ((y * width) + x) * 4, (Sample(0) - (16 * scale)) / (219 * scale), cb, cr);
                Put(pixels, ((y * width) + x + 1) * 4, (Sample(2) - (16 * scale)) / (219 * scale), cb, cr);
            }

            if ((width & 1) == 1)
            {
                // An odd last column keeps its neighbour's colour.
                var last = ((y * width) + width - 1) * 4;
                Array.Copy(pixels, last - 4, pixels, last, 4);
            }
        }

        return new DecodedFrame(pixels, width, height, durationMs);

        void Put(byte[] target, int index, double luma, double cb, double cr)
        {
            target[index] = ToByte(luma + (cbToBlue * cb));
            target[index + 1] = ToByte(luma - (cbToGreen * cb) - (crToGreen * cr));
            target[index + 2] = ToByte(luma + (crToRed * cr));
            target[index + 3] = 255;
        }

        static byte ToByte(double value) => (byte)Math.Clamp((int)Math.Round(value * 255), 0, 255);
    }

    private static double AverageLuma(DecodedFrame frame)
    {
        long total = 0;
        var samples = 0;
        var step = Math.Max(4, frame.Bgra.Length / 4 / 4096) * 4;
        for (var index = 0; index + 2 < frame.Bgra.Length; index += step)
        {
            total += (frame.Bgra[index] * 29 + frame.Bgra[index + 1] * 150 + frame.Bgra[index + 2] * 77) >> 8;
            samples++;
        }

        return samples == 0 ? 0 : total / (double)samples;
    }

    /// <summary>Clockwise rotation stored in the video track (portrait iPhone videos are 90).</summary>
    private static int ReadRotation(IMFSourceReader reader)
    {
        if (reader.GetNativeMediaType(FirstVideoStream, 0, out var nativeType) < 0 || nativeType is null)
        {
            return 0;
        }

        try
        {
            return nativeType.GetUINT32(MfMtVideoRotation, out var rotation) >= 0 ? (int)rotation % 360 : 0;
        }
        finally
        {
            Marshal.ReleaseComObject(nativeType);
        }
    }

    private static long ReadDuration(IMFSourceReader reader)
    {
        var value = default(PropVariant);
        try
        {
            if (reader.GetPresentationAttribute(MediaSource, MfPdDuration, ref value) >= 0 && value.vt == 21)
            {
                return value.hVal;
            }
        }
        finally
        {
            PropVariantClear(ref value);
        }

        return 0;
    }

    private static bool StartMediaFoundation()
    {
        try
        {
            if (MFStartup(MfVersion, MfStartupLite) < 0)
            {
                return false;
            }

            // T100 (D28): MPEG-2 video (DVD, VOB, MPG) through Pearl's own decoder, also where Windows has none.
            Mpeg2.Mpeg2DecoderRegistration.EnsureRegistered();
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            // Windows N editions without the Media Feature Pack have no Media Foundation.
            return false;
        }
    }

    private static void Check(int hr)
    {
        if (hr < 0)
        {
            Marshal.ThrowExceptionForHR(hr);
        }
    }

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFStartup(int version, int flags);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateAttributes(out IMFAttributes attributes, int initialSize);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateMediaType(out IMFMediaType mediaType);

    [DllImport("mfreadwrite.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int MFCreateSourceReaderFromURL(string url, IMFAttributes attributes, out IMFSourceReader reader);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int PropVariantClear(ref PropVariant value);

    [DllImport("mfreadwrite.dll", ExactSpelling = true)]
    private static extern int MFCreateSourceReaderFromByteStream([MarshalAs(UnmanagedType.IUnknown)] object byteStream, IMFAttributes attributes, out IMFSourceReader reader);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateMFByteStreamOnStream([MarshalAs(UnmanagedType.IUnknown)] object stream, [MarshalAs(UnmanagedType.IUnknown)] out object byteStream);

    [DllImport("mfplat.dll", ExactSpelling = true, EntryPoint = "MFCreateMFByteStreamOnStream")]
    private static extern int MFCreateMFByteStreamOnStreamPointer(IntPtr stream, [MarshalAs(UnmanagedType.IUnknown)] out object byteStream);

    [DllImport("shlwapi.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.IUnknown)]
    private static extern object? SHCreateMemStream(byte[] data, int length);

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)]
        public ushort vt;

        [FieldOffset(8)]
        public long hVal;
    }

    // Only the methods Pearl calls are typed; the others keep their vtable slot with a placeholder signature.
    [ComImport]
    [Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFAttributes
    {
        [PreserveSig] int GetItem();
        [PreserveSig] int GetItemType();
        [PreserveSig] int CompareItem();
        [PreserveSig] int Compare();
        [PreserveSig] int GetUINT32([MarshalAs(UnmanagedType.LPStruct)] Guid key, out uint value);
        [PreserveSig] int GetUINT64([MarshalAs(UnmanagedType.LPStruct)] Guid key, out ulong value);
        [PreserveSig] int GetDouble();
        [PreserveSig] int GetGUID();
        [PreserveSig] int GetStringLength();
        [PreserveSig] int GetString();
        [PreserveSig] int GetAllocatedString();
        [PreserveSig] int GetBlobSize();
        [PreserveSig] int GetBlob();
        [PreserveSig] int GetAllocatedBlob();
        [PreserveSig] int GetUnknown();
        [PreserveSig] int SetItem();
        [PreserveSig] int DeleteItem();
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32([MarshalAs(UnmanagedType.LPStruct)] Guid key, uint value);
        [PreserveSig] int SetUINT64();
        [PreserveSig] int SetDouble();
        [PreserveSig] int SetGUID([MarshalAs(UnmanagedType.LPStruct)] Guid key, [MarshalAs(UnmanagedType.LPStruct)] Guid value);
        [PreserveSig] int SetString([MarshalAs(UnmanagedType.LPStruct)] Guid key, [MarshalAs(UnmanagedType.LPWStr)] string value);
        [PreserveSig] int SetBlob();
        [PreserveSig] int SetUnknown();
        [PreserveSig] int LockStore();
        [PreserveSig] int UnlockStore();
        [PreserveSig] int GetCount();
        [PreserveSig] int GetItemByIndex();
        [PreserveSig] int CopyAllItems();
    }

    [ComImport]
    [Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaType
    {
        [PreserveSig] int GetItem();
        [PreserveSig] int GetItemType();
        [PreserveSig] int CompareItem();
        [PreserveSig] int Compare();
        [PreserveSig] int GetUINT32([MarshalAs(UnmanagedType.LPStruct)] Guid key, out uint value);
        [PreserveSig] int GetUINT64([MarshalAs(UnmanagedType.LPStruct)] Guid key, out ulong value);
        [PreserveSig] int GetDouble();
        [PreserveSig] int GetGUID();
        [PreserveSig] int GetStringLength();
        [PreserveSig] int GetString();
        [PreserveSig] int GetAllocatedString();
        [PreserveSig] int GetBlobSize();
        [PreserveSig] int GetBlob();
        [PreserveSig] int GetAllocatedBlob();
        [PreserveSig] int GetUnknown();
        [PreserveSig] int SetItem();
        [PreserveSig] int DeleteItem();
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32([MarshalAs(UnmanagedType.LPStruct)] Guid key, uint value);
        [PreserveSig] int SetUINT64();
        [PreserveSig] int SetDouble();
        [PreserveSig] int SetGUID([MarshalAs(UnmanagedType.LPStruct)] Guid key, [MarshalAs(UnmanagedType.LPStruct)] Guid value);
        [PreserveSig] int SetString();
        [PreserveSig] int SetBlob();
        [PreserveSig] int SetUnknown();
        [PreserveSig] int LockStore();
        [PreserveSig] int UnlockStore();
        [PreserveSig] int GetCount();
        [PreserveSig] int GetItemByIndex();
        [PreserveSig] int CopyAllItems();
        [PreserveSig] int GetMajorType();
        [PreserveSig] int IsCompressedFormat();
        [PreserveSig] int IsEqual();
        [PreserveSig] int GetRepresentation();
        [PreserveSig] int FreeRepresentation();
    }

    [ComImport]
    [Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSample
    {
        [PreserveSig] int GetItem();
        [PreserveSig] int GetItemType();
        [PreserveSig] int CompareItem();
        [PreserveSig] int Compare();
        [PreserveSig] int GetUINT32();
        [PreserveSig] int GetUINT64();
        [PreserveSig] int GetDouble();
        [PreserveSig] int GetGUID();
        [PreserveSig] int GetStringLength();
        [PreserveSig] int GetString();
        [PreserveSig] int GetAllocatedString();
        [PreserveSig] int GetBlobSize();
        [PreserveSig] int GetBlob();
        [PreserveSig] int GetAllocatedBlob();
        [PreserveSig] int GetUnknown();
        [PreserveSig] int SetItem();
        [PreserveSig] int DeleteItem();
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32();
        [PreserveSig] int SetUINT64();
        [PreserveSig] int SetDouble();
        [PreserveSig] int SetGUID();
        [PreserveSig] int SetString();
        [PreserveSig] int SetBlob();
        [PreserveSig] int SetUnknown();
        [PreserveSig] int LockStore();
        [PreserveSig] int UnlockStore();
        [PreserveSig] int GetCount();
        [PreserveSig] int GetItemByIndex();
        [PreserveSig] int CopyAllItems();
        [PreserveSig] int GetSampleFlags();
        [PreserveSig] int SetSampleFlags();
        [PreserveSig] int GetSampleTime();
        [PreserveSig] int SetSampleTime();
        [PreserveSig] int GetSampleDuration();
        [PreserveSig] int SetSampleDuration();
        [PreserveSig] int GetBufferCount();
        [PreserveSig] int GetBufferByIndex();
        [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer buffer);
    }

    [ComImport]
    [Guid("045fa593-8799-42b8-bc8d-8968c6453507")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaBuffer
    {
        [PreserveSig] int Lock(out IntPtr buffer, out int maxLength, out int currentLength);
        [PreserveSig] int Unlock();
    }

    [ComImport]
    [Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSourceReader
    {
        [PreserveSig] int GetStreamSelection(int streamIndex, out bool selected);
        [PreserveSig] int SetStreamSelection(int streamIndex, bool selected);
        [PreserveSig] int GetNativeMediaType(int streamIndex, int mediaTypeIndex, out IMFMediaType mediaType);
        [PreserveSig] int GetCurrentMediaType(int streamIndex, out IMFMediaType mediaType);
        [PreserveSig] int SetCurrentMediaType(int streamIndex, IntPtr reserved, IMFMediaType mediaType);
        [PreserveSig] int SetCurrentPosition([MarshalAs(UnmanagedType.LPStruct)] Guid timeFormat, ref PropVariant position);
        [PreserveSig] int ReadSample(int streamIndex, int controlFlags, out int actualStreamIndex, out int streamFlags, out long timestamp, out IMFSample? sample);
        [PreserveSig] int Flush(int streamIndex);
        [PreserveSig] int GetServiceForStream();
        [PreserveSig] int GetPresentationAttribute(int streamIndex, [MarshalAs(UnmanagedType.LPStruct)] Guid attribute, ref PropVariant value);
    }
}
