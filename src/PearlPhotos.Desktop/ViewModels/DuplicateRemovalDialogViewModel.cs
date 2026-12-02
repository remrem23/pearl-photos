using PearlPhotos.Core.Localization;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

/// <summary>One line of the confirmation's file list: the copy that stays, or a copy that goes and where to.</summary>
public sealed class DuplicateRemovalLine : ObservableObject
{
    private readonly DuplicateRemovalDialogViewModel dialog;

    internal DuplicateRemovalLine(DuplicateRemovalDialogViewModel dialog, DuplicateCopyViewModel copy, bool isKeep)
    {
        this.dialog = dialog;
        Copy = copy;
        IsKeep = isKeep;
    }

    public DuplicateCopyViewModel Copy { get; }

    public bool IsKeep { get; }

    public string Label => IsKeep ? Strings.DuplicateRemoval_KeepLabel : Strings.DuplicateRemoval_RemoveLabel;

    /// <summary>The full path: the line's tooltip.</summary>
    public string Path => Copy.FullPath;

    /// <summary>The path inside its place, as on the copy's card, shortened in the middle to one line.</summary>
    public string CompactPath => ShortenMiddle(Copy.ShortPath, CompactPathLength);

    /// <summary>Longest compact path (characters) that fits the dialog's line.</summary>
    internal const int CompactPathLength = 64;

    /// <summary>Where a removed copy goes, for the chosen option ("→ Pearl Trash", "→ Windows Recycle Bin").</summary>
    public string? Destination
        => IsKeep ? null
            : Copy.IsInPearlOriginals ? Strings.DuplicateRemoval_ToTrash
            : dialog.Mode == DuplicateRemovalMode.WindowsRecycleBin ? Strings.DuplicateRemoval_ToRecycleBin
            : Strings.DuplicateRemoval_StaysOnDisk;

    /// <summary>"Phone backup\DCIM\…\IMG_2024_0501_122742.JPG": the start and the end (the file name) stay.</summary>
    internal static string ShortenMiddle(string text, int maxLength) => TextFit.ShortenPath(text, maxLength);

    internal void RaiseDestination() => OnPropertyChanged(nameof(Destination));
}

/// <summary>
/// The confirmation before any copy is removed (a Pearl dialog, not a message box): which copy stays, which go and where,
/// the choice for copies in the person's folders (Windows Recycle Bin, or Pearl only — owner decision D10) when there are
/// any, and moving favorites and albums to the kept copy (on by default, D11/D13). Cancel is the default.
/// </summary>
public sealed class DuplicateRemovalDialogViewModel : ObservableObject
{
    private DuplicateRemovalMode mode;
    private bool transferMemberships = true;

    public DuplicateRemovalDialogViewModel(DuplicateCopyViewModel keep, IReadOnlyList<DuplicateCopyViewModel> remove, bool isSingleCopy)
    {
        ArgumentNullException.ThrowIfNull(keep);
        ArgumentNullException.ThrowIfNull(remove);
        if (remove.Count == 0 || remove.Contains(keep))
        {
            throw new ArgumentException("Remove at least one copy other than the one that stays.", nameof(remove));
        }

        Keep = keep;
        Remove = remove;
        IsSingleCopy = isSingleCopy;
        Lines = [new DuplicateRemovalLine(this, keep, isKeep: true), .. remove.Select(copy => new DuplicateRemovalLine(this, copy, isKeep: false))];
        var folderCopies = remove.Where(copy => copy.IsInLibraryFolder).ToList();
        HasLibraryFolderCopies = folderCopies.Count > 0;
        // One choice for all the folder copies: the Recycle Bin only when every one of them can go there.
        var blocked = folderCopies.FirstOrDefault(copy => !copy.Copy.CanUseWindowsRecycleBin);
        CanUseRecycleBin = HasLibraryFolderCopies && blocked is null;
        RecycleBinUnavailableReason = blocked is null
            ? null
            : folderCopies.Count == 1
                ? blocked.Copy.WindowsRecycleBinUnavailableReason ?? Strings.DuplicateRemoval_NoRecycleBinForDrive
                : $"{blocked.FileName}: {blocked.Copy.WindowsRecycleBinUnavailableReason ?? Strings.DuplicateRemoval_NoRecycleBinForDrive}";
        // T179: the dialog opens with a choice made: the Recycle Bin when every folder copy can go there, else Pearl only.
        mode = CanUseRecycleBin ? DuplicateRemovalMode.WindowsRecycleBin : DuplicateRemovalMode.PearlTrashOnly;
        OriginalsCount = remove.Count(copy => copy.IsInPearlOriginals);
        Groups = [];
        FolderCopiesCount = folderCopies.Count;
    }

    /// <summary>
    /// T180: one confirmation for many groups ("Remove 17 copies from 12 groups"): in each the copy marked "Keep" stays.
    /// The choice for the copies in the person's folders is made once; a group with a copy that can't go to the Windows
    /// Recycle Bin (a removable or network drive…) has its folder copies only removed from Pearl, and the dialog says so in
    /// a line of its own.
    /// </summary>
    public DuplicateRemovalDialogViewModel(IReadOnlyList<DuplicateGroupViewModel> groups)
    {
        ArgumentNullException.ThrowIfNull(groups);
        if (groups.Count == 0 || groups.Any(group => group.Keeper is null))
        {
            throw new ArgumentException("Every group needs the copy that stays.", nameof(groups));
        }

        Groups = groups;
        IsBulk = true;
        Keep = groups[0].Keeper!;
        Remove = groups.SelectMany(group => group.Others).ToList();
        Lines = [];
        var folderCopies = Remove.Where(copy => copy.IsInLibraryFolder).ToList();
        HasLibraryFolderCopies = folderCopies.Count > 0;
        FolderCopiesCount = folderCopies.Count;
        var withFolderCopies = groups.Where(group => group.Others.Any(copy => copy.IsInLibraryFolder)).ToList();
        var blockedGroups = withFolderCopies.Where(group => !CanGoToRecycleBin(group)).ToList();
        CanUseRecycleBin = withFolderCopies.Count > blockedGroups.Count;
        NotToRecycleBinCount = blockedGroups.Sum(group => group.Others.Count(copy => copy.IsInLibraryFolder));
        var reasons = blockedGroups.SelectMany(group => group.Others)
            .Where(copy => copy.IsInLibraryFolder && !copy.Copy.CanUseWindowsRecycleBin)
            .Select(copy => copy.Copy.WindowsRecycleBinUnavailableReason ?? Strings.DuplicateRemoval_NoRecycleBinForDrive)
            .Select(reason => reason.Trim().TrimEnd('.') + ".")
            .Distinct(StringComparer.CurrentCulture)
            .ToList();
        NotToRecycleBinReason = reasons.Count == 0 ? "" : string.Join(" ", reasons.Take(2)) + (reasons.Count > 2 ? " …" : "");
        RecycleBinUnavailableReason = CanUseRecycleBin || reasons.Count == 0 ? null : NotToRecycleBinReason;
        mode = CanUseRecycleBin ? DuplicateRemovalMode.WindowsRecycleBin : DuplicateRemovalMode.PearlTrashOnly;
        OriginalsCount = Remove.Count(copy => copy.IsInPearlOriginals);
    }

    /// <summary>Every folder copy of the group that goes can go to the Windows Recycle Bin.</summary>
    private static bool CanGoToRecycleBin(DuplicateGroupViewModel group)
        => group.Others.Where(copy => copy.IsInLibraryFolder).All(copy => copy.Copy.CanUseWindowsRecycleBin);

    /// <summary>T180: the groups of a confirmation for many (empty for one group or one copy).</summary>
    public IReadOnlyList<DuplicateGroupViewModel> Groups { get; }

    public bool IsBulk { get; }

    public bool IsSingle => !IsBulk;

    /// <summary>What happens to one group's folder copies: the choice, but Pearl only where the Recycle Bin can't take them.</summary>
    public DuplicateRemovalMode ModeFor(DuplicateGroupViewModel group)
        => Mode == DuplicateRemovalMode.WindowsRecycleBin && CanGoToRecycleBin(group) ? DuplicateRemovalMode.WindowsRecycleBin : DuplicateRemovalMode.PearlTrashOnly;

    /// <summary>Copies to remove that are in the person's folders.</summary>
    public int FolderCopiesCount { get; }

    /// <summary>"Copies in your folders (15)" (many groups); for one group, the block's own title.</summary>
    public string FolderChoiceTitle => IsBulk ? PearlText.Format(Strings.Duplicates_BulkFolderCopies, FolderCopiesCount) : Strings.DuplicateRemoval_CopiesInYourFolders;

    /// <summary>"One copy stays in each group — the one marked Keep. 1.3 GB will be freed."</summary>
    public string BulkSubtitle => IsBulk
        ? PearlText.Format(Strings.Duplicates_BulkSubtitle, DesktopMetadataFormatter.FormatFileSize(Remove.Sum(copy => copy.Copy.TotalBytes)))
        : "";

    /// <summary>Folder copies in groups the Recycle Bin can't take: only removed from Pearl even with the Recycle Bin chosen.</summary>
    public int NotToRecycleBinCount { get; }

    public string NotToRecycleBinReason { get; } = "";

    /// <summary>"2 copies can't go to the Windows Recycle Bin (a network drive) — they will only be removed from Pearl."</summary>
    public string NotToRecycleBinText => NotToRecycleBinCount == 0 ? "" : PearlText.Plural(Strings.Duplicates_BulkNotToBin, NotToRecycleBinCount, NotToRecycleBinReason);

    /// <summary>Said while the Recycle Bin is chosen (no copy is left out silently).</summary>
    public bool HasNotToRecycleBin => IsBulk && NotToRecycleBinCount > 0 && CanUseRecycleBin && Mode == DuplicateRemovalMode.WindowsRecycleBin;

    public DuplicateCopyViewModel Keep { get; }

    public IReadOnlyList<DuplicateCopyViewModel> Remove { get; }

    /// <summary>"Remove this copy…" from a copy's menu (the other copies stay); otherwise "Keep selected, remove N…".</summary>
    public bool IsSingleCopy { get; }

    public IReadOnlyList<DuplicateRemovalLine> Lines { get; }

    public string Title => IsBulk
        ? PearlText.Format(Strings.Duplicates_BulkTitle, PearlText.Plural(Strings.Duplicates_BulkCopiesAccusative, Remove.Count), PearlText.Plural(Strings.Duplicates_BulkGroupsGenitive, Groups.Count))
        : IsSingleCopy ? Strings.DuplicateRemoval_TitleRemoveThisCopy : PearlText.Format(Strings.DuplicateRemoval_TitleKeepOne, Remove.Count);

    public string ConfirmText => IsBulk ? PearlText.Plural(Strings.Duplicates_BulkConfirm, Remove.Count) : PearlText.Plural(Strings.DuplicateRemoval_ConfirmRemoveCopies, Remove.Count);

    /// <summary>The "Copies in your folders" block shows only when a copy to remove is in the person's folder.</summary>
    public bool HasLibraryFolderCopies { get; }

    public bool CanUseRecycleBin { get; }

    /// <summary>Why "Move to the Windows Recycle Bin" is off (removable or network drive, Recycle Bin off, cloud-only…).</summary>
    public string? RecycleBinUnavailableReason { get; }

    public bool HasRecycleBinUnavailableReason => RecycleBinUnavailableReason is not null;

    public int OriginalsCount { get; }

    public bool HasOriginalsCopies => OriginalsCount > 0;

    public string OriginalsNote => PearlText.Plural(Strings.DuplicateRemoval_OriginalsNote, OriginalsCount);

    /// <summary>
    /// What happens to copies in the person's folders (copies in Pearl Originals always go to Pearl Trash): "Move to the
    /// Windows Recycle Bin" (frees disk space, restorable from Windows; only when it is possible) or "Remove from Pearl
    /// only" (the files stay on disk; they go to Pearl Trash). T179: the one source of the choice; both options of the
    /// dialog show it (before, two options each bound to a bool of their own could show neither ticked).
    /// </summary>
    public DuplicateRemovalMode Mode
    {
        get => mode;
        set
        {
            if (SetProperty(ref mode, value == DuplicateRemovalMode.WindowsRecycleBin && !CanUseRecycleBin ? DuplicateRemovalMode.PearlTrashOnly : value))
            {
                foreach (var line in Lines)
                {
                    line.RaiseDestination();
                }

                OnPropertyChanged(nameof(HasNotToRecycleBin));
            }
        }
    }

    /// <summary>Move favorite and album membership to the copy you keep (on by default).</summary>
    public bool TransferMemberships
    {
        get => transferMemberships;
        set => SetProperty(ref transferMemberships, value);
    }

    public string RecheckNote => Strings.DuplicateRemoval_RecheckNote;
}
