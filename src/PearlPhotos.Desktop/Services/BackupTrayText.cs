using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// T114, the mock: the tray's line about the copies says each place in a few words, the one that needs a look first:
/// "Seagate: 320 files wait · The copy on E: is in order".
/// </summary>
public static class BackupTrayText
{
    public static string Line(IReadOnlyList<PhotoBackupStatus> statuses, bool paused)
    {
        var parts = statuses
            .Where(status => status.Destination.IsEnabled)
            .OrderBy(status => status.State switch
            {
                PhotoBackupState.Error => 0,
                PhotoBackupState.LowSpace => 1,
                PhotoBackupState.Waiting => 2,
                PhotoBackupState.Copying => 3,
                _ => 4
            })
            .Select(status => Part(status, paused))
            .Where(part => part.Length > 0)
            .ToList();
        return string.Join(" · ", parts);
    }

    /// <summary>
    /// The backups' line at the bottom left ends with the time left once it is known: " · 4 h left" (other work keeps its
    /// own line).
    /// </summary>
    public static string SidebarLeft(BackgroundActivity activity)
    {
        if (activity.Kind != BackgroundActivityFeed.Kinds.Backups || activity.IsPaused || activity.Remaining is not { } left || left <= TimeSpan.Zero)
        {
            return "";
        }

        var minutes = (int)Math.Ceiling(left.TotalMinutes);
        return " · " + (minutes < 60
            ? PearlText.Format(Strings.BackupsScreen_SidebarLeftMinutes, Math.Max(1, minutes))
            : PearlText.Format(Strings.BackupsScreen_SidebarLeftHours, (int)Math.Round(left.TotalHours)));
    }

    private static string Part(PhotoBackupStatus status, bool paused)
    {
        var name = BackupPlaceViewModel.ShortNameOf(status.Destination);
        // "Seagate:" and "E:" (a drive letter has its colon already).
        var label = name.EndsWith(':') ? name : name + ":";
        return status.State switch
        {
            PhotoBackupState.AllCopied => PearlText.Format(Strings.BackupsScreen_TrayInOrder, name),
            PhotoBackupState.Copying when paused => PearlText.Format(Strings.BackupsScreen_TrayPaused, label),
            PhotoBackupState.Copying => PearlText.Format(Strings.BackupsScreen_TrayCopying, label, status.FilesDone, status.FilesToCopy),
            PhotoBackupState.Waiting => PearlText.Plural(Strings.BackupsScreen_TrayWaiting, status.FilesWaiting, label),
            PhotoBackupState.LowSpace => PearlText.Format(Strings.BackupsScreen_TrayLowSpace, label),
            PhotoBackupState.Error => PearlText.Format(Strings.BackupsScreen_TrayStopped, label),
            _ => ""
        };
    }
}
