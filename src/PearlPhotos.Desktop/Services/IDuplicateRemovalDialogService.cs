using System.Windows;

namespace PearlPhotos.Desktop;

/// <summary>Asks before any duplicate copy is removed (tests replace it; nothing is removed without a yes).</summary>
public interface IDuplicateRemovalDialogService
{
    /// <summary>True when the person chose to remove; the dialog's choices are then on <paramref name="dialog"/>.</summary>
    bool Confirm(DuplicateRemovalDialogViewModel dialog);
}

/// <summary>The Pearl dialog (<see cref="DuplicateRemovalWindow"/>), never a message box.</summary>
public sealed class DuplicateRemovalDialogService : IDuplicateRemovalDialogService
{
    public bool Confirm(DuplicateRemovalDialogViewModel dialog)
    {
        var window = new DuplicateRemovalWindow(dialog);
        return PearlDialogScrim.ShowModal(window) == true;
    }
}
