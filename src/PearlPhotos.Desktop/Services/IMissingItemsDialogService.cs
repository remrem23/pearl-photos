using System.Windows;

namespace PearlPhotos.Desktop;

/// <summary>Asks before records of missing files are removed (tests replace it; nothing is removed without a yes).</summary>
public interface IMissingItemsDialogService
{
    /// <summary>True when the person chose to remove; the chosen records are then on <paramref name="dialog"/>.</summary>
    bool Confirm(MissingItemsDialogViewModel dialog);
}

/// <summary>The Pearl dialog (<see cref="MissingItemsWindow"/>), never a message box.</summary>
public sealed class MissingItemsDialogService : IMissingItemsDialogService
{
    public bool Confirm(MissingItemsDialogViewModel dialog)
    {
        var window = new MissingItemsWindow(dialog);
        return PearlDialogScrim.ShowModal(window) == true;
    }
}
