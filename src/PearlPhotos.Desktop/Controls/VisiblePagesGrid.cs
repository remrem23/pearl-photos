using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace PearlPhotos.Desktop;

/// <summary>
/// The grid that holds the window's pages (T98). Only the pages on screen are in its UI Automation tree. WPF lists every
/// child, hidden ones too, and while any UI Automation client is attached to the window (a screen reader, the touch
/// keyboard host, an automation tool) it brings the whole tree up to date after every layout pass, many times a second
/// while scrolling: about 1,200 automation peers of hidden pages, a gigabyte allocated in 10 s of scrolling. A hidden
/// page has nothing to read or to click, so leaving it out changes nothing for such a client.
/// </summary>
public sealed class VisiblePagesGrid : Grid
{
    protected override AutomationPeer OnCreateAutomationPeer() => new VisibleChildrenAutomationPeer(this);

    private sealed class VisibleChildrenAutomationPeer(VisiblePagesGrid owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override List<AutomationPeer>? GetChildrenCore()
        {
            var children = base.GetChildrenCore();
            if (children is null)
            {
                return null;
            }

            children.RemoveAll(peer => peer is UIElementAutomationPeer { Owner: { IsVisible: false } });
            return children.Count == 0 ? null : children;
        }
    }
}
