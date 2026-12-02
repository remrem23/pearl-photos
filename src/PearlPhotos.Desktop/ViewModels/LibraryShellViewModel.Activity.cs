using System.ComponentModel;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// T128: the "What Pearl is doing now" panel and its line on the sidebar card. The work comes from an
/// <see cref="IBackgroundActivityFeed"/>: the Platform's list of all background work when it is set, and until then the
/// shell's own feed, built from what the window already knows (an iPhone import, a folder being added, photo dates and
/// details, previews) with the tray's pause switch.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    private BackgroundActivityPanelViewModel? activity;

    public BackgroundActivityPanelViewModel Activity => activity ??= CreateActivityPanel();

    /// <summary>Shows another feed's work (the Platform's, or a test's).</summary>
    public void UseBackgroundActivityFeed(IBackgroundActivityFeed feed) => Activity.Attach(feed ?? throw new ArgumentNullException(nameof(feed)));

    private BackgroundActivityPanelViewModel CreateActivityPanel()
    {
        var panel = new BackgroundActivityPanelViewModel(() => LibraryStorageUsageText, () => LibraryDriveUsedFraction, () => LibraryStorageUsageTip);
        // The Platform's list of all background work (T128); the shell's own feed stays for tests that attach it.
        panel.Attach(BackgroundActivities);
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(LibraryStorageUsageText) or nameof(LibraryDriveUsedFraction) or nameof(LibraryStorageUsageTip))
            {
                panel.RefreshIdle();
            }
        };
        return panel;
    }

    /// <summary>The round of photo dates and details now: read so far and of how many (0 of 0 when none).</summary>
    internal (int Read, int Total) PhotoDetailsRound => IsReadingPhotoDetails ? (photoDetailsTotal - photoDetailsRemaining, photoDetailsTotal) : (0, 0);

    /// <summary>The background counts as Library health read them last.</summary>
    internal PearlPhotos.Storage.BackgroundWorkCounts ActivityWork => TrayWork;
}

/// <summary>
/// The shell's own feed of background work, until the Platform's list is wired in: what the window knows. Pause all is
/// the tray's switch (previews, photo details and the periodic folder check wait).
/// </summary>
internal sealed class ShellBackgroundActivityFeed : IBackgroundActivityFeed
{
    private static readonly HashSet<string> Watched =
    [
        nameof(LibraryShellViewModel.TrayStatusText),
        nameof(LibraryShellViewModel.IsReadingPhotoDetails),
        nameof(LibraryShellViewModel.SidebarLibraryStatusCount),
        nameof(LibraryShellViewModel.IsLibraryIndexing),
        nameof(LibraryShellViewModel.IsIPhoneImportInProgress),
        nameof(LibraryShellViewModel.IsBackgroundWorkPaused),
        nameof(LibraryShellViewModel.LibraryHealth),
        nameof(LibraryShellViewModel.HasLibrary)
    ];

    private readonly LibraryShellViewModel shell;

    public ShellBackgroundActivityFeed(LibraryShellViewModel shell)
    {
        this.shell = shell;
        shell.PropertyChanged += Shell_PropertyChanged;
    }

    public event EventHandler? Changed;

    public IReadOnlyList<BackgroundActivity> Snapshot()
    {
        var list = new List<BackgroundActivity>();
        if (!shell.HasLibrary)
        {
            return list;
        }

        var paused = shell.IsBackgroundWorkPaused;
        if (shell.IsIPhoneImportInProgress)
        {
            list.Add(new BackgroundActivity("iphone", Strings.Activity_IPhoneImport, 0, 0, null, false, null));
        }

        if (shell.IsLibraryIndexing)
        {
            list.Add(new BackgroundActivity("folder", Strings.Activity_AddingFolder, 0, 0, null, false, null));
        }

        var work = shell.ActivityWork;
        var (read, total) = shell.PhotoDetailsRound;
        if (total > 0)
        {
            list.Add(new BackgroundActivity("details", Strings.Activity_Details, read, total, null, paused, null));
        }
        else if (work.DetailsWaiting > 0)
        {
            list.Add(new BackgroundActivity("details", Strings.Activity_Details, work.DetailsRead, work.DetailsTotal, null, paused, null));
        }

        if (work.ThumbnailsWaiting > 0)
        {
            list.Add(new BackgroundActivity("thumbnails", Strings.Activity_Previews, work.ThumbnailsProcessed, work.ThumbnailsTotal, null, paused, null));
        }

        return list;
    }

    public void PauseAll() => shell.IsBackgroundWorkPaused = true;

    public void ResumeAll() => shell.IsBackgroundWorkPaused = false;

    private void Shell_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is { } name && Watched.Contains(name))
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
