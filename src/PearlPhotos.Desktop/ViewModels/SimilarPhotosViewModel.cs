using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

/// <summary>What Similar photos shows (T160): its first page, a group, the end of a portion, the portion done.</summary>
public enum SimilarScreenMode
{
    Overview,
    Group,
    Removing,
    Done
}

/// <summary>
/// Similar photos (T160, D47, D48): bursts and copies of one photo, month by month. Nothing is chosen in advance and
/// nothing moves until the portion's last button: the person marks what stays in each group, sees everything that would
/// go in one place, and only then puts it in Pearl Trash (T159), albums and Favorites carried over to what stays. The
/// search (T158) runs in the background; ready months can be gone through at once.
/// </summary>
public sealed class SimilarPhotosViewModel : ObservableObject
{
    private const int LargeImageSize = 2400;
    private const int LargeImageCacheSize = 8;

    private readonly ISimilarPhotosService service;
    private readonly Func<LibraryPaths?> paths;
    private readonly Func<LibraryPaths, IReadOnlyList<KeepAndTrashGroup>, Task<KeepAndTrashAction>> keepAndTrash;
    private readonly Func<LibraryPaths, KeepAndTrashAction, Task<KeepAndTrashUndoResult>> undoKeepAndTrash;
    private readonly Func<LibraryPaths, SimilarFrame, CancellationToken, Task<ImageSource?>> loadLargeImage;
    private readonly ThumbnailImageCache? thumbnails;
    private readonly SynchronizationContext? ui;
    private readonly Stack<Action> undoSteps = new();
    private readonly Dictionary<string, ImageSource> largeImages = new(StringComparer.Ordinal);
    private readonly LinkedList<string> largeImageOrder = new();

    private SimilarScreenMode mode = SimilarScreenMode.Overview;
    private SimilarOverview? overview;
    private SimilarSearchProgress? progress;
    private SimilarMonthRowViewModel? startMonth;
    private SimilarMonth? portionMonth;
    private SimilarGroupViewModel? currentGroup;
    private SimilarFrameViewModel? currentFrame;
    private SimilarFrameViewModel? compareFrame;
    private bool isCompare;
    private double zoom = 1;
    private double panX;
    private double panY;
    private string toastText = "";
    private bool canUndoToast;
    private bool isHowOpen;
    private bool isWorking;
    private string errorText = "";
    private KeepAndTrashAction? lastAction;
    private int doneKept;
    private int doneTrashed;
    private string doneNote = "";
    private SimilarMonthRowViewModel? nextMonth;
    private ImageSource? currentImage;
    private ImageSource? compareImage;
    private CancellationTokenSource? imageLoad;
    private int readyMonthsSeen = -1;
    private int groupsSeen = -1;
    private SimilarSearchState lastState = SimilarSearchState.NotStarted;
    private bool overviewRefreshQueued;

    public SimilarPhotosViewModel(
        ISimilarPhotosService service,
        Func<LibraryPaths?> paths,
        Func<LibraryPaths, IReadOnlyList<KeepAndTrashGroup>, Task<KeepAndTrashAction>> keepAndTrash,
        Func<LibraryPaths, KeepAndTrashAction, Task<KeepAndTrashUndoResult>> undoKeepAndTrash,
        Func<LibraryPaths, SimilarFrame, CancellationToken, Task<ImageSource?>>? loadLargeImage = null,
        ThumbnailImageCache? thumbnails = null)
    {
        this.thumbnails = thumbnails;
        this.service = service;
        this.paths = paths;
        this.keepAndTrash = keepAndTrash;
        this.undoKeepAndTrash = undoKeepAndTrash;
        this.loadLargeImage = loadLargeImage ?? ((_, _, _) => Task.FromResult<ImageSource?>(null));
        ui = SynchronizationContext.Current;
        service.ProgressChanged += OnProgressChanged;

        Months = [];
        Groups = [];
        RemovalTiles = [];
        InheritLines = [];
        Dismissals = [];
        OpenMonthCommand = new RelayCommand(parameter => _ = OpenMonthAsync(parameter as SimilarMonthRowViewModel ?? StartMonth));
        PauseCommand = new RelayCommand(() =>
        {
            service.PauseSearch();
            ApplyProgress(progress is null ? null : progress with { State = SimilarSearchState.Paused });
        });
        ResumeCommand = new RelayCommand(() =>
        {
            service.ResumeSearch();
            ApplyProgress(progress is null ? null : progress with { State = SimilarSearchState.Running });
        });
        ToggleHowCommand = new RelayCommand(() =>
        {
            IsHowOpen = !IsHowOpen;
            if (IsHowOpen)
            {
                _ = LoadDismissalsAsync();
            }
        });
        RestoreDismissalCommand = new RelayCommand(parameter => _ = RestoreDismissalAsync(parameter as SimilarDismissalRowViewModel));
        ToggleKeepCommand = new RelayCommand(parameter => ToggleKeep(parameter as SimilarFrameViewModel ?? (IsCompare ? CompareFrame : CurrentFrame)));
        ShowFrameCommand = new RelayCommand(parameter => ShowFrame(parameter as SimilarFrameViewModel));
        ApplyGroupCommand = new RelayCommand(ApplyGroup);
        CompareCommand = new RelayCommand(ToggleCompare);
        ResetZoomCommand = new RelayCommand(ResetZoom);
        DifferentCommand = new RelayCommand(MarkDifferent);
        RemoveFrameCommand = new RelayCommand(TakeFrameOut);
        PreviousGroupCommand = new RelayCommand(() => GoToGroup(CurrentGroupIndex - 1));
        SkipGroupCommand = new RelayCommand(SkipGroup);
        UndoCommand = new RelayCommand(() => _ = UndoAsync());
        ToMonthsCommand = new RelayCommand(() => _ = BackToMonthsAsync());
        BackToGroupsCommand = new RelayCommand(() => Mode = SimilarScreenMode.Group);
        ToggleReturnCommand = new RelayCommand(parameter => ToggleReturn(parameter as SimilarRemovalTileViewModel));
        PutInTrashCommand = new RelayCommand(() => _ = PutInTrashAsync(), () => !IsWorking);
        NextMonthCommand = new RelayCommand(() => _ = OpenMonthAsync(NextMonth));
    }

    // Commands ---------------------------------------------------------------------------------------------------------

    public ICommand OpenMonthCommand { get; }
    public ICommand PauseCommand { get; }
    public ICommand ResumeCommand { get; }
    public ICommand ToggleHowCommand { get; }
    public ICommand RestoreDismissalCommand { get; }
    public ICommand ToggleKeepCommand { get; }
    public ICommand ShowFrameCommand { get; }
    public ICommand ApplyGroupCommand { get; }
    public ICommand CompareCommand { get; }
    public ICommand ResetZoomCommand { get; }
    public ICommand DifferentCommand { get; }
    public ICommand RemoveFrameCommand { get; }
    public ICommand PreviousGroupCommand { get; }
    public ICommand SkipGroupCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand ToMonthsCommand { get; }
    public ICommand BackToGroupsCommand { get; }
    public ICommand ToggleReturnCommand { get; }
    public ICommand PutInTrashCommand { get; }
    public ICommand NextMonthCommand { get; }

    // The screen -------------------------------------------------------------------------------------------------------

    public SimilarScreenMode Mode
    {
        get => mode;
        private set
        {
            if (SetProperty(ref mode, value))
            {
                OnPropertyChanged(nameof(IsOverview));
                OnPropertyChanged(nameof(IsGroup));
                OnPropertyChanged(nameof(IsRemoving));
                OnPropertyChanged(nameof(IsDone));
                if (value == SimilarScreenMode.Removing)
                {
                    BuildRemoval();
                }
            }
        }
    }

    public bool IsOverview => Mode == SimilarScreenMode.Overview;
    public bool IsGroup => Mode == SimilarScreenMode.Group;
    public bool IsRemoving => Mode == SimilarScreenMode.Removing;
    public bool IsDone => Mode == SimilarScreenMode.Done;

    public bool IsWorking
    {
        get => isWorking;
        private set
        {
            if (SetProperty(ref isWorking, value))
            {
                ((RelayCommand)PutInTrashCommand).RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(PutInTrashText));
            }
        }
    }

    public string ErrorText
    {
        get => errorText;
        private set
        {
            if (SetProperty(ref errorText, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => ErrorText.Length > 0;

    public string ToastText
    {
        get => toastText;
        private set
        {
            if (SetProperty(ref toastText, value))
            {
                OnPropertyChanged(nameof(HasToast));
            }
        }
    }

    public bool HasToast => ToastText.Length > 0;

    public bool CanUndoToast
    {
        get => canUndoToast;
        private set => SetProperty(ref canUndoToast, value);
    }

    public void DismissToast()
    {
        ToastText = "";
        CanUndoToast = false;
    }

    // Overview ---------------------------------------------------------------------------------------------------------

    public ObservableCollection<SimilarMonthRowViewModel> Months { get; }

    public SimilarMonthRowViewModel? StartMonth
    {
        get => startMonth;
        private set => SetProperty(ref startMonth, value);
    }

    public bool HasStartMonth => StartMonth is not null;

    public bool HasMonths => Months.Count > 0;

    public string HeroTitle => StartMonth is { } month
        ? PearlText.Format(Strings.Similar_HeroTitle, MonthGenitive(month.Month.Month),
            PearlText.Plural(Strings.Similar_Groups, month.Month.GroupCount), PearlText.Plural(Strings.Similar_AboutMinutes, month.Month.EstimatedMinutes))
        : !HasMonths
            ? IsSearchDone ? Strings.Similar_NoneTitle : Strings.Similar_NothingYetTitle
            : Strings.Similar_AllDoneTitle;

    public string HeroText => StartMonth is not null ? Strings.Similar_HeroText
        : !HasMonths ? IsSearchDone ? Strings.Similar_NoneText : Strings.Similar_NothingYetText
        : Strings.Similar_AllDoneText;

    public string HeroButtonText => StartMonth is { } month ? PearlText.Format(Strings.Similar_GoThrough, MonthNominative(month.Month.Month)) : "";

    public string StatGroups => StartMonth is { } month ? PearlFormat.Number(month.Month.GroupCount) : "—";

    public string StatGroupsLabel => StartMonth is { } month
        ? PearlText.Plural(Strings.Similar_StatGroups, month.Month.GroupCount, MonthIn(month.Month.Month))
        : PearlText.Plural(Strings.Similar_StatGroups, 0, "");

    public string StatFrames => StartMonth is { } month ? PearlFormat.Number(month.Month.FrameCount) : "—";

    public string StatFramesLabel => PearlText.Plural(Strings.Similar_StatFrames, StartMonth?.Month.FrameCount ?? 0);

    public string StatMonths => PearlText.Format(Strings.Similar_StatMonthsValue, overview?.MonthsReviewed ?? 0, Months.Count);

    public string StatTrashed => PearlFormat.Number(overview?.TotalTrashed ?? 0);

    public string StatTrashedLabel => PearlText.Plural(Strings.Similar_StatTrashed, overview?.TotalTrashed ?? 0);

    // The search -------------------------------------------------------------------------------------------------------

    /// <summary>
    /// T187: the search's card is on the page until the search has ended, also before its first news and while photos wait
    /// for their thumbnails: never an empty page that only says "still looking".
    /// </summary>
    public bool IsSearchVisible => paths() is not null && progress is not { State: SimilarSearchState.Done, WaitingForThumbnails: 0 };

    public bool IsSearchPaused => progress?.State == SimilarSearchState.Paused;

    public bool IsSearchRunning => progress?.State is SimilarSearchState.Running or SimilarSearchState.NotStarted;

    /// <summary>The search has ended: only then "No similar photos found" (photos waiting for thumbnails are still to come, T187).</summary>
    public bool IsSearchDone => progress is { State: SimilarSearchState.Done, WaitingForThumbnails: 0 };

    public double SearchValue => progress is { Total: > 0 } now ? Math.Clamp(now.Done / (double)now.Total, 0, 1) : 0;

    /// <summary>Before the first news the bar moves on its own (Pearl is counting the photos).</summary>
    public bool IsSearchStarting => progress is null or { Total: 0, State: not SimilarSearchState.Done };

    public string SearchChip => progress?.State switch
    {
        SimilarSearchState.Paused => Strings.Similar_SearchPausedChip,
        SimilarSearchState.WaitingForThumbnails => Strings.Similar_SearchWaitingChip,
        _ => Strings.Similar_SearchRunning
    };

    public string SearchText
    {
        get
        {
            if (progress is not { } now || IsSearchStarting)
            {
                return Strings.Similar_SearchStarting;
            }

            // "Checked 3,200 of 10,000 photos" (the plural follows the total: "of 1 photo").
            var parts = new List<string> { PearlText.Plural(Strings.Similar_SearchCount, now.Total, now.Done) };
            if (now.State == SimilarSearchState.Running && now.Remaining is { } left)
            {
                parts.Add(left < TimeSpan.FromMinutes(1)
                    ? Strings.Similar_SearchUnderMinute
                    : PearlText.Plural(Strings.Similar_SearchRemaining, (long)Math.Round(left.TotalMinutes, MidpointRounding.AwayFromZero)));
            }

            if (now.WaitingForThumbnails > 0)
            {
                parts.Add(PearlText.Plural(Strings.Similar_SearchWaitingThumbnails, now.WaitingForThumbnails));
            }

            if (now.ReadyMonths.Count > 0 && now.State != SimilarSearchState.Done)
            {
                var names = now.ReadyMonths.Take(3).Select(key => MonthNominative(MonthOf(key))).ToList();
                parts.Add(PearlText.Format(Strings.Similar_SearchReady, JoinNames(names)));
            }

            return string.Join(" · ", parts);
        }
    }

    // How Pearl finds them ---------------------------------------------------------------------------------------------

    public bool IsHowOpen
    {
        get => isHowOpen;
        private set => SetProperty(ref isHowOpen, value);
    }

    public ObservableCollection<SimilarDismissalRowViewModel> Dismissals { get; }

    public bool HasNoDismissals => Dismissals.Count == 0;

    // A group ----------------------------------------------------------------------------------------------------------

    public ObservableCollection<SimilarGroupViewModel> Groups { get; }

    public string PortionTitle => portionMonth is { } month ? PearlText.MonthYear(month.Year, month.Month) : "";

    public SimilarGroupViewModel? CurrentGroup
    {
        get => currentGroup;
        private set
        {
            if (SetProperty(ref currentGroup, value))
            {
                OnPropertyChanged(nameof(CurrentGroupIndex));
                RaiseGroup();
            }
        }
    }

    public int CurrentGroupIndex => CurrentGroup is null ? -1 : Groups.IndexOf(CurrentGroup);

    public string GroupOfText => PearlText.Format(Strings.Similar_GroupOf, CurrentGroupIndex + 1, Groups.Count);

    public string GroupsAheadText => PearlText.Format(Strings.Similar_GroupsAhead, Groups.Count(group => group.IsDecided), Groups.Count(group => !group.IsDecided));

    public double PortionValue => Groups.Count == 0 ? 0 : Groups.Count(group => group.IsDecided) / (double)Groups.Count;

    public SimilarFrameViewModel? CurrentFrame
    {
        get => currentFrame;
        private set
        {
            var old = currentFrame;
            if (SetProperty(ref currentFrame, value))
            {
                if (old is not null)
                {
                    old.IsCurrent = false;
                    old.PropertyChanged -= Frame_PropertyChanged;
                }

                if (value is not null)
                {
                    value.IsCurrent = true;
                    value.PropertyChanged += Frame_PropertyChanged;
                }

                RaiseFrame();
            }
        }
    }

    public SimilarFrameViewModel? CompareFrame
    {
        get => compareFrame;
        private set
        {
            var old = compareFrame;
            if (SetProperty(ref compareFrame, value))
            {
                if (old is not null)
                {
                    old.IsContender = false;
                    old.PropertyChanged -= Frame_PropertyChanged;
                }

                if (value is not null)
                {
                    value.PropertyChanged += Frame_PropertyChanged;
                }

                if (value is not null && IsCompare)
                {
                    value.IsContender = true;
                }

                RaiseFrame();
            }
        }
    }

    public bool IsCompare
    {
        get => isCompare;
        private set
        {
            if (SetProperty(ref isCompare, value))
            {
                if (CompareFrame is not null)
                {
                    CompareFrame.IsContender = value;
                }

                RaiseFrame();
            }
        }
    }

    /// <summary>The zoom of both shots when compared (1 to 4): the wheel over a shot, the slider.</summary>
    public double Zoom
    {
        get => zoom;
        set
        {
            if (SetProperty(ref zoom, Math.Clamp(value, 1, 4)))
            {
                ClampPan();
                OnPropertyChanged(nameof(ZoomText));
            }
        }
    }

    public string ZoomText => PearlFormat.Number((long)Math.Round(Zoom * 100)) + " %";

    /// <summary>The shift of both shots, as a part of their width and height (dragging): -0.5..0.5 at most.</summary>
    public double PanX
    {
        get => panX;
        set => SetProperty(ref panX, value);
    }

    public double PanY
    {
        get => panY;
        set => SetProperty(ref panY, value);
    }

    public void PanBy(double dx, double dy)
    {
        PanX += dx;
        PanY += dy;
        ClampPan();
    }

    private void ClampPan()
    {
        var most = 0.5 - 0.5 / Zoom;
        PanX = Math.Clamp(PanX, -most, most);
        PanY = Math.Clamp(PanY, -most, most);
    }

    public ImageSource? CurrentImage
    {
        get => currentImage;
        private set
        {
            if (SetProperty(ref currentImage, value))
            {
                OnPropertyChanged(nameof(IsCurrentPictureMissing));
                OnPropertyChanged(nameof(CurrentPlaceholderText));
            }
        }
    }

    public ImageSource? CompareImage
    {
        get => compareImage;
        private set
        {
            if (SetProperty(ref compareImage, value))
            {
                OnPropertyChanged(nameof(IsComparePictureMissing));
                OnPropertyChanged(nameof(ComparePlaceholderText));
            }
        }
    }

    /// <summary>T166: no picture on the stage yet (or none at all): the theme's calm background and a photo sign.</summary>
    public bool IsCurrentPictureMissing => CurrentImage is null;

    public bool IsComparePictureMissing => CompareImage is null;

    /// <summary>Under the sign: "Loading…" after a second, "No preview" when there is none; otherwise nothing.</summary>
    public string CurrentPlaceholderText => CurrentImage is null ? CurrentFrame?.PreviewText ?? "" : "";

    public string ComparePlaceholderText => CompareImage is null ? CompareFrame?.PreviewText ?? "" : "";

    /// <summary>
    /// The folder, then a burst's day and seconds ("Dacha 2026 · 14 November 2026, 18:42:05–18:42:11"); copies: the day of
    /// the earliest (they come from many days).
    /// </summary>
    public string GroupWhere => CurrentGroup is { } group
        ? (group.Group.FolderName is { Length: > 0 } folder ? folder + " · " : "") + GroupWhen(group)
        : "";

    /// <summary>The folder's part of the title ("Dacha 2026 · "), cut on its own so the day and time always show.</summary>
    public string GroupFolder => CurrentGroup?.Group.FolderName is { Length: > 0 } folder ? folder + " · " : "";

    public string GroupFolderTip => CurrentGroup?.Group.FolderName ?? "";

    public bool HasGroupFolder => GroupFolder.Length > 0;

    public string GroupWhenText => CurrentGroup is { } group ? GroupWhen(group) : "";

    private static string GroupWhen(SimilarGroupViewModel group)
        => group.Group.Kind == SimilarGroupKind.Copy
            ? PearlText.Date(group.Group.StartedAt, "d MMMM yyyy")
            : PearlText.Date(group.Group.StartedAt, "d MMMM yyyy") + ", " + PearlFormat.TimeWithSeconds(group.Group.StartedAt)
          + (group.Group.EndedAt - group.Group.StartedAt >= TimeSpan.FromSeconds(1) ? "–" + PearlFormat.TimeWithSeconds(group.Group.EndedAt) : "");

    public string GroupKind => CurrentGroup is { } group
        ? group.Group.Kind == SimilarGroupKind.Series
            ? PearlText.Format(Strings.Similar_SeriesLine, PearlText.Plural(Strings.Similar_Frames, group.OwnFrameCount))
              + (group.CopyCount > 0 ? ", " + PearlText.Plural(Strings.Similar_Copies, group.CopyCount) : "")
              + (group.Group.CameraName is { Length: > 0 } camera ? " · " + camera : "")
            : PearlText.Format(Strings.Similar_CopyLine, PearlText.Plural(Strings.Similar_Files, group.Frames.Count))
        : "";

    public bool IsCopyGroup => CurrentGroup?.Group.Kind == SimilarGroupKind.Copy;

    public bool CanApplyGroup => CurrentGroup is { KeepCount: > 0 };

    public string ApplyText => CurrentGroup is { KeepCount: > 0 } group
        ? PearlText.Format(Strings.Similar_KeepRemove, group.KeepCount, group.InGroupCount - group.KeepCount)
        : Strings.Similar_MarkWhatStays;

    public bool CanGoBack => CurrentGroupIndex > 0;

    public string CurrentPaneText => FrameLabel(CurrentFrame, contender: false);

    public string ComparePaneText => FrameLabel(CompareFrame, contender: true);

    public bool IsCurrentKept => CurrentFrame?.IsKept == true;

    public bool IsCompareKept => CompareFrame?.IsKept == true;

    // "This shot" and "Goes to the kept ones".
    public SimilarFrameViewModel? InfoFrame => IsCompare ? CompareFrame : CurrentFrame;

    /// <summary>"This shot", or "Two shots" when comparing.</summary>
    public string InfoCardTitle => IsCompare ? Strings.Similar_TwoFrames : Strings.Similar_ThisFrame;

    /// <summary>
    /// T164: what "This shot" says: the shot on screen; comparing, both of them, shortly, each under its side (left and
    /// the contender), so the card never describes one while the other is looked at.
    /// </summary>
    public IReadOnlyList<SimilarFrameInfo> InfoCards => IsCompare
        ? new[] { SimilarFrameInfo.Of(CurrentFrame, CurrentGroup, Strings.Similar_Left, brief: true), SimilarFrameInfo.Of(CompareFrame, CurrentGroup, Strings.Similar_RightContender, brief: true) }
            .Where(info => info is not null).Select(info => info!).ToList()
        : new[] { SimilarFrameInfo.Of(CurrentFrame, CurrentGroup, "", brief: false) }.Where(info => info is not null).Select(info => info!).ToList();

    public string InfoTitle => InfoFrame is { } frame ? SimilarFrameInfo.TitleOf(frame, CurrentGroup) : "";

    public string InfoState => InfoFrame is { } frame ? SimilarFrameInfo.StateOf(frame) : "";

    public ObservableCollection<SimilarInheritLine> InheritLines { get; }

    public string InheritHint => CurrentGroup is { KeepCount: 0 } ? Strings.Similar_InheritNone
        : InheritLines.Count == 0 ? Strings.Similar_InheritNothing
        : "";

    public bool HasInheritHint => InheritHint.Length > 0;

    // The end of a portion ---------------------------------------------------------------------------------------------

    public ObservableCollection<SimilarRemovalTileViewModel> RemovalTiles { get; }

    public int RemovingCount => RemovalTiles.Count(tile => !tile.IsReturned);

    public int PortionFrameCount => Groups.Sum(group => group.Frames.Count);

    public string RemovingTitle => PearlText.Format(Strings.Similar_RemovingTitle, PortionTitle, PearlText.Plural(Strings.Similar_Photos, RemovingCount));

    public string RemovingHint => PearlText.Format(Strings.Similar_RemovingHint, PearlText.Plural(Strings.Similar_Groups, Groups.Count(group => group.IsDecided)));

    public string SumKeep => PearlFormat.Number(PortionFrameCount - RemovingCount);

    public string SumTrash => PearlFormat.Number(RemovingCount);

    public string SumInherit
    {
        get
        {
            var going = RemovalTiles.Where(tile => !tile.IsReturned).Select(tile => tile.Frame).ToList();
            var parts = new List<string>();
            if (going.Any(frame => frame.Frame.IsFavorite))
            {
                parts.Add(Strings.Similar_InheritFavoriteShort);
            }

            var albums = going.SelectMany(frame => frame.Frame.AlbumNames).Distinct(StringComparer.Ordinal).Count();
            if (albums > 0)
            {
                parts.Add(PearlText.Plural(Strings.Similar_Albums, albums));
            }

            return parts.Count == 0 ? "—" : string.Join(", ", parts);
        }
    }

    public string PutInTrashText => IsWorking ? Strings.Similar_Removing
        : RemovingCount == 0 ? Strings.Similar_FinishNothing
        : PearlText.Format(Strings.Similar_RemoveN, RemovingCount);

    // Done -------------------------------------------------------------------------------------------------------------

    public string DoneChip => portionMonth is { } month ? PearlText.Format(Strings.Similar_DoneChip, MonthNominative(month.Month)) : "";

    public string DoneTitle => PearlText.Format(Strings.Similar_DoneTitle, doneKept, doneTrashed);

    public string DoneText => doneNote.Length > 0 ? doneNote : Strings.Similar_DoneText;

    public SimilarMonthRowViewModel? NextMonth
    {
        get => nextMonth;
        private set
        {
            if (SetProperty(ref nextMonth, value))
            {
                OnPropertyChanged(nameof(HasNextMonth));
                OnPropertyChanged(nameof(NextMonthText));
                OnPropertyChanged(nameof(NextMonthButton));
            }
        }
    }

    public bool HasNextMonth => NextMonth is not null;

    public string NextMonthText => NextMonth is { } next
        ? PearlText.Format(Strings.Similar_DoneNext, MonthNominative(next.Month.Month), PearlText.Plural(Strings.Similar_Groups, next.Month.GroupCount))
        : Strings.Similar_AllDoneTitle + ".";

    public string NextMonthButton => NextMonth is { } next ? PearlText.Format(Strings.Similar_GoThrough, MonthNominative(next.Month.Month)) : "";

    public bool CanUndoPortion => lastAction is not null;

    // Opening ----------------------------------------------------------------------------------------------------------

    /// <summary>The section opens: its months, and the search goes on in the background (new photos join by themselves).</summary>
    public async Task OpenAsync()
    {
        if (paths() is not { } library)
        {
            return;
        }

        if (Mode is SimilarScreenMode.Done)
        {
            Mode = SimilarScreenMode.Overview;
        }

        try
        {
            ApplyProgress(await service.GetProgressAsync(library).ConfigureAwait(true));
            await RefreshOverviewAsync().ConfigureAwait(true);
            await service.StartSearchAsync(library).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PearlLog.Warning("similar", "Similar photos could not be read.", ex);
            ErrorText = ex.Message;
        }
    }

    public async Task RefreshOverviewAsync()
    {
        if (paths() is not { } library)
        {
            return;
        }

        overview = await service.GetOverviewAsync(library).ConfigureAwait(true);
        ApplyProgress(overview.Progress);
        var ready = new HashSet<string>(overview.Progress.ReadyMonths, StringComparer.Ordinal);
        var searchFinal = overview.Progress.State is SimilarSearchState.Done or SimilarSearchState.WaitingForThumbnails;
        Months.Clear();
        foreach (var month in overview.Months)
        {
            Months.Add(new SimilarMonthRowViewModel(month, searchFinal || ready.Contains(month.MonthKey)));
        }

        StartMonth = Months.FirstOrDefault(row => row.IsReady && (!row.Month.IsReviewed || row.Month.HasNewSinceReview));
        foreach (var row in Months)
        {
            row.IsNext = ReferenceEquals(row, StartMonth);
        }

        RaiseOverview();
    }

    private void RaiseOverview()
    {
        foreach (var name in new[]
                 {
                     nameof(HasStartMonth), nameof(HasMonths), nameof(HeroTitle), nameof(HeroText), nameof(HeroButtonText),
                     nameof(StatGroups), nameof(StatGroupsLabel), nameof(StatFrames), nameof(StatFramesLabel), nameof(StatMonths),
                     nameof(StatTrashed), nameof(StatTrashedLabel)
                 })
        {
            OnPropertyChanged(name);
        }
    }

    private void OnProgressChanged(object? sender, SimilarSearchProgress now)
    {
        if (ui is { } context && SynchronizationContext.Current != context)
        {
            context.Post(_ => ApplyProgress(now), null);
        }
        else
        {
            ApplyProgress(now);
        }
    }

    /// <summary>The search's progress on screen; a new ready month or the search's end reads the months again.</summary>
    internal void ApplyProgress(SimilarSearchProgress? now)
    {
        progress = now;
        foreach (var name in new[]
                 {
                     nameof(IsSearchVisible), nameof(IsSearchPaused), nameof(IsSearchRunning), nameof(IsSearchDone), nameof(SearchValue),
                     nameof(SearchChip), nameof(SearchText), nameof(IsSearchStarting), nameof(HeroTitle), nameof(HeroText)
                 })
        {
            OnPropertyChanged(name);
        }

        if (now is null)
        {
            return;
        }

        // A month became ready, groups were found (T187: they show while the search goes on), or the search ended.
        var changed = (readyMonthsSeen >= 0 && now.ReadyMonths.Count != readyMonthsSeen)
                      || (groupsSeen >= 0 && now.GroupsFound != groupsSeen)
                      || (now.State != lastState && now.State is SimilarSearchState.Done or SimilarSearchState.WaitingForThumbnails);
        readyMonthsSeen = now.ReadyMonths.Count;
        groupsSeen = now.GroupsFound;
        lastState = now.State;
        if (changed && IsOverview && !overviewRefreshQueued)
        {
            overviewRefreshQueued = true;
            _ = RefreshAfterProgressAsync();
        }
    }

    private async Task RefreshAfterProgressAsync()
    {
        try
        {
            await RefreshOverviewAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PearlLog.Warning("similar", "Similar photos' months could not be read again.", ex);
        }
        finally
        {
            overviewRefreshQueued = false;
        }
    }

    // A portion --------------------------------------------------------------------------------------------------------

    public async Task OpenMonthAsync(SimilarMonthRowViewModel? row)
    {
        if (row is null || paths() is not { } library || !row.IsReady)
        {
            return;
        }

        try
        {
            var groups = await service.GetMonthGroupsAsync(library, row.Month.MonthKey).ConfigureAwait(true);
            LoadPortion(row.Month, groups);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PearlLog.Warning("similar", "A month of Similar photos could not be read.", ex);
            ErrorText = ex.Message;
        }
    }

    /// <summary>A month's groups to go through, nothing marked (D48: nothing is chosen for the person).</summary>
    internal void LoadPortion(SimilarMonth month, IReadOnlyList<SimilarGroup> groups)
    {
        portionMonth = month;
        lastAction = null;
        undoSteps.Clear();
        DismissToast();
        ErrorText = "";
        Groups.Clear();
        var number = 1;
        foreach (var group in groups)
        {
            Groups.Add(new SimilarGroupViewModel(group, number++, thumbnails));
        }

        IsCompare = false;
        ResetZoom();
        OnPropertyChanged(nameof(PortionTitle));
        OnPropertyChanged(nameof(CanUndoPortion));
        CurrentGroup = null;
        GoToGroup(0);
        Mode = Groups.Count == 0 ? SimilarScreenMode.Removing : SimilarScreenMode.Group;
    }

    private void GoToGroup(int index)
    {
        if (index < 0 || index >= Groups.Count)
        {
            return;
        }

        CurrentGroup = Groups[index];
        var live = CurrentGroup.LiveFrames;
        CurrentFrame = live.FirstOrDefault();
        CompareFrame = live.Skip(1).FirstOrDefault() ?? live.FirstOrDefault();
        ResetZoom();
    }

    private void ShowFrame(SimilarFrameViewModel? frame)
    {
        if (frame is null || frame.IsOut || CurrentGroup is null || !CurrentGroup.Frames.Contains(frame))
        {
            return;
        }

        if (IsCompare)
        {
            if (!ReferenceEquals(frame, CurrentFrame))
            {
                CompareFrame = frame;
            }
        }
        else
        {
            CurrentFrame = frame;
        }
    }

    /// <summary>← and →: the next shot; compared, the contender on the right changes (the left one stays).</summary>
    public void StepFrame(int direction)
    {
        if (CurrentGroup?.LiveFrames is not { Count: > 0 } live)
        {
            return;
        }

        if (IsCompare && live.Count > 1)
        {
            var index = CompareFrame is null ? 0 : live.IndexOf(CompareFrame);
            do
            {
                index = (index + direction + live.Count) % live.Count;
            }
            while (ReferenceEquals(live[index], CurrentFrame));
            CompareFrame = live[index];
        }
        else
        {
            var index = CurrentFrame is null ? 0 : live.IndexOf(CurrentFrame);
            CurrentFrame = live[(index + direction + live.Count) % live.Count];
        }
    }

    private void ToggleKeep(SimilarFrameViewModel? frame)
    {
        if (frame is null || frame.IsOut || CurrentGroup is not { } group || !group.Frames.Contains(frame))
        {
            return;
        }

        Remember(group);
        group.IsDifferent = false;
        frame.IsKept = !frame.IsKept;
        RaiseGroup();
    }

    private void ToggleCompare()
    {
        if (CurrentGroup?.LiveFrames is not { Count: > 1 } live)
        {
            IsCompare = false;
            return;
        }

        if (!IsCompare && (CompareFrame is null || ReferenceEquals(CompareFrame, CurrentFrame) || CompareFrame.IsOut))
        {
            var index = CurrentFrame is null ? 0 : live.IndexOf(CurrentFrame);
            CompareFrame = live[(index + 1) % live.Count];
        }

        IsCompare = !IsCompare;
        Zoom = IsCompare ? 2 : 1;
        PanX = 0;
        PanY = 0;
    }

    private void ResetZoom()
    {
        Zoom = 1;
        PanX = 0;
        PanY = 0;
    }

    /// <summary>Enter: the group is done (something marked to stay); the next group, or the end of the portion.</summary>
    private void ApplyGroup()
    {
        if (CurrentGroup is not { KeepCount: > 0 } group)
        {
            return;
        }

        Remember(group);
        group.IsDone = true;
        ShowToast(PearlText.Format(Strings.Similar_ToastDecided, group.KeepCount, group.InGroupCount - group.KeepCount), undo: true);
        GoOn();
    }

    private void SkipGroup()
    {
        if (CurrentGroup is not { } group)
        {
            return;
        }

        Remember(group);
        group.IsSkipped = true;
        GoOn();
    }

    /// <summary>"These are different — don't show again": all of them stay; Pearl remembers it when the portion is put away.</summary>
    private void MarkDifferent()
    {
        if (CurrentGroup is not { } group)
        {
            return;
        }

        Remember(group);
        group.IsDifferent = true;
        foreach (var frame in group.Frames)
        {
            frame.IsKept = false;
        }

        ShowToast(Strings.Similar_ToastDifferent, undo: true);
        GoOn();
    }

    /// <summary>"Take this shot out of the group": it stays in the library and isn't grouped with these again.</summary>
    private void TakeFrameOut()
    {
        if (CurrentGroup is not { } group || (IsCompare ? CompareFrame : CurrentFrame) is not { } frame || frame.IsOut)
        {
            return;
        }

        Remember(group);
        frame.IsOut = true;
        frame.IsKept = false;
        var live = group.LiveFrames;
        if (live.Count < 2)
        {
            // One shot left: no longer a group; everything stays.
            group.IsSkipped = true;
            ShowToast(Strings.Similar_ToastTakenOut, undo: true);
            GoOn();
            return;
        }

        if (ReferenceEquals(frame, CurrentFrame))
        {
            CurrentFrame = live.FirstOrDefault(other => !ReferenceEquals(other, CompareFrame)) ?? live[0];
        }

        if (CompareFrame is null || CompareFrame.IsOut || ReferenceEquals(CompareFrame, CurrentFrame))
        {
            CompareFrame = live.FirstOrDefault(other => !ReferenceEquals(other, CurrentFrame));
        }

        ShowToast(Strings.Similar_ToastTakenOut, undo: true);
        RaiseGroup();
    }

    /// <summary>The next group not gone through yet; when there is none, the end of the portion.</summary>
    private void GoOn()
    {
        RaiseGroup();
        var start = Math.Max(0, CurrentGroupIndex);
        for (var offset = 1; offset <= Groups.Count; offset++)
        {
            var index = (start + offset) % Groups.Count;
            if (!Groups[index].IsDecided)
            {
                GoToGroup(index);
                return;
            }
        }

        Mode = SimilarScreenMode.Removing;
    }

    /// <summary>Ctrl+Z: the last mark of this portion; after the portion was put away, the whole of it (T159's undo).</summary>
    public async Task UndoAsync()
    {
        if (Mode == SimilarScreenMode.Done)
        {
            await UndoPortionAsync().ConfigureAwait(true);
            return;
        }

        if (undoSteps.TryPop(out var step))
        {
            step();
            DismissToast();
        }
    }

    private void Remember(SimilarGroupViewModel group)
    {
        var state = group.Snapshot();
        var index = CurrentGroupIndex;
        var wasMode = Mode;
        var frameAt = CurrentFrame;
        undoSteps.Push(() =>
        {
            group.Restore(state);
            Mode = wasMode == SimilarScreenMode.Removing ? SimilarScreenMode.Removing : SimilarScreenMode.Group;
            if (index >= 0 && index < Groups.Count && !ReferenceEquals(CurrentGroup, Groups[index]))
            {
                GoToGroup(index);
            }

            if (frameAt is not null && !frameAt.IsOut && group.Frames.Contains(frameAt))
            {
                CurrentFrame = frameAt;
            }

            RaiseGroup();
            if (Mode == SimilarScreenMode.Removing)
            {
                BuildRemoval();
            }
        });
    }

    private void ShowToast(string text, bool undo)
    {
        ToastText = text;
        CanUndoToast = undo;
    }

    private void RaiseGroup()
    {
        foreach (var name in new[]
                 {
                     nameof(GroupOfText), nameof(GroupsAheadText), nameof(PortionValue), nameof(GroupWhere), nameof(GroupFolder), nameof(GroupFolderTip),
                     nameof(HasGroupFolder), nameof(GroupWhenText), nameof(GroupKind),
                     nameof(IsCopyGroup), nameof(CanApplyGroup), nameof(ApplyText), nameof(CanGoBack)
                 })
        {
            OnPropertyChanged(name);
        }

        RaiseFrame();
    }

    private void RaiseFrame()
    {
        foreach (var name in new[]
                 {
                     nameof(CurrentPaneText), nameof(ComparePaneText), nameof(IsCurrentKept), nameof(IsCompareKept), nameof(InfoFrame), nameof(InfoCards), nameof(InfoCardTitle),
                     nameof(InfoTitle), nameof(InfoState), nameof(CanApplyGroup), nameof(ApplyText),
                     nameof(CurrentPlaceholderText), nameof(ComparePlaceholderText)
                 })
        {
            OnPropertyChanged(name);
        }

        BuildInherit();
        LoadImages();
    }

    private void BuildInherit()
    {
        InheritLines.Clear();
        if (CurrentGroup is { KeepCount: > 0 } group)
        {
            var kept = group.Frames.Where(frame => frame.IsKept).ToList();
            var going = group.Frames.Where(frame => !frame.IsKept && !frame.IsOut).ToList();
            if (!kept.Any(frame => frame.Frame.IsFavorite) && going.FirstOrDefault(frame => frame.Frame.IsFavorite) is { } favorite)
            {
                InheritLines.Add(new SimilarInheritLine(Strings.Similar_InheritFavorite, PearlText.Format(Strings.Similar_InheritFrom, favorite.Number), IsFavorite: true));
            }

            var keptAlbums = kept.SelectMany(frame => frame.Frame.AlbumNames).ToHashSet(StringComparer.Ordinal);
            foreach (var (album, frame) in going.SelectMany(frame => frame.Frame.AlbumNames.Select(album => (album, frame)))
                         .Where(pair => !keptAlbums.Contains(pair.album)).DistinctBy(pair => pair.album))
            {
                InheritLines.Add(new SimilarInheritLine(PearlText.Format(Strings.Similar_InheritAlbum, album), PearlText.Format(Strings.Similar_InheritFrom, frame.Number), IsFavorite: false));
            }
        }

        OnPropertyChanged(nameof(InheritHint));
        OnPropertyChanged(nameof(HasInheritHint));
    }

    private static string FrameLabel(SimilarFrameViewModel? frame, bool contender)
    {
        if (frame is null)
        {
            return "";
        }

        var text = frame.IsCopyOf
            ? (contender ? Strings.Similar_Contender + " · " : "") + PearlText.Format(Strings.Similar_InfoCopyOf, frame.Number) + " · " + PearlFormat.Size(frame.Frame.FileSizeBytes)
            : PearlText.Format(contender ? Strings.Similar_PaneContender : Strings.Similar_PaneShot, frame.Number, frame.TimeText);
        return frame.IsKept ? text + Strings.Similar_PaneStays : text;
    }

    // The large pictures -----------------------------------------------------------------------------------------------

    private void LoadImages()
    {
        CurrentImage = Cached(CurrentFrame) ?? CurrentFrame?.Thumbnail;
        CompareImage = Cached(CompareFrame) ?? CompareFrame?.Thumbnail;
        if (paths() is not { } library)
        {
            return;
        }

        imageLoad?.Cancel();
        var load = imageLoad = new CancellationTokenSource();
        _ = LoadLargeAsync(library, CurrentFrame, isCompare: false, load.Token);
        if (IsCompare)
        {
            _ = LoadLargeAsync(library, CompareFrame, isCompare: true, load.Token);
        }
    }

    /// <summary>A shot's thumbnail came while its large picture isn't there yet: the thumbnail is shown meanwhile.</summary>
    private void Frame_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not SimilarFrameViewModel frame)
        {
            return;
        }

        // T166: "Loading…" after a second, or "No preview": under the stage's sign, and the file's name in "This shot".
        if (e.PropertyName == nameof(SimilarFrameViewModel.PreviewText))
        {
            OnPropertyChanged(nameof(CurrentPlaceholderText));
            OnPropertyChanged(nameof(ComparePlaceholderText));
            OnPropertyChanged(nameof(InfoCards));
            return;
        }

        if (e.PropertyName != nameof(SimilarFrameViewModel.Thumbnail) || Cached(frame) is not null)
        {
            return;
        }

        if (ReferenceEquals(frame, CurrentFrame))
        {
            CurrentImage = frame.Thumbnail;
        }

        if (ReferenceEquals(frame, CompareFrame))
        {
            CompareImage = frame.Thumbnail;
        }
    }

    private ImageSource? Cached(SimilarFrameViewModel? frame)
        => frame is not null && largeImages.TryGetValue(frame.Frame.AssetId, out var image) ? image : null;

    private async Task LoadLargeAsync(LibraryPaths library, SimilarFrameViewModel? frame, bool isCompare, CancellationToken token)
    {
        if (frame is null || largeImages.ContainsKey(frame.Frame.AssetId))
        {
            return;
        }

        try
        {
            var image = await loadLargeImage(library, frame.Frame, token).ConfigureAwait(true);
            if (image is null || token.IsCancellationRequested)
            {
                return;
            }

            largeImages[frame.Frame.AssetId] = image;
            largeImageOrder.AddLast(frame.Frame.AssetId);
            while (largeImageOrder.Count > LargeImageCacheSize)
            {
                largeImages.Remove(largeImageOrder.First!.Value);
                largeImageOrder.RemoveFirst();
            }

            if (isCompare && ReferenceEquals(frame, CompareFrame))
            {
                CompareImage = image;
            }
            else if (!isCompare && ReferenceEquals(frame, CurrentFrame))
            {
                CurrentImage = image;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PearlLog.Info("similar", $"A large picture could not be read ({ex.GetType().Name}); the thumbnail stays.");
        }
        catch (OperationCanceledException)
        {
        }
    }

    // The end of a portion ---------------------------------------------------------------------------------------------

    private void BuildRemoval()
    {
        // A photo kept with a click stays kept when the list is made again (back from the groups, after Ctrl+Z).
        var returned = RemovalTiles.Where(tile => tile.IsReturned).Select(tile => tile.Frame).ToHashSet();
        RemovalTiles.Clear();
        foreach (var group in Groups.Where(group => group.IsTrashing))
        {
            foreach (var frame in group.Frames.Where(frame => !frame.IsKept && !frame.IsOut))
            {
                RemovalTiles.Add(new SimilarRemovalTileViewModel(frame, group.Number) { IsReturned = returned.Contains(frame) });
            }
        }

        RaiseRemoval();
    }

    private void ToggleReturn(SimilarRemovalTileViewModel? tile)
    {
        if (tile is null || IsWorking)
        {
            return;
        }

        tile.IsReturned = !tile.IsReturned;
        undoSteps.Push(() =>
        {
            tile.IsReturned = !tile.IsReturned;
            RaiseRemoval();
        });
        RaiseRemoval();
    }

    private void RaiseRemoval()
    {
        foreach (var name in new[]
                 {
                     nameof(RemovingCount), nameof(PortionFrameCount), nameof(RemovingTitle), nameof(RemovingHint), nameof(SumKeep),
                     nameof(SumTrash), nameof(SumInherit), nameof(PutInTrashText), nameof(PortionTitle)
                 })
        {
            OnPropertyChanged(name);
        }
    }

    /// <summary>
    /// "Put N in Pearl Trash": the only moment anything moves. Every group with something kept goes to T159 at once
    /// (both files of a RAW+JPEG pair); then "different" and "taken out" are remembered, and the month is marked done.
    /// </summary>
    public async Task PutInTrashAsync()
    {
        if (IsWorking || portionMonth is not { } month || paths() is not { } library)
        {
            return;
        }

        IsWorking = true;
        ErrorText = "";
        try
        {
            var trashing = Groups.Where(group => group.IsTrashing).ToList();
            var returned = RemovalTiles.Where(tile => tile.IsReturned).Select(tile => tile.Frame).ToHashSet();
            // A RAW+JPEG pair is one photo here; T159 takes both files (T163: the engine gives the RAW's id).
            static IReadOnlyList<string> WithRaws(IEnumerable<SimilarFrameViewModel> frames)
                => frames.SelectMany(frame => frame.Frame.RawPairAssetId is { Length: > 0 } raw ? [frame.Frame.AssetId, raw] : new[] { frame.Frame.AssetId })
                    .Distinct(StringComparer.Ordinal).ToList();

            var decided = new List<KeepAndTrashGroup>();
            var going = new List<SimilarFrameViewModel>();
            foreach (var group in trashing)
            {
                var keep = group.Frames.Where(frame => !frame.IsOut && (frame.IsKept || returned.Contains(frame))).ToList();
                var trash = group.Frames.Where(frame => !frame.IsOut && !frame.IsKept && !returned.Contains(frame)).ToList();
                if (trash.Count == 0)
                {
                    continue;
                }

                decided.Add(new KeepAndTrashGroup(WithRaws(keep), WithRaws(trash)));
                going.AddRange(trash);
            }

            KeepAndTrashAction? action = null;
            if (decided.Count > 0)
            {
                action = await keepAndTrash(library, decided).ConfigureAwait(true);
            }

            foreach (var group in Groups.Where(group => group.IsDifferent))
            {
                await service.MarkDifferentAsync(library, group.Group.GroupId).ConfigureAwait(true);
            }

            foreach (var group in Groups.Where(group => !group.IsDifferent))
            {
                foreach (var frame in group.Frames.Where(frame => frame.IsOut))
                {
                    await service.RemoveFrameFromGroupAsync(library, group.Group.GroupId, frame.Frame.AssetId).ConfigureAwait(true);
                }
            }

            var trashedIds = action?.TrashedTiles.ToHashSet(StringComparer.Ordinal) ?? [];
            doneTrashed = going.Count(frame => trashedIds.Contains(frame.Frame.AssetId));
            doneKept = PortionFrameCount - doneTrashed;
            await service.MarkMonthReviewedAsync(library, month.MonthKey, doneKept, doneTrashed).ConfigureAwait(true);
            lastAction = action;
            doneNote = "";
            undoSteps.Clear();
            DismissToast();
            await RefreshOverviewAsync().ConfigureAwait(true);
            NextMonth = Months.FirstOrDefault(row => row.IsReady && row.Month.MonthKey != month.MonthKey && (!row.Month.IsReviewed || row.Month.HasNewSinceReview));
            RaiseDone();
            Mode = SimilarScreenMode.Done;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PearlLog.Warning("similar", "Similar photos' portion could not be put in Pearl Trash.", ex);
            ErrorText = PearlText.Format(Strings.Similar_Failed, ex.Message);
        }
        finally
        {
            IsWorking = false;
        }
    }

    private async Task UndoPortionAsync()
    {
        if (lastAction is not { } action || paths() is not { } library || portionMonth is not { } month || IsWorking)
        {
            return;
        }

        IsWorking = true;
        try
        {
            await undoKeepAndTrash(library, action).ConfigureAwait(true);
            lastAction = null;
            var back = doneTrashed;
            doneKept = 0;
            doneTrashed = 0;
            // T163: the month's mark goes with its counts; the decisions stay on screen, to change and put away again.
            await service.UnmarkMonthReviewedAsync(library, month.MonthKey).ConfigureAwait(true);
            await RefreshOverviewAsync().ConfigureAwait(true);
            RaiseDone();
            Mode = SimilarScreenMode.Removing;
            ShowToast(PearlText.Format(Strings.Similar_DoneUndone, PearlText.Plural(Strings.Similar_Photos, back)), undo: false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PearlLog.Warning("similar", "Similar photos' portion could not be undone.", ex);
            ErrorText = ex.Message;
        }
        finally
        {
            IsWorking = false;
        }
    }

    private void RaiseDone()
    {
        foreach (var name in new[] { nameof(DoneChip), nameof(DoneTitle), nameof(DoneText), nameof(CanUndoPortion), nameof(NextMonthText), nameof(NextMonthButton) })
        {
            OnPropertyChanged(name);
        }
    }

    private async Task BackToMonthsAsync()
    {
        Mode = SimilarScreenMode.Overview;
        IsCompare = false;
        DismissToast();
        try
        {
            await RefreshOverviewAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PearlLog.Warning("similar", "Similar photos' months could not be read again.", ex);
        }
    }

    // How Pearl finds them ---------------------------------------------------------------------------------------------

    private async Task LoadDismissalsAsync()
    {
        if (paths() is not { } library)
        {
            return;
        }

        try
        {
            var list = await service.ListDismissalsAsync(library).ConfigureAwait(true);
            Dismissals.Clear();
            foreach (var dismissal in list)
            {
                Dismissals.Add(new SimilarDismissalRowViewModel(dismissal));
            }

            OnPropertyChanged(nameof(HasNoDismissals));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PearlLog.Warning("similar", "Similar photos' decisions could not be read.", ex);
        }
    }

    private async Task RestoreDismissalAsync(SimilarDismissalRowViewModel? row)
    {
        if (row is null || paths() is not { } library)
        {
            return;
        }

        try
        {
            await service.RestoreDismissalAsync(library, row.Dismissal.DismissalId).ConfigureAwait(true);
            Dismissals.Remove(row);
            OnPropertyChanged(nameof(HasNoDismissals));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PearlLog.Warning("similar", "A Similar photos decision could not be given back.", ex);
        }
    }

    // Keys -------------------------------------------------------------------------------------------------------------

    /// <summary>The section's keys (T160): ← → shots, Space keep, Enter done, C compare, Z reset the zoom, Ctrl+Z undo.</summary>
    public bool HandleKey(Key key, bool control)
    {
        if (control && key == Key.Z)
        {
            _ = UndoAsync();
            return true;
        }

        if (Mode != SimilarScreenMode.Group)
        {
            return false;
        }

        switch (key)
        {
            case Key.Left:
                StepFrame(-1);
                return true;
            case Key.Right:
                StepFrame(1);
                return true;
            case Key.Space:
                ToggleKeep(IsCompare ? CompareFrame : CurrentFrame);
                return true;
            case Key.Enter:
                ApplyGroup();
                return true;
            case Key.C when !control:
                ToggleCompare();
                return true;
            case Key.Z:
                ResetZoom();
                return true;
            case Key.Escape when IsCompare:
                ToggleCompare();
                return true;
            default:
                return false;
        }
    }

    // Words ------------------------------------------------------------------------------------------------------------

    internal static int MonthOf(string key) => int.Parse(key[5..7], System.Globalization.CultureInfo.InvariantCulture);

    internal static string MonthNominative(int month) => Strings.Similar_MonthsNominative.Split('|')[month - 1];

    internal static string MonthGenitive(int month) => Strings.Similar_MonthsGenitive.Split('|')[month - 1];

    internal static string MonthIn(int month) => Strings.Similar_MonthsIn.Split('|')[month - 1];

    private static string JoinNames(IReadOnlyList<string> names)
        => names.Count <= 1 ? string.Join("", names) : string.Join(", ", names.Take(names.Count - 1)) + Strings.Similar_And + names[^1];
}

/// <summary>A month on the section's first page.</summary>
public sealed class SimilarMonthRowViewModel(SimilarMonth month, bool isReady) : ObservableObject
{
    private bool isNext;

    public SimilarMonth Month { get; } = month;

    public bool IsReady { get; } = isReady;

    public bool IsNext
    {
        get => isNext;
        set
        {
            if (SetProperty(ref isNext, value))
            {
                OnPropertyChanged(nameof(ButtonText));
            }
        }
    }

    public string Title => PearlText.MonthYear(Month.Year, Month.Month);

    public bool IsReviewed => Month.IsReviewed;

    public bool HasNew => Month.HasNewSinceReview;

    public string WhatText
    {
        get
        {
            if (!IsReady)
            {
                return Strings.Similar_MonthNotReady;
            }

            if (Month.IsReviewed && !Month.HasNewSinceReview)
            {
                var parts = new List<string>();
                if (Month.KeptCount > 0 || Month.TrashedCount > 0)
                {
                    parts.Add(PearlText.Format(Strings.Similar_ReviewedResult, Month.KeptCount, Month.TrashedCount));
                }

                if (Month.DifferentCount > 0)
                {
                    parts.Add(PearlText.Plural(Strings.Similar_ReviewedDifferent, Month.DifferentCount));
                }

                return string.Join(" · ", parts);
            }

            var kinds = new List<string>();
            if (Month.SeriesCount > 0)
            {
                kinds.Add(PearlText.Plural(Strings.Similar_Series, Month.SeriesCount));
            }

            if (Month.CopyCount > 0)
            {
                kinds.Add(PearlText.Plural(Strings.Similar_Copies, Month.CopyCount));
            }

            return string.Join(" · ", new[]
            {
                PearlText.Plural(Strings.Similar_Groups, Month.GroupCount), string.Join(", ", kinds), PearlText.Format(Strings.Similar_MinutesShort, Month.EstimatedMinutes)
            }.Where(part => part.Length > 0));
        }
    }

    public string ButtonText => IsReviewed && !HasNew ? Strings.Similar_Look : IsNext ? Strings.Similar_Start : Strings.Similar_Open;
}

/// <summary>One group of a portion and what the person decided for it.</summary>
public sealed class SimilarGroupViewModel : ObservableObject
{
    private bool isDone;
    private bool isSkipped;
    private bool isDifferent;

    public SimilarGroupViewModel(SimilarGroup group, int number, ThumbnailImageCache? thumbnails = null)
    {
        Group = group;
        Number = number;
        var own = 0;
        Frames = group.Frames.Select(frame => frame.CopyOfAssetId is not null
            ? new SimilarFrameViewModel(frame, frame.CopyOfFrameNumber ?? Math.Max(1, own), this, thumbnails)
            : new SimilarFrameViewModel(frame, ++own, this, thumbnails)).ToList();
        OwnFrameCount = own;
    }

    public SimilarGroup Group { get; }

    public int Number { get; }

    /// <summary>A burst's own shots (its copies of a shot not counted).</summary>
    public int OwnFrameCount { get; }

    /// <summary>T162: copies of the burst's shots (a messenger's copy, saved again), each right after its shot.</summary>
    public int CopyCount => Frames.Count(frame => frame.IsCopyOf);

    public IReadOnlyList<SimilarFrameViewModel> Frames { get; }

    public List<SimilarFrameViewModel> LiveFrames => Frames.Where(frame => !frame.IsOut).ToList();

    public int KeepCount => Frames.Count(frame => frame.IsKept);

    public int InGroupCount => Frames.Count(frame => !frame.IsOut);

    /// <summary>Enter was pressed with something kept.</summary>
    public bool IsDone
    {
        get => isDone;
        set => SetProperty(ref isDone, value);
    }

    /// <summary>Skipped, or one shot left after taking shots out: everything stays.</summary>
    public bool IsSkipped
    {
        get => isSkipped;
        set => SetProperty(ref isSkipped, value);
    }

    public bool IsDifferent
    {
        get => isDifferent;
        set => SetProperty(ref isDifferent, value);
    }

    public bool IsDecided => IsDone || IsSkipped || IsDifferent || KeepCount > 0;

    /// <summary>Something stays and something goes: the group takes part in "Put N in Pearl Trash".</summary>
    public bool IsTrashing => !IsDifferent && !IsSkipped && KeepCount > 0;

    internal (bool Done, bool Skipped, bool Different, bool[] Kept, bool[] Out) Snapshot()
        => (IsDone, IsSkipped, IsDifferent, Frames.Select(frame => frame.IsKept).ToArray(), Frames.Select(frame => frame.IsOut).ToArray());

    internal void Restore((bool Done, bool Skipped, bool Different, bool[] Kept, bool[] Out) state)
    {
        IsDone = state.Done;
        IsSkipped = state.Skipped;
        IsDifferent = state.Different;
        for (var index = 0; index < Frames.Count; index++)
        {
            Frames[index].IsKept = state.Kept[index];
            Frames[index].IsOut = state.Out[index];
        }
    }
}

/// <summary>One shot of a group: its tile in the strip, its circle "keep".</summary>
public sealed class SimilarFrameViewModel : ObservableObject, IThumbnailImageConsumer
{
    /// <summary>T166: a thumbnail that takes longer than this says "Loading…"; a quick one never flashes it.</summary>
    internal static readonly TimeSpan SlowPreview = TimeSpan.FromSeconds(1);

    private readonly ThumbnailImageCache thumbnails;
    private bool isKept;
    private bool isOut;
    private bool isCurrent;
    private bool isContender;
    private bool thumbnailReady;
    private bool thumbnailFailed;
    private bool slowWatched;
    private bool isSlow;

    public SimilarFrameViewModel(SimilarFrame frame, int number, SimilarGroupViewModel group, ThumbnailImageCache? thumbnails = null)
    {
        Frame = frame;
        Number = number;
        Group = group;
        this.thumbnails = thumbnails ?? ThumbnailImageCache.Shared;
    }

    public SimilarFrame Frame { get; }

    public int Number { get; }

    public SimilarGroupViewModel Group { get; }

    public bool IsKept
    {
        get => isKept;
        set => SetProperty(ref isKept, value);
    }

    public bool IsOut
    {
        get => isOut;
        set => SetProperty(ref isOut, value);
    }

    public bool IsCurrent
    {
        get => isCurrent;
        set => SetProperty(ref isCurrent, value);
    }

    public bool IsContender
    {
        get => isContender;
        set => SetProperty(ref isContender, value);
    }

    public string TimeText => Frame.TakenAt is { } taken ? PearlFormat.TimeWithSeconds(taken) : "";

    /// <summary>T162: a copy of one of the burst's shots (it stands right after it).</summary>
    public bool IsCopyOf => Frame.CopyOfAssetId is not null;

    /// <summary>"copy of shot 3": the tag on its tile.</summary>
    public string CopyOfText => IsCopyOf ? PearlText.Format(Strings.Similar_CopyOfFrame, Number) : "";

    /// <summary>"1 · 42:05": the shot's number and its minute and second, under the tile; a copy: its size ("2 · 0,4 МБ").</summary>
    public string StripLabel => Group.Group.Kind == SimilarGroupKind.Copy
        ? $"{PearlFormat.Number(Number)} · {PearlFormat.Size(Frame.FileSizeBytes)}"
        : IsCopyOf
        ? PearlFormat.Size(Frame.FileSizeBytes)
        : Frame.TakenAt is { } taken
        ? $"{PearlFormat.Number(Number)} · {taken.ToString("mm:ss", System.Globalization.CultureInfo.InvariantCulture)}"
        : PearlFormat.Number(Number);

    public bool IsFavorite => Frame.IsFavorite;

    public bool HasAlbum => Frame.AlbumNames.Count > 0;

    public string AlbumTip => string.Join(", ", Frame.AlbumNames);

    /// <summary>The tile's tooltip; a copy's starts with "copy of shot 3", whole (its tag may end in "…", T196).</summary>
    public string Tip => string.Join(" · ", new[] { CopyOfText, Frame.OriginalFilename, TimeText, PearlFormat.Size(Frame.FileSizeBytes) }.Where(part => part.Length > 0));

    public ImageSource? Thumbnail
    {
        get
        {
            if (thumbnailFailed || Frame.ThumbnailPath is not { } path)
            {
                return null;
            }

            var image = thumbnails.Get(path, this);
            thumbnailReady = image is not null;
            if (image is null)
            {
                _ = WatchSlowAsync();
            }

            return image;
        }
    }

    /// <summary>T166: no preview could be made (or there is none): the shot can still be picked; "This shot" names its file.</summary>
    public bool HasNoPreview => thumbnailFailed || Frame.ThumbnailPath is null;

    /// <summary>Under the photo sign while there is no picture: "No preview", or "Loading…" once it takes over a second.</summary>
    public string PreviewText => HasNoPreview ? Strings.MainTrash_NoPreview : isSlow && !thumbnailReady ? Strings.Similar_Loading : "";

    public bool HasPreviewText => PreviewText.Length > 0;

    private async Task WatchSlowAsync()
    {
        if (slowWatched)
        {
            return;
        }

        slowWatched = true;
        await Task.Delay(SlowPreview).ConfigureAwait(true);
        if (!thumbnailReady && !thumbnailFailed)
        {
            isSlow = true;
            RaisePreview();
        }
    }

    private void RaisePreview()
    {
        OnPropertyChanged(nameof(HasNoPreview));
        OnPropertyChanged(nameof(HasPreviewText));
        OnPropertyChanged(nameof(PreviewText));
    }

    void IThumbnailImageConsumer.OnThumbnailImageReady()
    {
        thumbnailReady = true;
        isSlow = false;
        OnPropertyChanged(nameof(Thumbnail));
        RaisePreview();
    }

    void IThumbnailImageConsumer.OnThumbnailImageFailed()
    {
        thumbnailFailed = true;
        OnPropertyChanged(nameof(Thumbnail));
        RaisePreview();
    }
}

/// <summary>A photo on "you're removing N": a click keeps it.</summary>
public sealed class SimilarRemovalTileViewModel(SimilarFrameViewModel frame, int groupNumber) : ObservableObject
{
    private bool isReturned;

    public SimilarFrameViewModel Frame { get; } = frame;

    public bool IsReturned
    {
        get => isReturned;
        set
        {
            if (SetProperty(ref isReturned, value))
            {
                OnPropertyChanged(nameof(Label));
            }
        }
    }

    public string Label => IsReturned ? Strings.Similar_TileStays
        : Frame.IsCopyOf ? PearlText.Format(Strings.Similar_TileFromCopy, groupNumber, Frame.Number)
        : PearlText.Format(Strings.Similar_TileFrom, groupNumber, Frame.Number);

    public string Flag => Frame.IsFavorite ? Strings.Similar_TileFavorite : Frame.HasAlbum ? Strings.Similar_TileAlbum : "";

    public bool HasFlag => Flag.Length > 0;

    public bool IsFavorite => Frame.IsFavorite;
}

/// <summary>
/// "This shot" for one shot (T164: comparing, one for each side, shortly): which shot it is (or "copy of shot 3"), the
/// file (size, pixels, format), where it came from, Favorites and albums, and whether it stays.
/// </summary>
public sealed record SimilarFrameInfo(string Side, string Title, string File, string From, bool IsFavorite, string Albums, string State, bool IsKept,
    string NoPreviewName = "")
{
    public bool HasSide => Side.Length > 0;

    /// <summary>T166: the shot has no preview: its file's name, then "No preview".</summary>
    public bool HasNoPreview => NoPreviewName.Length > 0;

    public bool HasFrom => From.Length > 0;

    public bool HasAlbums => Albums.Length > 0;

    public static SimilarFrameInfo? Of(SimilarFrameViewModel? frame, SimilarGroupViewModel? group, string side, bool brief)
        => frame is null ? null : new SimilarFrameInfo(
            side,
            TitleOf(frame, group),
            string.Join(" · ", new[] { PearlFormat.Size(frame.Frame.FileSizeBytes), DesktopMetadataFormatter.FormatDimensions(frame.Frame.Width, frame.Frame.Height), frame.Frame.Format }.Where(part => part.Length > 0)),
            // Where it came from matters for a copy; shortly, only for one.
            frame.Frame.SourceFolder is { Length: > 0 } folder && (!brief || frame.IsCopyOf || group?.Group.Kind == SimilarGroupKind.Copy) ? PearlText.Format(Strings.Similar_FromFolder, folder) : "",
            frame.Frame.IsFavorite,
            brief || frame.Frame.AlbumNames.Count == 0 ? "" : string.Join(", ", frame.Frame.AlbumNames.Select(name => PearlText.Format(Strings.Similar_InAlbum, name))),
            StateOf(frame),
            frame.IsKept,
            frame.HasNoPreview ? (frame.Frame.OriginalFilename is { Length: > 0 } name ? name : frame.Frame.AssetId) : "");

    public static string TitleOf(SimilarFrameViewModel frame, SimilarGroupViewModel? group)
        => (frame.IsCopyOf
               ? PearlText.Format(Strings.Similar_InfoCopyOf, frame.Number)
               : PearlText.Format(Strings.Similar_FrameOf, frame.Number, group?.OwnFrameCount ?? 0))
           + (frame.TimeText.Length > 0 ? " · " + frame.TimeText : "");

    public static string StateOf(SimilarFrameViewModel frame)
        => frame.IsOut ? Strings.Similar_TakenOut : frame.IsKept ? Strings.Similar_Stays : Strings.Similar_NotMarked;
}

/// <summary>A line of "Goes to the kept ones": Favorites or an album, from which shot.</summary>
public sealed record SimilarInheritLine(string What, string From, bool IsFavorite);

/// <summary>"These are different" or "taken out of a group", to give back.</summary>
public sealed class SimilarDismissalRowViewModel(SimilarDismissal dismissal) : ObservableObject
{
    public SimilarDismissal Dismissal { get; } = dismissal;

    public string Text => Dismissal.Kind == SimilarDismissalKind.Different
        ? PearlText.Format(Strings.Similar_DismissalDifferent, PearlText.Date(Dismissal.CreatedAtUtc.ToLocalTime(), "d MMMM yyyy"), PearlText.Plural(Strings.Similar_Frames, Dismissal.AssetIds.Count))
        : PearlText.Format(Strings.Similar_DismissalFrame, PearlText.Date(Dismissal.CreatedAtUtc.ToLocalTime(), "d MMMM yyyy"));
}
