using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop.People;

namespace PearlPhotos.Desktop;

/// <summary>What the People page asks of the rest of Pearl (the shell): the viewer, the grid, the remembered settings.</summary>
public interface IPeopleHost
{
    /// <summary>A photo: the usual viewer, walking these photos.</summary>
    Task OpenPeoplePhotoAsync(string assetId, IReadOnlyList<string> assetIds);

    /// <summary>"Open all N", "Together with…": Pearl's usual grid with exactly these photos.</summary>
    void OpenPeoplePhotos(string title, IReadOnlyList<string> assetIds);

    /// <summary>"Not now": back to Home.</summary>
    void LeavePeople();

    /// <summary>D60: the Review tab opens as it was left (one by one the first time).</summary>
    PeopleReviewView PeopleReviewView { get; }

    void SavePeopleReviewView(PeopleReviewView view);

    /// <summary>People changed (names, merges, a rebuild): the search's names and the viewer's boxes read them again.</summary>
    void PeopleChanged();
}

/// <summary>Where the People page is.</summary>
public enum PeoplePageMode
{
    /// <summary>People is off: what it does, that nothing leaves the computer, "Turn on".</summary>
    Off,

    /// <summary>The people: favorites in their order, everyone by photos, without a name.</summary>
    List,

    /// <summary>One person's page.</summary>
    Person,

    /// <summary>"Review N": the faces Pearl is not sure of.</summary>
    Review,

    /// <summary>The hidden people (to bring back).</summary>
    Hidden
}

/// <summary>The Review tab's three views (the mock's 5.1–5.3).</summary>
public enum PeopleReviewTab
{
    OneByOne,
    Grid,
    SamePerson
}

/// <summary>A row of the virtualized People list: a section's title, or a row of cards.</summary>
public abstract record PeopleRow;

public sealed record PeopleHeaderRow(string Title, string Hint) : PeopleRow;

public sealed record PeopleCardRow(IReadOnlyList<PersonCardViewModel> Cards) : PeopleRow;

/// <summary>A row of a person's page: a month's title and count, or a row of their photos.</summary>
public abstract record PersonPhotoRow;

public sealed record PersonMonthRow(string Title, string Count) : PersonPhotoRow;

public sealed record PersonTileRow(IReadOnlyList<LibraryAssetTileViewModel> Tiles) : PersonPhotoRow;

/// <summary>A person's card: their face, name (or "Add a name") and photos.</summary>
public sealed class PersonCardViewModel
{
    public PersonCardViewModel(PersonSummary person)
    {
        Person = person;
        Face = FaceThumb.Of(person.Cover, 200);
    }

    public PersonSummary Person { get; }

    public string PersonId => Person.PersonId;

    public string? Name => Person.Name;

    public bool HasName => Person.Name is { Length: > 0 };

    public string DisplayName => Person.Name ?? Strings.People_NoName;

    public string PhotosText => PearlText.Plural(Strings.People_PhotoCount, Person.PhotoCount);

    public bool IsFavorite => Person.IsFavorite;

    public bool IsHidden => Person.IsHidden;

    public FaceThumb Face { get; }
}

/// <summary>"Most often with…": another person, their face and the photos together.</summary>
public sealed class CompanionViewModel(PersonCompanion companion)
{
    public PersonCompanion Companion { get; } = companion;

    public string DisplayName => Companion.Name ?? Strings.People_NoName;

    public string TogetherText => PearlText.Plural(Strings.People_PhotosTogether, Companion.PhotosTogether);

    public FaceThumb Face { get; } = FaceThumb.Of(companion.Cover, 96);
}

/// <summary>One face of a question (the Review tab), its picture and, in the grid, whether it is ticked.</summary>
public sealed class ReviewFaceViewModel(PeopleQuestion question) : ObservableObject
{
    private bool isTicked = true;
    private bool isCurrent;

    public PeopleQuestion Question { get; } = question;

    public FaceThumb Face { get; } = FaceThumb.Of(question.Face, 160);

    public bool IsTicked
    {
        get => isTicked;
        set => SetProperty(ref isTicked, value);
    }

    /// <summary>The face the keyboard is on (the grid's white frame).</summary>
    public bool IsCurrent
    {
        get => isCurrent;
        set => SetProperty(ref isCurrent, value);
    }
}

/// <summary>"Is this one person?": two people, their faces, names and photos.</summary>
public sealed class SamePersonViewModel(PeopleQuestion question)
{
    public PeopleQuestion Question { get; } = question;

    public string FirstName => Question.PersonName ?? Strings.People_NoName;

    public string SecondName => Question.OtherPersonName ?? Strings.People_NoName;

    public FaceThumb FirstFace { get; } = FaceThumb.Of(question.PersonCover, 160);

    public FaceThumb SecondFace { get; } = FaceThumb.Of(question.OtherPersonCover, 160);
}

/// <summary>
/// T206 (D60, mock T194): the People pages on T205's engine. Off: what People does and "Turn on". The first look: "checked
/// N of M", pause and resume, the battery's pause; people appear as they reach 5 photos and can be named at once. The
/// list: favorites in the person's order (drag), everyone by photos, without a name, hidden. A person's page: their photos
/// by month, name, cover, birthday, merge, "Most often with…", "Not them", hide, favorite. "Review N" (after the first
/// look): one face at a time or a grid of 20, and "Is this one person?". Two rebuilds, and the offer after 100 answers.
/// Lists are virtualized (rows), faces load only when on screen.
/// </summary>
public sealed partial class PeoplePageViewModel : ObservableObject
{
    /// <summary>A person's page shows this many of their newest photos; "Open all N" has the rest.</summary>
    public const int PersonPhotoLimit = 600;

    /// <summary>The grid view of the Review tab: one person's faces at a time.</summary>
    public const int GridSize = 20;

    /// <summary>While the first look runs, the list is read again this often (people appear as they reach 5 photos).</summary>
    public static TimeSpan ListRefreshDuringScan { get; set; } = TimeSpan.FromSeconds(8);

    private readonly DesktopLibraryCoordinator coordinator;
    private readonly Func<LibraryPaths?> paths;
    private readonly IPeopleHost host;
    private readonly Dispatcher dispatcher;
    private readonly DispatcherTimer listTimer;
    private PeoplePageMode mode = PeoplePageMode.Off;
    private PeopleStatus? status;
    private PeopleList? list;
    private int columns = 6;
    private int tileColumns = 8;
    private bool isShown;
    private bool isBusy;
    private string notice = "";
    private bool attached;

    public PeoplePageViewModel(DesktopLibraryCoordinator coordinator, Func<LibraryPaths?> paths, IPeopleHost host)
    {
        this.coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        this.paths = paths ?? throw new ArgumentNullException(nameof(paths));
        this.host = host ?? throw new ArgumentNullException(nameof(host));
        dispatcher = Dispatcher.CurrentDispatcher;
        Rows = [];
        PersonRows = [];
        Companions = [];
        CoverFaces = [];
        GridFaces = [];
        SamePeople = [];
        listTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = ListRefreshDuringScan };
        listTimer.Tick += async (_, _) => await RefreshDuringScanAsync().ConfigureAwait(true);
        reviewTab = host.PeopleReviewView == PeopleReviewView.Grid ? PeopleReviewTab.Grid : PeopleReviewTab.OneByOne;

        EnableCommand = new AsyncRelayCommand(EnableAsync, () => !IsBusy);
        NotNowCommand = new RelayCommand(host.LeavePeople);
        PauseCommand = new RelayCommand(Pause);
        ResumeCommand = new RelayCommand(Resume);
        ShowListCommand = new RelayCommand(() => _ = ShowListAsync());
        ShowReviewCommand = new RelayCommand(() => _ = ShowReviewAsync(), () => CanReview);
        ShowHiddenCommand = new RelayCommand(() => _ = ShowHiddenAsync());
        OpenPersonCommand = new RelayCommand(parameter => { if (PersonIdOf(parameter) is { } id) { _ = OpenPersonAsync(id); } });
        ToggleFavoriteCommand = new RelayCommand(parameter => { if (parameter is PersonCardViewModel card) { _ = SetFavoriteAsync(card.PersonId, !card.IsFavorite); } });
        HideCommand = new RelayCommand(parameter => { if (PersonIdOf(parameter) is { } id) { _ = SetHiddenAsync(id, true); } });
        UnhideCommand = new RelayCommand(parameter => { if (PersonIdOf(parameter) is { } id) { _ = SetHiddenAsync(id, false); } });
        RenameCardCommand = new RelayCommand(parameter => { if (parameter is PersonCardViewModel card) { NameRequested?.Invoke(this, new PeopleNameRequest(card.PersonId, card.Name, card.Person.BirthDate, AskBirthDate: false)); } });
        InitializePerson();
        InitializeReview();
        InitializeRebuild();
    }

    /// <summary>The view asks for a name (and a birthday): the "Name and birthday" dialog.</summary>
    public event EventHandler<PeopleNameRequest>? NameRequested;

    /// <summary>The view asks the person to choose someone ("Merge with…", "This is…").</summary>
    public event EventHandler<PeoplePickRequest>? PickRequested;

    /// <summary>The view asks before something that cannot be taken back (the rescan's long run).</summary>
    public event EventHandler<PeopleConfirmRequest>? ConfirmRequested;

    public ICommand EnableCommand { get; }

    public ICommand NotNowCommand { get; }

    public ICommand PauseCommand { get; }

    public ICommand ResumeCommand { get; }

    public ICommand ShowListCommand { get; }

    public ICommand ShowReviewCommand { get; }

    public ICommand ShowHiddenCommand { get; }

    public ICommand OpenPersonCommand { get; }

    public ICommand ToggleFavoriteCommand { get; }

    public ICommand HideCommand { get; }

    public ICommand UnhideCommand { get; }

    public ICommand RenameCardCommand { get; }

    /// <summary>The list's rows (section titles and rows of cards), for a virtualized list.</summary>
    public ObservableCollection<PeopleRow> Rows { get; }

    public PeoplePageMode Mode
    {
        get => mode;
        private set
        {
            if (SetProperty(ref mode, value))
            {
                OnPropertyChanged(nameof(IsOff));
                OnPropertyChanged(nameof(IsList));
                OnPropertyChanged(nameof(IsPerson));
                OnPropertyChanged(nameof(IsReview));
                OnPropertyChanged(nameof(IsHidden));
                OnPropertyChanged(nameof(IsListOrReview));
                OnPropertyChanged(nameof(Subtitle));
            }
        }
    }

    public bool IsOff => Mode == PeoplePageMode.Off;

    public bool IsList => Mode == PeoplePageMode.List;

    public bool IsPerson => Mode == PeoplePageMode.Person;

    public bool IsReview => Mode == PeoplePageMode.Review;

    public bool IsHidden => Mode == PeoplePageMode.Hidden;

    /// <summary>The page's tabs ("All people" / "Review N") show on these two.</summary>
    public bool IsListOrReview => IsList || IsReview;

    public bool IsBusy
    {
        get => isBusy;
        private set
        {
            if (SetProperty(ref isBusy, value))
            {
                (EnableCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>A line the page shows after something happened (or could not happen: "that face is no longer on the photo").</summary>
    public string Notice
    {
        get => notice;
        set
        {
            if (SetProperty(ref notice, value))
            {
                OnPropertyChanged(nameof(HasNotice));
            }
        }
    }

    public bool HasNotice => Notice.Length > 0;

    public PeopleStatus? Status => status;

    public bool IsEnabled => status?.IsEnabled == true;

    /// <summary>D60: the first look is not finished (names can be given; questions wait).</summary>
    public bool IsFirstPass => IsEnabled && status is { FirstPassDone: false };

    /// <summary>The face search is at work now or waits (the first look, a rescan, new photos).</summary>
    public bool IsSearching => IsEnabled && status is { State: not PeopleScanState.Done and not PeopleScanState.Off };

    public bool IsRunning => status?.State is PeopleScanState.Running or PeopleScanState.NotStarted;

    public bool IsPaused => status?.State == PeopleScanState.Paused;

    public bool IsOnBattery => status?.State == PeopleScanState.OnBattery;

    public bool IsWaiting => status?.State == PeopleScanState.Waiting;

    /// <summary>T207/T208: all background work paused from Pearl's icon by the clock; only that menu resumes it (not "Resume" here).</summary>
    public bool IsBackgroundPaused => status?.State == PeopleScanState.BackgroundPaused;

    public double Progress => status is { PhotosTotal: > 0 } s ? Math.Clamp((double)s.PhotosChecked / s.PhotosTotal, 0, 1) : 0;

    /// <summary>"checked 41,260 of 98,400 · about 30 minutes left".</summary>
    public string ProgressText
    {
        get
        {
            if (status is not { } s)
            {
                return "";
            }

            var text = PearlText.Format(Strings.People_Checked, s.PhotosChecked, s.PhotosTotal);
            return s.Remaining is { TotalMinutes: >= 1 } left && IsRunning ? text + " · " + PearlText.Format(Strings.People_Left, Duration(left)) : text;
        }
    }

    public string SearchTitle => status is { FirstPassDone: true } ? Strings.People_RescanTitle : Strings.People_SearchTitle;

    public string StateText => status?.State switch
    {
        PeopleScanState.Paused => Strings.People_StatePaused,
        PeopleScanState.OnBattery => Strings.People_StateOnBattery,
        PeopleScanState.Waiting => Strings.People_StateWaiting,
        PeopleScanState.BackgroundPaused => Strings.People_StateBackgroundPaused,
        _ => Strings.People_StateRunning
    };

    /// <summary>The page's subtitle, by where it is.</summary>
    public string Subtitle => Mode switch
    {
        PeoplePageMode.Off => Strings.People_OffSubtitle,
        PeoplePageMode.Review => ReviewSubtitle,
        _ when IsFirstPass => Strings.People_SearchSubtitle,
        _ when list is { } l => PearlText.Format(Strings.People_ListSubtitle, PearlText.Plural(Strings.People_Named, l.Favorites.Count(p => p.Name is not null) + l.Named.Count), PearlText.Plural(Strings.People_Unnamed, l.Unnamed.Count + l.Favorites.Count(p => p.Name is null))),
        _ => ""
    };

    public int PeopleCount => list is { } l ? l.Favorites.Count + l.Named.Count + l.Unnamed.Count : 0;

    public string PeopleNumber => PearlFormat.Number(PeopleCount);

    public string PeopleLabel => IsFirstPass ? PearlText.Plural(Strings.People_StatFound, PeopleCount) : PearlText.Plural(Strings.People_StatPeople, PeopleCount);

    public string FacesNumber => PearlFormat.Number(status?.Faces ?? 0);

    public string FacesLabel => PearlText.Plural(Strings.People_StatFaces, status?.Faces ?? 0);

    public int NamedCount => list is { } l ? l.Favorites.Count(p => p.Name is not null) + l.Named.Count : 0;

    public string NamedNumber => PearlFormat.Number(NamedCount);

    public string NamedLabel => PearlText.Plural(Strings.People_StatNamed, NamedCount);

    /// <summary>
    /// The questions waiting: the Review page's own count once it was read (it leaves out questions about faces gone
    /// meanwhile), else the engine's.
    /// </summary>
    public int ToReview => status is not { FirstPassDone: true } s ? 0 : reviewLoaded ? Math.Max(0, reviewTotal) : s.ToReview;

    public string ToReviewNumber => PearlFormat.Number(ToReview);

    public string ToReviewLabel => PearlText.Plural(Strings.People_StatToReview, ToReview);

    public bool CanReview => ToReview > 0;

    public string ReviewTabText => PearlText.Format(Strings.People_ReviewTab, ToReview);

    public int HiddenCount => list?.Hidden.Count ?? 0;

    public bool HasHidden => HiddenCount > 0;

    public string HiddenNumber => PearlFormat.Number(HiddenCount);

    public string HiddenLabel => PearlText.Plural(Strings.People_StatHidden, HiddenCount);

    public string RemainingNumber => status?.Remaining is { } left ? Duration(left) : "—";

    public bool HasPeople => PeopleCount > 0;

    /// <summary>On, the list is read, and nobody is there yet: what is going on (not an empty page).</summary>
    public bool IsListEmpty => IsList && list is not null && PeopleCount == 0;

    public string EmptyText => IsFirstPass ? Strings.People_EmptyDuringSearch : Strings.People_EmptyDone;

    /// <summary>D60: names can be given at once; "Is this Anna?" waits for the end of the first look.</summary>
    public bool ShowNamesNowTip => IsFirstPass && HasPeople;

    /// <summary>About how long the first look takes for this library (T205: ~85 ms a photo on a fast computer).</summary>
    public string EstimateText
    {
        get
        {
            var photos = status?.PhotosTotal ?? 0;
            var fast = TimeSpan.FromMilliseconds(photos * 85.0);
            return photos == 0 ? Strings.People_EstimateUnknown : PearlText.Format(Strings.People_Estimate, PearlFormat.Number(photos), Duration(fast), Duration(fast * 3));
        }
    }

    /// <summary>The view tells how many cards and tiles fit a row (the list is rows, virtualized).</summary>
    public void SetColumns(int cards, int tiles)
    {
        cards = Math.Max(1, cards);
        tiles = Math.Max(1, tiles);
        var changed = cards != columns;
        var tilesChanged = tiles != tileColumns;
        columns = cards;
        tileColumns = tiles;
        if (changed)
        {
            BuildRows();
        }

        if (tilesChanged)
        {
            BuildPersonRows();
        }
    }

    /// <summary>The page shows: People's state is read; the list (or the off page) follows; progress is listened to.</summary>
    public async Task OpenAsync()
    {
        isShown = true;
        Attach();
        await RefreshAsync().ConfigureAwait(true);
        if (!IsEnabled)
        {
            Mode = PeoplePageMode.Off;
        }
        else if (Mode is PeoplePageMode.Off)
        {
            Mode = PeoplePageMode.List;
        }

        if (Mode == PeoplePageMode.Review)
        {
            await LoadReviewAsync().ConfigureAwait(true);
        }

        UpdateTimer();
    }

    /// <summary>Another library: the faces kept in memory go.</summary>
    public void FaceImagesForget() => FaceImages.Clear();

    public void Leave()
    {
        isShown = false;
        listTimer.Stop();
    }

    /// <summary>Another library: everything is read anew.</summary>
    public void Reset()
    {
        listTimer.Stop();
        status = null;
        list = null;
        Rows.Clear();
        ClosePerson();
        ResetReview();
        Mode = PeoplePageMode.Off;
        Notice = "";
        RaiseAll();
    }

    private void Attach()
    {
        if (attached)
        {
            return;
        }

        attached = true;
        coordinator.People.ProgressChanged += (_, progress) => dispatcher.BeginInvoke(() => OnProgress(progress));
        coordinator.People.RebuildSuggested += (_, _) => dispatcher.BeginInvoke(() => IsRebuildSuggested = true);
    }

    private void OnProgress(PeopleScanProgress progress)
    {
        if (status is null)
        {
            return;
        }

        var wasDone = status.FirstPassDone;
        status = status with { State = progress.State, PhotosChecked = progress.PhotosChecked, PhotosTotal = progress.PhotosTotal, Faces = progress.Faces, Remaining = progress.Remaining };
        RaiseStatus();
        UpdateTimer();
        if (progress.State == PeopleScanState.Done && isShown)
        {
            // The end of a pass: the people and (D60) the questions are read again.
            _ = RefreshAsync(alsoList: true, wasDone);
        }
    }

    private async Task RefreshDuringScanAsync()
    {
        if (!isShown || !IsEnabled)
        {
            listTimer.Stop();
            return;
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        await RefreshAsync().ConfigureAwait(true);
        // A big library reads its list longer: the page asks again at most a tenth of the time (the search goes first).
        lastRefreshCost = watch.Elapsed;
        UpdateTimer();
    }

    private TimeSpan lastRefreshCost;

    private void UpdateTimer()
    {
        if (isShown && IsSearching && Mode == PeoplePageMode.List)
        {
            var interval = TimeSpan.FromTicks(Math.Max(ListRefreshDuringScan.Ticks, lastRefreshCost.Ticks * 10));
            if (listTimer.Interval != interval)
            {
                listTimer.Interval = interval;
            }

            listTimer.Start();
        }
        else
        {
            listTimer.Stop();
        }
    }

    /// <summary>People's state and (on) its list, read again.</summary>
    public async Task RefreshAsync(bool alsoList = true, bool wasDone = true)
    {
        if (paths() is not { } library)
        {
            return;
        }

        try
        {
            status = await coordinator.GetPeopleStatusAsync(library).ConfigureAwait(true);
            if (status.SuggestRebuild)
            {
                IsRebuildSuggested = true;
            }

            if (alsoList && status.IsEnabled)
            {
                list = await coordinator.ListPeopleAsync(library).ConfigureAwait(true);
                BuildRows();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PearlLog.Warning("people", "Could not read People.", ex);
        }

        if (!ReferenceEquals(library, paths()))
        {
            return;
        }

        RaiseAll();
        if (!wasDone && status is { FirstPassDone: true })
        {
            Notice = Strings.People_FirstPassDone;
        }
    }

    private async Task EnableAsync()
    {
        if (paths() is not { } library)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await coordinator.EnablePeopleAsync(library).ConfigureAwait(true);
            _ = coordinator.StartPeopleSearchAsync(library);
            Mode = PeoplePageMode.List;
            await RefreshAsync().ConfigureAwait(true);
            UpdateTimer();
            host.PeopleChanged();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Pause()
    {
        coordinator.PausePeopleSearch();
        if (status is not null)
        {
            status = status with { State = PeopleScanState.Paused };
            RaiseStatus();
        }
    }

    private void Resume()
    {
        coordinator.ResumePeopleSearch();
        if (paths() is { } library)
        {
            _ = coordinator.StartPeopleSearchAsync(library);
        }

        if (status is not null)
        {
            status = status with { State = PeopleScanState.Running };
            RaiseStatus();
        }
    }

    private async Task ShowListAsync()
    {
        ClosePerson();
        Mode = PeoplePageMode.List;
        await RefreshAsync().ConfigureAwait(true);
        UpdateTimer();
    }

    private async Task ShowHiddenAsync()
    {
        ClosePerson();
        Mode = PeoplePageMode.Hidden;
        BuildRows();
        await RefreshAsync().ConfigureAwait(true);
    }

    /// <summary>The list as rows of <see cref="columns"/> cards: favorites, everyone by photos, without a name (or the hidden).</summary>
    private void BuildRows()
    {
        Rows.Clear();
        if (list is not { } l)
        {
            return;
        }

        void Section(string title, string hint, IReadOnlyList<PersonSummary> people)
        {
            if (people.Count == 0)
            {
                return;
            }

            Rows.Add(new PeopleHeaderRow(title, hint));
            for (var start = 0; start < people.Count; start += columns)
            {
                Rows.Add(new PeopleCardRow(people.Skip(start).Take(columns).Select(person => new PersonCardViewModel(person)).ToList()));
            }
        }

        if (Mode == PeoplePageMode.Hidden)
        {
            Section(Strings.People_HiddenTitle, Strings.People_HiddenHint, l.Hidden);
            return;
        }

        Section(Strings.People_Favorites, Strings.People_FavoritesHint, l.Favorites);
        Section(l.Favorites.Count > 0 ? Strings.People_AllPeople : Strings.People_AllPeopleFirst, Strings.People_AllPeopleHint, l.Named);
        Section(PearlText.Format(Strings.People_UnnamedTitle, PearlFormat.Number(l.Unnamed.Count)), Strings.People_UnnamedHint, l.Unnamed);
    }

    /// <summary>Favorites dragged (D60's order): <paramref name="moved"/> now stands before <paramref name="before"/> (null: last).</summary>
    public async Task MoveFavoriteAsync(string moved, string? before)
    {
        if (list is not { } l || paths() is not { } library)
        {
            return;
        }

        var order = l.Favorites.Select(person => person.PersonId).Where(id => id != moved).ToList();
        var at = before is null ? order.Count : order.IndexOf(before);
        order.Insert(at < 0 ? order.Count : at, moved);
        await coordinator.ReorderFavoritePeopleAsync(library, order).ConfigureAwait(true);
        await RefreshAsync().ConfigureAwait(true);
    }

    private async Task SetFavoriteAsync(string personId, bool favorite)
    {
        if (paths() is not { } library)
        {
            return;
        }

        await coordinator.SetPersonFavoriteAsync(library, personId, favorite).ConfigureAwait(true);
        await AfterChangeAsync(personId).ConfigureAwait(true);
    }

    private async Task SetHiddenAsync(string personId, bool hidden)
    {
        if (paths() is not { } library)
        {
            return;
        }

        await coordinator.SetPersonHiddenAsync(library, personId, hidden).ConfigureAwait(true);
        if (hidden && Mode == PeoplePageMode.Person && personId == person?.PersonId)
        {
            await ShowListAsync().ConfigureAwait(true);
        }

        await AfterChangeAsync(personId).ConfigureAwait(true);
    }

    /// <summary>A name (and birthday) given in the dialog.</summary>
    public async Task SaveNameAsync(string personId, string? name, DateOnly? birthDate, bool alsoBirthDate)
    {
        if (paths() is not { } library)
        {
            return;
        }

        await coordinator.RenamePersonAsync(library, personId, name).ConfigureAwait(true);
        if (alsoBirthDate)
        {
            await coordinator.SetPersonBirthDateAsync(library, personId, birthDate).ConfigureAwait(true);
        }

        await AfterChangeAsync(personId).ConfigureAwait(true);
    }

    private async Task AfterChangeAsync(string? personId)
    {
        await RefreshAsync().ConfigureAwait(true);
        if (Mode == PeoplePageMode.Person && personId is not null && personId == person?.PersonId)
        {
            await ReloadPersonAsync().ConfigureAwait(true);
        }

        host.PeopleChanged();
    }

    /// <summary>All the people (not hidden) for a choice: favorites, named, then without a name.</summary>
    public IReadOnlyList<PersonSummary> PeopleForChoice()
        => list is { } l ? l.Favorites.Concat(l.Named).Concat(l.Unnamed).ToList() : [];

    private static string? PersonIdOf(object? parameter) => parameter switch
    {
        PersonCardViewModel card => card.PersonId,
        CompanionViewModel companion => companion.Companion.PersonId,
        string id => id,
        _ => null
    };

    private void RaiseStatus()
    {
        foreach (var name in new[]
                 {
                     nameof(Status), nameof(IsEnabled), nameof(IsFirstPass), nameof(IsSearching), nameof(IsRunning), nameof(IsPaused),
                     nameof(IsOnBattery), nameof(IsWaiting), nameof(IsBackgroundPaused), nameof(Progress), nameof(ProgressText), nameof(StateText), nameof(SearchTitle),
                     nameof(FacesNumber), nameof(FacesLabel), nameof(RemainingNumber), nameof(ToReview), nameof(ToReviewNumber),
                     nameof(ToReviewLabel), nameof(CanReview), nameof(ReviewTabText), nameof(EstimateText), nameof(Subtitle), nameof(PeopleLabel),
                     nameof(EmptyText), nameof(ShowNamesNowTip), nameof(IsListEmpty)
                 })
        {
            OnPropertyChanged(name);
        }

        (ShowReviewCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    private void RaiseAll()
    {
        RaiseStatus();
        foreach (var name in new[]
                 {
                     nameof(PeopleCount), nameof(PeopleNumber), nameof(NamedCount), nameof(NamedNumber), nameof(NamedLabel), nameof(HiddenCount),
                     nameof(HasHidden), nameof(HiddenNumber), nameof(HiddenLabel), nameof(HasPeople), nameof(IsListEmpty)
                 })
        {
            OnPropertyChanged(name);
        }
    }

    /// <summary>"about 30 minutes", "about 2 hours 10 minutes", in Pearl's language.</summary>
    public static string Duration(TimeSpan span)
    {
        if (span.TotalMinutes < 1)
        {
            return Strings.People_LessThanMinute;
        }

        var hours = (int)span.TotalHours;
        var minutes = span.Minutes;
        if (hours == 0)
        {
            return PearlText.Plural(Strings.People_Minutes, (int)Math.Ceiling(span.TotalMinutes));
        }

        return minutes == 0 || hours >= 10
            ? PearlText.Plural(Strings.People_Hours, hours)
            : PearlText.Plural(Strings.People_Hours, hours) + " " + PearlText.Plural(Strings.People_Minutes, minutes);
    }

    private void Run(Func<Task> work)
    {
        _ = RunAsync(work);
    }

    /// <summary>
    /// An action of the page; "that face is no longer on the photo" (T205's KeyNotFoundException: a rescan or a removed photo
    /// meanwhile) is said plainly and the page goes on.
    /// </summary>
    private async Task RunAsync(Func<Task> work)
    {
        try
        {
            await work().ConfigureAwait(true);
        }
        catch (KeyNotFoundException)
        {
            Notice = Strings.People_FaceGone;
            await RefreshAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PearlLog.Warning("people", "A People action failed.", ex);
            Notice = PearlText.Format(Strings.People_ActionFailed, ex.Message);
        }
    }
}

/// <summary>"Name and birthday" for a person (a new name, or the person's page's pencil).</summary>
public sealed record PeopleNameRequest(string PersonId, string? Name, DateOnly? BirthDate, bool AskBirthDate);

/// <summary>Choose a person: "Merge with…" (others only) or "This is…" (also a new person by name).</summary>
public sealed record PeoplePickRequest(string Title, IReadOnlyList<PersonSummary> People, bool AllowNew, Func<string?, string?, Task> Chosen);

/// <summary>"Are you sure?" before a long or lasting step.</summary>
public sealed record PeopleConfirmRequest(string Title, string Text, string Yes, Func<Task> Confirmed);
