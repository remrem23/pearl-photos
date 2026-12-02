using System.Windows;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

public sealed class AlbumPickerService : IAlbumPickerService
{
    public AlbumSelection? ChooseAlbum(IReadOnlyList<AlbumSummary> albums)
    {
        var dialog = new AlbumPickerWindow(albums);
        return PearlDialogScrim.ShowModal(dialog) == true ? dialog.Selection : null;
    }

    public Task<bool> RenameAlbumAsync(
        string currentName,
        IReadOnlyCollection<string> otherAlbumNames,
        Func<string, Task<string?>> save)
    {
        var dialog = new AlbumRenameWindow(new AlbumRenameViewModel(currentName, otherAlbumNames), save);
        return Task.FromResult(PearlDialogScrim.ShowModal(dialog) == true);
    }

    public Task<bool> NameNewAlbumAsync(IReadOnlyCollection<string> albumNames, Func<string, Task<string?>> save)
    {
        var dialog = new AlbumRenameWindow(new AlbumRenameViewModel("", albumNames, isNew: true), save);
        return Task.FromResult(PearlDialogScrim.ShowModal(dialog) == true);
    }
}
