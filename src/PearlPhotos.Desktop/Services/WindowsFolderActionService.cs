using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

public sealed class WindowsFolderActionService : IFolderActionService
{
    private readonly Action<ProcessStartInfo> startProcess;

    public WindowsFolderActionService()
        : this(startInfo => Process.Start(startInfo))
    {
    }

    public WindowsFolderActionService(Action<ProcessStartInfo> startProcess)
    {
        this.startProcess = startProcess ?? throw new ArgumentNullException(nameof(startProcess));
    }

    public void OpenFolder(string absoluteFolderPath)
    {
        if (string.IsNullOrWhiteSpace(absoluteFolderPath) || !Directory.Exists(absoluteFolderPath))
        {
            throw new DirectoryNotFoundException(PearlText.Format(Strings.Media_FolderNotThere, absoluteFolderPath));
        }

        startProcess(new ProcessStartInfo
        {
            FileName = WindowsExplorer.ExecutablePath,
            Arguments = $"\"{Path.GetFullPath(absoluteFolderPath)}\"",
            UseShellExecute = true
        });
    }

    public void OpenDocument(string absoluteFilePath)
    {
        if (string.IsNullOrWhiteSpace(absoluteFilePath) || !File.Exists(absoluteFilePath))
        {
            throw new FileNotFoundException(Strings.Media_DocumentNotThere, absoluteFilePath);
        }

        try
        {
            startProcess(new ProcessStartInfo { FileName = absoluteFilePath, UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            // No app for Markdown on this PC: Notepad reads it as plain text.
            startProcess(new ProcessStartInfo { FileName = "notepad.exe", Arguments = $"\"{absoluteFilePath}\"", UseShellExecute = true });
        }
    }

    public void CopyText(string text) => Clipboard.SetText(text);
}
