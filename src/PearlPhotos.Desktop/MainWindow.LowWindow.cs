using System.Windows;

namespace PearlPhotos.Desktop;

/// <summary>
/// T190 (P3 of T184): a laptop's window, 1280 x 720 at 100 %. Below <see cref="LowWindowHeight"/> the sidebar is tighter
/// (smaller menu items, group labels and separators, a smaller logo and a lower card), so the whole menu, down to
/// Library health, shows without scrolling, and "Support the author" and the card stay below it. A taller window keeps
/// the roomy sidebar.
/// </summary>
public partial class MainWindow
{
    /// <summary>The window height under which the roomy sidebar no longer fits.</summary>
    internal const double LowWindowHeight = 900;

    /// <summary>The window width under which an open album's toolbar shows Filters as an icon.</summary>
    internal const double NarrowWindowWidth = 1440;

    private bool? sidebarIsLow;

    /// <summary>The sidebar is the tight one now (tests).</summary>
    internal bool IsSidebarLow => sidebarIsLow == true;

    private void FitSidebarToHeight()
    {
        PearlLayout.SetIsNarrowWindow(this, ActualWidth > 0 && ActualWidth < NarrowWindowWidth);
        var low = ActualHeight > 0 && ActualHeight < LowWindowHeight;
        if (sidebarIsLow == low)
        {
            return;
        }

        sidebarIsLow = low;
        // The pages follow: Duplicates and Trash show their compact forms (PearlLayout).
        PearlLayout.SetIsLowWindow(this, low);
        var resources = SidebarPanel.Resources;
        resources["SidebarPadding"] = low ? new Thickness(19, 14, 19, 12) : new Thickness(19, 26, 19, 18);
        resources["SidebarLogoRowMargin"] = low ? new Thickness(0, 0, 0, 8) : new Thickness(0, 0, 0, 20);
        resources["SidebarLogoSize"] = low ? 42.0 : 54.0;
        resources["SidebarEyebrowMargin"] = low ? new Thickness(4, 0, 0, 2) : new Thickness(4, 0, 0, 7);
        resources["SidebarSeparatorMargin"] = low ? new Thickness(4, 5, 4, 6) : new Thickness(4, 13, 4, 15);
        resources["SidebarCardPadding"] = low ? new Thickness(12, 8, 12, 8) : new Thickness(14, 14, 14, 13);
        resources["SidebarCardMargin"] = low ? new Thickness(0, 6, 0, 0) : new Thickness(0, 12, 0, 0);
        resources["SidebarCardStatusMargin"] = low ? new Thickness(0, 1, 0, 5) : new Thickness(0, 3, 0, 9);
        // The menu's items (and "Support the author"), in the sidebar only: Settings' own list keeps its size.
        resources["PearlNavItemMinHeight"] = low ? 27.0 : 32.0;
        resources["PearlNavItemPadding"] = low ? new Thickness(10, 3, 10, 3) : new Thickness(10, 5, 10, 5);
    }
}
