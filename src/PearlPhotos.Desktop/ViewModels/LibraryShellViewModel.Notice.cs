using System.Windows.Input;
using PearlPhotos.Core.Localization;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

/// <summary>
/// The window's notice (T51): the outcome of an action, or what went wrong, in one floating bar over every page (the
/// window has no status bar). A failure stays until it is closed; a result goes after a few seconds. The exception's own
/// text goes to the diagnostics log (Library health → For support), never to the bar.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    /// <summary>How long a result stays.</summary>
    public static readonly TimeSpan NoticeDuration = TimeSpan.FromSeconds(4);

    private string noticeText = "";
    private bool isNoticeError;
    private int noticeVersion;
    private ICommand? dismissNoticeCommand;

    public string NoticeText
    {
        get => noticeText;
        private set
        {
            if (SetProperty(ref noticeText, value))
            {
                OnPropertyChanged(nameof(IsNoticeVisible));
            }
        }
    }

    /// <summary>The notice is a failure (red, stays until closed).</summary>
    public bool IsNoticeError
    {
        get => isNoticeError;
        private set => SetProperty(ref isNoticeError, value);
    }

    public bool IsNoticeVisible => NoticeText.Length > 0;

    public ICommand DismissNoticeCommand => dismissNoticeCommand ??= new RelayCommand(_ => DismissNotice());

    /// <summary>The outcome of an action the user took: shown for a few seconds.</summary>
    public void ShowResult(string text)
    {
        StatusMessage = text;
        var version = SetNotice(text, error: false);
        _ = HideNoticeAsync(version);
    }

    /// <summary>What went wrong: shown until closed; the exception (if any) is written to the diagnostics log.</summary>
    public void ShowError(string text, Exception? exception = null)
    {
        StatusMessage = text;
        SetNotice(text, error: true);
        // T110: what the person was told, with the exception and its stack.
        PearlPhotos.Core.PearlLog.Warning("window", text, exception);
        if (exception is not null)
        {
            _ = WriteLocalDiagnosticAsync("ActionFailed", $"{text} {exception.GetType().Name}: {exception.Message}", severity: PearlPhotos.Core.DiagnosticSeverity.Warning);
        }
    }

    /// <summary>
    /// T115: a failure belongs to the place and the moment it happened. It used to float over every page until closed, so
    /// an old failure (a photo's original not found) sat over Settings and looked like the answer to a button there.
    /// It now goes when the person moves to another page or Settings section, and when they do the next thing.
    /// </summary>
    private void ClearPassedProblems()
    {
        DismissErrorNotice();
        SettingsNotice = "";
    }

    /// <summary>The next action starts: a failure shown before it is no longer about what is on screen.</summary>
    private void DismissErrorNotice()
    {
        if (IsNoticeError)
        {
            DismissNotice();
        }
    }

    public void DismissNotice()
    {
        noticeVersion++;
        NoticeText = "";
        IsNoticeError = false;
    }

    /// <summary>
    /// The bar's sentence for a failed action, always with its reason (T135: "Could not add the folder. The details are
    /// in the diagnostics log" told the tester nothing, and the reason was a sentence written for him). The work log
    /// gets the same sentence with the exception and its stack.
    /// </summary>
    internal static string DescribeFailure(string failurePrefix, Exception exception)
        => IsWrittenForPeople(exception)
            ? exception.Message
            : exception is LibraryLockException
            ? PearlText.Format(Strings.Shell_FailureLibraryBusy, failurePrefix)
            : PearlText.Format(Strings.Shell_FailureDetailsInLog, failurePrefix.TrimEnd('.', ' '), Reason(exception));

    /// <summary>
    /// The exception's own words, the innermost meaningful one (a wrapped task failure says nothing itself). T137: never
    /// SQLite's "database is locked": a catalog still busy after Pearl waited and tried again is said in words.
    /// </summary>
    internal static string Reason(Exception exception)
    {
        if (StorageErrors.IsCatalogBusy(exception))
        {
            return StorageErrors.CatalogBusyMessage;
        }

        var inner = exception is AggregateException aggregate ? aggregate.GetBaseException() : exception;
        while (inner is System.Reflection.TargetInvocationException { InnerException: { } next })
        {
            inner = next;
        }

        var message = inner.Message.Trim();
        return message.Length == 0 ? inner.GetType().Name : message;
    }

    /// <summary>
    /// T12: failures whose own words tell the person what to do (a catalog from a newer Pearl, a folder Windows does not
    /// let Pearl write): shown as they are, not as "the details are in the diagnostics log".
    /// </summary>
    internal static bool IsWrittenForPeople(Exception exception)
        => exception is CatalogFromNewerVersionException or LibraryNotWritableException;

    private int SetNotice(string text, bool error)
    {
        IsNoticeError = error;
        NoticeText = text;
        return ++noticeVersion;
    }

    private async Task HideNoticeAsync(int version)
    {
        await Task.Delay(NoticeDuration).ConfigureAwait(true);
        if (version == noticeVersion)
        {
            NoticeText = "";
        }
    }
}
