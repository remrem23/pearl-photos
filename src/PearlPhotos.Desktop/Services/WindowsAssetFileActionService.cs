using System.Diagnostics;
using System.Collections.Specialized;
using System.IO;
using System.Windows;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

public sealed class WindowsAssetFileActionService : IAssetFileActionService
{
    private static readonly PearlPhotos.Import.SupportedMediaTypePolicy MediaTypes = new();

    private readonly Action<ProcessStartInfo> startProcess;

    public WindowsAssetFileActionService()
        : this(startInfo => Process.Start(startInfo))
    {
    }

    public WindowsAssetFileActionService(Action<ProcessStartInfo> startProcess)
    {
        this.startProcess = startProcess ?? throw new ArgumentNullException(nameof(startProcess));
    }

    public void RevealInExplorer(string absoluteFilePath)
    {
        var path = RequireExistingFile(absoluteFilePath);
        startProcess(new ProcessStartInfo
        {
            FileName = WindowsExplorer.ExecutablePath,
            Arguments = $"/select,\"{path}\"",
            UseShellExecute = true
        });
    }

    /// <summary>
    /// Opens a photo or video in its Windows app. Nothing else (T91): the path comes from the catalog, and a changed or
    /// foreign catalog could point at a program or a shortcut, which the shell would run.
    /// </summary>
    public void OpenFile(string absoluteFilePath)
    {
        var path = RequireExistingFile(absoluteFilePath);
        if (!MediaTypes.IsSupported(path))
        {
            throw new InvalidOperationException(Strings.Media_OpensPhotosAndVideosOnly);
        }

        startProcess(new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = true
        });
    }

    public void CopyFileToClipboard(string absoluteFilePath)
    {
        var path = RequireExistingFile(absoluteFilePath);
        var files = new StringCollection { path };
        Clipboard.SetFileDropList(files);
    }

    public void CopyPathToClipboard(string absoluteFilePath)
    {
        var path = RequireExistingFile(absoluteFilePath);
        Clipboard.SetText(path);
    }

    public string ExportCopy(string absoluteFilePath, string destinationFolder, string preferredFilename)
    {
        var source = RequireExistingFile(absoluteFilePath);
        if (string.IsNullOrWhiteSpace(destinationFolder) || !Directory.Exists(destinationFolder))
        {
            throw new DirectoryNotFoundException(Strings.Media_ChooseExistingExportFolder);
        }

        var filename = Path.GetFileName(preferredFilename);
        if (string.IsNullOrWhiteSpace(filename))
        {
            filename = Path.GetFileName(source);
        }

        var destination = GetUniqueDestination(Path.Combine(destinationFolder, filename));
        File.Copy(source, destination, overwrite: false);
        return destination;
    }

    private static string RequireExistingFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            throw new FileNotFoundException(Strings.Media_OriginalMissingOrOffline, path);
        }

        return Path.GetFullPath(path);
    }

    private static string GetUniqueDestination(string path)
    {
        if (!File.Exists(path))
        {
            return path;
        }

        var directory = Path.GetDirectoryName(path) ?? throw new InvalidOperationException(Strings.Media_ExportDestinationInvalid);
        var stem = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (var index = 2; ; index++)
        {
            var candidate = Path.Combine(directory, $"{stem} ({index}){extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }
    }
}
