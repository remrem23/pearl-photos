using System.IO;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// Restoring a catalog backup the person chooses (T50): Settings → Backups → Restore…, Library Health's "Restore latest
/// backup…" when the catalog has a problem, and the places that say a change "can be undone from Backups". The library
/// closes, the catalog of now is kept as a "Before restore" backup, the chosen backup is restored, and the library opens
/// again by itself. No photo or other file changes.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    private ICommand? restoreBackupCommand;
    private ICommand? restoreLatestBackupCommand;
    private ICommand? openBackupsCommand;

    /// <summary>Restore… on a row of Settings → Backups (the row is the parameter).</summary>
    public ICommand RestoreBackupCommand
        => restoreBackupCommand ??= new RelayCommand(parameter =>
        {
            if (parameter is DatabaseBackupRowViewModel row)
            {
                // Watched: a failure shows on the bar instead of being lost (T91).
                RestoreWork = RunQuietlyAsync(() => RestoreBackupAsync(row), Strings.Restore_Failed);
            }
        }, () => HasLibrary && !IsBusy && LibraryWriteInProgress is null);

    /// <summary>Library Health, a problem with the catalog: the newest backup that passes its check.</summary>
    public ICommand RestoreLatestBackupCommand
        => restoreLatestBackupCommand ??= new AsyncRelayCommand(
            () => RunQuietlyAsync(RestoreLatestBackupAsync, Strings.Restore_Failed),
            () => HasLibrary && !IsBusy && LibraryWriteInProgress is null);

    /// <summary>"Backups" from a promise that something can be undone: Settings → Backups.</summary>
    public ICommand OpenBackupsCommand
        => openBackupsCommand ??= new RelayCommand(_ => OpenBackups());

    /// <summary>Library Health shows "Restore latest backup…": the catalog has a problem and there is a backup.</summary>
    public bool CanRestoreLatestBackup => LibraryHealth.State == LibraryHealthState.Problem && BackupCount > 0;

    /// <summary>The last restore started from the page (tests).</summary>
    internal Task RestoreWork { get; private set; } = Task.CompletedTask;

    /// <summary>What the last restore did (tests).</summary>
    internal CatalogRestore? LastRestore { get; private set; }

    public Task RestoreBackupAsync(DatabaseBackupRowViewModel row)
        => ConfirmAndRestoreAsync(new RestoreBackupDialogViewModel(row.BackupFilePath, row.CreatedAtUtc, row.Kind, row.Size, DateTimeOffset.Now));

    public async Task RestoreLatestBackupAsync()
    {
        var paths = RequirePaths();
        var latest = await coordinator.FindLatestValidBackupAsync(paths).ConfigureAwait(true);
        if (latest is null)
        {
            ShowResult(Strings.Restore_NoValidBackup);
            return;
        }

        await ConfirmAndRestoreAsync(new RestoreBackupDialogViewModel(
                latest.Path, latest.CreatedAtUtc, CatalogBackupRetention.Label(latest.Kind), DesktopMetadataFormatter.FormatFileSize(latest.SizeBytes), DateTimeOffset.Now))
            .ConfigureAwait(true);
    }

    private void OpenBackups()
    {
        // D45: Backups is a page of its own.
        NavigateToPage(BackupsPage);
    }

    private async Task ConfirmAndRestoreAsync(RestoreBackupDialogViewModel dialog)
    {
        if (LibraryWriteInProgress is { } writing)
        {
            SettingsNotice = PearlText.Format(Strings.Restore_WriteInProgress, writing);
            ShowResult(SettingsNotice);
            return;
        }

        if (!restoreBackupDialogService.Confirm(dialog))
        {
            StatusMessage = "Nothing was restored.";
            return;
        }

        var paths = RequirePaths();
        try
        {
            EnterBusy();
            SettingsNotice = "";
            // The library closes first: background work, the health check and its session (the lock) end.
            iphoneThumbnails?.Dispose();
            iphoneThumbnails = null;
            await StopIPhoneCheckAndWaitAsync().ConfigureAwait(true);
            await StopLibraryServicesAsync().ConfigureAwait(true);
            coordinator.CloseLibrarySession();
            // A catalog file that is still open cannot be replaced on Windows: let go of any connection not closed yet.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            string message;
            try
            {
                LastRestore = await coordinator.RestoreChosenBackupAsync(paths, dialog.BackupPath).ConfigureAwait(true);
                message = PearlText.Format(Strings.Restore_Done, dialog.When);
            }
            catch (Exception ex) when (ex is CatalogRecoveryException or LibraryLockException or IOException or InvalidOperationException)
            {
                message = PearlText.Format(Strings.Restore_NotRestored, ex.Message);
            }

            // Opened again either way: the restored catalog, or the unchanged one.
            try
            {
                await OpenLibraryCoreAsync(paths.Root, saveLastLibrary: true, CancellationToken.None).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The library is closed and did not open again (T91): Pearl says so and shows no library, instead of a
                // half-closed one that looks open.
                await StopLibraryServicesAsync().ConfigureAwait(true);
                coordinator.CloseLibrarySession();
                CurrentLibraryPath = null;
                currentPaths = null;
                var failed = PearlText.Format(Strings.Restore_CouldNotReopen, message, ex.Message);
                SettingsNotice = failed;
                ShowError(failed, ex);
                return;
            }

            // Opening Settings reads it again (SettingsPageLoad): wait for that one. A second read of its own here (T84)
            // did the same work twice, and without a UI thread (tests) both filled the same lists at once ("Source array
            // was not long enough" in SettingsDataLocations).
            OpenBackups();
            await SettingsPageLoad.ConfigureAwait(true);
            SettingsNotice = message;
            ShowResult(message);
        }
        finally
        {
            LeaveBusy();
        }
    }
}
