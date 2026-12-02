using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace PearlPhotos.Desktop;

/// <summary>
/// Windows' own "Open with" dialog for one file (T99): the person picks a program that can show it. The option to make
/// that program the default for the file type is hidden, so nothing in Windows' settings changes; Pearl itself never
/// installs or suggests anything.
/// </summary>
public static class WindowsOpenWith
{
    public static void Show(string path)
    {
        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive) is { } active
            ? new WindowInteropHelper(active).Handle
            : IntPtr.Zero;
        var info = new OpenAsInfo { File = path, Flags = OaifExec | OaifHideRegistration };
        _ = SHOpenWithDialog(owner, ref info);
    }

    private const int OaifExec = 0x00000004;
    private const int OaifHideRegistration = 0x00000020;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenAsInfo
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string File;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string? Class;

        public int Flags;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHOpenWithDialog(IntPtr parent, ref OpenAsInfo info);
}
