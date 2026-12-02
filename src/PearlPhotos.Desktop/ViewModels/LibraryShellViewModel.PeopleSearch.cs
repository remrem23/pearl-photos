using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop.People;

namespace PearlPhotos.Desktop;

/// <summary>A person in the search's suggestions or the People filter: their face, name, photos and (filter) whether chosen.</summary>
public sealed class PeopleChoiceViewModel(PersonSummary person, Action changed) : ObservableObject
{
    private bool isChosen;

    public PersonSummary Person { get; } = person;

    public string Name => Person.Name ?? Strings.People_NoName;

    public string PhotosText => PearlFormat.Number(Person.PhotoCount);

    public FaceThumb Face { get; } = FaceThumb.Of(person.Cover, 64);

    public bool IsChosen
    {
        get => isChosen;
        set
        {
            if (SetProperty(ref isChosen, value))
            {
                changed();
            }
        }
    }
}

/// <summary>
/// T206 (mock T194 §8): names in the usual search box and the People filter of All photos. Names written in the box (in
/// any order, with other words: "Anna Peter 2023") become "photos with these people": all of them together by default,
/// or any of them; the other words search as before. While typing, the names that begin so are suggested (Tab or a
/// click takes one). The Filters panel's "People" chooses them by ticks. The names known are read when People changes.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    /// <summary>The people with a name, for the search's names and suggestions (empty while People is off).</summary>
    private IReadOnlyList<PersonSummary> peopleNames = [];

    private PeopleMatch peopleMatch = PeopleMatch.All;
    private string? peopleFilterKey;
    private IReadOnlyList<string>? peopleFilterIds;
    private int peopleAllCount;
    private int peopleAnyCount;
    private ICommand? acceptSuggestionCommand;
    private ICommand? setPeopleMatchCommand;
    private ICommand? clearPeopleFilterCommand;
    private bool isPeopleFilterOpen;

    internal IReadOnlyList<PersonSummary> PeopleNames => peopleNames;

    /// <summary>The names suggested for the word being typed in the search box.</summary>
    public ObservableCollection<PeopleChoiceViewModel> SearchSuggestions { get; } = [];

    public bool HasSearchSuggestions => SearchSuggestions.Count > 0;

    /// <summary>The Filters panel's "People": every named person, ticked or not.</summary>
    public ObservableCollection<PeopleChoiceViewModel> PeopleFilterChoices { get; } = [];

    public bool HasPeopleToFilter => PeopleFilterChoices.Count > 0;

    public bool IsPeopleFilterOpen
    {
        get => isPeopleFilterOpen;
        set => SetProperty(ref isPeopleFilterOpen, value);
    }

    /// <summary>"People: Anna" / "People: Anna, Peter" / "People".</summary>
    public string PeopleFilterChipText
    {
        get
        {
            var chosen = PeopleFilterChoices.Where(choice => choice.IsChosen).Select(choice => choice.Name).ToList();
            return chosen.Count == 0 ? Strings.People_FilterChip : PearlText.Format(Strings.People_FilterChipChosen, string.Join(", ", chosen));
        }
    }

    public bool HasPeopleFilterChosen => PeopleFilterChoices.Any(choice => choice.IsChosen);

    /// <summary>The people the grid is narrowed to now: the search's names and the filter's ticks.</summary>
    public IReadOnlyList<PersonSummary> ActivePeople
    {
        get
        {
            var fromSearch = ParseSearch(SearchText).People;
            var fromFilter = PeopleFilterChoices.Where(choice => choice.IsChosen).Select(choice => choice.Person);
            return fromSearch.Concat(fromFilter).DistinctBy(person => person.PersonId).ToList();
        }
    }

    /// <summary>The grid shows photos with people (the names were found and their photos read).</summary>
    public bool IsPeopleSearchActive => PeopleFilterApplies;

    /// <summary>"All together / Any of them": only for two people or more.</summary>
    public bool HasPeopleMatchChoice => IsPeopleSearchActive && ActivePeople.Count > 1;

    public bool IsPeopleMatchAll => peopleMatch == PeopleMatch.All;

    public bool IsPeopleMatchAny => peopleMatch == PeopleMatch.Any;

    public string PeopleMatchAllText => PearlText.Format(Strings.People_MatchAll, PearlFormat.Number(peopleAllCount));

    public string PeopleMatchAnyText => PearlText.Format(Strings.People_MatchAny, PearlFormat.Number(peopleAnyCount));

    /// <summary>"Anna, Peter and Mom: 214 photos where they are all together".</summary>
    public string PeopleSearchTitle
    {
        get
        {
            var people = ActivePeople.Select(person => person.Name ?? Strings.People_NoName).ToList();
            if (people.Count == 0)
            {
                return "";
            }

            var names = people.Count == 1 ? people[0] : PearlText.Format(Strings.People_NamesAnd, string.Join(", ", people.SkipLast(1)), people[^1]);
            var count = peopleMatch == PeopleMatch.All ? peopleAllCount : peopleAnyCount;
            return people.Count == 1
                ? PearlText.Format(Strings.People_SearchOne, names, PearlText.Plural(Strings.People_PhotoCount, count))
                : PearlText.Format(peopleMatch == PeopleMatch.All ? Strings.People_SearchAll : Strings.People_SearchAny, names, PearlText.Plural(Strings.People_PhotoCount, count));
        }
    }

    public ICommand AcceptSuggestionCommand => acceptSuggestionCommand ??= new RelayCommand(parameter =>
    {
        if ((parameter as PeopleChoiceViewModel ?? SearchSuggestions.FirstOrDefault()) is { } choice)
        {
            AcceptSuggestion(choice);
        }
    }, () => HasSearchSuggestions);

    public ICommand SetPeopleMatchCommand => setPeopleMatchCommand ??= new RelayCommand(parameter =>
    {
        var match = parameter is PeopleMatch value ? value : string.Equals(parameter as string, "Any", StringComparison.Ordinal) ? PeopleMatch.Any : PeopleMatch.All;
        if (match != peopleMatch)
        {
            peopleMatch = match;
            OnCatalogFilterPropertyChanged(applyDelayMs: 0);
            RaisePeopleSearch();
        }
    });

    public ICommand ClearPeopleFilterCommand => clearPeopleFilterCommand ??= new RelayCommand(() =>
    {
        foreach (var choice in PeopleFilterChoices)
        {
            choice.IsChosen = false;
        }
    });

    private async Task RefreshPeopleNamesAsync()
    {
        if (currentPaths is not { } paths)
        {
            peopleNames = [];
            return;
        }

        var status = await coordinator.GetPeopleStatusAsync(paths).ConfigureAwait(true);
        var list = status.IsEnabled ? await coordinator.ListPeopleAsync(paths).ConfigureAwait(true) : null;
        if (!ReferenceEquals(paths, currentPaths))
        {
            return;
        }

        peopleNames = list is null ? [] : list.Favorites.Concat(list.Named).Where(person => person.Name is { Length: > 0 }).ToList();
        var chosen = PeopleFilterChoices.Where(choice => choice.IsChosen).Select(choice => choice.Person.PersonId).ToHashSet(StringComparer.Ordinal);
        PeopleFilterChoices.Clear();
        foreach (var person in peopleNames)
        {
            PeopleFilterChoices.Add(new PeopleChoiceViewModel(person, OnPeopleFilterChanged) { IsChosen = chosen.Contains(person.PersonId) });
        }

        // The names changed (a rename, a merge): what was read for the old ones is read again.
        peopleFilterKey = null;
        OnPropertyChanged(nameof(HasPeopleToFilter));
        UpdateSearchSuggestions();
        RaisePeopleSearch();
    }

    /// <summary>
    /// The search's words split into the people named and the rest. Names may have several words ("Grandma Nina"); the
    /// longest one that fits is taken first; case does not matter; the order of names does not either.
    /// </summary>
    internal (IReadOnlyList<PersonSummary> People, string Remainder) ParseSearch(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || peopleNames.Count == 0)
        {
            return ([], text ?? "");
        }

        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var byName = peopleNames
            .Select(person => (Person: person, Words: person.Name!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
            .OrderByDescending(entry => entry.Words.Length)
            .ToList();
        var found = new List<PersonSummary>();
        var rest = new List<string>();
        for (var at = 0; at < words.Length;)
        {
            var match = byName.FirstOrDefault(entry => at + entry.Words.Length <= words.Length
                && entry.Words.Select((word, i) => string.Equals(word, words[at + i], StringComparison.CurrentCultureIgnoreCase)).All(same => same));
            if (match.Person is not null)
            {
                if (!found.Any(person => person.PersonId == match.Person.PersonId))
                {
                    found.Add(match.Person);
                }

                at += match.Words.Length;
            }
            else
            {
                rest.Add(words[at]);
                at++;
            }
        }

        return (found, string.Join(' ', rest));
    }

    /// <summary>The search's text without the names (what the catalog's own search looks for).</summary>
    private string? SearchTextForCatalog => PeopleFilterApplies ? ParseSearch(SearchText).Remainder : SearchText;

    private string? CurrentPeopleKey()
    {
        var people = ActivePeople;
        return people.Count == 0 ? null : string.Join(",", people.Select(person => person.PersonId).Order(StringComparer.Ordinal)) + "|" + peopleMatch;
    }

    /// <summary>The photos of the people chosen were read for exactly these people (the grid uses them).</summary>
    private bool PeopleFilterApplies => peopleFilterIds is not null && peopleFilterKey is not null && peopleFilterKey == CurrentPeopleKey();

    private IReadOnlyList<string>? PeopleFilterIdsForCatalog => PeopleFilterApplies ? peopleFilterIds : null;

    /// <summary>Before the grid is read: the photos with the people chosen (all together and any), when they changed.</summary>
    private async Task UpdatePeopleFilterAsync()
    {
        var key = CurrentPeopleKey();
        if (key == peopleFilterKey)
        {
            return;
        }

        if (key is null || currentPaths is not { } paths)
        {
            peopleFilterKey = null;
            peopleFilterIds = null;
            RaisePeopleSearch();
            return;
        }

        var ids = ActivePeople.Select(person => person.PersonId).ToList();
        var all = await coordinator.GetPhotosWithPeopleAsync(paths, ids, PeopleMatch.All).ConfigureAwait(true);
        var any = ids.Count > 1 ? await coordinator.GetPhotosWithPeopleAsync(paths, ids, PeopleMatch.Any).ConfigureAwait(true) : all;
        peopleAllCount = all.Count;
        peopleAnyCount = any.Count;
        peopleFilterIds = peopleMatch == PeopleMatch.All ? all : any;
        peopleFilterKey = key;
        RaisePeopleSearch();
    }

    /// <summary>The word being typed: the named people whose name (or a word of it) begins so.</summary>
    private void UpdateSearchSuggestions()
    {
        SearchSuggestions.Clear();
        var text = SearchText ?? "";
        if (peopleNames.Count > 0 && text.Length > 0 && !char.IsWhiteSpace(text[^1]))
        {
            var last = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
            var already = ParseSearch(text).People.Select(person => person.PersonId).ToHashSet(StringComparer.Ordinal);
            if (last.Length > 0)
            {
                foreach (var person in peopleNames
                             .Where(person => !already.Contains(person.PersonId)
                                 && person.Name!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Any(word => word.StartsWith(last, StringComparison.CurrentCultureIgnoreCase)))
                             .OrderByDescending(person => person.PhotoCount)
                             .Take(6))
                {
                    SearchSuggestions.Add(new PeopleChoiceViewModel(person, () => { }));
                }
            }
        }

        OnPropertyChanged(nameof(HasSearchSuggestions));
        (acceptSuggestionCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    /// <summary>Tab or a click: the word being typed becomes the person's name, and the grid shows their photos.</summary>
    public void AcceptSuggestion(PeopleChoiceViewModel choice)
    {
        var text = SearchText ?? "";
        var cut = text.TrimEnd().LastIndexOfAny([' ', '\t']);
        SearchText = (cut < 0 ? "" : text[..(cut + 1)]) + choice.Person.Name + " ";
        SearchSuggestions.Clear();
        OnPropertyChanged(nameof(HasSearchSuggestions));
        OnCatalogFilterPropertyChanged(applyDelayMs: 0);
    }

    private void OnPeopleFilterChanged()
    {
        OnPropertyChanged(nameof(PeopleFilterChipText));
        OnPropertyChanged(nameof(HasPeopleFilterChosen));
        OnCatalogFilterPropertyChanged(applyDelayMs: 0);
    }

    /// <summary>The search box changed (each key): the names suggested follow.</summary>
    private void OnSearchTextChangedForPeople() => UpdateSearchSuggestions();

    private void RaisePeopleSearch()
    {
        foreach (var name in new[]
                 {
                     nameof(IsPeopleSearchActive), nameof(HasPeopleMatchChoice), nameof(IsPeopleMatchAll), nameof(IsPeopleMatchAny),
                     nameof(PeopleMatchAllText), nameof(PeopleMatchAnyText), nameof(PeopleSearchTitle), nameof(PeopleFilterChipText), nameof(HasPeopleFilterChosen)
                 })
        {
            OnPropertyChanged(name);
        }
    }
}
