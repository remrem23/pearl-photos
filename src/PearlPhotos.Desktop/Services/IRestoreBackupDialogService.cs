using System.Windows;

namespace PearlPhotos.Desktop;

/// <summary>Asks before a catalog backup is restored (tests replace it; nothing is restored without a yes).</summary>
public interface IRestoreBackupDialogService
{
    bool Confirm(RestoreBackupDialogViewModel dialog);
}

/// <summary>The Pearl dialog (<see cref="RestoreBackupWindow"/>), never a message box.</summary>
public sealed class RestoreBackupDialogService : IRestoreBackupDialogService
{
    public bool Confirm(RestoreBackupDialogViewModel dialog)
    {
        var window = new RestoreBackupWindow(dialog);
        return PearlDialogScrim.ShowModal(window) == true;
    }
}
