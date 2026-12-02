using System.Windows.Automation.Peers;

namespace PearlPhotos.Desktop;

/// <summary>
/// The window's UI Automation peer (T98). It behaves as WPF's own; the performance run reads how often it was asked for
/// its children while scrolling, and the first call stack that asked.
/// </summary>
public partial class MainWindow
{
    /// <summary>How many times the window's automation peer listed its children (performance run).</summary>
    internal static int AutomationChildrenListed;

    /// <summary>The call stack of the first listing (performance run).</summary>
    internal static string? AutomationChildrenStack;

    protected override AutomationPeer OnCreateAutomationPeer() => new MainWindowAutomationPeer(this);

    private sealed class MainWindowAutomationPeer(MainWindow owner) : WindowAutomationPeer(owner)
    {
        protected override List<AutomationPeer>? GetChildrenCore()
        {
            if (Interlocked.Increment(ref AutomationChildrenListed) == 1)
            {
                AutomationChildrenStack = string.Join(" ← ", new System.Diagnostics.StackTrace(1, false).GetFrames()
                    .Select(frame => frame.GetMethod())
                    .Where(method => method is not null)
                    .Take(14)
                    .Select(method => $"{method!.DeclaringType?.Name}.{method.Name}"));
            }

            return base.GetChildrenCore();
        }
    }
}
