using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>One line of the tray menu (T123): its words, whether it can be chosen, and what it does.</summary>
public sealed record TrayMenuItem(string Text, bool IsEnabled, Action? Run, bool SeparatorBefore = false);

/// <summary>
/// Pearl in the tray (T123, the owner's walkthrough). Closing the main window hides it, and background work goes on;
/// the first time, a Windows notification says so. Settings → General can make closing close Pearl instead. The icon's
/// tooltip says what Pearl is doing; a double click opens the window as it was; its menu opens Pearl, shows the status,
/// pauses or resumes the background work, reports a problem and exits (asking first when work would stop). Nothing
/// starts Pearl with Windows.
/// </summary>
public sealed class TrayController : IDisposable
{
    private readonly Window window;
    private readonly LibraryShellViewModel viewModel;
    private readonly ITrayIcon icon;
    private readonly DispatcherTimer statusTimer;
    private WindowState stateBeforeHiding = WindowState.Normal;
    private ContextMenu? menu;
    private bool disposed;

    public TrayController(Window window, LibraryShellViewModel viewModel, ITrayIcon icon)
    {
        this.window = window;
        this.viewModel = viewModel;
        this.icon = icon;
        window.Closing += OnClosing;
        window.StateChanged += OnStateChanged;
        icon.OpenRequested += (_, _) => Open();
        icon.MenuRequested += (_, point) => ShowMenu(point);
        icon.Show(viewModel.TrayToolTip);
        // The counts move at most every 10 s (Library health's background refresh): a look every 2 s is enough.
        statusTimer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => RefreshStatus(), window.Dispatcher);
        statusTimer.Start();
    }

    /// <summary>Exit was chosen (or the setting closes Pearl, or Windows is ending the session): the window may close.</summary>
    public bool IsExiting { get; private set; }

    /// <summary>T137: Exit was chosen in the tray menu (not the window closed with "close to the tray" off).</summary>
    public bool ExitChosenInTray { get; private set; }

    /// <summary>The window is hidden in the tray.</summary>
    public bool IsInTray { get; private set; }

    /// <summary>The window closed and Pearl goes on in the tray.</summary>
    public event EventHandler? HiddenToTray;

    public void RefreshStatus() => icon.SetToolTip(viewModel.TrayToolTip);

    /// <summary>Opens the window where the person left it (the same page, maximized when it was).</summary>
    public void Open()
    {
        if (disposed)
        {
            return;
        }

        IsInTray = false;
        if (!window.IsVisible)
        {
            window.Show();
        }

        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = stateBeforeHiding;
        }

        QuickView.WindowActivation.BringToFront(window);
    }

    /// <summary>The menu's lines, top to bottom (the tests read them; the icon's menu is made from them).</summary>
    public IReadOnlyList<TrayMenuItem> MenuItems()
    {
        var items = new List<TrayMenuItem>
        {
            new(Strings.Tray_Open, true, Open),
            new(viewModel.TrayMenuStatusText, false, null, SeparatorBefore: true)
        };
        // T114: the photo backups' state, grey, when there is a place for copies.
        if (viewModel.PhotoBackupTrayText is { Length: > 0 } backup)
        {
            items.Add(new(backup, false, null));
        }

        items.Add(new(viewModel.IsBackgroundWorkPaused ? Strings.Tray_Resume : Strings.Tray_Pause, viewModel.HasLibrary,
            () => viewModel.IsBackgroundWorkPaused = !viewModel.IsBackgroundWorkPaused));
        // T119: a new version waits: its line opens the window, where its strip says what to do.
        if (viewModel.UpdateTrayDownloadText is { Length: > 0 } downloading)
        {
            // T171: the download of the new version, and a way to stop it from here.
            items.Add(new(downloading, false, null));
            items.Add(new(Strings.Update_TrayCancelDownload, true, viewModel.CancelUpdateDownload));
        }
        else if (viewModel.UpdateTrayText is { Length: > 0 } update)
        {
            items.Add(new(update, true, Open));
        }

        items.Add(new(Strings.Shell_ReportProblem, true, ReportProblem, SeparatorBefore: true));
        items.Add(new(Strings.Tray_Exit, true, () => RequestExit()));
        return items;
    }

    /// <summary>T119: Pearl closes to install a new version (the person said yes to that question already).</summary>
    public void ExitWithoutAsking()
    {
        if (IsExiting)
        {
            return;
        }

        PearlLog.Info("tray", "Exit to install a new version.");
        IsExiting = true;
        statusTimer.Stop();
        window.Close();
    }

    /// <summary>Exit from the tray: asks first when background work or an iPhone import would stop. True when closing.</summary>
    public bool RequestExit()
    {
        if (IsExiting)
        {
            return true;
        }

        if (!viewModel.ConfirmExitFromTray())
        {
            return false;
        }

        PearlLog.Info("tray", "Exit from the tray.");
        IsExiting = true;
        ExitChosenInTray = true;
        statusTimer.Stop();
        // Closing the window (hidden or not) runs the usual exit: work stops, the catalog session ends, Pearl ends.
        window.Close();
        return true;
    }

    /// <summary>Windows is ending the session: nothing more is hidden, the App closes Pearl now.</summary>
    public void ExitForSessionEnd()
    {
        IsExiting = true;
        statusTimer.Stop();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (IsExiting || e.Cancel)
        {
            return;
        }

        if (!viewModel.CloseWindowToTray)
        {
            // Settings → General: closing the window closes Pearl.
            IsExiting = true;
            statusTimer.Stop();
            return;
        }

        e.Cancel = true;
        HideToTray();
    }

    private void HideToTray()
    {
        if (window.WindowState != WindowState.Minimized)
        {
            stateBeforeHiding = window.WindowState;
        }

        window.Hide();
        IsInTray = true;
        RefreshStatus();
        PearlLog.Info("tray", "Window closed to the tray; background work goes on.");
        if (!viewModel.TrayNoticeShown)
        {
            icon.ShowNotification(Strings.Tray_NoticeTitle, Strings.Tray_NoticeText);
            _ = viewModel.MarkTrayNoticeShownAsync();
        }

        HiddenToTray?.Invoke(this, EventArgs.Empty);
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (window.WindowState != WindowState.Minimized)
        {
            stateBeforeHiding = window.WindowState;
        }
    }

    private void ReportProblem()
    {
        // The form is the window's own dialog: the window comes first.
        Open();
        if (viewModel.ReportProblemCommand.CanExecute(null))
        {
            viewModel.ReportProblemCommand.Execute(null);
        }
    }

    private void ShowMenu(Point screenPoint)
    {
        if (disposed)
        {
            return;
        }

        menu ??= new ContextMenu { Placement = PlacementMode.AbsolutePoint, StaysOpen = false };
        menu.Items.Clear();
        foreach (var item in MenuItems())
        {
            if (item.SeparatorBefore)
            {
                menu.Items.Add(new Separator());
            }

            var line = new MenuItem { Header = item.Text, IsEnabled = item.IsEnabled };
            if (item.Run is { } run)
            {
                line.Click += (_, _) => run();
            }

            menu.Items.Add(line);
        }

        menu.HorizontalOffset = screenPoint.X;
        menu.VerticalOffset = screenPoint.Y;
        (icon as WindowsTrayIcon)?.PrepareForMenu();
        menu.IsOpen = true;
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        statusTimer.Stop();
        window.Closing -= OnClosing;
        window.StateChanged -= OnStateChanged;
        if (menu is not null)
        {
            menu.IsOpen = false;
        }

        icon.Dispose();
    }
}
