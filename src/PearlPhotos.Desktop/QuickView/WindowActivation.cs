using System.Windows;

namespace PearlPhotos.Desktop.QuickView;

public static class WindowActivation
{
    /// <summary>
    /// Brings a window to the front for a file handed over from another Pearl process (which allowed it: see
    /// <see cref="PathChannel.TrySend"/>), restoring it when minimized.
    /// </summary>
    /// <returns>False when the window is already closed (T134: a request that came while Pearl was closing).</returns>
    public static bool BringToFront(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        try
        {
            window.Show();
        }
        catch (InvalidOperationException ex)
        {
            // Closed: WPF refuses to show it again. Nothing to bring forward.
            PearlPhotos.Core.PearlLog.Info("start", $"A closed window was asked to come forward; ignored ({ex.Message})");
            return false;
        }

        window.Activate();
        // Topmost for a moment: Windows otherwise only flashes the taskbar button of a window that was behind.
        window.Topmost = true;
        window.Topmost = false;
        window.Focus();
        return true;
    }
}
