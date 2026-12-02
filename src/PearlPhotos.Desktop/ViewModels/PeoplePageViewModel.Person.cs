using System.Collections.ObjectModel;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop.People;

namespace PearlPhotos.Desktop;

/// <summary>
/// T206 (mock T194 §4): a person's page. Their photos by month (the newest <see cref="PeoplePageViewModel.PersonPhotoLimit"/>;
/// "Open all N" is Pearl's grid), name and birthday (the pencil), cover (one of their faces), favorite, "Merge with…",
/// "Most often with…" (a click: the photos they share), hide; on a photo: open, make it the cover, "This is not Anna".
/// </summary>
public sealed partial class PeoplePageViewModel
{
    private PersonSummary? person;
    private IReadOnlyList<string> personPhotoIds = [];
    private List<LibraryAssetTileViewModel> personTiles = [];
    private int personVersion;
    private FaceThumb personFace = new(null, null);

    public ObservableCollection<PersonPhotoRow> PersonRows { get; }

    public ObservableCollection<CompanionViewModel> Companions { get; }

    /// <summary>Faces of the person to choose the cover from (on their newest photos).</summary>
    public ObservableCollection<PersonCoverChoice> CoverFaces { get; }

    public ICommand BackToListCommand { get; private set; } = null!;

    public ICommand RenamePersonCommand { get; private set; } = null!;

    public ICommand TogglePersonFavoriteCommand { get; private set; } = null!;

    public ICommand MergePersonCommand { get; private set; } = null!;

    public ICommand HidePersonCommand { get; private set; } = null!;

    public ICommand OpenAllPersonPhotosCommand { get; private set; } = null!;

    public ICommand OpenPersonPhotoCommand { get; private set; } = null!;

    public ICommand MakeCoverCommand { get; private set; } = null!;

    public ICommand NotThemCommand { get; private set; } = null!;

    public ICommand ChooseCoverCommand { get; private set; } = null!;

    public ICommand OpenTogetherCommand { get; private set; } = null!;

    public PersonSummary? Person => person;

    public string PersonName => person?.Name ?? Strings.People_NoName;

    public bool PersonHasName => person?.Name is { Length: > 0 };

    public FaceThumb PersonFace => personFace;

    public bool PersonIsFavorite => person?.IsFavorite == true;

    public string PersonFavoriteText => PersonIsFavorite ? Strings.People_InFavorites : Strings.People_AddToFavorites;

    /// <summary>"1,240 photos · 2021–2026 · 5 years old".</summary>
    public string PersonSubtitle
    {
        get
        {
            if (person is not { } p)
            {
                return "";
            }

            var parts = new List<string> { PearlText.Plural(Strings.People_PhotoCount, p.PhotoCount) };
            if (p.FirstPhoto is { } first && p.LastPhoto is { } last)
            {
                var (from, to) = (first.ToLocalTime().Year, last.ToLocalTime().Year);
                parts.Add(from == to ? from.ToString(System.Globalization.CultureInfo.InvariantCulture) : $"{from}–{to}");
            }

            if (p.BirthDate is { } birth && AgeOn(birth, DateOnly.FromDateTime(DateTime.Today)) is var age and >= 0)
            {
                parts.Add(PearlText.Plural(Strings.People_Age, age));
            }

            return string.Join(" · ", parts);
        }
    }

    public string BirthDateText => person?.BirthDate is { } birth ? PearlText.Date(birth.ToDateTime(TimeOnly.MinValue), "d MMMM yyyy") : Strings.People_NoBirthDate;

    public bool HasMorePersonPhotos => person is { } p && p.PhotoCount > personTiles.Count;

    public string OpenAllPersonText => PearlText.Format(Strings.People_OpenAll, person?.PhotoCount ?? 0);

    public string NotThemText => PearlText.Format(Strings.People_NotThem, PersonName);

    public bool HasCompanions => Companions.Count > 0;

    /// <summary>The age on a day: full years since the birthday.</summary>
    public static int AgeOn(DateOnly birth, DateOnly day)
    {
        var age = day.Year - birth.Year;
        if (day < birth.AddYears(age))
        {
            age--;
        }

        return age;
    }

    private void InitializePerson()
    {
        BackToListCommand = new RelayCommand(() => _ = ShowListAsync());
        RenamePersonCommand = new RelayCommand(() =>
        {
            if (person is { } p)
            {
                NameRequested?.Invoke(this, new PeopleNameRequest(p.PersonId, p.Name, p.BirthDate, AskBirthDate: true));
            }
        });
        TogglePersonFavoriteCommand = new RelayCommand(() => { if (person is { } p) { _ = SetFavoriteAsync(p.PersonId, !p.IsFavorite); } });
        MergePersonCommand = new RelayCommand(AskMerge);
        HidePersonCommand = new RelayCommand(() => { if (person is { } p) { _ = SetHiddenAsync(p.PersonId, true); } });
        OpenAllPersonPhotosCommand = new RelayCommand(() =>
        {
            if (person is { } p && personPhotoIds.Count > 0)
            {
                host.OpenPeoplePhotos(PersonName, personPhotoIds);
            }
        });
        OpenPersonPhotoCommand = new RelayCommand(parameter =>
        {
            if (parameter is LibraryAssetTileViewModel tile)
            {
                _ = host.OpenPeoplePhotoAsync(tile.AssetId, personPhotoIds);
            }
        });
        MakeCoverCommand = new RelayCommand(parameter => { if (parameter is LibraryAssetTileViewModel tile) { Run(() => MakeCoverFromPhotoAsync(tile.AssetId)); } });
        NotThemCommand = new RelayCommand(parameter => { if (parameter is LibraryAssetTileViewModel tile) { Run(() => NotThemAsync(tile.AssetId)); } });
        ChooseCoverCommand = new RelayCommand(parameter => { if (parameter is PersonCoverChoice choice) { Run(() => SetCoverAsync(choice.FaceId)); } });
        OpenTogetherCommand = new RelayCommand(parameter => { if (parameter is CompanionViewModel companion) { Run(() => OpenTogetherAsync(companion)); } });
    }

    /// <summary>A person's page: their card's data, photos by month, faces for the cover, who they are most often with.</summary>
    public async Task OpenPersonAsync(string personId)
    {
        var found = PeopleForChoice().Concat(list?.Hidden ?? []).FirstOrDefault(p => p.PersonId == personId);
        if (found is null)
        {
            await RefreshAsync().ConfigureAwait(true);
            found = PeopleForChoice().Concat(list?.Hidden ?? []).FirstOrDefault(p => p.PersonId == personId);
        }

        if (found is null)
        {
            return;
        }

        person = found;
        personFace = FaceThumb.Of(found.Cover, 240);
        Mode = PeoplePageMode.Person;
        listTimer.Stop();
        RaisePerson();
        await LoadPersonAsync().ConfigureAwait(true);
    }

    private async Task ReloadPersonAsync()
    {
        if (person is not { } p)
        {
            return;
        }

        var fresh = PeopleForChoice().Concat(list?.Hidden ?? []).FirstOrDefault(other => other.PersonId == p.PersonId);
        if (fresh is null)
        {
            // Merged into someone else, or gone with a rebuild.
            await ShowListAsync().ConfigureAwait(true);
            return;
        }

        person = fresh;
        personFace = FaceThumb.Of(fresh.Cover, 240);
        RaisePerson();
        await LoadPersonAsync().ConfigureAwait(true);
    }

    private async Task LoadPersonAsync()
    {
        if (person is not { } p || paths() is not { } library)
        {
            return;
        }

        var mine = ++personVersion;
        var ids = await coordinator.GetPersonPhotosAsync(library, p.PersonId).ConfigureAwait(true);
        var first = ids.Take(PersonPhotoLimit).ToList();
        var groups = first.Count == 0 ? [] : await coordinator.GetTimelineAsync(library, new LibraryCatalogQuery(Limit: first.Count, AssetIds: first, Grouping: LibraryTimelineGrouping.None), CancellationToken.None).ConfigureAwait(true);
        var companions = await coordinator.GetPersonCompanionsAsync(library, p.PersonId).ConfigureAwait(true);
        if (mine != personVersion)
        {
            return;
        }

        personPhotoIds = ids;
        var assets = groups.SelectMany(group => group.Items).ToDictionary(asset => asset.AssetId, StringComparer.Ordinal);
        personTiles = first.Where(assets.ContainsKey).Select(id => new LibraryAssetTileViewModel(assets[id], library)).ToList();
        BuildPersonRows();
        Companions.Clear();
        foreach (var companion in companions)
        {
            Companions.Add(new CompanionViewModel(companion));
        }

        OnPropertyChanged(nameof(HasCompanions));
        OnPropertyChanged(nameof(HasMorePersonPhotos));
        OnPropertyChanged(nameof(OpenAllPersonText));
        await LoadCoverChoicesAsync(library, p.PersonId, first.Take(16).ToList(), mine).ConfigureAwait(true);
    }

    /// <summary>The cover's choice: their faces on their newest photos (up to 8).</summary>
    private async Task LoadCoverChoicesAsync(LibraryPaths library, string personId, IReadOnlyList<string> photos, int mine)
    {
        var faces = new List<PhotoFace>();
        foreach (var photo in photos)
        {
            var onPhoto = await coordinator.GetPhotoFacesAsync(library, photo).ConfigureAwait(true);
            faces.AddRange(onPhoto.Where(face => face.PersonId == personId && !face.IsSmall));
            if (faces.Count >= 8)
            {
                break;
            }
        }

        if (mine != personVersion)
        {
            return;
        }

        CoverFaces.Clear();
        foreach (var face in faces.Take(8))
        {
            CoverFaces.Add(new PersonCoverChoice(face.FaceId, FaceThumb.Of(face, 96), face.FaceId == person?.Cover?.FaceId));
        }
    }

    private void BuildPersonRows()
    {
        PersonRows.Clear();
        foreach (var month in personTiles.GroupBy(tile => (tile.DisplayDateUtc.ToLocalTime().Year, tile.DisplayDateUtc.ToLocalTime().Month)))
        {
            var tiles = month.ToList();
            var date = tiles[0].DisplayDateUtc.ToLocalTime().DateTime;
            var title = PearlText.Date(date, "MMMM yyyy");
            PersonRows.Add(new PersonMonthRow(title.Length > 0 ? char.ToUpper(title[0], PearlFormat.Culture) + title[1..] : title, PearlFormat.Number(tiles.Count)));
            for (var start = 0; start < tiles.Count; start += tileColumns)
            {
                PersonRows.Add(new PersonTileRow(tiles.Skip(start).Take(tileColumns).ToList()));
            }
        }
    }

    private void ClosePerson()
    {
        personVersion++;
        person = null;
        personPhotoIds = [];
        personTiles = [];
        PersonRows.Clear();
        Companions.Clear();
        CoverFaces.Clear();
    }

    private void AskMerge()
    {
        if (person is not { } p)
        {
            return;
        }

        var others = PeopleForChoice().Where(other => other.PersonId != p.PersonId).ToList();
        PickRequested?.Invoke(this, new PeoplePickRequest(
            PearlText.Format(Strings.People_MergeTitle, PersonName),
            others,
            AllowNew: false,
            async (chosen, _) =>
            {
                if (chosen is not null && paths() is { } library)
                {
                    // The other's photos join this card: its name, cover and favorite stay as this one's.
                    await RunAsync(() => coordinator.MergePeopleAsync(library, chosen, p.PersonId)).ConfigureAwait(true);
                    Notice = Strings.People_Merged;
                    await AfterChangeAsync(p.PersonId).ConfigureAwait(true);
                }
            }));
    }

    private async Task<PhotoFace?> FaceOnPhotoAsync(string assetId)
    {
        if (person is not { } p || paths() is not { } library)
        {
            return null;
        }

        var faces = await coordinator.GetPhotoFacesAsync(library, assetId).ConfigureAwait(true);
        return faces.FirstOrDefault(face => face.PersonId == p.PersonId) ?? throw new KeyNotFoundException();
    }

    private async Task MakeCoverFromPhotoAsync(string assetId)
    {
        if (await FaceOnPhotoAsync(assetId).ConfigureAwait(true) is { } face)
        {
            await SetCoverAsync(face.FaceId).ConfigureAwait(true);
        }
    }

    private async Task SetCoverAsync(string faceId)
    {
        if (person is not { } p || paths() is not { } library)
        {
            return;
        }

        await coordinator.SetPersonCoverAsync(library, p.PersonId, faceId).ConfigureAwait(true);
        await AfterChangeAsync(p.PersonId).ConfigureAwait(true);
    }

    /// <summary>"This is not Anna": a lasting "no" about the face; the photo leaves her page.</summary>
    private async Task NotThemAsync(string assetId)
    {
        if (person is not { } p || paths() is not { } library || await FaceOnPhotoAsync(assetId).ConfigureAwait(true) is not { } face)
        {
            return;
        }

        await coordinator.AnswerFaceAsync(library, face.FaceId, p.PersonId, FaceAnswerKind.No).ConfigureAwait(true);
        personTiles.RemoveAll(tile => tile.AssetId == assetId);
        personPhotoIds = personPhotoIds.Where(id => id != assetId).ToList();
        BuildPersonRows();
        Notice = PearlText.Format(Strings.People_NotThemDone, PersonName);
        await RefreshAsync().ConfigureAwait(true);
        if (PeopleForChoice().FirstOrDefault(other => other.PersonId == p.PersonId) is { } fresh)
        {
            person = fresh;
            RaisePerson();
        }

        host.PeopleChanged();
    }

    /// <summary>"Most often with Mom": the photos where both are.</summary>
    private async Task OpenTogetherAsync(CompanionViewModel companion)
    {
        if (person is not { } p || paths() is not { } library)
        {
            return;
        }

        var ids = await coordinator.GetPhotosWithPeopleAsync(library, [p.PersonId, companion.Companion.PersonId], PeopleMatch.All).ConfigureAwait(true);
        host.OpenPeoplePhotos(PearlText.Format(Strings.People_TogetherTitle, PersonName, companion.DisplayName), ids);
    }

    private void RaisePerson()
    {
        foreach (var name in new[]
                 {
                     nameof(Person), nameof(PersonName), nameof(PersonHasName), nameof(PersonFace), nameof(PersonIsFavorite), nameof(PersonFavoriteText),
                     nameof(PersonSubtitle), nameof(BirthDateText), nameof(HasMorePersonPhotos), nameof(OpenAllPersonText), nameof(NotThemText), nameof(HasCompanions)
                 })
        {
            OnPropertyChanged(name);
        }
    }
}

/// <summary>One of the person's faces to make the cover.</summary>
public sealed record PersonCoverChoice(string FaceId, FaceThumb Face, bool IsCover);
