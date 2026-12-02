using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// T206 (mock T194 §6, D60): "Rebuild…" offers two things. "Rebuild people with your answers" (minutes, no file read): the
/// result in one line, "Pearl moved N faces, M left to review". "Rescan faces" (long, in the background, with a warning).
/// After 100 answers Pearl offers the rebuild itself: a quiet line on the page, not a window over it.
/// </summary>
public sealed partial class PeoplePageViewModel
{
    private bool isRebuildPanelOpen;
    private bool isRebuilding;
    private bool isRebuildSuggested;
    private string rebuildResult = "";
    private int rebuildToReview;

    public ICommand OpenRebuildCommand { get; private set; } = null!;

    public ICommand CloseRebuildCommand { get; private set; } = null!;

    public ICommand RebuildCommand { get; private set; } = null!;

    public ICommand RescanCommand { get; private set; } = null!;

    public ICommand DismissRebuildSuggestionCommand { get; private set; } = null!;

    public ICommand DismissRebuildResultCommand { get; private set; } = null!;

    public bool IsRebuildPanelOpen
    {
        get => isRebuildPanelOpen;
        private set => SetProperty(ref isRebuildPanelOpen, value);
    }

    public bool IsRebuilding
    {
        get => isRebuilding;
        private set
        {
            if (SetProperty(ref isRebuilding, value))
            {
                (RebuildCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
                (RescanCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>D60: after 100 answers, "rebuild with your answers?" as a line on the page (it can be put off).</summary>
    public bool IsRebuildSuggested
    {
        get => isRebuildSuggested && !IsRebuilding && IsEnabled;
        set
        {
            if (SetProperty(ref isRebuildSuggested, value))
            {
                OnPropertyChanged(nameof(RebuildSuggestionText));
            }
        }
    }

    public string RebuildSuggestionText => PearlText.Plural(Strings.People_RebuildSuggestion, Math.Max(PeopleRules.SuggestRebuildAfterAnswers, status?.AnswersSinceRebuild ?? 0));

    public string AnswersSinceRebuildText => status?.AnswersSinceRebuild is > 0 and var answers ? PearlText.Plural(Strings.People_AnswersSinceRebuild, answers) : "";

    /// <summary>"Done. Pearl moved 240 faces, 18 left to review."</summary>
    public string RebuildResult
    {
        get => rebuildResult;
        private set
        {
            if (SetProperty(ref rebuildResult, value))
            {
                OnPropertyChanged(nameof(HasRebuildResult));
            }
        }
    }

    public bool HasRebuildResult => RebuildResult.Length > 0;

    public bool RebuildResultHasReview => rebuildToReview > 0;

    public string RebuildReviewText => PearlText.Format(Strings.People_ReviewTab, rebuildToReview);

    private void InitializeRebuild()
    {
        OpenRebuildCommand = new RelayCommand(() =>
        {
            IsRebuildPanelOpen = true;
            OnPropertyChanged(nameof(AnswersSinceRebuildText));
        });
        CloseRebuildCommand = new RelayCommand(() => IsRebuildPanelOpen = false);
        RebuildCommand = new AsyncRelayCommand(RebuildAsync, () => !IsRebuilding);
        RescanCommand = new RelayCommand(AskRescan, () => !IsRebuilding);
        DismissRebuildSuggestionCommand = new RelayCommand(() => IsRebuildSuggested = false);
        DismissRebuildResultCommand = new RelayCommand(() => RebuildResult = "");
    }

    /// <summary>"Rebuild people with your answers": names, yes and no, merges and hidden people stay.</summary>
    public async Task RebuildAsync()
    {
        if (paths() is not { } library)
        {
            return;
        }

        IsRebuildPanelOpen = false;
        IsRebuildSuggested = false;
        IsRebuilding = true;
        OnPropertyChanged(nameof(IsRebuildSuggested));
        try
        {
            var result = await coordinator.RebuildPeopleAsync(library).ConfigureAwait(true);
            rebuildToReview = result.ToReview;
            RebuildResult = PearlText.Format(Strings.People_RebuildDone, PearlText.Plural(Strings.People_FacesMoved, result.FacesMoved), PearlText.Plural(Strings.People_LeftToReview, result.ToReview));
            OnPropertyChanged(nameof(RebuildResultHasReview));
            OnPropertyChanged(nameof(RebuildReviewText));
            await RefreshAsync().ConfigureAwait(true);
            // The questions changed: the Review page reads them again (or when it opens).
            await LoadReviewAsync().ConfigureAwait(true);

            host.PeopleChanged();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PearlLog.Warning("people", "Rebuilding people failed.", ex);
            Notice = PearlText.Format(Strings.People_ActionFailed, ex.Message);
        }
        finally
        {
            IsRebuilding = false;
            OnPropertyChanged(nameof(IsRebuildSuggested));
        }
    }

    /// <summary>"Rescan faces": long, asked first; the people and names stay until the new search replaces them at its end.</summary>
    private void AskRescan()
    {
        IsRebuildPanelOpen = false;
        ConfirmRequested?.Invoke(this, new PeopleConfirmRequest(
            Strings.People_RescanConfirmTitle,
            PearlText.Format(Strings.People_RescanConfirmText, EstimateRange()),
            Strings.People_RescanConfirmYes,
            RescanAsync));
    }

    public async Task RescanAsync()
    {
        if (paths() is not { } library)
        {
            return;
        }

        await coordinator.RescanFacesAsync(library).ConfigureAwait(true);
        _ = coordinator.StartPeopleSearchAsync(library);
        await RefreshAsync().ConfigureAwait(true);
        UpdateTimer();
    }

    private string EstimateRange()
    {
        var photos = status?.PhotosTotal ?? 0;
        var fast = TimeSpan.FromMilliseconds(photos * 85.0);
        return PearlText.Format(Strings.People_EstimateRange, Duration(fast), Duration(fast * 3));
    }
}
