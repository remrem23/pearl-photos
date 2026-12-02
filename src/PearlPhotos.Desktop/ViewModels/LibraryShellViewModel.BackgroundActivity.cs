using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using Kinds = PearlPhotos.Desktop.BackgroundActivityFeed.Kinds;

namespace PearlPhotos.Desktop;

/// <summary>
/// T128: the background work Pearl does, as one list (<see cref="BackgroundActivities"/>) for Interface's panel, the line
/// at the bottom left and the tray. Each piece reports here where it already reported its progress.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    private BackgroundActivityFeed? backgroundActivities;
    private int backgroundActivityRaise;
    private readonly HashSet<string> walkingFolders = new(StringComparer.Ordinal);
    private volatile bool isFolderWalkRunning;
    private volatile bool lastJobsRunFoundWork = true;

    /// <summary>
    /// T132: the rest of the background work waits while it is paused, while a folder is walked (added, or checked when
    /// Pearl starts) and while an iPhone import runs. The owner's walk of G:\Photo took 866 s instead of 339 s with
    /// details, previews and Live Photos writing beside it ("database is locked"); a tester's background writes met the
    /// iPhone helper's lock during an import.
    /// </summary>
    internal bool IsBackgroundHeld => isBackgroundWorkPaused || isLibraryIndexing || isFolderWalkRunning || isIPhoneImportInProgress;

    /// <summary>The previews made in the background follow the hold (the ones on screen are still made).</summary>
    private void UpdateBackgroundHold()
    {
        if (thumbnailService is { } service)
        {
            service.IsBacklogPaused = IsBackgroundHeld;
        }

        // T207: the tray's pause holds People's face search too (its own pause and the battery's stay apart).
        coordinator.SetPeopleBackgroundPaused(isBackgroundWorkPaused);
        // T208: Settings → People says so at once when it is open.
        RefreshSettingsPeopleIfShown();

        if (!IsBackgroundHeld)
        {
            backgroundJobsSignal.Release();
            photoBackups?.RequestPass();
        }
    }

    internal void ClearFolderWalks()
    {
        lock (walkingFolders)
        {
            walkingFolders.Clear();
            isFolderWalkRunning = false;
        }

        ReportActivity(BackgroundActivityFeed.Kinds.FolderWalk, false, 0, 0);
        UpdateBackgroundHold();
    }

    /// <summary>A folder walk started or ended (the monitor's progress).</summary>
    internal void NoteFolderWalk(string folderId, bool running)
    {
        bool changed;
        lock (walkingFolders)
        {
            changed = running ? walkingFolders.Add(folderId) : walkingFolders.Remove(folderId);
            isFolderWalkRunning = walkingFolders.Count > 0;
        }

        if (changed)
        {
            UpdateBackgroundHold();
        }
    }
    private string loggedActivityKinds = "";

    /// <summary>All background work now (empty: Pearl does nothing in the background). Pause/Resume stop and start it all.</summary>
    public BackgroundActivityFeed BackgroundActivities
    {
        get
        {
            if (backgroundActivities is null)
            {
                backgroundActivities = new BackgroundActivityFeed(paused => IsBackgroundWorkPaused = paused, () => IsBackgroundWorkPaused);
                backgroundActivities.Changed += (_, _) => RaiseBackgroundActivitySoon();
            }

            return backgroundActivities;
        }
    }

    /// <summary>The list as it is now (for bindings; raised as it changes).</summary>
    public IReadOnlyList<BackgroundActivity> BackgroundActivityList => BackgroundActivities.Snapshot();

    public bool HasBackgroundActivity => !BackgroundActivities.IsEmpty;

    /// <summary>The first piece of work, for the line at the bottom left and the tray; null when there is none.</summary>
    private BackgroundActivity? FirstActivity => BackgroundActivities.Snapshot().FirstOrDefault();

    private void ReportActivity(string kind, bool running, long done, long total, string? currentItem = null, string? title = null)
    {
        if (running)
        {
            BackgroundActivities.Report(kind, done, total, currentItem, title);
        }
        else
        {
            BackgroundActivities.Complete(kind);
        }
    }

    /// <summary>Library health read the counts again: previews still to make, and whether a check is running.</summary>
    private void ReportHealthActivities(PearlPhotos.Import.LibraryHealthSnapshot snapshot)
    {
        var work = snapshot.Background;
        ReportActivity(Kinds.Previews, work.ThumbnailsWaiting > 0, work.ThumbnailsProcessed, work.ThumbnailsTotal);
        ReportActivity(Kinds.Health, snapshot.State == PearlPhotos.Import.LibraryHealthState.Checking, 0, 0);
    }

    /// <summary>The photo backups: one line for all places that are copying.</summary>
    private void ReportBackupActivity(IReadOnlyList<PhotoBackupStatus> statuses)
    {
        var copying = statuses.Where(status => status.State == PhotoBackupState.Copying).ToList();
        // T114, the mock: "Backup to E: · 17,900 of 48,189 · 4 h left" (the place by its name; two or more: how many).
        var title = copying.Count switch
        {
            0 => null,
            1 => PearlText.Format(Strings.BackupsScreen_ActivityTo, BackupPlaceViewModel.ShortNameOf(copying[0].Destination)),
            _ => PearlText.Plural(Strings.BackupsScreen_ActivityToMany, copying.Count)
        };
        ReportActivity(Kinds.Backups, copying.Count > 0, copying.Sum(status => (long)status.FilesDone), copying.Sum(status => (long)status.FilesToCopy), title: title);
    }

    /// <summary>The work log says what Pearl does in the background when that changes, and when all of it is done.</summary>
    private void LogActivityKinds()
    {
        var kinds = string.Join(", ", BackgroundActivities.Snapshot().Select(activity => activity.Kind));
        if (string.Equals(kinds, Interlocked.Exchange(ref loggedActivityKinds, kinds), StringComparison.Ordinal))
        {
            return;
        }

        PearlLog.Info("background", kinds.Length == 0 ? "All background work is done." : $"Background work: {kinds}.");
    }

    /// <summary>Changes come from many threads, often: the bindings follow at most a few times a second.</summary>
    private void RaiseBackgroundActivitySoon()
    {
        if (Interlocked.Exchange(ref backgroundActivityRaise, 1) == 1)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(250).ConfigureAwait(false);
            Interlocked.Exchange(ref backgroundActivityRaise, 0);
            LogActivityKinds();
            PostToUi(() =>
            {
                OnPropertyChanged(nameof(BackgroundActivityList));
                OnPropertyChanged(nameof(HasBackgroundActivity));
                OnPropertyChanged(nameof(SidebarLibraryStatusText));
                OnPropertyChanged(nameof(SidebarLibraryStatusLabel));
                OnPropertyChanged(nameof(SidebarLibraryStatusCount));
                OnPropertyChanged(nameof(SidebarLibraryFraction));
                OnPropertyChanged(nameof(TrayStatusText));
            });
        });
    }
}
