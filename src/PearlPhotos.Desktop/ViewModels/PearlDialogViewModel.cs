using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// The Pearl dialog's words (T66): the question, a sentence, the details with their icons, and the two buttons — the
/// action by name and Cancel (Close for something to know).
/// </summary>
public sealed class PearlDialogViewModel
{
    public PearlDialogViewModel(
        string title,
        string message,
        string confirmText,
        ConfirmationKind kind,
        PearlIconKind? icon = null,
        IReadOnlyList<ConfirmationLine>? lines = null,
        string? cancelText = null)
    {
        this.cancelText = cancelText;
        Title = title;
        Message = message;
        ConfirmText = confirmText;
        Kind = kind;
        Icon = icon ?? kind switch
        {
            ConfirmationKind.Destructive => PearlIconKind.Trash,
            ConfirmationKind.Info => PearlIconKind.Info,
            _ => PearlIconKind.Check
        };
        Lines = lines ?? [];
    }

    public string Title { get; }

    public string Message { get; }

    public bool HasMessage => Message.Length > 0;

    public string ConfirmText { get; }

    private readonly string? cancelText;

    /// <summary>Cancel, or Close when there is nothing to cancel (Info), or the words the question gives ("Not now").</summary>
    public string CancelText => cancelText ?? (Kind == ConfirmationKind.Info ? Strings.Common_Close : Strings.Common_Cancel);

    public ConfirmationKind Kind { get; }

    public bool IsDestructive => Kind == ConfirmationKind.Destructive;

    public PearlIconKind Icon { get; }

    public IReadOnlyList<ConfirmationLine> Lines { get; }

    public bool HasLines => Lines.Count > 0;
}
