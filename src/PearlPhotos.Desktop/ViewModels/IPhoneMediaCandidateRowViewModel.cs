using System.Windows.Media;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>Which filter chip of iPhone Import's grid an item belongs to.</summary>
public enum IPhoneCandidateCategory
{
    /// <summary>Not in the library as far as the scan can tell: importable, and what All new selects.</summary>
    New,

    /// <summary>The scan couldn't tell whether it is in the library (too few facts): importable, shown under All only.</summary>
    Unsure,

    /// <summary>Likely already in the library (a planning hint; exact copies are still checked by SHA-256), or imported in this session.</summary>
    InLibrary,

    /// <summary>Unsupported, unreadable, possibly only in iCloud, or an error: never selectable.</summary>
    CantImport
}

public sealed class IPhoneMediaCandidateRowViewModel : ObservableObject
{
    private readonly IPhoneMediaCandidate candidate;
    private readonly bool isEligible;
    private bool isSelected;
    private ImportItemStatus? itemStatus;
    private bool isLive;
    private bool isCurrent;
    private ImageSource? thumbnail;
    private bool isNotShownOnIPhone;

    public IPhoneMediaCandidateRowViewModel(IPhoneMediaCandidate candidate, bool isSelected = false, ImportItemStatus? itemStatus = null)
    {
        this.candidate = candidate;
        CandidateId = candidate.CandidateId;
        OriginalFilename = candidate.OriginalFilename;
        MediaType = candidate.MediaTypeGuess.ToString();
        FileSize = candidate.FileSize is null
            ? Strings.IPhone_SizeMissing
            : DesktopMetadataFormatter.FormatFileSize(candidate.FileSize.Value);
        FileSizeBytes = candidate.FileSize;
        Date = DesktopMetadataFormatter.FormatDate(candidate.ModifiedAtUtc ?? candidate.CreatedAtUtc);
        LocalTakenAt = (candidate.ModifiedAtUtc ?? candidate.CreatedAtUtc)?.ToLocalTime().DateTime;
        PlanningStatus = candidate.PlanningStatus.ToString();
        AccessStatus = candidate.AccessStatus.ToString();
        Warning = candidate.WarningMessage ?? "";
        isEligible = IPhoneImportSelectionPolicy.IsEligible(PlanningStatus, AccessStatus);
        this.itemStatus = itemStatus;
        this.isSelected = isSelected && IsSelectionEnabled;
    }

    public string CandidateId { get; }

    public string OriginalFilename { get; }

    public string MediaType { get; }

    public string FileSize { get; }

    public long? FileSizeBytes { get; }

    public string Date { get; }

    public string PlanningStatus { get; }

    public string AccessStatus { get; }

    public string Warning { get; }

    /// <summary>When the item was taken, in local time (its day and month in the picker); null: "No date".</summary>
    public DateTime? LocalTakenAt { get; }

    /// <summary>The scan says the original may be only in iCloud (it can't be copied over USB).</summary>
    public bool IsICloudOnly => candidate.AccessStatus == IPhoneMediaAccessStatus.ICloudOnlyPossible;

    // The picker's place of the item (T68): its day as shown, its place among the items shown, its row and column.
    internal IPhonePickerGroup? PickerDay { get; set; }

    internal int ShownIndex { get; set; } = -1;

    internal int RowIndex { get; set; } = -1;

    internal int Column { get; set; }

    /// <summary>The keyboard's item in the picker: its tile has the focus ring.</summary>
    public bool IsCurrent
    {
        get => isCurrent;
        set => SetProperty(ref isCurrent, value);
    }

    /// <summary>The device folder the item is in (a Live Photo's still and motion share it and the name).</summary>
    public string? ParentPath => candidate.ParentPath;

    /// <summary>The scanned item behind the row (for pairing a Live Photo's halves).</summary>
    internal IPhoneMediaCandidate Candidate => candidate;

    public bool IsVideo => candidate.MediaTypeGuess == Core.MediaType.Video;

    /// <summary>
    /// What this scan session's import did with the item (null or Pending: not imported yet). Imported or skipped
    /// items show as in the library, failed ones as can't import; neither can be chosen again in this session.
    /// </summary>
    public ImportItemStatus? ItemStatus
    {
        get => itemStatus;
        set
        {
            if (SetProperty(ref itemStatus, value))
            {
                if (!IsSelectionEnabled)
                {
                    IsSelected = false;
                }

                RaiseDerived();
            }
        }
    }

    public bool IsImported => IsDoneInThisSession && itemStatus is (ImportItemStatus.Imported or ImportItemStatus.SkippedDuplicate);

    // Only an importable item's status says what an import did (the scan already marks the others as not importable).
    private bool IsDoneInThisSession => isEligible && itemStatus is not null and not ImportItemStatus.Pending;

    /// <summary>A Live Photo's still or its motion: the two are selected (and so copied) together.</summary>
    public bool IsLive
    {
        get => isLive;
        set
        {
            if (SetProperty(ref isLive, value))
            {
                RaiseDerived();
            }
        }
    }

    /// <summary>The other half of a Live Photo (the motion of a still, the still of a motion); null for other items.</summary>
    public IPhoneMediaCandidateRowViewModel? LivePartner { get; set; }

    /// <summary>A Live Photo's motion file: part of the photo, not a video of its own.</summary>
    public bool IsLiveMotion => IsLive && IsVideo;

    /// <summary>
    /// The tile shows the placeholder of a video only for a real video; a Live Photo is a photo (its motion file is
    /// shown as the photo's tile only when the photo itself was already imported).
    /// </summary>
    public bool ShowsVideoPlaceholder => IsVideo && !IsLive;

    /// <summary>Whose thumbnail the tile shows: a Live Photo's still, whichever half the tile stands for.</summary>
    public string ThumbnailCandidateId => IsLiveMotion && LivePartner is not null ? LivePartner.CandidateId : CandidateId;

    /// <summary>The iPhone's own small picture of the item, once read (null: the placeholder shows).</summary>
    public ImageSource? Thumbnail
    {
        get => thumbnail;
        set
        {
            if (SetProperty(ref thumbnail, value))
            {
                OnPropertyChanged(nameof(HasThumbnail));
            }
        }
    }

    public bool HasThumbnail => thumbnail is not null;

    public bool IsSelectionEnabled => isEligible && !IsDoneInThisSession;

    public bool IsSelected
    {
        get => isSelected;
        set => SetProperty(ref isSelected, value && IsSelectionEnabled);
    }

    public IPhoneCandidateCategory Category
        => IsNotReadableButInLibrary
            ? IPhoneCandidateCategory.InLibrary
            : !isEligible || (IsDoneInThisSession && !IsImported)
            ? IPhoneCandidateCategory.CantImport
            : IsImported || candidate.PlanningStatus == IPhoneMediaPlanningStatus.LikelyExisting
                ? IPhoneCandidateCategory.InLibrary
                : candidate.PlanningStatus == IPhoneMediaPlanningStatus.Unknown
                    ? IPhoneCandidateCategory.Unsure
                    : IPhoneCandidateCategory.New;

    /// <summary>The iPhone doesn't show it now, and it is imported already: it says so, and still can't be ticked (T77).</summary>
    private bool IsNotReadableButInLibrary
        => candidate.AccessStatus == IPhoneMediaAccessStatus.Inaccessible && candidate.WarningCode == DiagnosticEventCodes.IPhoneMediaLikelyExisting;

    /// <summary>The tile's corner badge: LIVE for a Live Photo's still and motion.</summary>
    public string? Badge => IsLive ? "LIVE" : null;

    public string? BadgeToolTip => IsLive ? Strings.IPhone_LiveBadgeToolTip : null;

    /// <summary>A video's length at the tile's corner ("0:42"); empty when the iPhone didn't say.</summary>
    public string VideoLength => ShowsVideoPlaceholder && candidate.DurationMs is > 0 ? DesktopMetadataFormatter.FormatDuration(candidate.DurationMs) : "";

    /// <summary>The words at the tile's bottom left: "In library", "Only in iCloud" or "Can't copy"; null for a new item.</summary>
    public string? StateTag => Category switch
    {
        IPhoneCandidateCategory.InLibrary => Strings.IPhone_TagInLibrary,
        IPhoneCandidateCategory.CantImport when IsNotShownOnIPhone => Strings.IPhone_TagNotShownNow,
        IPhoneCandidateCategory.CantImport => IsICloudOnly && !IsDoneInThisSession ? Strings.IPhone_OnlyInICloud_Label : Strings.IPhone_CantCopy,
        _ => null
    };

    /// <summary>In a folder the iPhone doesn't show now (T73c): listed, marked, not ticked or imported.</summary>
    public bool IsNotShownOnIPhone
    {
        get => isNotShownOnIPhone;
        set
        {
            if (SetProperty(ref isNotShownOnIPhone, value))
            {
                OnPropertyChanged(nameof(StateTag));
                OnPropertyChanged(nameof(ToolTip));
            }
        }
    }

    /// <summary>Already in the library: the tile is a little paler (while not ticked).</summary>
    public bool IsInLibrary => Category == IPhoneCandidateCategory.InLibrary;

    /// <summary>The tile's tooltip: the name, and why it cannot be imported or what is known about it.</summary>
    public string ToolTip
    {
        get
        {
            // A Live Photo whose photo is already in the library: its tile now stands for the motion that wasn't copied.
            var why = IsLiveMotion && LivePartner is { IsSelectionEnabled: false } && IsSelectionEnabled
                ? Strings.IPhone_TipLiveMotionLeft
                : Category switch
            {
                IPhoneCandidateCategory.CantImport when IsNotShownOnIPhone => Strings.IPhone_TipNotShown,
                IPhoneCandidateCategory.CantImport when IsDoneInThisSession => Strings.IPhone_TipFailedThisTime,
                IPhoneCandidateCategory.CantImport => candidate.AccessStatus switch
                {
                    IPhoneMediaAccessStatus.ICloudOnlyPossible => Strings.IPhone_TipICloud,
                    IPhoneMediaAccessStatus.Inaccessible => Strings.IPhone_TipInaccessible,
                    _ => candidate.PlanningStatus == IPhoneMediaPlanningStatus.Unsupported
                        ? Strings.IPhone_TipUnsupported
                        : Strings.IPhone_TipUnreadable
                },
                IPhoneCandidateCategory.InLibrary when IsImported => Strings.IPhone_TipImported,
                IPhoneCandidateCategory.InLibrary => Strings.IPhone_TipProbablyInLibrary,
                IPhoneCandidateCategory.Unsure => Strings.IPhone_TipUnsure,
                _ => null
            };
            // The name is not under the tile (T68): it is here, with the date and the size.
            var facts = LocalTakenAt is null ? FileSize : $"{Date} · {FileSize}";
            return why is null ? $"{OriginalFilename}\n{facts}" : $"{OriginalFilename}\n{facts}\n{why}";
        }
    }

    private void RaiseDerived()
    {
        foreach (var name in new[]
                 {
                     nameof(IsSelectionEnabled), nameof(IsImported), nameof(Category), nameof(Badge), nameof(BadgeToolTip), nameof(ToolTip),
                     nameof(IsLiveMotion), nameof(ShowsVideoPlaceholder), nameof(VideoLength), nameof(StateTag), nameof(IsInLibrary)
                 })
        {
            OnPropertyChanged(name);
        }
    }
}
