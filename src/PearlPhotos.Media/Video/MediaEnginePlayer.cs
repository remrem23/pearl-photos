using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using PearlPhotos.Media.Mpeg2;
using MfAttributes = PearlPhotos.Media.Mpeg2.IMFAttributes;

namespace PearlPhotos.Media.Video;

/// <summary>What the player says happened (raised on a Media Foundation thread).</summary>
public enum MediaEngineEvent
{
    Opened,
    FirstFrame,
    Playing,
    Paused,
    Seeked,
    Ended,
    DurationChanged,
    Failed,
}

/// <summary>
/// T100 (proposal option A): Windows' Media Foundation player (IMFMediaEngine, the engine behind Windows' MediaPlayer),
/// with the frames handed to Pearl instead of a window. Each new frame is drawn, scaled to the display proportions and
/// with interlaced pictures woven by the video card, into a texture shared with Direct3D 9, which WPF shows
/// (D3DImage). It plays what Windows can open and what WPF's MediaElement cannot: DVD movies (several VOBs as one), VOB
/// and MPG with Pearl's MPEG-2 decoder (D28), WEBM. Sound goes to Windows' default output.
/// Methods are called on one thread (the UI thread); <see cref="EventRaised"/> comes from Media Foundation's threads.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class MediaEnginePlayer : IDisposable
{
    private const int DxgiFormatB8G8R8A8 = 87;
    private const int D3D9FormatA8R8G8B8 = 21;
    private const int MediaErrorEvent = 5;
    private const int SFalse = 1;

    private static readonly Guid EngineCallback = new("c60381b8-83a4-41f8-a3d0-de05076849a9");
    private static readonly Guid EngineDxgiManager = new("065702da-1094-486d-8617-ee7cc4ee4648");
    private static readonly Guid EngineVideoOutputFormat = new("5066893c-8cf9-42bc-8b8a-472212e52726");
    private static readonly Guid EngineClassFactory = new("b44392da-499b-446b-a4cb-005fead0e6d5");
    private static readonly Guid MediaEngineExId = new("83015ead-b1e6-40d0-a98a-37145ffe1ad1");
    private static readonly Guid Multithread10Id = new("9b7e4e00-342c-4106-a19f-4f2704f689f0");
    private static readonly Guid DxgiResourceId = new("035f3ab4-482e-4e50-b41f-8a7f8bd8960b");
    private static readonly Guid ByteStreamOriginName = new("fc358288-3cb6-460c-a424-b6681260375a");

    private readonly Notify notify;
    private IntPtr device11;
    private IntPtr context11;
    private IntPtr manager;
    private IntPtr query;
    private IntPtr d3d9;
    private IntPtr device9;
    private IMFMediaEngine? engine;
    private IntPtr texture11;
    private IntPtr texture9;
    private IntPtr surface9;
    private int textureWidth;
    private int textureHeight;
    private Stream? sourceStream;
    private bool startKnown;
    private double startOffset;
    private bool disposed;

    private MediaEnginePlayer()
    {
        notify = new Notify(this);
    }

    public event Action<MediaEngineEvent>? EventRaised;

    /// <summary>Why the player could not start or the movie failed, for the log (never shown as is).</summary>
    public string? ErrorText { get; private set; }

    /// <summary>The Direct3D 9 surface (IDirect3DSurface9) the frames are drawn to; changes when the picture size does.</summary>
    public IntPtr Surface => surface9;

    /// <summary>The picture's size on screen, its pixel proportions applied (720 x 576 PAL 4:3 is 768 x 576).</summary>
    public (int Width, int Height) DisplaySize { get; private set; }

    /// <summary>What the engine reported as the video's aspect ratio (diagnostics).</summary>
    public (int X, int Y) AspectRatio { get; private set; }

    /// <summary>
    /// Seconds, from the movie's first frame. An MPEG program stream (VOB, MPG) keeps its own clock, which seldom starts
    /// at 0 (0.5 s on a disc, minutes into a disc's second VOB): the engine's times are taken from its first frame's.
    /// </summary>
    public double Duration => engine is { } e && e.GetDuration() is var value && double.IsFinite(value) ? Math.Max(0, value - startOffset) : 0;

    public double Position
    {
        get => engine is null ? 0 : Math.Max(0, engine.GetCurrentTime() - startOffset);
        set => engine?.SetCurrentTime(Math.Max(0, value) + startOffset);
    }

    /// <summary>The engine's time of the first frame (seconds): 0 for most files, the stream's clock for VOB and MPG.</summary>
    public double StartOffset => startOffset;

    public bool IsEnded => engine?.IsEnded() ?? false;

    public bool IsPaused => engine?.IsPaused() ?? true;

    public bool IsSeeking => engine?.IsSeeking() ?? false;

    public bool Muted
    {
        get => engine?.GetMuted() ?? false;
        set => engine?.SetMuted(value);
    }

    public double Volume
    {
        get => engine?.GetVolume() ?? 1;
        set => engine?.SetVolume(Math.Clamp(value, 0, 1));
    }

    /// <summary>
    /// The files this player plays in place of WPF's (which cannot open them): DVD and MPEG program streams (VOB, MPG,
    /// MPEG) and WEBM. Other videos stay with WPF's player until this one has been tried on them (T100: a later step).
    /// </summary>
    public static bool IsPreferredFor(string path)
        => System.IO.Path.GetExtension(path).ToLowerInvariant() is ".vob" or ".mpg" or ".mpeg" or ".webm";

    /// <summary>A player, or null (with <paramref name="error"/>) where Media Foundation or Direct3D 11 is missing.</summary>
    public static MediaEnginePlayer? TryCreate(out string? error)
    {
        var player = new MediaEnginePlayer();
        try
        {
            player.Start();
            error = null;
            return player;
        }
        catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException or InvalidCastException or InvalidOperationException)
        {
            error = ex.Message;
            player.Dispose();
            return null;
        }
    }

    public void OpenFile(string path)
    {
        ThrowIfDisposed();
        ReleaseSource();
        Check(engine!.SetSource(new Uri(path).AbsoluteUri));
    }

    /// <summary>A movie read from a stream (a DVD movie); <paramref name="nameHint"/> names its kind ("movie.vob").</summary>
    public void OpenStream(Stream stream, string nameHint)
    {
        ThrowIfDisposed();
        ReleaseSource();
        sourceStream = stream;
        var comStream = Marshal.GetComInterfaceForObject(new Dvd.ReadOnlyComStream(stream), typeof(System.Runtime.InteropServices.ComTypes.IStream));
        IntPtr byteStream;
        try
        {
            Check(MFCreateMFByteStreamOnStream(comStream, out byteStream));
        }
        finally
        {
            Marshal.Release(comStream);
        }

        try
        {
            var attributes = (MfAttributes)Marshal.GetObjectForIUnknown(byteStream);
            attributes.SetString(ByteStreamOriginName, nameHint);
            Marshal.ReleaseComObject(attributes);
            var unknown = Marshal.GetIUnknownForObject(engine!);
            try
            {
                Check(Marshal.QueryInterface(unknown, in MediaEngineExId, out var engineEx));
                try
                {
                    var url = Marshal.StringToBSTR(nameHint);
                    try
                    {
                        // IMFMediaEngineEx::SetSourceFromByteStream, the first method after IMFMediaEngine's 45.
                        Check(Call(engineEx, 45, byteStream, url));
                    }
                    finally
                    {
                        Marshal.FreeBSTR(url);
                    }
                }
                finally
                {
                    Marshal.Release(engineEx);
                }
            }
            finally
            {
                Marshal.Release(unknown);
            }
        }
        finally
        {
            Marshal.Release(byteStream);
        }
    }

    public void Play()
    {
        ThrowIfDisposed();
        Check(engine!.Play());
    }

    public void Pause()
    {
        ThrowIfDisposed();
        Check(engine!.Pause());
    }

    /// <summary>
    /// Draws the frame due now into <see cref="Surface"/> when there is a new one (call once a screen refresh). True: the
    /// surface holds a new frame; <paramref name="surfaceChanged"/>: it is a new surface (the picture size changed).
    /// </summary>
    public bool RenderFrame(out bool surfaceChanged)
    {
        surfaceChanged = false;
        if (disposed || engine is null || !engine.HasVideo() || engine.OnVideoStreamTick(out var presentationTime) != 0)
        {
            return false;
        }

        if (!startKnown)
        {
            // The first frame after opening (before any seek): where the movie's own clock starts.
            startKnown = true;
            startOffset = Math.Max(0, presentationTime / 10_000_000.0);
        }

        if (engine.GetNativeVideoSize(out var width, out var height) < 0 || width <= 0 || height <= 0)
        {
            return false;
        }

        var display = DisplayFor(width, height);
        if (display != DisplaySize || surface9 == IntPtr.Zero)
        {
            DisplaySize = display;
            CreateSurfaces(display.Width, display.Height);
            surfaceChanged = true;
        }

        var target = new MediaEnginePlayerRect { Right = textureWidth, Bottom = textureHeight };
        var border = 0xFF000000u;
        if (engine.TransferVideoFrame(texture11, IntPtr.Zero, ref target, ref border) < 0)
        {
            return false;
        }

        // The frame must be drawn before Direct3D 9 (WPF) reads the shared texture.
        Call(context11, 28, query); // End
        Call(context11, 111); // Flush
        for (var spin = 0; spin < 2000 && Call(context11, 29, query, IntPtr.Zero, 0, 0) == SFalse; spin++)
        {
            Thread.SpinWait(50);
        }

        return true;
    }

    /// <summary>The last drawn frame as BGRA (for tests and measurements); null before the first frame.</summary>
    public byte[]? ReadFrame()
    {
        if (texture11 == IntPtr.Zero)
        {
            return null;
        }

        var desc = new TextureDescription
        {
            Width = (uint)textureWidth,
            Height = (uint)textureHeight,
            MipLevels = 1,
            ArraySize = 1,
            Format = DxgiFormatB8G8R8A8,
            SampleCount = 1,
            Usage = 3, // staging
            CpuAccessFlags = 0x20000, // read
        };
        IntPtr staging;
        Check(Call(device11, 5, (IntPtr)(&desc), IntPtr.Zero, (IntPtr)(&staging)));
        try
        {
            Call(context11, 47, staging, texture11); // CopyResource
            MappedSubresource mapped;
            Check(Call(context11, 14, staging, 0, 1, 0, (IntPtr)(&mapped)));
            try
            {
                var pixels = new byte[textureWidth * textureHeight * 4];
                for (var row = 0; row < textureHeight; row++)
                {
                    Marshal.Copy(mapped.Data + (int)(row * mapped.RowPitch), pixels, row * textureWidth * 4, textureWidth * 4);
                }

                return pixels;
            }
            finally
            {
                Call(context11, 15, staging, 0); // Unmap
            }
        }
        finally
        {
            Marshal.Release(staging);
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        if (engine is not null)
        {
            engine.Shutdown();
            Marshal.ReleaseComObject(engine);
            engine = null;
        }

        ReleaseSurfaces();
        ReleaseSource();
        foreach (var pointer in new[] { query, manager, context11, device11, device9, d3d9 })
        {
            if (pointer != IntPtr.Zero)
            {
                Marshal.Release(pointer);
            }
        }

        query = manager = context11 = device11 = device9 = d3d9 = IntPtr.Zero;
    }

    private void Start()
    {
        Check(MFStartup(MediaFoundation.Version, 0));
        Mpeg2DecoderRegistration.EnsureRegistered();

        // Direct3D 11 with video support (the engine's video processor) on the video card, else Windows' software device.
        const int bgraAndVideo = 0x20 | 0x800;
        var hr = D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, bgraAndVideo, IntPtr.Zero, 0, 7, out device11, out _, out context11);
        if (hr < 0)
        {
            Check(D3D11CreateDevice(IntPtr.Zero, 5, IntPtr.Zero, bgraAndVideo, IntPtr.Zero, 0, 7, out device11, out _, out context11));
        }

        Check(Marshal.QueryInterface(device11, in Multithread10Id, out var multithread));
        Call(multithread, 5, 1); // SetMultithreadProtected(TRUE): the engine uses the device from its threads
        Marshal.Release(multithread);

        var queryDescription = stackalloc int[2]; // D3D11_QUERY_EVENT, no flags
        IntPtr created;
        Check(Call(device11, 24, (IntPtr)queryDescription, (IntPtr)(&created)));
        query = created;

        Check(MFCreateDXGIDeviceManager(out var token, out manager));
        Check(Call(manager, 7, device11, (nint)token)); // ResetDevice

        Check(Direct3DCreate9Ex(32, out d3d9));
        var parameters = new PresentParameters
        {
            BackBufferWidth = 1,
            BackBufferHeight = 1,
            BackBufferCount = 1,
            SwapEffect = 1, // discard
            DeviceWindow = GetDesktopWindow(),
            Windowed = 1,
        };
        const int hardwareMultithreadedFpu = 0x40 | 0x4 | 0x2;
        IntPtr createdDevice;
        Check(Call(d3d9, 20, 0, 1, parameters.DeviceWindow, hardwareMultithreadedFpu, (IntPtr)(&parameters), IntPtr.Zero, (IntPtr)(&createdDevice)));
        device9 = createdDevice;

        Check(MediaFoundation.MFCreateAttributes(out var attributes, 3));
        try
        {
            Check(attributes.SetUnknown(EngineCallback, notify));
            Check(attributes.SetUnknown(EngineDxgiManager, Marshal.GetObjectForIUnknown(manager)));
            Check(attributes.SetUINT32(EngineVideoOutputFormat, DxgiFormatB8G8R8A8));
            var factory = (IMFMediaEngineClassFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(EngineClassFactory, throwOnError: true)!)!;
            try
            {
                Check(factory.CreateInstance(0, attributes, out var created2));
                engine = created2;
            }
            finally
            {
                Marshal.ReleaseComObject(factory);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(attributes);
        }

        engine.SetAutoPlay(false);
        engine.SetPreload(4); // automatic: open and show the first frame without playing
    }

    private (int Width, int Height) DisplayFor(int width, int height)
    {
        // The native size is already the size on screen (720 x 576 PAL 4:3 comes as 768 x 576); the ratio is the picture's.
        if (engine!.GetVideoAspectRatio(out var x, out var y) >= 0)
        {
            AspectRatio = (x, y);
        }

        return ((width + 1) & ~1, (height + 1) & ~1);
    }

    private void CreateSurfaces(int width, int height)
    {
        ReleaseSurfaces();
        var desc = new TextureDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = DxgiFormatB8G8R8A8,
            SampleCount = 1,
            Usage = 0,
            BindFlags = 0x20 | 0x8, // render target, shader resource
            MiscFlags = 0x2, // shared
        };
        IntPtr created;
        Check(Call(device11, 5, (IntPtr)(&desc), IntPtr.Zero, (IntPtr)(&created)));
        texture11 = created;

        Check(Marshal.QueryInterface(texture11, in DxgiResourceId, out var resource));
        IntPtr shared;
        try
        {
            Check(Call(resource, 8, (IntPtr)(&shared)));
        }
        finally
        {
            Marshal.Release(resource);
        }

        IntPtr texture;
        const int renderTarget = 1;
        Check(Call(device9, 23, width, height, 1, renderTarget, D3D9FormatA8R8G8B8, 0, (IntPtr)(&texture), (IntPtr)(&shared)));
        texture9 = texture;
        IntPtr surface;
        Check(Call(texture9, 18, 0, (IntPtr)(&surface)));
        surface9 = surface;
        textureWidth = width;
        textureHeight = height;
    }

    private void ReleaseSurfaces()
    {
        foreach (var pointer in new[] { surface9, texture9, texture11 })
        {
            if (pointer != IntPtr.Zero)
            {
                Marshal.Release(pointer);
            }
        }

        surface9 = texture9 = texture11 = IntPtr.Zero;
    }

    private void ReleaseSource()
    {
        startKnown = false;
        startOffset = 0;
        sourceStream?.Dispose();
        sourceStream = null;
    }

    private void Raise(int code, IntPtr first, int second)
    {
        MediaEngineEvent? translated = code switch
        {
            10 => MediaEngineEvent.Opened,
            11 => MediaEngineEvent.FirstFrame,
            13 => MediaEngineEvent.Playing,
            9 => MediaEngineEvent.Paused,
            17 => MediaEngineEvent.Seeked,
            19 => MediaEngineEvent.Ended,
            21 => MediaEngineEvent.DurationChanged,
            MediaErrorEvent => MediaEngineEvent.Failed,
            _ => null,
        };
        if (code == MediaErrorEvent)
        {
            ErrorText = $"Media engine error {(long)first}, 0x{second:X8}";
        }

        if (translated is { } value)
        {
            EventRaised?.Invoke(value);
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, this);

    private static void Check(int hr)
    {
        if (hr < 0)
        {
            Marshal.ThrowExceptionForHR(hr);
        }
    }

    // Calls into a COM object's vtable by slot (Direct3D, which has no type library to import). Every argument is passed
    // pointer-sized: integers and pointers alike take one register or stack slot in the Windows calling conventions.
    private static int Call(IntPtr self, int slot)
        => ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(self, slot))(self);

    private static int Call(IntPtr self, int slot, nint a0)
        => ((delegate* unmanaged[Stdcall]<IntPtr, nint, int>)Slot(self, slot))(self, a0);

    private static int Call(IntPtr self, int slot, nint a0, nint a1)
        => ((delegate* unmanaged[Stdcall]<IntPtr, nint, nint, int>)Slot(self, slot))(self, a0, a1);

    private static int Call(IntPtr self, int slot, nint a0, nint a1, nint a2)
        => ((delegate* unmanaged[Stdcall]<IntPtr, nint, nint, nint, int>)Slot(self, slot))(self, a0, a1, a2);

    private static int Call(IntPtr self, int slot, nint a0, nint a1, nint a2, nint a3)
        => ((delegate* unmanaged[Stdcall]<IntPtr, nint, nint, nint, nint, int>)Slot(self, slot))(self, a0, a1, a2, a3);

    private static int Call(IntPtr self, int slot, nint a0, nint a1, nint a2, nint a3, nint a4)
        => ((delegate* unmanaged[Stdcall]<IntPtr, nint, nint, nint, nint, nint, int>)Slot(self, slot))(self, a0, a1, a2, a3, a4);

    private static int Call(IntPtr self, int slot, nint a0, nint a1, nint a2, nint a3, nint a4, nint a5)
        => ((delegate* unmanaged[Stdcall]<IntPtr, nint, nint, nint, nint, nint, nint, int>)Slot(self, slot))(self, a0, a1, a2, a3, a4, a5);

    private static int Call(IntPtr self, int slot, nint a0, nint a1, nint a2, nint a3, nint a4, nint a5, nint a6)
        => ((delegate* unmanaged[Stdcall]<IntPtr, nint, nint, nint, nint, nint, nint, nint, int>)Slot(self, slot))(self, a0, a1, a2, a3, a4, a5, a6);

    private static int Call(IntPtr self, int slot, nint a0, nint a1, nint a2, nint a3, nint a4, nint a5, nint a6, nint a7)
        => ((delegate* unmanaged[Stdcall]<IntPtr, nint, nint, nint, nint, nint, nint, nint, nint, int>)Slot(self, slot))(self, a0, a1, a2, a3, a4, a5, a6, a7);

    private static IntPtr Slot(IntPtr self, int slot) => (*(IntPtr**)self)[slot];

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFStartup(int version, int flags);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateDXGIDeviceManager(out uint token, out IntPtr manager);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateMFByteStreamOnStream(IntPtr stream, out IntPtr byteStream);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, int flags, IntPtr featureLevels, int levels, int sdkVersion, out IntPtr device, out int level, out IntPtr context);

    [DllImport("d3d9.dll", ExactSpelling = true)]
    private static extern int Direct3DCreate9Ex(int sdkVersion, out IntPtr direct3D);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetDesktopWindow();

    [StructLayout(LayoutKind.Sequential)]
    private struct TextureDescription
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public int Format;
        public uint SampleCount;
        public uint SampleQuality;
        public int Usage;
        public uint BindFlags;
        public uint CpuAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MappedSubresource
    {
        public IntPtr Data;
        public uint RowPitch;
        public uint DepthPitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PresentParameters
    {
        public uint BackBufferWidth;
        public uint BackBufferHeight;
        public int BackBufferFormat;
        public uint BackBufferCount;
        public int MultiSampleType;
        public uint MultiSampleQuality;
        public int SwapEffect;
        public IntPtr DeviceWindow;
        public int Windowed;
        public int EnableAutoDepthStencil;
        public int AutoDepthStencilFormat;
        public uint Flags;
        public uint FullScreenRefreshRate;
        public uint PresentationInterval;
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class Notify : IMFMediaEngineNotify
    {
        private readonly WeakReference<MediaEnginePlayer> owner;

        public Notify(MediaEnginePlayer player)
        {
            owner = new WeakReference<MediaEnginePlayer>(player);
        }

        public int EventNotify(int code, IntPtr first, int second)
        {
            if (owner.TryGetTarget(out var player))
            {
                player.Raise(code, first, second);
            }

            return 0;
        }
    }
}

[StructLayout(LayoutKind.Sequential)]
internal struct MediaEnginePlayerRect
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
}

[ComImport]
[Guid("fee7c112-e776-42b5-9bbf-0048524e2bd5")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFMediaEngineNotify
{
    [PreserveSig] int EventNotify(int code, IntPtr first, int second);
}

[ComImport]
[Guid("4d645ace-26aa-4688-9be1-df3516990b93")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFMediaEngineClassFactory
{
    [PreserveSig] int CreateInstance(int flags, MfAttributes attributes, out IMFMediaEngine engine);
}

[ComImport]
[Guid("98a1b0bb-03eb-4935-ae7c-93c1fa0e1c93")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFMediaEngine
{
    [PreserveSig] int GetError(out IntPtr error);
    [PreserveSig] int SetErrorCode(int error);
    [PreserveSig] int SetSourceElements(IntPtr elements);
    [PreserveSig] int SetSource([MarshalAs(UnmanagedType.BStr)] string url);
    [PreserveSig] int GetCurrentSource(out IntPtr url);
    [PreserveSig] ushort GetNetworkState();
    [PreserveSig] int GetPreload();
    [PreserveSig] int SetPreload(int preload);
    [PreserveSig] int GetBuffered(out IntPtr ranges);
    [PreserveSig] int Load();
    [PreserveSig] int CanPlayType([MarshalAs(UnmanagedType.BStr)] string type, out int answer);
    [PreserveSig] ushort GetReadyState();
    [PreserveSig] [return: MarshalAs(UnmanagedType.Bool)] bool IsSeeking();
    [PreserveSig] double GetCurrentTime();
    [PreserveSig] int SetCurrentTime(double seconds);
    [PreserveSig] double GetStartTime();
    [PreserveSig] double GetDuration();
    [PreserveSig] [return: MarshalAs(UnmanagedType.Bool)] bool IsPaused();
    [PreserveSig] double GetDefaultPlaybackRate();
    [PreserveSig] int SetDefaultPlaybackRate(double rate);
    [PreserveSig] double GetPlaybackRate();
    [PreserveSig] int SetPlaybackRate(double rate);
    [PreserveSig] int GetPlayed(out IntPtr played);
    [PreserveSig] int GetSeekable(out IntPtr seekable);
    [PreserveSig] [return: MarshalAs(UnmanagedType.Bool)] bool IsEnded();
    [PreserveSig] [return: MarshalAs(UnmanagedType.Bool)] bool GetAutoPlay();
    [PreserveSig] int SetAutoPlay([MarshalAs(UnmanagedType.Bool)] bool autoPlay);
    [PreserveSig] [return: MarshalAs(UnmanagedType.Bool)] bool GetLoop();
    [PreserveSig] int SetLoop([MarshalAs(UnmanagedType.Bool)] bool loop);
    [PreserveSig] int Play();
    [PreserveSig] int Pause();
    [PreserveSig] [return: MarshalAs(UnmanagedType.Bool)] bool GetMuted();
    [PreserveSig] int SetMuted([MarshalAs(UnmanagedType.Bool)] bool muted);
    [PreserveSig] double GetVolume();
    [PreserveSig] int SetVolume(double volume);
    [PreserveSig] [return: MarshalAs(UnmanagedType.Bool)] bool HasVideo();
    [PreserveSig] [return: MarshalAs(UnmanagedType.Bool)] bool HasAudio();
    [PreserveSig] int GetNativeVideoSize(out int width, out int height);
    [PreserveSig] int GetVideoAspectRatio(out int x, out int y);
    [PreserveSig] int Shutdown();
    [PreserveSig] int TransferVideoFrame(IntPtr destination, IntPtr sourceRect, ref MediaEnginePlayerRect destinationRect, ref uint borderColor);
    [PreserveSig] int OnVideoStreamTick(out long presentationTime);
}
