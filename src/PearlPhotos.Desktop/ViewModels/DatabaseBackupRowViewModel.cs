using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

/// <summary>A catalog backup in Settings → Backups: when (local time, in words), its kind and size; the file name in the tooltip.</summary>
public sealed class DatabaseBackupRowViewModel
{
    public DatabaseBackupRowViewModel(DatabaseBackupInfo backup)
    {
        FileName = System.IO.Path.GetFileName(backup.BackupFilePath);
        BackupFilePath = backup.BackupFilePath;
        CreatedAtUtc = backup.CreatedAtUtc;
        CreatedAt = DesktopMetadataFormatter.FormatDayAndTime(backup.CreatedAtUtc, DateTimeOffset.Now);
        Size = DesktopMetadataFormatter.FormatFileSize(backup.SizeBytes);
        SchemaVersion = backup.SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Kind = backup.Kind;
    }

    public string FileName { get; }

    public string BackupFilePath { get; }

    public DateTimeOffset CreatedAtUtc { get; }

    /// <summary>"Today · 14:03", "24 October 2026 · 14:03" (local time; the file name carries UTC).</summary>
    public string CreatedAt { get; }

    public string Size { get; }

    public string SchemaVersion { get; }

    /// <summary>Manual, Automatic, Before update, Before cleanup, Before restore or Before recovery.</summary>
    public string Kind { get; }

    public string ToolTip => $"{FileName} ({Size})";
}
