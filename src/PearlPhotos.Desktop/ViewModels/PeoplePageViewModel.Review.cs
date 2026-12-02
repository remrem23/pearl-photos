using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop.People;

namespace PearlPhotos.Desktop;

/// <summary>
/// T206 (mock T194 §5, D60): "Review N", only after the first look. One face at a time, large (Enter yes, Delete no, ← →
/// the previous and next face, "This is…" by click); a grid of 20 faces of one person (untick the wrong ones, Enter
/// confirms: ticked "yes", unticked "no"); "Is this one person?" (Merge / Different people). The view chosen is remembered
/// (people_review_view), one by one the first time. The large face is cut from the medium thumbnail by its box.
/// </summary>
public sealed partial class PeoplePageViewModel
{
    /// <summary>How many questions are read at a time (the grid groups one person's faces among them).</summary>
    public const int QuestionsPage = 200;

    private PeopleReviewTab reviewTab;
    private readonly List<PeopleQuestion> faceQuestions = [];
    private readonly List<PeopleQuestion> pairQuestions = [];
    private int reviewIndex;
    private int answeredNow;
    private int reviewTotal;
    private ImageSource? largeFace;
    private ImageSource? contextPhoto;
    private FaceBox? contextBox;
    private (int Width, int Height) contextSize;
    private int reviewVersion;
    private bool reviewLoaded;
    private int gridCurrent;
    private string? gridPersonId;
    private string gridPersonName = "";
    private FaceThumb gridPersonFace = new(null, null);
    private FaceThumb questionPersonFace = new(null, null);

    public ObservableCollection<ReviewFaceViewModel> GridFaces { get; }

    public ObservableCollection<SamePersonViewModel> SamePeople { get; }

    public ICommand SetReviewTabCommand { get; private set; } = null!;

    public ICommand YesCommand { get; private set; } = null!;

    public ICommand NoCommand { get; private set; } = null!;

    public ICommand ItsCommand { get; private set; } = null!;

    public ICommand NextFaceCommand { get; private set; } = null!;

    public ICommand PreviousFaceCommand { get; private set; } = null!;

    public ICommand ConfirmGridCommand { get; private set; } = null!;

    public ICommand ToggleGridFaceCommand { get; private set; } = null!;

    public ICommand NextGridCommand { get; private set; } = null!;

    public ICommand MergePairCommand { get; private set; } = null!;

    public ICommand DifferentPairCommand { get; private set; } = null!;

    public PeopleReviewTab ReviewTab
    {
        get => reviewTab;
        private set
        {
            if (SetProperty(ref reviewTab, value))
            {
                OnPropertyChanged(nameof(IsOneByOne));
                OnPropertyChanged(nameof(IsGrid));
                OnPropertyChanged(nameof(IsSamePerson));
                if (value != PeopleReviewTab.SamePerson)
                {
                    host.SavePeopleReviewView(value == PeopleReviewTab.Grid ? PeopleReviewView.Grid : PeopleReviewView.OneByOne);
                }
            }
        }
    }

    public bool IsOneByOne => ReviewTab == PeopleReviewTab.OneByOne;

    public bool IsGrid => ReviewTab == PeopleReviewTab.Grid;

    public bool IsSamePerson => ReviewTab == PeopleReviewTab.SamePerson;

    public PeopleQuestion? CurrentQuestion => reviewIndex >= 0 && reviewIndex < faceQuestions.Count ? faceQuestions[reviewIndex] : null;

    public bool HasCurrentQuestion => CurrentQuestion is not null;

    /// <summary>"Is this Anna?" (or "Is this the same person?" for someone without a name, with their face beside).</summary>
    public string QuestionText => CurrentQuestion is { } q
        ? q.PersonName is { Length: > 0 } name ? PearlText.Format(Strings.People_IsThis, name) : Strings.People_IsThisUnnamed
        : "";

    public string QuestionHint => CurrentQuestion is { } q ? PearlText.Format(Strings.People_QuestionHint, PearlFormat.Number((int)Math.Round(q.Similarity * 100))) : "";

    public string YesText => CurrentQuestion?.PersonName is { Length: > 0 } name ? PearlText.Format(Strings.People_YesIsThem, name) : Strings.People_Yes;

    public ImageSource? LargeFace => largeFace;

    public FaceThumb QuestionPersonFace => questionPersonFace;

    public ImageSource? ContextPhoto => contextPhoto;

    public double ContextWidth => contextSize.Width;

    public double ContextHeight => contextSize.Height;

    public double ContextBoxLeft => contextBox is { } b ? b.X * contextSize.Width : 0;

    public double ContextBoxTop => contextBox is { } b ? b.Y * contextSize.Height : 0;

    public double ContextBoxWidth => contextBox is { } b ? b.Width * contextSize.Width : 0;

    public double ContextBoxHeight => contextBox is { } b ? b.Height * contextSize.Height : 0;

    public string ReviewSubtitle => answeredNow > 0
        ? PearlText.Format(Strings.People_ReviewSubtitleAnswered, PearlFormat.Number(Math.Max(0, reviewTotal)), PearlFormat.Number(answeredNow))
        : PearlText.Format(Strings.People_ReviewLeft, PearlFormat.Number(Math.Max(0, reviewTotal)));

    public bool IsReviewEmpty => IsReview && ReviewTab != PeopleReviewTab.SamePerson ? faceQuestions.Count == 0 : IsReview && pairQuestions.Count == 0;

    public string SamePersonTabText => pairQuestions.Count > 0 ? PearlText.Format(Strings.People_SamePersonTabCount, pairQuestions.Count) : Strings.People_SamePersonTab;

    public string GridTitle => PearlText.Format(gridPersonName.Length > 0 ? Strings.People_GridTitle : Strings.People_GridTitleUnnamed, gridPersonName);

    public FaceThumb GridPersonFace => gridPersonFace;

    public string GridTickedText => PearlText.Format(Strings.People_GridTicked, GridFaces.Count(face => face.IsTicked), GridFaces.Count);

    public string GridConfirmText => PearlText.Plural(Strings.People_GridConfirm, GridFaces.Count(face => face.IsTicked));

    private void InitializeReview()
    {
        SetReviewTabCommand = new RelayCommand(parameter =>
        {
            if (parameter is PeopleReviewTab tab || (parameter is string text && Enum.TryParse(text, out tab)))
            {
                ReviewTab = tab;
                if (tab == PeopleReviewTab.Grid)
                {
                    BuildGrid();
                }

                RaiseReview();
            }
        });
        YesCommand = new RelayCommand(() => Run(() => AnswerCurrentAsync(FaceAnswerKind.Yes)), () => HasCurrentQuestion);
        NoCommand = new RelayCommand(() => Run(() => AnswerCurrentAsync(FaceAnswerKind.No)), () => HasCurrentQuestion);
        ItsCommand = new RelayCommand(AskItsCurrent, () => HasCurrentQuestion);
        NextFaceCommand = new RelayCommand(() => MoveFace(+1));
        PreviousFaceCommand = new RelayCommand(() => MoveFace(-1));
        ConfirmGridCommand = new RelayCommand(() => Run(ConfirmGridAsync), () => GridFaces.Count > 0);
        ToggleGridFaceCommand = new RelayCommand(parameter =>
        {
            if (parameter is ReviewFaceViewModel face)
            {
                face.IsTicked = !face.IsTicked;
                SetGridCurrent(GridFaces.IndexOf(face));
                RaiseGrid();
            }
        });
        NextGridCommand = new RelayCommand(() => { SkipGridPerson(); });
        MergePairCommand = new RelayCommand(parameter => { if (parameter is SamePersonViewModel pair) { Run(() => AnswerPairAsync(pair, merge: true)); } });
        DifferentPairCommand = new RelayCommand(parameter => { if (parameter is SamePersonViewModel pair) { Run(() => AnswerPairAsync(pair, merge: false)); } });
    }

    private async Task ShowReviewAsync()
    {
        ClosePerson();
        Mode = PeoplePageMode.Review;
        listTimer.Stop();
        await LoadReviewAsync().ConfigureAwait(true);
    }

    /// <summary>The questions, the most useful first (T205): the faces' ones and the pairs'.</summary>
    public async Task LoadReviewAsync()
    {
        if (paths() is not { } library)
        {
            return;
        }

        var mine = ++reviewVersion;
        var page = await coordinator.GetPeopleQuestionsAsync(library, 0, QuestionsPage).ConfigureAwait(true);
        if (mine != reviewVersion)
        {
            return;
        }

        faceQuestions.Clear();
        faceQuestions.AddRange(page.Questions.Where(q => q.Kind == PeopleQuestionKind.IsThisPerson && q.Face is not null));
        pairQuestions.Clear();
        pairQuestions.AddRange(page.Questions.Where(q => q.Kind == PeopleQuestionKind.SamePerson));
        reviewTotal = page.Total;
        reviewIndex = 0;
        reviewLoaded = true;
        RaiseStatus();

        SamePeople.Clear();
        foreach (var pair in pairQuestions)
        {
            SamePeople.Add(new SamePersonViewModel(pair));
        }

        BuildGrid();
        await ShowCurrentAsync().ConfigureAwait(true);
        RaiseReview();
    }

    private void ResetReview()
    {
        reviewVersion++;
        reviewLoaded = false;
        faceQuestions.Clear();
        pairQuestions.Clear();
        GridFaces.Clear();
        SamePeople.Clear();
        reviewIndex = 0;
        answeredNow = 0;
        largeFace = contextPhoto = null;
        contextBox = null;
    }

    private void MoveFace(int step)
    {
        if (faceQuestions.Count == 0)
        {
            return;
        }

        reviewIndex = Math.Clamp(reviewIndex + step, 0, faceQuestions.Count - 1);
        _ = ShowCurrentAsync();
        RaiseReview();
    }

    /// <summary>The large face (from the medium thumbnail) and the whole photo with the face's frame.</summary>
    private async Task ShowCurrentAsync()
    {
        var question = CurrentQuestion;
        largeFace = null;
        contextPhoto = null;
        contextBox = null;
        questionPersonFace = FaceThumb.Of(question?.PersonCover, 120);
        RaiseCurrent();
        if (question?.Face is not { } face || paths() is not { } library)
        {
            return;
        }

        var mine = reviewVersion;
        var asset = await coordinator.GetViewerAssetAsync(library, face.AssetId).ConfigureAwait(true);
        var path = asset?.MediumThumbnailPath ?? face.ThumbnailPath ?? asset?.SmallThumbnailPath;
        var large = await FaceImages.GetAsync(path, face.Box, 360).ConfigureAwait(true);
        var photo = await Task.Run(() => LoadPhoto(path)).ConfigureAwait(true);
        if (mine != reviewVersion || !ReferenceEquals(question, CurrentQuestion))
        {
            return;
        }

        largeFace = large;
        contextPhoto = photo is null ? null : Framed(photo, face.Box);
        contextBox = face.Box;
        contextSize = photo is null ? (0, 0) : (photo.PixelWidth, photo.PixelHeight);
        RaiseCurrent();
    }

    /// <summary>The photo with a white frame around the face (as the mock: which face is asked about).</summary>
    private static ImageSource Framed(System.Windows.Media.Imaging.BitmapSource photo, FaceBox box)
    {
        var (width, height) = (photo.PixelWidth, photo.PixelHeight);
        var visual = new DrawingVisual();
        using (var g = visual.RenderOpen())
        {
            g.DrawImage(photo, new System.Windows.Rect(0, 0, width, height));
            var thickness = Math.Max(2, width / 200.0);
            var frame = System.Windows.Application.Current?.TryFindResource("PearlFaceFrameBrush") as Brush ?? new SolidColorBrush();
            g.DrawRoundedRectangle(null, new Pen(frame, thickness), new System.Windows.Rect(box.X * width, box.Y * height, box.Width * width, box.Height * height), thickness * 2, thickness * 2);
        }

        var framed = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        framed.Render(visual);
        framed.Freeze();
        return framed;
    }

    private static System.Windows.Media.Imaging.BitmapSource? LoadPhoto(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path))
        {
            return null;
        }

        try
        {
            var image = new System.Windows.Media.Imaging.BitmapImage();
            image.BeginInit();
            image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is System.IO.IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private async Task AnswerCurrentAsync(FaceAnswerKind answer)
    {
        if (CurrentQuestion is not { Face: { } face } question || paths() is not { } library)
        {
            return;
        }

        try
        {
            await coordinator.AnswerFaceAsync(library, face.FaceId, question.PersonId, answer).ConfigureAwait(true);
        }
        finally
        {
            Answered(question);
        }

        await ShowCurrentAsync().ConfigureAwait(true);
        host.PeopleChanged();
    }

    /// <summary>"This is…": someone else, or a new person (with a name, or not yet).</summary>
    private void AskItsCurrent()
    {
        if (CurrentQuestion is not { Face: { } face } question)
        {
            return;
        }

        PickRequested?.Invoke(this, new PeoplePickRequest(
            Strings.People_ItsTitle,
            PeopleForChoice().Where(p => p.PersonId != question.PersonId).ToList(),
            AllowNew: true,
            async (chosen, newName) =>
            {
                if (paths() is not { } library || (chosen is null && newName is null))
                {
                    return;
                }

                await RunAsync(async () =>
                {
                    try
                    {
                        await coordinator.AssignFaceAsync(library, face.FaceId, question.PersonId, chosen, chosen is null ? newName : null).ConfigureAwait(true);
                    }
                    finally
                    {
                        Answered(question);
                    }

                    await ShowCurrentAsync().ConfigureAwait(true);
                    await RefreshAsync().ConfigureAwait(true);
                    host.PeopleChanged();
                }).ConfigureAwait(true);
            }));
    }

    private void Answered(PeopleQuestion question)
    {
        var at = faceQuestions.IndexOf(question);
        if (at >= 0)
        {
            faceQuestions.RemoveAt(at);
        }

        pairQuestions.Remove(question);
        answeredNow++;
        reviewTotal = Math.Max(0, reviewTotal - 1);
        reviewIndex = Math.Clamp(reviewIndex, 0, Math.Max(0, faceQuestions.Count - 1));
        RaiseReview();
        RaiseStatus();
        if (faceQuestions.Count + pairQuestions.Count == 0 && reviewTotal > 0)
        {
            // This page of questions is done; the next one is read.
            _ = LoadReviewAsync();
        }
    }

    /// <summary>The grid: one person's faces (the person with most questions among those read), up to 20.</summary>
    private void BuildGrid()
    {
        GridFaces.Clear();
        var group = faceQuestions.GroupBy(q => q.PersonId)
            .OrderByDescending(g => g.First().PersonName is not null)
            .ThenByDescending(g => g.Count())
            .FirstOrDefault(g => g.Key != skippedGridPerson) ?? faceQuestions.GroupBy(q => q.PersonId).FirstOrDefault();
        gridPersonId = group?.Key;
        gridPersonName = group?.First().PersonName ?? "";
        gridPersonFace = FaceThumb.Of(group?.First().PersonCover, 120);
        foreach (var question in group?.Take(GridSize) ?? [])
        {
            GridFaces.Add(new ReviewFaceViewModel(question));
        }

        gridCurrent = 0;
        SetGridCurrent(0);
        RaiseGrid();
    }

    private string? skippedGridPerson;

    private void SkipGridPerson()
    {
        skippedGridPerson = gridPersonId;
        BuildGrid();
    }

    /// <summary>The grid's keyboard: arrows move, Delete unticks, Enter confirms.</summary>
    public void MoveGrid(int step)
    {
        if (GridFaces.Count > 0)
        {
            SetGridCurrent(Math.Clamp(gridCurrent + step, 0, GridFaces.Count - 1));
        }
    }

    public void ToggleGridCurrent()
    {
        if (gridCurrent >= 0 && gridCurrent < GridFaces.Count)
        {
            GridFaces[gridCurrent].IsTicked = !GridFaces[gridCurrent].IsTicked;
            RaiseGrid();
        }
    }

    private void SetGridCurrent(int index)
    {
        gridCurrent = index;
        for (var i = 0; i < GridFaces.Count; i++)
        {
            GridFaces[i].IsCurrent = i == index;
        }
    }

    /// <summary>"Confirm N faces": the ticked are "yes", the unticked "no" (not this person; Pearl asks about them later).</summary>
    private async Task ConfirmGridAsync()
    {
        if (paths() is not { } library || GridFaces.Count == 0)
        {
            return;
        }

        var gone = 0;
        foreach (var face in GridFaces.ToList())
        {
            try
            {
                await coordinator.AnswerFaceAsync(library, face.Question.Face!.FaceId, face.Question.PersonId, face.IsTicked ? FaceAnswerKind.Yes : FaceAnswerKind.No).ConfigureAwait(true);
            }
            catch (KeyNotFoundException)
            {
                gone++;
            }

            Answered(face.Question);
        }

        Notice = gone > 0 ? Strings.People_FaceGone : "";
        skippedGridPerson = null;
        BuildGrid();
        await ShowCurrentAsync().ConfigureAwait(true);
        host.PeopleChanged();
    }

    private async Task AnswerPairAsync(SamePersonViewModel pair, bool merge)
    {
        if (paths() is not { } library || pair.Question.OtherPersonId is not { } other)
        {
            return;
        }

        try
        {
            if (merge)
            {
                // The one with a name keeps it (and its cover); without names, the first.
                var (into, from) = pair.Question.PersonName is null && pair.Question.OtherPersonName is not null
                    ? (other, pair.Question.PersonId)
                    : (pair.Question.PersonId, other);
                await coordinator.MergePeopleAsync(library, from, into).ConfigureAwait(true);
            }
            else
            {
                await coordinator.MarkPeopleDifferentAsync(library, pair.Question.PersonId, other).ConfigureAwait(true);
            }
        }
        finally
        {
            SamePeople.Remove(pair);
            Answered(pair.Question);
        }

        await RefreshAsync().ConfigureAwait(true);
        host.PeopleChanged();
    }

    private void RaiseCurrent()
    {
        foreach (var name in new[]
                 {
                     nameof(CurrentQuestion), nameof(HasCurrentQuestion), nameof(QuestionText), nameof(QuestionHint), nameof(YesText), nameof(LargeFace),
                     nameof(QuestionPersonFace), nameof(ContextPhoto), nameof(ContextWidth), nameof(ContextHeight), nameof(ContextBoxLeft),
                     nameof(ContextBoxTop), nameof(ContextBoxWidth), nameof(ContextBoxHeight)
                 })
        {
            OnPropertyChanged(name);
        }

        foreach (var command in new[] { YesCommand, NoCommand, ItsCommand })
        {
            (command as RelayCommand)?.RaiseCanExecuteChanged();
        }
    }

    private void RaiseGrid()
    {
        OnPropertyChanged(nameof(GridTitle));
        OnPropertyChanged(nameof(GridPersonFace));
        OnPropertyChanged(nameof(GridTickedText));
        OnPropertyChanged(nameof(GridConfirmText));
        (ConfirmGridCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    private void RaiseReview()
    {
        RaiseCurrent();
        RaiseGrid();
        OnPropertyChanged(nameof(ReviewSubtitle));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(IsReviewEmpty));
        OnPropertyChanged(nameof(SamePersonTabText));
    }
}
