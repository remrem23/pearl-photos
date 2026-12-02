using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// T114, D44 2A: Library health says when the photos have no copy on another drive ("No photo copies — add a place",
/// with a way to Settings → Backups), and when a place has not been connected for a week (a dot on Library health's icon
/// and "External drive «Seagate» not connected for 7 days — 320 files wait").
/// </summary>
public sealed partial class LibraryShellViewModel
{
    /// <summary>A place away this long gets the dot and the line.</summary>
    public static readonly TimeSpan BackupAwayWarnAfter = TimeSpan.FromDays(7);

    /// <summary>Tests move the clock.</summary>
    internal Func<DateTimeOffset> BackupClock { get; set; } = () => DateTimeOffset.UtcNow;

    /// <summary>A library is open and no place for copies is set: "No photo copies — add a place".</summary>
    public bool HasNoBackupPlacesForHealth => IsBackupsEmpty;

    /// <summary>
    /// The first place away for a week or more: not connected now, and its last full copy (or, never copied in full, the
    /// day it was added) a week ago or more. Pearl does not keep when a drive was last plugged in; the last full copy
    /// is the closest it knows.
    /// </summary>
    private BackupPlaceViewModel? BackupPlaceLongAway
        => BackupPlaces.FirstOrDefault(place => place.IsEnabled && place.Status.State == PhotoBackupState.Waiting
                                                && BackupClock() - (place.Destination.LastFullMatchAtUtc ?? place.Destination.CreatedAtUtc) >= BackupAwayWarnAfter);

    public bool HasBackupPlaceLongAway => HasLibrary && BackupPlaceLongAway is not null;

    /// <summary>"Drive «Seagate» (F:) not connected for 7 days — 320 files wait".</summary>
    public string BackupLongAwayText => BackupPlaceLongAway is { } place
        ? PearlText.Plural(place.IsNetwork ? Strings.BackupsScreen_HealthFolderAway : Strings.BackupsScreen_HealthDriveAway,
            place.Status.FilesWaiting, place.Name,
            PearlText.Plural(Strings.BackupsScreen_Days, (int)(BackupClock() - (place.Destination.LastFullMatchAtUtc ?? place.Destination.CreatedAtUtc)).TotalDays))
        : "";

    /// <summary>Library health's row about the copies is shown (no place, or one away for a week).</summary>
    public bool IsBackupHealthRowVisible => HasNoBackupPlacesForHealth || HasBackupPlaceLongAway;

    public string BackupHealthText => HasNoBackupPlacesForHealth ? Strings.BackupsScreen_HealthNoCopies : BackupLongAwayText;

    public string BackupHealthButtonText => HasNoBackupPlacesForHealth ? Strings.BackupsScreen_AddButton : Strings.MainShared_Backups;

    private void RaiseBackupHealth()
    {
        foreach (var name in new[]
                 {
                     nameof(HasNoBackupPlacesForHealth), nameof(HasBackupPlaceLongAway), nameof(BackupLongAwayText), nameof(IsBackupHealthRowVisible),
                     nameof(BackupHealthText), nameof(BackupHealthButtonText), nameof(IsLibraryHealthAlert)
                 })
        {
            OnPropertyChanged(name);
        }
    }
}
