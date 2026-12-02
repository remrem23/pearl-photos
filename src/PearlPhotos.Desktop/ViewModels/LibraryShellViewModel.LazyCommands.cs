using System.Windows.Input;

namespace PearlPhotos.Desktop;

/// <summary>
/// T136: a command made on first use (<c>??=</c>) is asked whether it can run when a button first binds to it, often
/// before a library is open. Unless it is asked again when the library opens or Pearl stops being busy, its button stays
/// pale for good ("From iPhone" on the first run did, for every tester). The lazily made commands whose answer depends
/// on that are asked again here, with the others in <see cref="RaiseCommandState"/>; a test checks that every lazy
/// command with a condition is asked again somewhere.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    private void RaiseLazyCommands()
    {
        foreach (var command in new ICommand?[]
                 {
                     chooseLibraryFolderCommand, openChosenLibraryCommand, pickRoomierDriveCommand, tryLatestBackupCommand,
                     exportDiagnosticReportCommand, reviewMissingItemsCommand, newAlbumCommand, addPhotosToAlbumCommand,
                     addChosenPhotosToAlbumCommand, runLibraryHealthCheckCommand, runDeepLibraryHealthCheckCommand, repairSafeIssuesCommand
                 })
        {
            switch (command)
            {
                case RelayCommand relay:
                    relay.RaiseCanExecuteChanged();
                    break;
                case AsyncRelayCommand async:
                    async.RaiseCanExecuteChanged();
                    break;
            }
        }
    }
}
