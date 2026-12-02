using System.Runtime.InteropServices;

namespace PearlPhotos.Media;

/// <summary>
/// The small preview a HEIC photo carries next to the full image (iPhone: 320×240 or 416×312), read through Windows'
/// own HEIF decoder from bytes already in memory. Decoding it takes about 21 ms instead of 315 ms for the full photo
/// (T88, 92 photos from an iPhone). On those photos the preview and the main image both come upright and with the same
/// proportions; callers still compare the proportions, so a letterboxed or unrelated preview is never used.
/// </summary>
internal static class EmbeddedPreviewReader
{
    /// <summary>The preview in BGRA and the main image's (upright) size; null when there is none or Windows cannot read it.</summary>
    public static (DecodedFrame Preview, int ImageWidth, int ImageHeight)? TryRead(byte[] bytes)
    {
        if (!OperatingSystem.IsWindows() || bytes.Length == 0)
        {
            return null;
        }

        var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        IWICStream? stream = null;
        IWICBitmapDecoder? decoder = null;
        IWICBitmapFrameDecode? frame = null;
        IWICBitmapSource? thumbnail = null;
        IWICFormatConverter? converter = null;
        try
        {
            var factory = Factory;
            factory.CreateStream(out stream);
            stream.InitializeFromMemory(pinned.AddrOfPinnedObject(), (uint)bytes.Length);
            factory.CreateDecoderFromStream(stream, IntPtr.Zero, DecodeMetadataCacheOnDemand, out decoder);
            decoder.GetFrame(0, out frame);
            frame.GetSize(out var imageWidth, out var imageHeight);
            frame.GetThumbnail(out thumbnail);
            factory.CreateFormatConverter(out converter);
            var format = Bgra32;
            converter.Initialize(thumbnail, ref format, 0, IntPtr.Zero, 0, 0);
            converter.GetSize(out var width, out var height);
            if (width == 0 || height == 0 || width > 4096 || height > 4096)
            {
                return null;
            }

            var stride = width * 4;
            var pixels = new byte[stride * height];
            var target = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                converter.CopyPixels(IntPtr.Zero, stride, (uint)pixels.Length, target.AddrOfPinnedObject());
            }
            finally
            {
                target.Free();
            }

            return (new DecodedFrame(pixels, (int)width, (int)height), (int)imageWidth, (int)imageHeight);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
        {
            // No preview (WINCODEC_ERR_CODECNOTHUMBNAIL), no HEIF decoder on this Windows, or an unreadable file.
            return null;
        }
        finally
        {
            Release(converter);
            Release(thumbnail);
            Release(frame);
            Release(decoder);
            Release(stream);
            pinned.Free();
        }
    }

    [ThreadStatic]
    private static IWICImagingFactory? factory;

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static IWICImagingFactory Factory
        => factory ??= (IWICImagingFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(FactoryClsid, throwOnError: true)!)!;

    private static void Release(object? com)
    {
        if (com is not null && OperatingSystem.IsWindows())
        {
            Marshal.ReleaseComObject(com);
        }
    }

    private const int DecodeMetadataCacheOnDemand = 0;
    private static readonly Guid FactoryClsid = new("cacaf262-9370-4615-a13b-9f5539da4c0a");
    private static readonly Guid Bgra32 = new("6fddc324-4e03-4bfe-b185-3d77768dc90f");

    [ComImport, Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IWICImagingFactory
    {
        void CreateDecoderFromFilename();
        void CreateDecoderFromStream(IWICStream stream, IntPtr vendor, int options, out IWICBitmapDecoder decoder);
        void CreateDecoderFromFileHandle();
        void CreateComponentInfo();
        void CreateDecoder();
        void CreateEncoder();
        void CreatePalette();
        void CreateFormatConverter(out IWICFormatConverter converter);
        void CreateBitmapScaler();
        void CreateBitmapClipper();
        void CreateBitmapFlipRotator();
        void CreateStream(out IWICStream stream);
    }

    [ComImport, Guid("135FF860-22B7-4ddf-B0F6-218F4F299A43"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IWICStream
    {
        void Read();
        void Write();
        void Seek();
        void SetSize();
        void CopyTo();
        void Commit();
        void Revert();
        void LockRegion();
        void UnlockRegion();
        void Stat();
        void Clone();
        void InitializeFromIStream();
        void InitializeFromFilename();
        void InitializeFromMemory(IntPtr buffer, uint size);
    }

    [ComImport, Guid("9EDDE9E7-8DEE-47ea-99DF-E6FAF2ED44BF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IWICBitmapDecoder
    {
        void QueryCapability();
        void Initialize();
        void GetContainerFormat();
        void GetDecoderInfo();
        void CopyPalette();
        void GetMetadataQueryReader();
        void GetPreview();
        void GetColorContexts();
        void GetThumbnail();
        void GetFrameCount();
        void GetFrame(uint index, out IWICBitmapFrameDecode frame);
    }

    [ComImport, Guid("00000120-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IWICBitmapSource
    {
        void GetSize(out uint width, out uint height);
    }

    [ComImport, Guid("3B16811B-6A43-4ec9-A813-3D930C13B940"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IWICBitmapFrameDecode
    {
        void GetSize(out uint width, out uint height);
        void GetPixelFormat();
        void GetResolution();
        void CopyPalette();
        void CopyPixels();
        void GetMetadataQueryReader();
        void GetColorContexts();
        void GetThumbnail(out IWICBitmapSource thumbnail);
    }

    [ComImport, Guid("00000301-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IWICFormatConverter
    {
        void GetSize(out uint width, out uint height);
        void GetPixelFormat();
        void GetResolution();
        void CopyPalette();
        void CopyPixels(IntPtr rect, uint stride, uint size, IntPtr buffer);
        void Initialize(IWICBitmapSource source, ref Guid format, int dither, IntPtr palette, double alpha, int paletteType);
    }
}
