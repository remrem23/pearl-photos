namespace PearlPhotos.Desktop;

/// <summary>
/// T150: a language applied while the window is open (at start the window is made after it; tests and the design capture
/// apply one again). The left menu's counts are written again ("1 500" in Russian) and Library health's checks take
/// their names in it, as the sort words did in T138.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    public void FollowLanguage()
    {
        OnPropertyChanged(nameof(AssetCount));
        // T151: Home's numbers too.
        OnPropertyChanged(nameof(PhotoCount));
        OnPropertyChanged(nameof(VideoCount));
        OnPropertyChanged(nameof(FavoriteCount));
        OnPropertyChanged(nameof(AlbumCount));
        OnPropertyChanged(nameof(TrashCount));
        OnPropertyChanged(nameof(DuplicateGroupCount));
        OnPropertyChanged(nameof(CatalogCopiesStatusText));
        // The check rows are made again from the snapshot they show; a row whose name changed is replaced.
        lock (healthApplyGate)
        {
            SyncRows(LibraryHealthRows, LibraryHealth.Areas.Select(ToRow).ToList());
            SyncRows(LibraryHealthAllCategories, LibraryHealth.Areas.Concat(LibraryHealth.OtherChecks).Select(ToRow).ToList());
        }
    }

    /// <summary>The left menu's counts as the pictures and tests show them (nothing is read or changed in the library).</summary>
    internal void ShowLibraryCountsForCapture(int assets, int favorites, int albums, int trash)
    {
        AssetCount = assets;
        FavoriteCount = favorites;
        AlbumCount = albums;
        TrashCount = trash;
    }
}
