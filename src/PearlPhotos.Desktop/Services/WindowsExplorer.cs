using System.IO;

namespace PearlPhotos.Desktop;

/// <summary>
/// Explorer by its full path in the Windows folder (T91): a bare "explorer.exe" may be looked up in the current folder
/// first when it is started without the shell.
/// </summary>
internal static class WindowsExplorer
{
    public static string ExecutablePath { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
}
