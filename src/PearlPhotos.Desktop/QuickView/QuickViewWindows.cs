using System.Windows;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop.QuickView;

/// <summary>
/// T124: every double click in Explorer (and each file of "Open with" on several files) gets a window of its own, as in
/// Windows' Photos, in the one quick viewer process (D21): the files come over the <see cref="PathChannel"/>, a new
/// process is never started. The windows are independent (their own folder, zoom and drag); closing one leaves the
/// others; the process ends with the last one. Past <see cref="Limit"/> windows the file opens in the window used last,
/// which says so. A new window opens a step down and to the right of the one before, not exactly over it.
/// </summary>
public sealed class QuickViewWindows
{
    /// <summary>More windows than this and the file opens in the window used last.</summary>
    public const int Limit = 20;

    /// <summary>How far a new window opens from the one before it, right and down.</summary>
    public const double Step = 32;

    private readonly List<QuickViewWindow> windows = [];
    private readonly Func<QuickViewWindow> create;
    private readonly Action<QuickViewWindow> closing;
    private readonly Action lastClosed;
    private readonly Func<Rect> workArea;

    /// <param name="create">Makes a window with its own view model (not shown yet).</param>
    /// <param name="closing">A window is closing (its place is kept for the next first window).</param>
    /// <param name="lastClosed">The last window closed: the quick viewer ends.</param>
    /// <param name="workArea">The screen's area for windows (tests give their own).</param>
    public QuickViewWindows(Func<QuickViewWindow> create, Action<QuickViewWindow> closing, Action lastClosed, Func<Rect>? workArea = null)
    {
        this.create = create ?? throw new ArgumentNullException(nameof(create));
        this.closing = closing ?? throw new ArgumentNullException(nameof(closing));
        this.lastClosed = lastClosed ?? throw new ArgumentNullException(nameof(lastClosed));
        this.workArea = workArea ?? (() => SystemParameters.WorkArea);
    }

    /// <summary>The open windows, the one used last at the end.</summary>
    public IReadOnlyList<QuickViewWindow> Open => windows;

    /// <summary>
    /// Shows <paramref name="path"/> in a new window: the first one where the quick viewer was last closed
    /// (<paramref name="firstPlacement"/>), the next ones a step from the window opened before. At the limit, in the
    /// window used last, with a word that more windows are not opened.
    /// </summary>
    /// <param name="prepare">Called with the window's model before the file opens (the first photo's early decode, timing).</param>
    public QuickViewWindow Show(string path, WindowPlacement? firstPlacement = null, Action<QuickViewWindow, QuickViewViewModel>? prepare = null)
    {
        if (windows.Count >= Limit)
        {
            var last = windows[^1];
            if (last.DataContext is QuickViewViewModel model)
            {
                model.Open(path);
                model.ShowNotice(PearlText.Format(Strings.QuickView_TooManyWindows, Limit));
            }

            last.BringToFront();
            return last;
        }

        var window = create();
        if (windows.Count == 0)
        {
            window.ApplyPlacement(firstPlacement);
        }
        else
        {
            PlaceAfter(window, windows[^1]);
        }

        windows.Add(window);
        window.Activated += (_, _) => UsedLast(window);
        window.Closing += (_, _) => closing(window);
        window.Closed += (_, _) =>
        {
            windows.Remove(window);
            if (windows.Count == 0)
            {
                lastClosed();
            }
        };

        window.Show();
        if (window.DataContext is QuickViewViewModel viewModel)
        {
            prepare?.Invoke(window, viewModel);
            viewModel.Open(path);
        }

        return window;
    }

    /// <summary>The window used last goes to the end of the list (it takes a file past the limit).</summary>
    private void UsedLast(QuickViewWindow window)
    {
        if (windows.Remove(window))
        {
            windows.Add(window);
        }
    }

    /// <summary>A step down and right of <paramref name="previous"/>'s normal place; back to the top left when that leaves the screen.</summary>
    internal void PlaceAfter(QuickViewWindow window, QuickViewWindow previous)
    {
        var before = previous.Placement;
        var area = workArea();
        var width = Math.Min(Math.Max(window.MinWidth, before.Width), area.Width);
        var height = Math.Min(Math.Max(window.MinHeight, before.Height), area.Height);
        var left = before.Left + Step;
        var top = before.Top + Step;
        if (left + width > area.Right || top + height > area.Bottom || left < area.Left || top < area.Top)
        {
            left = area.Left + Step * (windows.Count % 4);
            top = area.Top + Step * (windows.Count % 4);
        }

        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = left;
        window.Top = top;
        window.Width = width;
        window.Height = height;
    }
}
