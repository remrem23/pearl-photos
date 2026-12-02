namespace PearlPhotos.Desktop;

/// <summary>The backups screen's windows over the main window (T114).</summary>
public sealed class BackupsDialogService : IBackupsDialogService
{
    public void ShowAddPlace(AddBackupPlaceViewModel dialog) => PearlDialogScrim.ShowModal(new AddBackupPlaceWindow(dialog));

    public void ShowDeletedList(BackupDeletedListViewModel list) => PearlDialogScrim.ShowModal(new BackupDeletedListWindow(list));
}
