using System.Windows;

namespace PearlPhotos.Desktop;

/// <summary>Asks with the Pearl dialog over the main window (T66); Windows' message box is no longer used for questions.</summary>
public sealed class PearlDialogConfirmationService : IUserConfirmationService
{
    public bool Confirm(
        string title,
        string message,
        string confirmText,
        ConfirmationKind kind,
        PearlIconKind? icon = null,
        IReadOnlyList<ConfirmationLine>? lines = null)
    {
        var window = new PearlDialogWindow(new PearlDialogViewModel(title, message, confirmText, kind, icon, lines));
        PearlDialogScrim.ShowModal(window);
        return window.Confirmed;
    }

    public bool Confirm(string title, string message, string confirmText, string cancelText, ConfirmationKind kind)
    {
        var window = new PearlDialogWindow(new PearlDialogViewModel(title, message, confirmText, kind, cancelText: cancelText));
        PearlDialogScrim.ShowModal(window);
        return window.Confirmed;
    }
}
