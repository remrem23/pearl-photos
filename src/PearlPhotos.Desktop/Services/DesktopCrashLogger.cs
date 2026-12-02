using System.IO;
using System.Text;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

public static class DesktopCrashLogger
{
    private static readonly object SyncRoot = new();
    private static string? libraryPath;
    private static string? currentAction;
    private static bool isIPhoneScanActive;

    public static void SetLibraryPath(string? path)
    {
        lock (SyncRoot)
        {
            libraryPath = string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
        }
    }

    public static void SetCurrentAction(string? action)
    {
        lock (SyncRoot)
        {
            currentAction = string.IsNullOrWhiteSpace(action) ? null : action;
        }
    }

    public static void SetIPhoneScanActive(bool active)
    {
        lock (SyncRoot)
        {
            isIPhoneScanActive = active;
        }
    }

    public static string? Write(string eventCode, Exception exception)
    {
        string? root;
        string? action;
        bool iphoneActive;
        lock (SyncRoot)
        {
            root = libraryPath;
            action = currentAction;
            iphoneActive = isIPhoneScanActive;
        }

        // T110: in the work log too, written at once (the process may be about to end).
        PearlLog.Error("crash", $"{eventCode} (action: {action ?? "-"}; iPhone scan: {iphoneActive})", exception);
        PearlLog.Flush();

        var directory = root is not null
            ? Path.Combine(root, "Logs", "DesktopCrashes")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PearlPhotos", "Logs", "DesktopCrashes");
        var filename = $"desktop-crash-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss-fff}.log";
        var builder = new StringBuilder()
            .AppendLine($"timestamp_utc={DateTimeOffset.UtcNow:O}")
            .AppendLine($"event_code={eventCode}")
            .AppendLine($"current_action={action ?? "-"}")
            .AppendLine($"iphone_scan_active={iphoneActive}")
            .AppendLine($"exception_type={exception.GetType().FullName}")
            .AppendLine($"message={exception.Message}")
            .AppendLine("stack_trace:")
            .AppendLine(exception.ToString());
        var contents = builder.ToString();
        var fallbackDirectory = Path.Combine(Path.GetTempPath(), "PearlPhotos", "Logs", "DesktopCrashes");

        return WriteToDirectories(directory, fallbackDirectory, filename, contents);
    }

    internal static string? WriteToDirectories(string preferredDirectory, string fallbackDirectory, string filename, string contents)
    {
        var preferredPath = TryWriteToDirectory(preferredDirectory, filename, contents);
        if (preferredPath is not null)
        {
            return preferredPath;
        }

        if (string.Equals(preferredDirectory, fallbackDirectory, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return TryWriteToDirectory(fallbackDirectory, filename, contents);
    }

    private static string? TryWriteToDirectory(string directory, string filename, string contents)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, filename);
            File.WriteAllText(path, contents);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }
}
