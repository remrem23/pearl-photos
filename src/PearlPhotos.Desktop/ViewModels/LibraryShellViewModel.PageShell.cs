using System.Windows.Input;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// What the shared page parts show on the library pages: the page header of All Photos, Recently Added and Favorites,
/// and the empty state of their grid (an empty library, no favorites yet, nothing recent, a search without results).
/// </summary>
public sealed partial class LibraryShellViewModel
{
    public PearlIconKind LibraryGridIcon => ActiveNavigation switch
    {
        RecentlyAddedNavigation => PearlIconKind.Recent,
        FavoritesNavigation => PearlIconKind.Heart,
        _ => PearlIconKind.Photos
    };

    /// <summary>What the page shows: narrowed to an import, it says which (the banner says how to see all again).</summary>
    public string LibraryGridSubtitle => SelectedImportSessionFilter.ImportSessionId is not null && ActiveNavigation != HomeNavigation
        ? PearlText.Format(Strings.Library_GridSubtitleFromImport, ImportFilterDescription)
        : ActiveNavigation switch
    {
        RecentlyAddedNavigation => Strings.Library_GridSubtitleRecent,
        FavoritesNavigation => Strings.Library_GridSubtitleFavorites,
        _ => Strings.Library_GridSubtitleAll
    };

    /// <summary>
    /// The grid of All Photos, Recently Added or Favorites has nothing to show; or an open album's, narrowed by its
    /// Filters to nothing (T186: "No match", with Clear; an album with no photos at all has its own empty state).
    /// </summary>
    public bool IsCatalogEmptyStateVisible => HasLibrary && IsCatalogViewVisible && (!IsAlbumSurfaceActive || HasActiveFilterChoices) && TimelineGroups.Count == 0;

    /// <summary>
    /// D41 (T138): the library has nothing yet (Home or All photos, nothing narrows the grid): "Nothing here yet" with both
    /// ways in, Import from iPhone and Add a folder, instead of the usual empty grid.
    /// </summary>
    public bool IsEmptyLibraryWelcomeVisible => IsCatalogEmptyStateVisible && !IsCatalogNarrowedByUser
        && ActiveNavigation is HomeNavigation or AllPhotosNavigation;

    /// <summary>
    /// T144: while the empty library's two big buttons are on the page, the import buttons at the top of the window and
    /// in Home's hero are not: one way in, said once. The first photo brings them back. Report a problem stays.
    /// </summary>
    public bool IsTopImportVisible => !IsEmptyLibraryWelcomeVisible;

    /// <summary>The usual empty grid's note (Favorites, Recently added, a search or filter with no match).</summary>
    public bool IsCatalogEmptyNoteVisible => IsCatalogEmptyStateVisible && !IsEmptyLibraryWelcomeVisible;

    /// <summary>
    /// A search or a filter the user chose narrows the grid (the heart filter that is the Favorites page itself, and the
    /// sort order, do not count).
    /// </summary>
    public bool IsCatalogNarrowedByUser
        => !string.IsNullOrWhiteSpace(SearchText)
           || SelectedMediaFilter != MediaFilterOption.Defaults[0]
           || SelectedDateFilter != DateFilterOption.Defaults[0]
           || SelectedImportSessionFilter.ImportSessionId is not null
           || !string.IsNullOrWhiteSpace(CameraFilterText)
           || HasGpsOnly
           || (FavoriteOnly && ActiveNavigation != FavoritesNavigation);

    public PearlIconKind CatalogEmptyIcon => IsCatalogNarrowedByUser ? PearlIconKind.Search : LibraryGridIcon;

    /// <summary>A library just made with Create new library and still empty: its first step is adding a folder.</summary>
    public bool IsNewLibraryEmptyState => isNewEmptyLibrary && !IsCatalogNarrowedByUser
        && ActiveNavigation is HomeNavigation or AllPhotosNavigation;

    public string CatalogEmptyTitle => IsNewLibraryEmptyState ? Strings.Library_EmptyNewLibraryTitle
        : IsCatalogNarrowedByUser
        ? Strings.Library_EmptyNoMatchTitle
        : ActiveNavigation switch
        {
            FavoritesNavigation => Strings.Library_EmptyNoFavoritesTitle,
            RecentlyAddedNavigation => Strings.Library_EmptyNothingImportedTitle,
            _ => Strings.Library_EmptyNoPhotosTitle
        };

    public string CatalogEmptyText => IsNewLibraryEmptyState ? Strings.Library_EmptyNewLibraryText
        : IsCatalogNarrowedByUser
        ? string.IsNullOrWhiteSpace(SearchText)
            ? Strings.Library_EmptyTryOtherFilters
            : PearlText.Format(Strings.Library_EmptyNothingMatches, SearchText.Trim())
        : ActiveNavigation switch
        {
            FavoritesNavigation => Strings.Library_EmptyFavoritesText,
            RecentlyAddedNavigation => Strings.Library_EmptyRecentText,
            _ => Strings.Library_EmptyNoPhotosText
        };

    public string? CatalogEmptyActionText => IsNewLibraryEmptyState ? Strings.Library_EmptyAddFolder
        : IsCatalogNarrowedByUser
        ? Strings.Library_EmptyClearFilters
        : ActiveNavigation == FavoritesNavigation ? null : Strings.Library_EmptyImportFromFolder;

    /// <summary>Clear filters, or go to Folder Import (the button's parameter is the Folder Import page).</summary>
    public ICommand CatalogEmptyActionCommand => IsNewLibraryEmptyState ? AddLibraryFolderCommand
        : IsCatalogNarrowedByUser ? ClearFiltersCommand : NavigateCommand;

    /// <summary>
    /// The details panel beside the grid: folded away while the grid has nothing to show, so an empty page is not half
    /// an empty "Choose a memory" panel (T54, G17).
    /// </summary>
    public bool IsDetailsPanelShown => !IsCatalogEmptyStateVisible;

    private void RaiseCatalogEmptyState()
    {
        OnPropertyChanged(nameof(IsCatalogEmptyStateVisible));
        OnPropertyChanged(nameof(IsEmptyLibraryWelcomeVisible));
        OnPropertyChanged(nameof(IsTopImportVisible));
        OnPropertyChanged(nameof(IsCatalogEmptyNoteVisible));
        OnPropertyChanged(nameof(IsDetailsPanelShown));
        OnPropertyChanged(nameof(IsCatalogNarrowedByUser));
        OnPropertyChanged(nameof(CatalogEmptyIcon));
        OnPropertyChanged(nameof(IsNewLibraryEmptyState));
        OnPropertyChanged(nameof(CatalogEmptyTitle));
        OnPropertyChanged(nameof(CatalogEmptyText));
        OnPropertyChanged(nameof(CatalogEmptyActionText));
        OnPropertyChanged(nameof(CatalogEmptyActionCommand));
    }

    private void RaiseLibraryGridHeader()
    {
        OnPropertyChanged(nameof(LibraryGridIcon));
        OnPropertyChanged(nameof(LibraryGridSubtitle));
        RaiseCatalogEmptyState();
    }
}
