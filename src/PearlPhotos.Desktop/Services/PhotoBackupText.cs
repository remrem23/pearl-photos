using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>The words for a place's state (T114, item 7), the same in Settings → Backups and in the tray.</summary>
public static class PhotoBackupText
{
    /// <summary>"All copied", "Copying: 120 of 1,840 (2.4 GB)", "1,840 files waiting — the drive is not connected"…</summary>
    public static string State(PhotoBackupStatus status) => status.State switch
    {
        PhotoBackupState.AllCopied => Strings.Backup_StateAllCopied,
        PhotoBackupState.Copying => PearlText.Format(Strings.Backup_StateCopying, status.FilesDone, status.FilesToCopy, DesktopMetadataFormatter.FormatFileSize(status.BytesToCopy)),
        PhotoBackupState.Waiting => PearlText.Plural(Strings.Backup_StateWaiting, status.FilesWaiting),
        PhotoBackupState.LowSpace => Strings.Backup_StateLowSpace,
        PhotoBackupState.Error => PearlText.Format(Strings.Backup_StateError, status.Error ?? ""),
        PhotoBackupState.Paused => Strings.Backup_StatePaused,
        _ => Strings.Backup_StateNotLookedYet
    };

    /// <summary>"Last full check: 6 Nov 2026 14:02", or "Not fully copied yet".</summary>
    public static string LastFullMatch(PhotoBackupStatus status)
        => status.Destination.LastFullMatchAtUtc is { } at
            ? PearlText.Format(Strings.Backup_LastFullMatch, DesktopMetadataFormatter.FormatDate(at))
            : Strings.Backup_NeverFullyMatched;

    /// <summary>One line for the tray: the place that needs a look first (error, low space, waiting), else copying, else all copied.</summary>
    public static string Tray(IReadOnlyList<PhotoBackupStatus> statuses)
    {
        var first = statuses
            .Where(status => status.Destination.IsEnabled)
            .OrderBy(status => status.State switch
            {
                PhotoBackupState.Error => 0,
                PhotoBackupState.LowSpace => 1,
                PhotoBackupState.Waiting => 2,
                PhotoBackupState.Copying => 3,
                _ => 4
            })
            .FirstOrDefault();
        return first is null ? "" : PearlText.Format(Strings.Tray_StatusBackup, State(first));
    }
}
