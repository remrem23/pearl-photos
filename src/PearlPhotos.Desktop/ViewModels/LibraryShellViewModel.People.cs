using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// T206 (D60, mock T194): "People", a page of the menu (<see cref="PeoplePageViewModel"/>, <see cref="Views.PeopleView"/>)
/// on T205's engine. Its "Open all N" and "Together with…" open Pearl's usual grid with exactly those photos ("Back to
/// People" returns); a photo opens the usual viewer walking the person's photos.
/// </summary>
public sealed partial class LibraryShellViewModel : IPeopleHost
{
    public const string PeoplePage = "People";

    private PeoplePageViewModel? people;

    public bool IsPeoplePage => CurrentPage == PeoplePage;

    /// <summary>The menu's "People" is lit on its page and on the grid opened from it.</summary>
    public bool IsPeopleNavigation => ActiveNavigation == PeoplePage || (ActiveNavigation == PlacesPhotosNavigation && chosenPhotosFromPeople);

    public PeoplePageViewModel People => people ??= new PeoplePageViewModel(coordinator, () => currentPaths, this);

    /// <summary>The People page's own load (tests wait for it).</summary>
    public Task PeoplePageLoad { get; private set; } = Task.CompletedTask;

    /// <summary>The "new" tag beside People in the menu until it is first opened (as Places, T201).</summary>
    public bool IsPeopleNew => !appSettings.PeopleOpened;

    private void OnPeoplePageShown() => PeoplePageLoad = RunQuietlyAsync(OpenPeoplePageAsync, Strings.People_LoadFailed);

    private async Task OpenPeoplePageAsync()
    {
        if (!appSettings.PeopleOpened)
        {
            await SaveUpdateSettingsAsync(settings => settings with { PeopleOpened = true }).ConfigureAwait(true);
            OnPropertyChanged(nameof(IsPeopleNew));
        }

        await People.OpenAsync().ConfigureAwait(true);
    }

    private void OnPeoplePageLeft()
    {
        if (CurrentPage != PeoplePage)
        {
            people?.Leave();
        }
    }

    /// <summary>Another library: People reads everything anew.</summary>
    private void ResetPeople()
    {
        people?.Reset();
        peopleNames = [];
        People.FaceImagesForget();
    }

    async Task IPeopleHost.OpenPeoplePhotoAsync(string assetId, IReadOnlyList<string> assetIds)
    {
        var paths = RequirePaths();
        var viewer = CreateViewer(paths, new LibraryCatalogQuery(Limit: CatalogPageSize, AssetIds: assetIds));
        await viewer.LoadAsync(assetId).ConfigureAwait(true);
        viewerWindowService.ShowViewer(viewer);
    }

    void IPeopleHost.OpenPeoplePhotos(string title, IReadOnlyList<string> assetIds)
    {
        if (assetIds.Count > 0)
        {
            OpenChosenPhotos(title, assetIds, fromPeople: true);
        }
    }

    void IPeopleHost.LeavePeople() => NavigateToPage(HomeNavigation);

    PeopleReviewView IPeopleHost.PeopleReviewView => appSettings.PeopleReviewView;

    void IPeopleHost.SavePeopleReviewView(PeopleReviewView view)
    {
        if (appSettings.PeopleReviewView == view)
        {
            return;
        }

        appSettings = appSettings with { PeopleReviewView = view };
        ObserveBackgroundFault(SaveUpdateSettingsAsync(settings => settings with { PeopleReviewView = view }));
    }

    void IPeopleHost.PeopleChanged() => ObserveBackgroundFault(RefreshPeopleNamesAsync());
}
