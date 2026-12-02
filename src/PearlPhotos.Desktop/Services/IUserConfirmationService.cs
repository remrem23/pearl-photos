namespace PearlPhotos.Desktop;

/// <summary>What a question is about: its main button's look and which button has the focus (T66).</summary>
public enum ConfirmationKind
{
    /// <summary>An ordinary action: the accent button, which Enter presses.</summary>
    Normal,

    /// <summary>Something that removes or deletes: the danger button; Cancel has the focus, so Enter is safe.</summary>
    Destructive,

    /// <summary>Something to know: the main button and Close (an error, for instance).</summary>
    Info
}

/// <summary>A line of a question's details: an icon, a few words, and the whole text as the tooltip (a long path).</summary>
public sealed record ConfirmationLine(PearlIconKind Icon, string Text, string? ToolTip = null);

/// <summary>
/// A question before Pearl does something (T66): a Pearl dialog over the main window, never Windows' message box. The
/// title asks the question; the main button says the action ("Import 93 items", "Move to trash"), the other one cancels.
/// </summary>
public interface IUserConfirmationService
{
    /// <param name="title">The question: "Import 93 items from iPhone 15 Pro?".</param>
    /// <param name="message">A sentence or two, or empty when the lines say it all.</param>
    /// <param name="confirmText">The main button: a verb ("Import 93 items"), never Yes.</param>
    /// <param name="kind">Normal, Destructive (danger button, Cancel focused) or Info.</param>
    /// <param name="icon">The dialog's icon; by default the kind's own.</param>
    /// <param name="lines">Details, each with its icon (what, where, what is skipped, what stays untouched).</param>
    /// <returns>True when the main button was pressed.</returns>
    bool Confirm(
        string title,
        string message,
        string confirmText,
        ConfirmationKind kind,
        PearlIconKind? icon = null,
        IReadOnlyList<ConfirmationLine>? lines = null);

    /// <summary>
    /// The same question with the words of the other button instead of Cancel (T117: "Choose another"). Services that
    /// do not show buttons (tests) answer as the plain question.
    /// </summary>
    bool Confirm(string title, string message, string confirmText, string cancelText, ConfirmationKind kind)
        => Confirm(title, message, confirmText, kind);
}
