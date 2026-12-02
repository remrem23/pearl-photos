using System.Windows.Input;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

/// <summary>
/// T114, D44 3A: one reminder, once ever. When the first large folder (1,000 files or more) has been added and the photos
/// have no place for copies, a calm card says "Your photos have no copy on another drive. Set it up?" with Set up / Not
/// now. It is remembered when it shows: never again, whatever the answer; with a place already set it doesn't show.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    /// <summary>A folder this large is "the first large folder".</summary>
    public const int BackupReminderMinFiles = 1000;

    private const string BackupReminderSetting = "BackupReminder";

    private bool isBackupReminderVisible;
    private ICommand? backupReminderSetUpCommand;
    private ICommand? backupReminderNotNowCommand;

    public bool IsBackupReminderVisible
    {
        get => isBackupReminderVisible;
        private set => SetProperty(ref isBackupReminderVisible, value);
    }

    /// <summary>Set up: Settings → Backups.</summary>
    public ICommand BackupReminderSetUpCommand => backupReminderSetUpCommand ??= new RelayCommand(_ =>
    {
        IsBackupReminderVisible = false;
        OpenBackupsSettings();
    });

    public ICommand BackupReminderNotNowCommand => backupReminderNotNowCommand ??= new RelayCommand(_ => IsBackupReminderVisible = false);

    /// <summary>Tests: the look at the places after a folder was added.</summary>
    internal Task BackupReminderCheck { get; private set; } = Task.CompletedTask;

    /// <summary>A folder was added (copied or added in place) with this many files.</summary>
    internal void NoteFolderAddedForBackupReminder(int files)
    {
        if (files < BackupReminderMinFiles || appSettings.BackupReminderShown || IsBackupReminderVisible || currentPaths is null)
        {
            return;
        }

        BackupReminderCheck = ShowBackupReminderIfNoPlaceAsync();
    }

    private async Task ShowBackupReminderIfNoPlaceAsync()
    {
        try
        {
            var places = await BackupService().ListDestinationsAsync().ConfigureAwait(true);
            if (places.Count > 0 || appSettings.BackupReminderShown)
            {
                return;
            }

            IsBackupReminderVisible = true;
            PearlLog.Info("backup", "The one reminder about photo copies is shown (a large folder was added, no place for copies).");
            SaveUserSetting(BackupReminderSetting, settings => settings with { BackupReminderShown = true });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PearlLog.Warning("backup", "Pearl could not look whether the photos have copies.", ex);
        }
    }
}
