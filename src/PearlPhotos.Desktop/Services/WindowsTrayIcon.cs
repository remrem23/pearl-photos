using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

/// <summary>The tray icon as the controller sees it (T123): tests give a fake one.</summary>
public interface ITrayIcon : IDisposable
{
    /// <summary>Double click (or Enter on the icon): open the window.</summary>
    event EventHandler? OpenRequested;

    /// <summary>Right click (or the menu key): the menu, at this point on screen in device-independent units.</summary>
    event EventHandler<Point>? MenuRequested;

    void Show(string toolTip);

    void SetToolTip(string toolTip);

    /// <summary>A Windows notification from the icon (shown once, the first time Pearl goes to the tray).</summary>
    void ShowNotification(string title, string text);
}

/// <summary>
/// Pearl's icon in the notification area (T123), with Shell_NotifyIcon and a hidden window for its messages; no
/// Windows Forms. It comes back when Explorer restarts (TaskbarCreated). The picture is the exe's icon file
/// (Assets/Brand/PearlPhotos.ico, when the build has it) or, until then, Pearl's logo.
/// </summary>
internal sealed class WindowsTrayIcon : ITrayIcon
{
    private const int CallbackMessage = 0x8000 + 0x51; // WM_APP + 0x51
    private const int NimAdd = 0, NimModify = 1, NimDelete = 2, NimSetVersion = 4;
    private const int NifMessage = 0x1, NifIcon = 0x2, NifTip = 0x4, NifInfo = 0x10, NifShowTip = 0x80;
    private const int NiifUser = 0x4, NiifLargeIcon = 0x20;
    private const int NotifyIconVersion4 = 4;
    private const int WmContextMenu = 0x007B, WmLButtonDblClk = 0x0203, NinKeySelect = 0x0401;

    private static readonly int TaskbarCreated = RegisterWindowMessage("TaskbarCreated");

    private readonly HwndSource window;
    private readonly IntPtr icon;
    private string toolTip = "Pearl Photos";
    private bool added;
    private bool disposed;

    public WindowsTrayIcon()
    {
        window = new HwndSource(new HwndSourceParameters("Pearl Photos tray") { Width = 0, Height = 0, WindowStyle = 0 });
        window.AddHook(WndProc);
        icon = LoadIcon();
    }

    public event EventHandler? OpenRequested;

    public event EventHandler<Point>? MenuRequested;

    /// <summary>The hidden window: the menu brings it to the front first, so a click elsewhere closes the menu.</summary>
    public IntPtr Handle => window.Handle;

    public void Show(string text)
    {
        toolTip = text;
        Add();
    }

    public void SetToolTip(string text)
    {
        if (string.Equals(text, toolTip, StringComparison.Ordinal))
        {
            return;
        }

        toolTip = text;
        if (added)
        {
            var data = NewData(NifTip | NifShowTip);
            Shell_NotifyIcon(NimModify, ref data);
        }
    }

    public void ShowNotification(string title, string text)
    {
        if (!added)
        {
            return;
        }

        var data = NewData(NifInfo);
        data.szInfoTitle = Trim(title, 63);
        data.szInfo = Trim(text, 255);
        data.dwInfoFlags = NiifUser | NiifLargeIcon;
        data.hBalloonIcon = icon;
        Shell_NotifyIcon(NimModify, ref data);
    }

    /// <summary>Brings the hidden window to the front (for the menu: Windows closes it on a click elsewhere then).</summary>
    public void PrepareForMenu() => SetForegroundWindow(window.Handle);

    private void Add()
    {
        var data = NewData(NifMessage | NifIcon | NifTip | NifShowTip);
        added = Shell_NotifyIcon(NimAdd, ref data);
        if (!added)
        {
            // Left over from a Pearl that crashed: taken back.
            Shell_NotifyIcon(NimDelete, ref data);
            added = Shell_NotifyIcon(NimAdd, ref data);
        }

        if (added)
        {
            data.uTimeoutOrVersion = NotifyIconVersion4;
            Shell_NotifyIcon(NimSetVersion, ref data);
            PearlLog.Info("tray", "Tray icon added.");
        }
        else
        {
            PearlLog.Warning("tray", "The tray icon could not be added.");
        }
    }

    private NotifyIconData NewData(int flags) => new()
    {
        cbSize = Marshal.SizeOf<NotifyIconData>(),
        hWnd = window.Handle,
        uID = 1,
        uFlags = flags,
        uCallbackMessage = CallbackMessage,
        hIcon = icon,
        szTip = Trim(toolTip, 127),
        szInfo = "",
        szInfoTitle = ""
    };

    private IntPtr WndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == CallbackMessage)
        {
            // NOTIFYICON_VERSION_4: the event in lParam's low word, the point in wParam (physical pixels).
            var notification = (int)(lParam.ToInt64() & 0xFFFF);
            if (notification is WmLButtonDblClk or NinKeySelect)
            {
                OpenRequested?.Invoke(this, EventArgs.Empty);
                handled = true;
            }
            else if (notification == WmContextMenu)
            {
                var x = (short)(wParam.ToInt64() & 0xFFFF);
                var y = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
                var scale = VisualTreeHelper.GetDpi(new DrawingVisual());
                var dpi = window.CompositionTarget?.TransformFromDevice;
                var point = dpi is { } transform ? transform.Transform(new Point(x, y)) : new Point(x / scale.DpiScaleX, y / scale.DpiScaleY);
                MenuRequested?.Invoke(this, point);
                handled = true;
            }
        }
        else if (message == TaskbarCreated && TaskbarCreated != 0)
        {
            // Explorer started again: the icon is put back.
            added = false;
            Add();
        }

        return IntPtr.Zero;
    }

    /// <summary>The icon at the tray's size: from PearlPhotos.ico when the build has it, else from the logo.</summary>
    private static IntPtr LoadIcon()
    {
        var size = Math.Max(16, GetSystemMetrics(49)); // SM_CXSMICON, at the system's DPI
        try
        {
            if (TryReadResource("Assets/Brand/PearlPhotos.ico") is { } ico && FromIcoFile(ico, size) is { } fromIco && fromIco != IntPtr.Zero)
            {
                return fromIco;
            }

            if (TryReadResource("Assets/Brand/logo.png") is { } png)
            {
                return FromPicture(png, size);
            }
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or InvalidOperationException or COMException)
        {
            PearlLog.Warning("tray", "The tray icon's picture could not be read.", ex);
        }

        return IntPtr.Zero;
    }

    private static byte[]? TryReadResource(string path)
    {
        try
        {
            var info = Application.GetResourceStream(new Uri($"pack://application:,,,/PearlPhotos.Desktop;component/{path}", UriKind.Absolute));
            if (info is null)
            {
                return null;
            }

            using var stream = info.Stream;
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>The .ico's image nearest above <paramref name="size"/> (PNG or bitmap inside), as an icon.</summary>
    private static IntPtr? FromIcoFile(byte[] ico, int size)
    {
        if (ico.Length < 6 || BitConverter.ToUInt16(ico, 2) != 1)
        {
            return null;
        }

        var count = BitConverter.ToUInt16(ico, 4);
        int bestOffset = -1, bestLength = 0, bestSide = int.MaxValue, largestSide = 0, largestOffset = -1, largestLength = 0;
        for (var index = 0; index < count && 6 + index * 16 + 16 <= ico.Length; index++)
        {
            var entry = 6 + index * 16;
            var side = ico[entry] == 0 ? 256 : ico[entry];
            var length = BitConverter.ToInt32(ico, entry + 8);
            var offset = BitConverter.ToInt32(ico, entry + 12);
            if (offset < 0 || length <= 0 || offset + length > ico.Length)
            {
                continue;
            }

            if (side >= size && side < bestSide)
            {
                (bestSide, bestOffset, bestLength) = (side, offset, length);
            }

            if (side > largestSide)
            {
                (largestSide, largestOffset, largestLength) = (side, offset, length);
            }
        }

        if (bestOffset < 0)
        {
            (bestOffset, bestLength) = (largestOffset, largestLength);
        }

        if (bestOffset < 0)
        {
            return null;
        }

        var image = new byte[bestLength];
        Array.Copy(ico, bestOffset, image, 0, bestLength);
        return CreateIconFromResourceEx(image, image.Length, true, 0x00030000, size, size, 0);
    }

    /// <summary>A picture made into a square icon of <paramref name="size"/> (PNG inside, as Windows reads it).</summary>
    private static IntPtr FromPicture(byte[] picture, int size)
    {
        var source = BitmapFrame.Create(new MemoryStream(picture), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            var scale = Math.Min(size / (double)source.PixelWidth, size / (double)source.PixelHeight);
            var width = source.PixelWidth * scale;
            var height = source.PixelHeight * scale;
            context.DrawImage(source, new Rect((size - width) / 2, (size - height) / 2, width, height));
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var png = new MemoryStream();
        encoder.Save(png);
        var bytes = png.ToArray();
        return CreateIconFromResourceEx(bytes, bytes.Length, true, 0x00030000, size, size, 0);
    }

    private static string Trim(string text, int max) => text.Length <= max ? text : text[..max];

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        if (added)
        {
            var data = NewData(0);
            Shell_NotifyIcon(NimDelete, ref data);
            added = false;
        }

        window.RemoveHook(WndProc);
        window.Dispose();
        if (icon != IntPtr.Zero)
        {
            DestroyIcon(icon);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public int uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIcon(int message, ref NotifyIconData data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateIconFromResourceEx(byte[] bits, int length, [MarshalAs(UnmanagedType.Bool)] bool icon, int version, int width, int height, int flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);
}
