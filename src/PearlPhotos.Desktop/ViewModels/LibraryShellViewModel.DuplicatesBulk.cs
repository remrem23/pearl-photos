using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Desktop;

/// <summary>
/// T180 (the owner chose the list, variant A): the duplicate groups as compact rows with a tick each; "Select all N" (every
/// group of the filter, the pages not loaded yet too); a bar at the bottom while groups are ticked ("12 groups selected ·
/// 17 copies will go · 1.3 GB will be freed"); one confirmation for all; then group after group through the same path as
/// "Keep selected, remove N" (the copy marked Keep stays), off the UI thread, with its progress in the background panel,
/// Stop after the current group, and a group that is refused left in the list with its reason.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    private readonly HashSet<string> pickedDuplicateGroups = new(StringComparer.Ordinal);
    private int lastPickedDuplicateIndex = -1;
    private bool isPickingAllDuplicates;
    private bool isRemovingPickedDuplicates;
    private CancellationTokenSource? pickedRemovalStop;
    private int pickedRemovalDone;
    private int pickedRemovalTotal;
    private ICommand? pickDuplicateGroupCommand;
    private ICommand? clearDuplicatePicksCommand;
    private ICommand? removePickedDuplicatesCommand;
    private ICommand? stopPickedRemovalCommand;
    private ICommand? toggleDuplicateRowCommand;

    /// <summary>Tests: the last removal of many (the work, and its end).</summary>
    internal Task PickedDuplicatesRemoval { get; private set; } = Task.CompletedTask;

    /// <summary>Tests: awaited before each group of a removal of many (to stop in the middle).</summary>
    internal Func<int, Task>? BeforePickedGroupRemoval { get; set; }

    public ICommand PickDuplicateGroupCommand => pickDuplicateGroupCommand ??= new RelayCommand(parameter =>
    {
        if (parameter is DuplicateGroupViewModel group)
        {
            PickDuplicateGroup(group, range: false);
        }
    });

    public ICommand ToggleDuplicateRowCommand => toggleDuplicateRowCommand ??= new RelayCommand(parameter =>
    {
        if (parameter is DuplicateGroupViewModel group)
        {
            group.IsExpanded = !group.IsExpanded;
        }
    });

    /// <summary>"Select all N": all of the filter, or none when all are ticked.</summary>
    public ICommand TogglePickAllDuplicatesCommand => togglePickAllDuplicatesCommand ??= new RelayCommand(() => AllDuplicatesPicked = true, () => !isRemovingPickedDuplicates);

    private ICommand? togglePickAllDuplicatesCommand;

    public ICommand ClearDuplicatePicksCommand => clearDuplicatePicksCommand ??= new RelayCommand(ClearDuplicatePicks, () => !isRemovingPickedDuplicates);

    public ICommand RemovePickedDuplicatesCommand => removePickedDuplicatesCommand ??= new RelayCommand(
        () => PickedDuplicatesRemoval = RemovePickedDuplicatesAsync(),
        () => HasPickedDuplicates && !isRemovingPickedDuplicates);

    public ICommand StopPickedRemovalCommand => stopPickedRemovalCommand ??= new RelayCommand(() =>
    {
        pickedRemovalStop?.Cancel();
        OnPropertyChanged(nameof(PickedRemovalProgressText));
    });

    /// <summary>The ticked groups (loaded), in the list's order.</summary>
    public IReadOnlyList<DuplicateGroupViewModel> PickedDuplicateGroups => DuplicateGroups.Where(group => group.IsPicked).ToList();

    public bool HasPickedDuplicates => DuplicateGroups.Any(group => group.IsPicked);

    /// <summary>The bar shows while groups are ticked, and while their removal goes on.</summary>
    public bool IsDuplicateBarVisible => HasPickedDuplicates || isRemovingPickedDuplicates;

    public bool IsRemovingPickedDuplicates => isRemovingPickedDuplicates;

    public bool IsNotRemovingPickedDuplicates => !isRemovingPickedDuplicates;

    /// <summary>"12 groups selected".</summary>
    public string PickedDuplicatesTitle => PearlText.Plural(Strings.Duplicates_BulkPicked, PickedDuplicateGroups.Count);

    /// <summary>"· 17 copies will go · 1.3 GB will be freed".</summary>
    public string PickedDuplicatesDetail
    {
        get
        {
            var picked = PickedDuplicateGroups;
            var copies = picked.Sum(group => group.ExtraCount);
            var bytes = picked.Sum(group => group.ExtraBytes);
            return " · " + PearlText.Plural(Strings.Duplicates_BulkWillRemove, copies) + " · " + PearlText.Format(Strings.Duplicates_BulkWillFree, DesktopMetadataFormatter.FormatFileSize(bytes));
        }
    }

    /// <summary>"Remove 17 copies…".</summary>
    public string RemovePickedDuplicatesText => PearlText.Plural(Strings.Duplicates_BulkRemove, PickedDuplicateGroups.Sum(group => group.ExtraCount));

    /// <summary>"Removing duplicates: 7 of 12 groups" (or "Stopping after this group…").</summary>
    public string PickedRemovalProgressText => pickedRemovalStop?.IsCancellationRequested == true
        ? Strings.Duplicates_BulkStopping
        : PearlText.Plural(Strings.Duplicates_BulkProgress, pickedRemovalTotal, pickedRemovalDone);

    /// <summary>"Select all 248": every group of the filter. Three states: all, some (null), none.</summary>
    public bool? AllDuplicatesPicked
    {
        get
        {
            var pickable = DuplicateGroups.Count(group => group.CanBePicked);
            var picked = DuplicateGroups.Count(group => group.IsPicked);
            if (picked == 0)
            {
                return false;
            }

            return picked == pickable && !HasMoreDuplicateGroups ? true : null;
        }
        set
        {
            // A click: from "all" to none; from none or some, all of the filter.
            if (AllDuplicatesPicked == true)
            {
                ClearDuplicatePicks();
            }
            else
            {
                PickedDuplicatesLoad = PickAllDuplicatesAsync();
            }
        }
    }

    /// <summary>Tests: the last "Select all" (it may load the pages not shown yet).</summary>
    internal Task PickedDuplicatesLoad { get; private set; } = Task.CompletedTask;

    public string PickAllDuplicatesText => PearlText.Format(Strings.Duplicates_PickAll, duplicateTotalGroups);

    /// <summary>A click on a row (not on its buttons): its tick on or off; with Shift, every row from the last one clicked.</summary>
    public void PickDuplicateGroup(DuplicateGroupViewModel group, bool range)
    {
        var index = DuplicateGroups.IndexOf(group);
        if (index < 0 || isRemovingPickedDuplicates)
        {
            return;
        }

        if (range && lastPickedDuplicateIndex >= 0 && lastPickedDuplicateIndex < DuplicateGroups.Count)
        {
            var on = !group.IsPicked || DuplicateGroups[lastPickedDuplicateIndex].IsPicked;
            for (var each = Math.Min(index, lastPickedDuplicateIndex); each <= Math.Max(index, lastPickedDuplicateIndex); each++)
            {
                SetPicked(DuplicateGroups[each], on);
            }
        }
        else
        {
            SetPicked(group, !group.IsPicked);
        }

        lastPickedDuplicateIndex = index;
        RaisePickedDuplicates();
    }

    /// <summary>Every group of the filter ticked: the pages not loaded yet are loaded first.</summary>
    public async Task PickAllDuplicatesAsync()
    {
        if (!HasLibrary || isPickingAllDuplicates || isRemovingPickedDuplicates)
        {
            return;
        }

        isPickingAllDuplicates = true;
        try
        {
            while (HasMoreDuplicateGroups)
            {
                var before = DuplicateGroups.Count;
                await LoadMoreDuplicateGroupsAsync().ConfigureAwait(true);
                if (DuplicateGroups.Count == before)
                {
                    break;
                }
            }

            foreach (var group in DuplicateGroups)
            {
                SetPicked(group, true);
            }
        }
        finally
        {
            isPickingAllDuplicates = false;
            RaisePickedDuplicates();
        }
    }

    public void ClearDuplicatePicks()
    {
        foreach (var group in DuplicateGroups)
        {
            group.IsPicked = false;
        }

        pickedDuplicateGroups.Clear();
        lastPickedDuplicateIndex = -1;
        RaisePickedDuplicates();
    }

    private void SetPicked(DuplicateGroupViewModel group, bool on)
    {
        group.IsPicked = on;
        if (group.IsPicked)
        {
            pickedDuplicateGroups.Add(group.Sha256);
        }
        else
        {
            pickedDuplicateGroups.Remove(group.Sha256);
        }
    }

    /// <summary>The list was loaded or reloaded: the groups ticked before stay ticked.</summary>
    private void ApplyDuplicatePicks()
    {
        foreach (var group in DuplicateGroups)
        {
            group.IsPicked = pickedDuplicateGroups.Contains(group.Sha256);
        }

        RaisePickedDuplicates();
    }

    /// <summary>A filter or sort chosen: a new list, nothing ticked.</summary>
    private void ForgetDuplicatePicks()
    {
        pickedDuplicateGroups.Clear();
        lastPickedDuplicateIndex = -1;
        RaisePickedDuplicates();
    }

    /// <summary>"Remove N copies…": one confirmation, then group after group (the copy marked Keep stays in each).</summary>
    public async Task RemovePickedDuplicatesAsync()
    {
        var groups = PickedDuplicateGroups.Where(group => group.CanBePicked && group.Keeper is not null).ToList();
        if (!HasLibrary || groups.Count == 0 || isRemovingPickedDuplicates)
        {
            return;
        }

        var dialog = new DuplicateRemovalDialogViewModel(groups);
        if (!duplicateRemovalDialogService.Confirm(dialog))
        {
            StatusMessage = Strings.Duplicates_NothingRemovedStatus;
            return;
        }

        var paths = RequirePaths();
        isRemovingPickedDuplicates = true;
        using var stop = new CancellationTokenSource();
        pickedRemovalStop = stop;
        pickedRemovalTotal = groups.Count;
        pickedRemovalDone = 0;
        RaisePickedDuplicates();
        ReportActivity(BackgroundActivityFeed.Kinds.DuplicatesRemoval, true, 0, groups.Count);
        int removedCopies = 0, toRecycleBin = 0, toPearlTrash = 0, doneGroups = 0;
        var refused = new List<(DuplicateGroupViewModel Group, string Reason)>();
        var removedFrom = new List<DuplicateGroupViewModel>();
        try
        {
            for (var index = 0; index < groups.Count; index++)
            {
                if (stop.IsCancellationRequested)
                {
                    break;
                }

                if (BeforePickedGroupRemoval is { } before)
                {
                    await before(index).ConfigureAwait(true);
                    if (stop.IsCancellationRequested)
                    {
                        break;
                    }
                }

                var group = groups[index];
                var keeper = group.Keeper!;
                var others = group.Others.ToList();
                // Exactly the copies the dialog counted (T91): a copy found meanwhile is not removed with them.
                var confirmed = others.Select(copy => copy.AssetId).Append(keeper.AssetId).ToList();
                group.IsWorking = true;
                DuplicateActionResult? result = null;
                string? failure = null;
                try
                {
                    result = await coordinator.KeepOneDuplicateAsync(paths, group.Sha256, keeper.AssetId, dialog.ModeFor(group), dialog.TransferMemberships, CancellationToken.None, confirmed)
                        .ConfigureAwait(true);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    failure = ex is LibraryLockException ? Strings.Duplicates_LibraryBusy : Reason(ex);
                }
                finally
                {
                    group.IsWorking = false;
                }

                var moved = result is null ? 0 : result.MovedToPearlTrash.Count + result.MovedToWindowsRecycleBin.Count;
                if (result is not null && moved > 0)
                {
                    removedCopies += moved;
                    toRecycleBin += result.MovedToWindowsRecycleBin.Count;
                    toPearlTrash += result.MovedToPearlTrash.Count;
                    doneGroups++;
                    removedFrom.Add(group);
                }

                if (failure is not null || result is null || !result.Succeeded)
                {
                    refused.Add((group, failure ?? (result is null ? Strings.Duplicates_NothingRemovedTitle : DescribeDuplicateRefusal(result))));
                }

                pickedRemovalDone = index + 1;
                ReportActivity(BackgroundActivityFeed.Kinds.DuplicatesRemoval, true, pickedRemovalDone, groups.Count);
                OnPropertyChanged(nameof(PickedRemovalProgressText));
            }
        }
        finally
        {
            ReportActivity(BackgroundActivityFeed.Kinds.DuplicatesRemoval, false, 0, 0);
            pickedRemovalStop = null;
        }

        var stopped = stop.IsCancellationRequested && pickedRemovalDone < groups.Count;
        var notTried = groups.Count - pickedRemovalDone;

        // The list follows: groups resolved leave it, a refused one stays with its reason; the rest stay ticked when stopped.
        var reasons = refused.ToDictionary(item => item.Group, item => item.Reason);
        foreach (var group in groups.Take(pickedRemovalDone))
        {
            pickedDuplicateGroups.Remove(group.Sha256);
            var now = await UpdateDuplicateGroupInListAsync(paths, group).ConfigureAwait(true);
            if (now is not null && reasons.TryGetValue(group, out var reason))
            {
                now.RefusalText = PearlText.Format(Strings.Duplicates_RowRefused, reason);
                now.IsPicked = false;
            }
        }

        isRemovingPickedDuplicates = false;
        await RefreshDuplicateStatusCoreAsync(CancellationToken.None).ConfigureAwait(true);
        ApplyDuplicatePicks();
        RaiseDuplicateList();
        if (removedCopies > 0)
        {
            // Pearl Trash and the photos changed: their counts and the grid follow.
            ObserveBackgroundFault(RunQuietlyAsync(() => RefreshTrashCoreAsync(CancellationToken.None), Strings.Trash_RefreshFailed));
            ObserveBackgroundFault(RunQuietlyAsync(() => RefreshLibrarySummaryCoreAsync(CancellationToken.None), Strings.Duplicates_LibraryRefreshFailed));
            ScheduleCatalogRefresh();
        }

        DuplicateResult = DescribePickedRemoval(removedCopies, doneGroups, toRecycleBin, toPearlTrash, refused.Count, stopped ? notTried : 0);
    }

    /// <summary>"Removed 17 copies from 12 groups. 15 in the Windows Recycle Bin, 2 in Pearl Trash." (+ refusals, a stop).</summary>
    internal static DuplicateResultText DescribePickedRemoval(int copies, int groups, int toRecycleBin, int toPearlTrash, int refused, int notTried)
    {
        var lines = new List<string>();
        // Where the copies went; a bin that got nothing isn't named (T183: no "0 copies in Pearl Trash").
        if (toRecycleBin > 0 && toPearlTrash > 0)
        {
            lines.Add(PearlText.Format(Strings.Duplicates_BulkDoneDetail, PearlText.Plural(Strings.Duplicates_BulkCopies, toRecycleBin), PearlText.Plural(Strings.Duplicates_BulkCopies, toPearlTrash)));
        }
        else if (toRecycleBin > 0)
        {
            lines.Add(PearlText.Format(Strings.Duplicates_BulkDoneToRecycleBin, PearlText.Plural(Strings.Duplicates_BulkCopies, toRecycleBin)));
        }
        else if (toPearlTrash > 0)
        {
            lines.Add(PearlText.Format(Strings.Duplicates_BulkDoneToPearlTrash, PearlText.Plural(Strings.Duplicates_BulkCopies, toPearlTrash)));
        }

        if (refused > 0)
        {
            lines.Add(PearlText.Format(Strings.Duplicates_BulkRefused, PearlText.Plural(Strings.Duplicates_BulkGroups, refused)));
        }

        if (notTried > 0)
        {
            lines.Add(PearlText.Plural(Strings.Duplicates_BulkStopped, notTried));
        }

        var title = copies > 0
            ? PearlText.Format(Strings.Duplicates_BulkDoneTitle, PearlText.Plural(Strings.Duplicates_BulkCopies, copies), PearlText.Plural(Strings.Duplicates_BulkGroupsGenitive, groups))
            : Strings.Duplicates_NothingRemovedTitle;
        var tone = copies > 0 && refused == 0 ? DuplicateResultTone.Done : DuplicateResultTone.Refused;
        return new DuplicateResultText(tone, title, string.Join(" ", lines));
    }

    private void RaisePickedDuplicates()
    {
        foreach (var name in new[]
                 {
                     nameof(HasPickedDuplicates), nameof(IsDuplicateBarVisible), nameof(PickedDuplicatesTitle), nameof(PickedDuplicatesDetail),
                     nameof(RemovePickedDuplicatesText), nameof(AllDuplicatesPicked), nameof(PickAllDuplicatesText), nameof(IsRemovingPickedDuplicates),
                     nameof(IsNotRemovingPickedDuplicates), nameof(PickedRemovalProgressText), nameof(PickedDuplicateGroups)
                 })
        {
            OnPropertyChanged(name);
        }

        (togglePickAllDuplicatesCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (clearDuplicatePicksCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (removePickedDuplicatesCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }
}
