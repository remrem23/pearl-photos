using System.Windows.Threading;

namespace PearlPhotos.Desktop.QuickView;

/// <summary>
/// A short word from the quick viewer (T124): shown over the photo for a few seconds, then gone, e.g. that the file
/// opened in this window because many windows are open already.
/// </summary>
public sealed partial class QuickViewViewModel
{
    /// <summary>How long the word stays.</summary>
    public static readonly TimeSpan NoticeDuration = TimeSpan.FromSeconds(5);

    private string notice = "";
    private DispatcherTimer? noticeTimer;

    public string Notice
    {
        get => notice;
        private set
        {
            if (SetProperty(ref notice, value))
            {
                OnPropertyChanged(nameof(HasNotice));
            }
        }
    }

    public bool HasNotice => Notice.Length > 0;

    public void ShowNotice(string text)
    {
        Notice = text ?? "";
        noticeTimer?.Stop();
        if (Notice.Length == 0)
        {
            return;
        }

        noticeTimer ??= CreateNoticeTimer();
        noticeTimer.Start();
    }

    private DispatcherTimer CreateNoticeTimer()
    {
        var timer = new DispatcherTimer { Interval = NoticeDuration };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Notice = "";
        };
        return timer;
    }
}
