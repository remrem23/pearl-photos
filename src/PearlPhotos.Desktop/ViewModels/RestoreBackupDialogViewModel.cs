using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// "Restore this backup?" (T50): what happens when a catalog backup is restored, said before anything happens. The
/// catalog goes back to the backup's moment, later changes in Pearl go, the files do not change, and the catalog of now
/// is kept first as a "Before restore" backup.
/// </summary>
public sealed class RestoreBackupDialogViewModel
{
    public RestoreBackupDialogViewModel(string backupPath, DateTimeOffset createdAtUtc, string kind, string size, DateTimeOffset now)
    {
        BackupPath = backupPath;
        When = DesktopMetadataFormatter.FormatDayAndTime(createdAtUtc, now);
        var day = DesktopMetadataFormatter.FormatDayWords(createdAtUtc, now);
        isRelativeDay = day == Strings.Format_Today || day == Strings.Format_Yesterday;
        Kind = kind;
        Size = size;
    }

    private readonly bool isRelativeDay;

    public string BackupPath { get; }

    public string Title => Strings.Restore_DialogTitle;

    /// <summary>"Today · 14:03" or "24 October 2026 · 14:03".</summary>
    public string When { get; }

    public string Kind { get; }

    public string Size { get; }

    public string BackupLine => $"{When} · {Kind} · {Size}";

    /// <summary>"…how it was today at 14:03" (a word for the day, in the sentence's case), "…how it was on 24 October 2026 at 14:03".</summary>
    public string WhatHappens
    {
        get
        {
            var moment = When.Replace(" · ", " " + Strings.Restore_At + " ", StringComparison.Ordinal);
            return isRelativeDay
                ? PearlText.Format(Strings.Restore_WhatHappensRelative, char.ToLower(moment[0], System.Globalization.CultureInfo.CurrentUICulture) + moment[1..])
                : PearlText.Format(Strings.Restore_WhatHappens, moment);
        }
    }

    public string WhatIsLost => Strings.Restore_WhatIsLost;

    public string FilesStay => Strings.Restore_FilesStay;

    public string CanChangeMind => Strings.Restore_CanChangeMind;

    public string Reopens => Strings.Restore_Reopens;

    public string ConfirmText => Strings.Restore_Confirm;
}
