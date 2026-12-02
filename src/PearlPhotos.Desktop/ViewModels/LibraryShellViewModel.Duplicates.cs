using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Desktop;

/// <summary>A sort of the Duplicates list ("Sort: Most space").</summary>
public sealed record DuplicateSortOption(DuplicateGroupSort Sort, string Label)
{
    private readonly string label = Label;

    /// <summary>
    /// The words, read from the resources in the language now when the option was made from one (<see cref="Key"/>), so a
    /// language applied after the options were first made is followed (T138: "Most space" stayed English).
    /// </summary>
    public string Label
    {
        get => Key is null ? label : Strings.ResourceManager.GetString(Key, Strings.Culture) ?? label;
        init => label = value;
    }

    /// <summary>The resource the words come from (null: the words as given).</summary>
    public string? Key { get; init; }

    public static IReadOnlyList<DuplicateSortOption> All { get; } =
    [
        new(DuplicateGroupSort.MostSpace, Strings.Duplicates_SortMostSpace) { Key = nameof(Strings.Duplicates_SortMostSpace) },
        new(DuplicateGroupSort.MostCopies, Strings.Duplicates_SortMostCopies) { Key = nameof(Strings.Duplicates_SortMostCopies) },
        new(DuplicateGroupSort.Newest, Strings.Duplicates_SortNewest) { Key = nameof(Strings.Duplicates_SortNewest) }
    ];

    public override string ToString() => Label;
}

/// <summary>How the result line above the list looks: done (green), nothing done or stopped (amber), incident (red).</summary>
public enum DuplicateResultTone
{
    Done,
    Refused,
    Incident
}

/// <summary>What the result line says after an action.</summary>
public sealed record DuplicateResultText(DuplicateResultTone Tone, string Title, string Detail);

/// <summary>
/// Duplicates (T13c): exact copies of the same file, found by SHA-256 in the background. The summary (groups, extra
/// copies, space), filters and sort, the groups as cards (pages of 100), the copy the person keeps, and the actions —
/// each through the coordinator and its <see cref="DuplicateActionService"/>, which checks everything again, and only after
/// the Pearl confirmation (<see cref="IDuplicateRemovalDialogService"/>). Nothing is ever deleted permanently here.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    public const string DuplicatesPage = "Duplicates";
    internal const int DuplicateGroupPageSize = 100;

    /// <summary>While the check runs, the list follows what it finds at most this often.</summary>
    private static readonly TimeSpan DuplicateLiveRefreshInterval = TimeSpan.FromSeconds(3);

    private readonly IDuplicateRemovalDialogService duplicateRemovalDialogService;
    private DuplicateSummary duplicateSummary = DuplicateSummary.Empty;
    private DuplicateCheckStatus duplicateCheckStatus = new(0, 0);
    private DuplicateGroupFilter duplicateFilter = DuplicateGroupFilter.All;
    private DuplicateSortOption selectedDuplicateSort = DuplicateSortOption.All[0];
    private int duplicateTotalGroups;
    private bool duplicatesLoaded;
    private bool duplicateHashRunning;
    private bool duplicateHashAttempted;
    private int duplicatePassProcessed;
    private int duplicatePassTotal;
    private DateTimeOffset? duplicatesCheckedAt;
    private DateTimeOffset lastDuplicateLiveRefresh = DateTimeOffset.MinValue;
    private int duplicateListVersion;
    private bool isLoadingMoreDuplicates;
    private DuplicateResultText? duplicateResult;
    private DuplicateGroupViewModel? focusedDuplicateGroup;
    private RelayCommand? selectDuplicateKeeperCommand;
    private RelayCommand? keepAllDuplicatesCommand;
    private RelayCommand? keepSelectedDuplicatesCommand;
    private RelayCommand? removeDuplicateCopyCommand;
    private RelayCommand? openDuplicateCopyCommand;
    private RelayCommand? showDuplicateCopyInExplorerCommand;
    private RelayCommand? checkDuplicatesAgainCommand;
    private RelayCommand? dismissDuplicateResultCommand;
    private RelayCommand? setDuplicateFilterCommand;

    /// <summary>Clock of the Duplicates screen ("Checked today 14:05"); tests set it.</summary>
    internal Func<DateTimeOffset> DuplicatesClock { get; set; } = () => DateTimeOffset.Now;

    public bool IsDuplicatesPage => CurrentPage == DuplicatesPage;

    /// <summary>The groups loaded so far, in the chosen sort and filter (the list virtualizes the cards).</summary>
    public ObservableCollection<DuplicateGroupViewModel> DuplicateGroups { get; } = [];

    public IReadOnlyList<DuplicateSortOption> DuplicateSortOptions => DuplicateSortOption.All;

    public DuplicateSummary DuplicateSummary => duplicateSummary;

    public DuplicateCheckStatus DuplicateCheckStatus => duplicateCheckStatus;

    /// <summary>The sidebar's counter: groups of exact copies (not the kept ones); hidden at 0.</summary>
    public int DuplicateGroupCount => duplicateSummary.Groups;

    public bool HasDuplicateGroupCount => duplicateSummary.Groups > 0;

    // The summary's numbers, each once.
    public string DuplicateGroupsText => PearlFormat.Number(duplicateSummary.Groups);

    public string DuplicateExtraCopiesText => PearlFormat.Number(duplicateSummary.ExtraCopies);

    public string DuplicateFreeableText => DesktopMetadataFormatter.FormatFileSize(duplicateSummary.ExtraBytes);

    public string DuplicateInOriginalsText => DesktopMetadataFormatter.FormatFileSize(duplicateSummary.ExtraBytesInOriginals);

    public string DuplicateInFoldersText => DesktopMetadataFormatter.FormatFileSize(duplicateSummary.ExtraBytesInLibraryFolders);

    public string DuplicateFreeableToolTip
        => Strings.Duplicates_FreeableToolTip;

    /// <summary>The check is running (a hashing pass is under way, or candidates wait for their first pass).</summary>
    public bool IsDuplicateChecking => duplicateHashRunning || (!duplicateHashAttempted && duplicateCheckStatus.Pending > 0);

    public bool IsDuplicateCheckDone => !IsDuplicateChecking;

    /// <summary>Files compared so far (the files whose size matches another's are the ones to compare).</summary>
    public int DuplicateCheckedCount
        => duplicateHashRunning && duplicatePassTotal > 0
            ? Math.Clamp(duplicateCheckStatus.Candidates - duplicatePassTotal + duplicatePassProcessed, 0, duplicateCheckStatus.Candidates)
            : duplicateCheckStatus.Hashed;

    /// <summary>The check's progress, 0 to 1 (PearlProgress).</summary>
    public double DuplicateCheckProgress
        => duplicateCheckStatus.Candidates == 0 ? 0 : (double)DuplicateCheckedCount / duplicateCheckStatus.Candidates;

    public string DuplicateCheckProgressText
        => PearlText.Format(Strings.Duplicates_CheckProgress, DuplicateCheckedCount, duplicateCheckStatus.Candidates);

    public string DuplicatesHeroTitle
        => IsDuplicateChecking
            ? duplicateSummary.Groups switch
            {
                0 => Strings.Duplicates_HeroNoneFoundYet,
                var groups => PearlText.Plural(Strings.Duplicates_HeroGroupsSoFar, groups)
            }
            : duplicateSummary.Groups switch
            {
                0 => Strings.Duplicates_HeroNoDuplicates,
                var groups => PearlText.Plural(Strings.Duplicates_HeroGroups, groups)
            };

    /// <summary>"Checked today 14:05 · 3 050 photos and videos of the same size compared byte for byte".</summary>
    public string DuplicateCheckLine
    {
        get
        {
            var when = duplicatesCheckedAt is { } at
                ? PearlText.Format(Strings.Duplicates_CheckedAt, FormatDuplicateCheckTime(at, DuplicatesClock()))
                : Strings.Duplicates_Checked;
            var compared = duplicateCheckStatus.Candidates == 0
                ? Strings.Duplicates_NoSameSize
                : PearlText.Format(Strings.Duplicates_ComparedCount, duplicateCheckStatus.Hashed);
            var unread = duplicateCheckStatus.Pending > 0
                ? " · " + PearlText.Format(Strings.Duplicates_CouldNotRead, duplicateCheckStatus.Pending)
                : "";
            return $"{when} · {compared}{unread}";
        }
    }

    public bool HasDuplicateGroupsSoFar => IsDuplicateChecking && duplicateSummary.Groups > 0;

    public bool HasDuplicateGroups => DuplicateGroups.Count > 0;

    /// <summary>The summary's picture: two copies of the first group (the copy kept in front).</summary>
    public DuplicateCopyViewModel? DuplicateHeroFront => DuplicateGroups.FirstOrDefault() is { } group ? group.Keeper ?? group.Copies[0] : null;

    public DuplicateCopyViewModel? DuplicateHeroBack => DuplicateGroups.FirstOrDefault() is { } group ? group.Others.FirstOrDefault() ?? group.Copies[^1] : null;

    public bool HasDuplicateHero => DuplicateGroups.Count > 0;

    public bool HasNoDuplicateHero => DuplicateGroups.Count == 0;

    /// <summary>Before the first check has found anything: "Checking…" with progress instead of the list.</summary>
    public bool IsDuplicateFirstCheckVisible => IsDuplicateChecking && duplicateSummary.Groups == 0 && DuplicateGroups.Count == 0;

    /// <summary>"No exact duplicates": the check is done and found nothing.</summary>
    public bool IsDuplicateEmptyVisible => duplicatesLoaded && !IsDuplicateChecking && duplicateSummary.Groups == 0;

    /// <summary>The chosen filter has no groups (others do).</summary>
    public bool IsDuplicateFilterEmptyVisible => duplicatesLoaded && duplicateSummary.Groups > 0 && DuplicateGroups.Count == 0;

    public bool IsDuplicateToolbarVisible => duplicateSummary.Groups > 0;

    public bool IsDuplicateStatsVisible => duplicateSummary.Groups > 0;

    public string DuplicateEmptyText
        => duplicateCheckStatus.Candidates == 0
            ? Strings.Duplicates_EmptyNoSameSize
            : PearlText.Format(Strings.Duplicates_EmptyCompared, duplicateCheckStatus.Hashed);

    public DuplicateGroupFilter DuplicateFilter
    {
        get => duplicateFilter;
        set
        {
            if (SetProperty(ref duplicateFilter, value))
            {
                RaiseDuplicateFilter();
                ReloadDuplicateList();
            }
        }
    }

    public bool IsDuplicateFilterAll
    {
        get => duplicateFilter == DuplicateGroupFilter.All;
        set
        {
            if (value)
            {
                DuplicateFilter = DuplicateGroupFilter.All;
            }
        }
    }

    public bool IsDuplicateFilterPearlCopy
    {
        get => duplicateFilter == DuplicateGroupFilter.HasPearlOriginalsCopy;
        set
        {
            if (value)
            {
                DuplicateFilter = DuplicateGroupFilter.HasPearlOriginalsCopy;
            }
        }
    }

    public bool IsDuplicateFilterFoldersOnly
    {
        get => duplicateFilter == DuplicateGroupFilter.OnlyLibraryFolders;
        set
        {
            if (value)
            {
                DuplicateFilter = DuplicateGroupFilter.OnlyLibraryFolders;
            }
        }
    }

    public string DuplicateFilterAllCount => PearlFormat.Number(duplicateSummary.Groups);

    public string DuplicateFilterPearlCopyCount => PearlFormat.Number(duplicateSummary.GroupsWithPearlCopy);

    public string DuplicateFilterFoldersOnlyCount => PearlFormat.Number(duplicateSummary.GroupsOnlyInLibraryFolders);

    public DuplicateSortOption SelectedDuplicateSort
    {
        get => selectedDuplicateSort;
        set
        {
            // A ComboBox sets null while its items are replaced: keep the sort.
            if (value is not null && SetProperty(ref selectedDuplicateSort, value))
            {
                ReloadDuplicateList();
            }
        }
    }

    /// <summary>Groups in the chosen filter (all of them, not only the loaded ones).</summary>
    public int DuplicateTotalGroups => duplicateTotalGroups;

    public bool HasMoreDuplicateGroups => DuplicateGroups.Count < duplicateTotalGroups;

    public DuplicateResultText? DuplicateResult
    {
        get => duplicateResult;
        private set
        {
            if (SetProperty(ref duplicateResult, value))
            {
                OnPropertyChanged(nameof(HasDuplicateResult));
            }
        }
    }

    public bool HasDuplicateResult => duplicateResult is not null;

    public DuplicateGroupViewModel? FocusedDuplicateGroup => focusedDuplicateGroup;

    /// <summary>The list should bring this group into view (keyboard).</summary>
    public event EventHandler<DuplicateGroupViewModel>? DuplicateGroupFocusRequested;

    /// <summary>Click on a copy: it becomes the one that stays (a copy that can't be kept is refused).</summary>
    public ICommand SelectDuplicateKeeperCommand
        => selectDuplicateKeeperCommand ??= new RelayCommand(parameter =>
        {
            if (parameter is DuplicateCopyViewModel copy)
            {
                FocusDuplicateCopy(copy);
                copy.Group.SelectKeeper(copy);
                // T180: the bar's numbers follow the copy that stays.
                RaisePickedDuplicates();
            }
        });

    public ICommand KeepAllDuplicatesCommand
        => keepAllDuplicatesCommand ??= new RelayCommand(parameter =>
        {
            if (parameter is DuplicateGroupViewModel group)
            {
                _ = RunQuietlyAsync(() => KeepAllDuplicatesAsync(group), Strings.Duplicates_KeepAllFailed);
            }
        });

    public ICommand KeepSelectedDuplicatesCommand
        => keepSelectedDuplicatesCommand ??= new RelayCommand(parameter =>
        {
            if (parameter is DuplicateGroupViewModel group)
            {
                _ = RunQuietlyAsync(() => KeepSelectedDuplicatesAsync(group), Strings.Duplicates_RemovingFailed);
            }
        });

    public ICommand RemoveDuplicateCopyCommand
        => removeDuplicateCopyCommand ??= new RelayCommand(parameter =>
        {
            if (parameter is DuplicateCopyViewModel copy)
            {
                _ = RunQuietlyAsync(() => RemoveDuplicateCopyAsync(copy), Strings.Duplicates_RemovingCopyFailed);
            }
        });

    public ICommand OpenDuplicateCopyCommand
        => openDuplicateCopyCommand ??= new RelayCommand(parameter =>
        {
            if (parameter is DuplicateCopyViewModel copy)
            {
                _ = RunQuietlyAsync(() => OpenDuplicateCopyAsync(copy), Strings.Duplicates_OpenViewerFailed);
            }
        });

    public ICommand ShowDuplicateCopyInExplorerCommand
        => showDuplicateCopyInExplorerCommand ??= new RelayCommand(parameter =>
        {
            if (parameter is DuplicateCopyViewModel copy)
            {
                ShowDuplicateCopyInExplorer(copy);
            }
        });

    /// <summary>Check again: look at every group's files again now, and let the background check run at once.</summary>
    public ICommand CheckDuplicatesAgainCommand
        => checkDuplicatesAgainCommand ??= new RelayCommand(() =>
        {
            backgroundJobsSignal.Release();
            _ = RunQuietlyAsync(() => RefreshDuplicatesCoreAsync(CancellationToken.None), Strings.Duplicates_Failed);
        });

    public ICommand DismissDuplicateResultCommand
        => dismissDuplicateResultCommand ??= new RelayCommand(() => DuplicateResult = null);

    /// <summary>The empty-filter state's "Show all groups".</summary>
    public ICommand SetDuplicateFilterCommand
        => setDuplicateFilterCommand ??= new RelayCommand(parameter =>
        {
            if (parameter is DuplicateGroupFilter filter)
            {
                DuplicateFilter = filter;
            }
        });

    /// <summary>The page opens: the check's state, the summary and the first page of groups.</summary>
    public async Task RefreshDuplicatesCoreAsync(CancellationToken cancellationToken)
    {
        if (!HasLibrary)
        {
            return;
        }

        await RefreshDuplicateStatusCoreAsync(cancellationToken).ConfigureAwait(true);
        await LoadDuplicateGroupsCoreAsync(merge: false, cancellationToken).ConfigureAwait(true);
    }

    /// <summary>The check's state and the summary (the sidebar counter): catalog only, no file is read.</summary>
    private async Task RefreshDuplicateStatusCoreAsync(CancellationToken cancellationToken)
    {
        var paths = RequirePaths();
        duplicateCheckStatus = await coordinator.GetDuplicateCheckStatusAsync(paths, cancellationToken).ConfigureAwait(true);
        duplicateSummary = await coordinator.GetDuplicateSummaryAsync(paths, cancellationToken).ConfigureAwait(true);
        if (!IsDuplicateChecking)
        {
            duplicatesCheckedAt = DuplicatesClock();
        }

        RaiseDuplicateSummary();
    }

    /// <summary>
    /// Loads the groups of the chosen filter and sort: the first page, or (<paramref name="merge"/>) as many as are loaded,
    /// updating the cards in place so the list does not jump and the copies chosen to keep stay chosen.
    /// </summary>
    private async Task LoadDuplicateGroupsCoreAsync(bool merge, CancellationToken cancellationToken)
    {
        var version = ++duplicateListVersion;
        var paths = RequirePaths();
        var limit = merge ? Math.Clamp(DuplicateGroups.Count, DuplicateGroupPageSize, 500) : DuplicateGroupPageSize;
        var page = await coordinator.ListDuplicateGroupsAsync(
                paths,
                new DuplicateGroupQuery(selectedDuplicateSort.Sort, duplicateFilter, 0, limit),
                cancellationToken)
            .ConfigureAwait(true);
        if (version != duplicateListVersion)
        {
            return;
        }

        var keepers = DuplicateGroups.Where(group => group.Keeper is not null).ToDictionary(group => group.Sha256, group => group.Keeper!.AssetId, StringComparer.Ordinal);
        var existing = DuplicateGroups.ToDictionary(group => group.Sha256, StringComparer.Ordinal);
        var groups = page.Groups.Select(view => existing.TryGetValue(view.Sha256, out var same) && Signature(same.View) == Signature(view)
                ? same
                : Restore(new DuplicateGroupViewModel(view, paths), keepers))
            .ToList();

        ReplaceDuplicateGroups(groups);
        duplicateTotalGroups = page.TotalGroups;
        duplicatesLoaded = true;
        RaiseDuplicateList();
        await LoadDuplicateThumbnailsAsync(paths, groups.Where(group => !existing.ContainsKey(group.Sha256) || existing[group.Sha256] != group).ToList(), cancellationToken).ConfigureAwait(true);
    }

    /// <summary>The next page of groups (the list asks when it nears its end).</summary>
    public async Task LoadMoreDuplicateGroupsAsync()
    {
        if (!HasLibrary || isLoadingMoreDuplicates || !HasMoreDuplicateGroups)
        {
            return;
        }

        isLoadingMoreDuplicates = true;
        try
        {
            var version = duplicateListVersion;
            var paths = RequirePaths();
            var page = await coordinator.ListDuplicateGroupsAsync(
                    paths,
                    new DuplicateGroupQuery(selectedDuplicateSort.Sort, duplicateFilter, DuplicateGroups.Count, DuplicateGroupPageSize))
                .ConfigureAwait(true);
            if (version != duplicateListVersion)
            {
                return;
            }

            var known = DuplicateGroups.Select(group => group.Sha256).ToHashSet(StringComparer.Ordinal);
            var added = page.Groups.Where(view => known.Add(view.Sha256)).Select(view => new DuplicateGroupViewModel(view, paths)).ToList();
            foreach (var group in added)
            {
                DuplicateGroups.Add(group);
            }

            duplicateTotalGroups = page.TotalGroups;
            RaiseDuplicateList();
            await LoadDuplicateThumbnailsAsync(paths, added, CancellationToken.None).ConfigureAwait(true);
        }
        finally
        {
            isLoadingMoreDuplicates = false;
        }
    }

    /// <summary>"Keep all": the group goes away until another copy joins it. Nothing is changed on disk.</summary>
    public async Task KeepAllDuplicatesAsync(DuplicateGroupViewModel group)
    {
        if (!HasLibrary || group.IsWorking)
        {
            return;
        }

        group.IsWorking = true;
        DuplicateActionResult result;
        try
        {
            // The copies on the card: a copy that joined the group meanwhile is not hidden with them (T91).
            result = await coordinator.KeepAllDuplicatesAsync(
                    RequirePaths(), group.Sha256, confirmedCopyIds: group.Copies.Select(copy => copy.AssetId).ToList())
                .ConfigureAwait(true);
        }
        finally
        {
            group.IsWorking = false;
        }

        DuplicateResult = result.Succeeded
            ? new DuplicateResultText(
                DuplicateResultTone.Done,
                PearlText.Format(Strings.Duplicates_KeptAllTitle, group.Copies.Count),
                Strings.Duplicates_KeptAllDetail)
            : new DuplicateResultText(DuplicateResultTone.Refused, Strings.Duplicates_NothingChangedTitle, DescribeDuplicateRefusal(result));
        await AfterDuplicateActionAsync(group, anyMoved: false).ConfigureAwait(true);
    }

    /// <summary>"Keep selected, remove N…": the confirmation, then keep the chosen copy and remove the others.</summary>
    public async Task<DuplicateActionResult?> KeepSelectedDuplicatesAsync(DuplicateGroupViewModel group)
    {
        if (!HasLibrary || !group.CanKeepSelected || group.Keeper is not { } keeper)
        {
            return null;
        }

        var others = group.Others.ToList();
        var dialog = new DuplicateRemovalDialogViewModel(keeper, others, isSingleCopy: false);
        if (!duplicateRemovalDialogService.Confirm(dialog))
        {
            StatusMessage = Strings.Duplicates_NothingRemovedStatus;
            return null;
        }

        // Exactly the copies the dialog showed (T91): the background check may have added one while it was open.
        var confirmed = others.Select(copy => copy.AssetId).Append(keeper.AssetId).ToList();
        return await RunDuplicateRemovalAsync(
                group,
                dialog,
                () => coordinator.KeepOneDuplicateAsync(
                    RequirePaths(), group.Sha256, keeper.AssetId, dialog.Mode, dialog.TransferMemberships, confirmedCopyIds: confirmed))
            .ConfigureAwait(true);
    }

    /// <summary>⋯ › Remove this copy… (or Delete): the confirmation, then this copy only; the others stay.</summary>
    public async Task<DuplicateActionResult?> RemoveDuplicateCopyAsync(DuplicateCopyViewModel copy)
    {
        var group = copy.Group;
        if (!HasLibrary || group.IsWorking || !copy.CanRemove || group.KeeperForRemoving(copy) is not { } stays)
        {
            if (copy.RemoveBlockedReason is { } why)
            {
                StatusMessage = why;
            }

            return null;
        }

        var dialog = new DuplicateRemovalDialogViewModel(stays, [copy], isSingleCopy: true);
        if (!duplicateRemovalDialogService.Confirm(dialog))
        {
            StatusMessage = Strings.Duplicates_NothingRemovedStatus;
            return null;
        }

        return await RunDuplicateRemovalAsync(
                group,
                dialog,
                () => coordinator.RemoveDuplicateCopyAsync(RequirePaths(), group.Sha256, copy.AssetId, dialog.Mode, stays.AssetId, dialog.TransferMemberships))
            .ConfigureAwait(true);
    }

    private async Task<DuplicateActionResult?> RunDuplicateRemovalAsync(
        DuplicateGroupViewModel group,
        DuplicateRemovalDialogViewModel dialog,
        Func<Task<DuplicateActionResult>> action)
    {
        group.IsWorking = true;
        DuplicateActionResult result;
        try
        {
            result = await action().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            DuplicateResult = new DuplicateResultText(
                DuplicateResultTone.Refused,
                Strings.Duplicates_NothingRemovedTitle,
                ex is LibraryLockException ? Strings.Duplicates_LibraryBusy : Reason(ex));
            return null;
        }
        finally
        {
            group.IsWorking = false;
        }

        DuplicateResult = DescribeDuplicateResult(result, dialog.Remove);
        var anyMoved = result.MovedToPearlTrash.Count > 0 || result.MovedToWindowsRecycleBin.Count > 0;
        await AfterDuplicateActionAsync(group, anyMoved).ConfigureAwait(true);
        return result;
    }

    /// <summary>The group is updated in place or leaves the list; the summary and counter follow. No full reload.</summary>
    private async Task AfterDuplicateActionAsync(DuplicateGroupViewModel group, bool anyMoved)
    {
        await UpdateDuplicateGroupInListAsync(RequirePaths(), group).ConfigureAwait(true);
        await RefreshDuplicateStatusCoreAsync(CancellationToken.None).ConfigureAwait(true);
        RaiseDuplicateList();
        if (anyMoved)
        {
            // Pearl Trash and the photos changed: their counts and the grid follow.
            ObserveBackgroundFault(RunQuietlyAsync(() => RefreshTrashCoreAsync(CancellationToken.None), Strings.Trash_RefreshFailed));
            ObserveBackgroundFault(RunQuietlyAsync(() => RefreshLibrarySummaryCoreAsync(CancellationToken.None), Strings.Duplicates_LibraryRefreshFailed));
            ScheduleCatalogRefresh();
        }
    }

    /// <summary>
    /// The group as the catalog has it now: updated in place (the copy chosen to keep stays chosen, an open row stays open),
    /// or out of the list. Returns the group's new row, or null when it left the list.
    /// </summary>
    private async Task<DuplicateGroupViewModel?> UpdateDuplicateGroupInListAsync(LibraryPaths paths, DuplicateGroupViewModel group)
    {
        var now = await coordinator.GetDuplicateGroupAsync(paths, group.Sha256).ConfigureAwait(true);
        var index = DuplicateGroups.IndexOf(group);
        if (index < 0)
        {
            return null;
        }

        if (now is null || now.IsDismissed || !Matches(now, duplicateFilter))
        {
            DuplicateGroups.RemoveAt(index);
            duplicateTotalGroups = Math.Max(0, duplicateTotalGroups - 1);
            if (focusedDuplicateGroup == group)
            {
                FocusDuplicateGroup(DuplicateGroups.Count == 0 ? null : DuplicateGroups[Math.Min(index, DuplicateGroups.Count - 1)]);
            }

            return null;
        }

        var updated = Restore(new DuplicateGroupViewModel(now, paths), new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [group.Sha256] = group.Keeper?.AssetId ?? ""
        });
        updated.IsExpanded = group.IsExpanded;
        DuplicateGroups[index] = updated;
        if (focusedDuplicateGroup == group)
        {
            FocusDuplicateGroup(updated);
        }

        await LoadDuplicateThumbnailsAsync(paths, [updated], CancellationToken.None).ConfigureAwait(true);
        return updated;
    }

    private async Task OpenDuplicateCopyAsync(DuplicateCopyViewModel copy)
    {
        var paths = RequirePaths();
        var viewer = CreateViewer(paths, new LibraryCatalogQuery());
        await viewer.LoadAsync(copy.AssetId).ConfigureAwait(true);
        viewerWindowService.ShowViewer(viewer);
        StatusMessage = PearlText.Format(Strings.Duplicates_ViewerOpened, copy.FileName);
    }

    private void ShowDuplicateCopyInExplorer(DuplicateCopyViewModel copy)
    {
        if (!copy.Copy.IsRootAvailable || copy.Copy.FileExists == false)
        {
            ShowError(copy.KeepBlockedReason ?? Strings.Duplicates_CopyFileMissing);
            return;
        }

        try
        {
            assetFileActionService.RevealInExplorer(copy.FullPath);
        }
        catch (Exception ex) when (ex is System.IO.IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ShowError(PearlText.Format(Strings.Duplicates_CantShowInExplorer, ex.Message), ex);
        }
    }

    /// <summary>
    /// The Duplicates screen's keys: ↑/↓ between groups, ←/→ between copies, Space keeps the copy, Enter opens it in
    /// the viewer, Delete asks to remove it. (Esc closes the confirmation, which is its own window.)
    /// </summary>
    public bool HandleDuplicatesKey(Key key)
    {
        if (!IsDuplicatesPage || DuplicateGroups.Count == 0)
        {
            return false;
        }

        var group = focusedDuplicateGroup is { } focused && DuplicateGroups.Contains(focused) ? focused : null;
        switch (key)
        {
            case Key.Down or Key.Up:
            {
                var index = group is null ? -1 : DuplicateGroups.IndexOf(group);
                var next = group is null ? 0 : Math.Clamp(index + (key == Key.Down ? 1 : -1), 0, DuplicateGroups.Count - 1);
                FocusDuplicateGroup(DuplicateGroups[next]);
                if (key == Key.Down && next >= DuplicateGroups.Count - 3)
                {
                    _ = RunQuietlyAsync(LoadMoreDuplicateGroupsAsync, Strings.Duplicates_Failed);
                }

                return true;
            }
            case Key.Left or Key.Right:
            {
                group ??= DuplicateGroups[0];
                var current = group.Copies.FirstOrDefault(copy => copy.IsFocused);
                var index = current is null ? -1 : IndexOf(group.Copies, current);
                var next = current is null ? 0 : Math.Clamp(index + (key == Key.Right ? 1 : -1), 0, group.Copies.Count - 1);
                FocusDuplicateCopy(group.Copies[next]);
                return true;
            }
            case Key.Space when FocusedCopy(group) is { } copy:
                copy.Group.SelectKeeper(copy);
                return true;
            case Key.Enter when FocusedCopy(group) is { } copy:
                OpenDuplicateCopyCommand.Execute(copy);
                return true;
            case Key.Delete when FocusedCopy(group) is { } copy:
                RemoveDuplicateCopyCommand.Execute(copy);
                return true;
            default:
                return false;
        }

        static DuplicateCopyViewModel? FocusedCopy(DuplicateGroupViewModel? group)
            => group?.Copies.FirstOrDefault(copy => copy.IsFocused) ?? group?.Keeper;
    }

    private void FocusDuplicateGroup(DuplicateGroupViewModel? group)
    {
        if (focusedDuplicateGroup is { } previous && previous != group)
        {
            previous.IsFocused = false;
            foreach (var copy in previous.Copies)
            {
                copy.IsFocused = false;
            }
        }

        focusedDuplicateGroup = group;
        if (group is not null)
        {
            group.IsFocused = true;
            if (!group.Copies.Any(copy => copy.IsFocused))
            {
                (group.Keeper ?? group.Copies[0]).IsFocused = true;
            }

            DuplicateGroupFocusRequested?.Invoke(this, group);
        }

        OnPropertyChanged(nameof(FocusedDuplicateGroup));
    }

    private void FocusDuplicateCopy(DuplicateCopyViewModel copy)
    {
        FocusDuplicateGroup(copy.Group);
        foreach (var each in copy.Group.Copies)
        {
            each.IsFocused = each == copy;
        }
    }

    /// <summary>The background check reports progress (a background thread): the hero follows; the list now and then.</summary>
    private void OnDuplicateHashProgress(object? sender, HashBackfillProgress progress)
        => PostToUi(() => ApplyDuplicateHashProgress(progress));

    internal void ApplyDuplicateHashProgress(HashBackfillProgress progress)
    {
        duplicatePassProcessed = progress.Processed;
        duplicatePassTotal = progress.Total;
        var finished = progress.Processed >= progress.Total;
        duplicateHashRunning = !finished;
        if (finished)
        {
            duplicateHashAttempted = true;
        }

        RaiseDuplicateCheckState();
        ReportActivity(BackgroundActivityFeed.Kinds.Duplicates, !finished, progress.Processed, progress.Total);
        var now = DateTimeOffset.UtcNow;
        if (HasLibrary && (finished || progress.Processed == 0 || now - lastDuplicateLiveRefresh >= DuplicateLiveRefreshInterval))
        {
            lastDuplicateLiveRefresh = now;
            ObserveBackgroundFault(RunQuietlyAsync(RefreshDuplicatesLiveAsync, Strings.Duplicates_Failed));
        }
    }

    /// <summary>What the check found so far: the summary always (the counter), the list while the page is open.</summary>
    private async Task RefreshDuplicatesLiveAsync()
    {
        if (!HasLibrary)
        {
            return;
        }

        await RefreshDuplicateStatusCoreAsync(CancellationToken.None).ConfigureAwait(true);
        if (IsDuplicatesPage)
        {
            await LoadDuplicateGroupsCoreAsync(merge: true, CancellationToken.None).ConfigureAwait(true);
        }
    }

    /// <summary>A library opens: the screen starts empty, the check's state is read again.</summary>
    private void ResetDuplicates()
    {
        duplicateListVersion++;
        DuplicateGroups.Clear();
        focusedDuplicateGroup = null;
        duplicateSummary = DuplicateSummary.Empty;
        duplicateCheckStatus = new DuplicateCheckStatus(0, 0);
        duplicateTotalGroups = 0;
        duplicatesLoaded = false;
        duplicateHashRunning = false;
        duplicateHashAttempted = false;
        duplicatePassProcessed = 0;
        duplicatePassTotal = 0;
        duplicatesCheckedAt = null;
        DuplicateResult = null;
        RaiseDuplicateSummary();
        RaiseDuplicateList();
    }

    /// <summary>The latest reload of the list after a filter or sort change (tests wait for it).</summary>
    internal Task DuplicateListLoad { get; private set; } = Task.CompletedTask;

    private void ReloadDuplicateList()
    {
        if (HasLibrary)
        {
            DuplicateGroups.Clear();
            FocusDuplicateGroup(null);
            // T180: another filter or sort is another list: nothing ticked.
            ForgetDuplicatePicks();
            RaiseDuplicateList();
            DuplicateListLoad = RunQuietlyAsync(() => LoadDuplicateGroupsCoreAsync(merge: false, CancellationToken.None), Strings.Duplicates_Failed);
        }
    }

    /// <summary>
    /// Pictures and tests: the screen shows these groups (as the catalog would give them), with their thumbnails. The
    /// person's real Downloads or Desktop are never needed to show a copy there.
    /// </summary>
    internal async Task ShowDuplicateGroupsSampleAsync(IReadOnlyList<DuplicateGroupView> views)
    {
        var paths = RequirePaths();
        var groups = views.Select(view => new DuplicateGroupViewModel(view, paths)).ToList();
        duplicateSummary = new DuplicateSummary(
            views.Count,
            views.Sum(view => view.CopyCount - 1),
            views.Sum(view => view.ReclaimableBytesInOriginals),
            views.Sum(view => view.ExtraBytesInLibraryFolders) is var folders && folders > 0 ? folders : views.Sum(view => view.FileSize * (view.CopyCount - 1)),
            views.Count(view => view.Copies.Any(copy => copy.Location == DuplicateCopyLocation.PearlOriginals)),
            views.Count(view => view.Copies.All(copy => copy.Location == DuplicateCopyLocation.LibraryFolder)));
        duplicatesLoaded = true;
        ReplaceDuplicateGroups(groups);
        RaiseDuplicateSummary();
        RaiseDuplicateList();
        await LoadDuplicateThumbnailsAsync(paths, groups, CancellationToken.None).ConfigureAwait(true);
    }

    private void ReplaceDuplicateGroups(IReadOnlyList<DuplicateGroupViewModel> groups)
    {
        for (var index = 0; index < groups.Count; index++)
        {
            if (index < DuplicateGroups.Count)
            {
                if (DuplicateGroups[index] != groups[index])
                {
                    DuplicateGroups[index] = groups[index];
                }
            }
            else
            {
                DuplicateGroups.Add(groups[index]);
            }
        }

        while (DuplicateGroups.Count > groups.Count)
        {
            DuplicateGroups.RemoveAt(DuplicateGroups.Count - 1);
        }

        if (focusedDuplicateGroup is { } focused && !DuplicateGroups.Contains(focused))
        {
            FocusDuplicateGroup(DuplicateGroups.FirstOrDefault(group => group.Sha256 == focused.Sha256));
        }
    }

    private async Task LoadDuplicateThumbnailsAsync(LibraryPaths paths, IReadOnlyList<DuplicateGroupViewModel> groups, CancellationToken cancellationToken)
    {
        var copies = groups.SelectMany(group => group.Copies).ToList();
        if (copies.Count == 0)
        {
            return;
        }

        try
        {
            var previews = await coordinator.GetAssetPreviewsAsync(paths, copies.Select(copy => copy.AssetId).ToList(), cancellationToken).ConfigureAwait(true);
            var byId = previews.ToDictionary(preview => preview.AssetId, StringComparer.Ordinal);
            var missing = new List<DuplicateCopyViewModel>();
            foreach (var copy in copies)
            {
                var path = byId.TryGetValue(copy.AssetId, out var preview)
                    ? LibraryAssetTileViewModel.ResolveThumbnailPath(paths, preview.SmallThumbnailPath, preview.SmallThumbnailStatus)
                    : null;
                copy.SetThumbnailPath(path);
                if (path is null && copy.Copy.IsRootAvailable && copy.Copy.IsCloudOnly != true)
                {
                    missing.Add(copy);
                }
            }

            // Copies never shown before have no thumbnail yet: the thumbnail service makes them (reading, never changing,
            // the files), as for the grid's tiles.
            if (missing.Count > 0 && thumbnailService is { } service)
            {
                ObserveBackgroundFault(MakeDuplicateThumbnailsAsync(service, missing));
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            // The cards stay with placeholders; everything else on them is complete.
        }
    }

    private static async Task MakeDuplicateThumbnailsAsync(ThumbnailService service, IReadOnlyList<DuplicateCopyViewModel> copies)
    {
        foreach (var copy in copies)
        {
            var update = await service.RequestAsync(copy.AssetId, ThumbnailVariant.Small, ThumbnailPriority.Visible).ConfigureAwait(true);
            if (update.Status == ThumbnailStatus.Completed && update.AbsolutePath is { } path)
            {
                copy.SetThumbnailPath(path);
            }
        }
    }

    private static DuplicateGroupViewModel Restore(DuplicateGroupViewModel group, IReadOnlyDictionary<string, string> keepers)
    {
        if (keepers.TryGetValue(group.Sha256, out var keeperId) && group.Copies.FirstOrDefault(copy => copy.AssetId == keeperId) is { } keeper)
        {
            group.SelectKeeper(keeper);
        }

        return group;
    }

    private static bool Matches(DuplicateGroupView group, DuplicateGroupFilter filter) => filter switch
    {
        DuplicateGroupFilter.HasPearlOriginalsCopy => group.Copies.Any(copy => copy.Location == DuplicateCopyLocation.PearlOriginals),
        DuplicateGroupFilter.OnlyLibraryFolders => group.Copies.All(copy => copy.Location == DuplicateCopyLocation.LibraryFolder),
        _ => true
    };

    /// <summary>What a card shows of a group; an unchanged group keeps its card.</summary>
    private static string Signature(DuplicateGroupView group)
        => string.Join(
            "|",
            group.Copies.Select(copy => string.Join(
                ",",
                copy.AssetId,
                copy.IsRootAvailable,
                copy.FileExists,
                copy.IsCloudOnly,
                copy.IsBusy,
                copy.IsFavorite,
                copy.AlbumCount,
                copy.MotionStatus,
                copy.SameFileAsAssetId,
                copy.CanUseWindowsRecycleBin,
                copy.WindowsRecycleBinUnavailableReason)))
           + $"|{group.SuggestedKeeperId}|{group.Motion}";

    private static int IndexOf(IReadOnlyList<DuplicateCopyViewModel> copies, DuplicateCopyViewModel copy)
    {
        for (var index = 0; index < copies.Count; index++)
        {
            if (copies[index] == copy)
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>In a sentence ("Checked today · 14:03"): D20's day and time, Today and Yesterday in lower case.</summary>
    internal static string FormatDuplicateCheckTime(DateTimeOffset at, DateTimeOffset now)
        => DesktopMetadataFormatter.FormatDateInSentence(at, now);

    /// <summary>
    /// The result line, honest about where each copy went: Pearl Trash (restorable there; space freed when it is emptied),
    /// a file left in the person's folder (removed from Pearl only), the Windows Recycle Bin (restorable from Windows).
    /// </summary>
    internal static DuplicateResultText DescribeDuplicateResult(DuplicateActionResult result, IReadOnlyList<DuplicateCopyViewModel> removed)
    {
        if (result.Refusal == DuplicateRefusal.RecycleBinIncident)
        {
            return new DuplicateResultText(
                DuplicateResultTone.Incident,
                Strings.Duplicates_IncidentTitle,
                PearlText.Format(Strings.Duplicates_IncidentDetail, result.Message));
        }

        var moved = result.MovedToPearlTrash.Count + result.MovedToWindowsRecycleBin.Count;
        if (!result.Succeeded && moved == 0)
        {
            return new DuplicateResultText(DuplicateResultTone.Refused, Strings.Duplicates_NothingRemovedTitle, DescribeDuplicateRefusal(result));
        }

        var byId = removed.ToDictionary(copy => copy.AssetId, StringComparer.Ordinal);
        var toTrash = result.MovedToPearlTrash.Select(id => byId.GetValueOrDefault(id)).ToList();
        var fromOriginals = toTrash.Count(copy => copy?.IsInPearlOriginals != false);
        var leftOnDisk = toTrash.Count - fromOriginals;
        var recycled = result.MovedToWindowsRecycleBin.Count;
        var bytes = result.MovedToPearlTrash.Concat(result.MovedToWindowsRecycleBin)
            .Sum(id => byId.TryGetValue(id, out var copy) ? copy.Copy.TotalBytes : 0);

        var lines = new List<string>();
        if (fromOriginals > 0)
        {
            lines.Add(PearlText.Plural(Strings.Duplicates_ResultInTrash, fromOriginals));
        }

        if (recycled > 0)
        {
            lines.Add(PearlText.Plural(Strings.Duplicates_ResultInRecycleBin, recycled));
        }

        if (leftOnDisk > 0)
        {
            lines.Add(PearlText.Plural(Strings.Duplicates_ResultLeftOnDisk, leftOnDisk));
        }

        // One sentence for each case, so the words around the number can follow Russian grammar (T86).
        if (result.FavoritesTransferred > 0 && result.AlbumMembershipsTransferred > 0)
        {
            lines.Add(PearlText.Plural(Strings.Duplicates_ResultTransferFavoriteAndAlbums, result.AlbumMembershipsTransferred));
        }
        else if (result.FavoritesTransferred > 0)
        {
            lines.Add(Strings.Duplicates_ResultTransferFavorite);
        }
        else if (result.AlbumMembershipsTransferred > 0)
        {
            lines.Add(PearlText.Plural(Strings.Duplicates_ResultTransferAlbums, result.AlbumMembershipsTransferred));
        }

        var title = PearlText.Plural(Strings.Duplicates_ResultRemovedTitle, moved, DesktopMetadataFormatter.FormatFileSize(bytes));
        if (!result.Succeeded)
        {
            // Part of the copies went before Pearl stopped: say what was done and why the rest was not.
            var left = result.LeftUnchanged.Count;
            lines.Add(left > 0
                ? PearlText.Plural(Strings.Duplicates_ResultStoppedLeft, left, StoppedReason(result))
                : PearlText.Format(Strings.Duplicates_ResultStopped, StoppedReason(result)));
            return new DuplicateResultText(DuplicateResultTone.Refused, title, string.Join(" ", lines));
        }

        return new DuplicateResultText(DuplicateResultTone.Done, title, string.Join(" ", lines));
    }

    /// <summary>The service's message after its "Stopped: " ("Остановлено: " in Russian; the words before {0} of the resource).</summary>
    private static string StoppedReason(DuplicateActionResult result)
    {
        var marker = Strings.DuplicateRemoval_StoppedReason.Split("{0}")[0];
        var index = marker.Length == 0 ? -1 : result.Message.IndexOf(marker, StringComparison.Ordinal);
        return index >= 0 ? result.Message[(index + marker.Length)..] : result.Message;
    }

    /// <summary>Why nothing was done, in one plain sentence (the service's own words when they are already plain).</summary>
    internal static string DescribeDuplicateRefusal(DuplicateActionResult result) => result.Refusal switch
    {
        DuplicateRefusal.GroupNotFound => Strings.Duplicates_RefusalGroupNotFound,
        DuplicateRefusal.KeeperChanged or DuplicateRefusal.CopyChanged => Strings.Duplicates_RefusalFileChanged,
        DuplicateRefusal.KeeperUnavailable or DuplicateRefusal.CopyUnavailable => Strings.Duplicates_RefusalDriveOffline,
        DuplicateRefusal.KeeperMissing or DuplicateRefusal.CopyMissing => Strings.Duplicates_RefusalFileMissing,
        DuplicateRefusal.KeeperCloudOnly => Strings.Duplicates_RefusalKeeperCloudOnly,
        DuplicateRefusal.CopyCloudOnly => Strings.Duplicates_RefusalCopyCloudOnly,
        DuplicateRefusal.SameFileAsKeeper => Strings.Duplicates_SameFileTwoPaths,
        DuplicateRefusal.FileIdentityUnknown => Strings.Duplicates_RefusalIdentityUnknown,
        DuplicateRefusal.RecycleBinUnavailable => Strings.Duplicates_RefusalNoRecycleBin,
        DuplicateRefusal.RecycleBinBusy => PendingRecycleOperations.BusyMessage,
        DuplicateRefusal.GroupChanged => Strings.Duplicates_RefusalGroupChanged,
        _ => result.Message
    };

    private void RaiseDuplicateFilter()
    {
        OnPropertyChanged(nameof(IsDuplicateFilterAll));
        OnPropertyChanged(nameof(IsDuplicateFilterPearlCopy));
        OnPropertyChanged(nameof(IsDuplicateFilterFoldersOnly));
    }

    private void RaiseDuplicateSummary()
    {
        foreach (var name in new[]
                 {
                     nameof(DuplicateSummary), nameof(DuplicateCheckStatus), nameof(DuplicateGroupCount), nameof(HasDuplicateGroupCount),
                     nameof(DuplicateGroupsText), nameof(DuplicateExtraCopiesText), nameof(DuplicateFreeableText), nameof(DuplicateInOriginalsText),
                     nameof(DuplicateInFoldersText), nameof(DuplicateFilterAllCount), nameof(DuplicateFilterPearlCopyCount),
                     nameof(DuplicateFilterFoldersOnlyCount), nameof(IsDuplicateToolbarVisible), nameof(IsDuplicateStatsVisible),
                     nameof(DuplicateEmptyText), nameof(DuplicateCheckLine)
                 })
        {
            OnPropertyChanged(name);
        }

        RaiseDuplicateCheckState();
    }

    private void RaiseDuplicateCheckState()
    {
        foreach (var name in new[]
                 {
                     nameof(IsDuplicateChecking), nameof(IsDuplicateCheckDone), nameof(DuplicateCheckedCount), nameof(DuplicateCheckProgress),
                     nameof(DuplicateCheckProgressText), nameof(DuplicatesHeroTitle), nameof(HasDuplicateGroupsSoFar), nameof(DuplicateCheckLine),
                     nameof(IsDuplicateFirstCheckVisible), nameof(IsDuplicateEmptyVisible), nameof(IsDuplicateFilterEmptyVisible), nameof(HasNoDuplicateHero)
                 })
        {
            OnPropertyChanged(name);
        }
    }

    private void RaiseDuplicateList()
    {
        foreach (var name in new[]
                 {
                     nameof(HasDuplicateGroups), nameof(DuplicateHeroFront), nameof(DuplicateHeroBack), nameof(HasDuplicateHero), nameof(HasNoDuplicateHero),
                     nameof(DuplicateTotalGroups), nameof(HasMoreDuplicateGroups), nameof(IsDuplicateFirstCheckVisible),
                     nameof(IsDuplicateEmptyVisible), nameof(IsDuplicateFilterEmptyVisible)
                 })
        {
            OnPropertyChanged(name);
        }

        // T180: the ticks of the groups loaded (again) and the bar.
        ApplyDuplicatePicks();
    }
}
