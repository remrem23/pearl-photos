using System.IO;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop.QuickView;

namespace PearlPhotos.Desktop;

/// <summary>
/// "Open in Pearl" from the quick viewer (T57a): the photo is found in the library and selected in All Photos, or,
/// when it is not in the library, Pearl offers to add its folder (indexed where it is; nothing is copied).
/// </summary>
public sealed partial class LibraryShellViewModel
{
    /// <summary>The last "Open in Pearl" handled (tests wait on it).</summary>
    public Task FileReveal { get; private set; } = Task.CompletedTask;

    /// <summary>Shows <paramref name="filePath"/> in the library: called with a path handed over by the quick viewer.</summary>
    public Task RevealFileAsync(string filePath)
    {
        FileReveal = RevealFileCoreAsync(filePath, offerFolder: true);
        return FileReveal;
    }

    private async Task RevealFileCoreAsync(string filePath, bool offerFolder)
    {
        var name = Path.GetFileName(filePath);
        if (currentPaths is not { } paths)
        {
            StatusMessage = PearlText.Format(Strings.QuickView_RevealNoLibrary, name);
            return;
        }

        var match = await LibraryFileLookup.FindAsync(paths.Root, filePath).ConfigureAwait(true);
        switch (match.State)
        {
            case LibraryFileState.InLibrary when match.AssetId is { } assetId:
                try
                {
                    await SelectRevealedAssetAsync(paths, assetId, name).ConfigureAwait(true);
                }
                catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException)
                {
                    // The catalog became busy between the look-up and the grid (a restore, a migration): said, not thrown.
                    StatusMessage = PearlText.Format(Strings.QuickView_RevealLookupFailed, name);
                }

                break;
            case LibraryFileState.FolderInLibrary:
                StatusMessage = PearlText.Format(Strings.QuickView_RevealFolderOnly, name);
                break;
            case LibraryFileState.NotInLibrary when offerFolder && match.Folder is { } folder:
                await OfferFolderAsync(filePath, folder).ConfigureAwait(true);
                break;
            case LibraryFileState.NotInLibrary:
                StatusMessage = PearlText.Format(Strings.QuickView_RevealNotInLibrary, name);
                break;
            default:
                StatusMessage = PearlText.Format(Strings.QuickView_RevealLookupFailed, name);
                break;
        }
    }

    private async Task SelectRevealedAssetAsync(PearlPhotos.Core.LibraryPaths paths, string assetId, string name)
    {
        // All Photos without filters: the photo is there whatever the grid showed before.
        if (!IsLibraryPage || SelectedAlbum is not null || IsAlbumSurfaceActive)
        {
            NavigateToPage(AllPhotosNavigation);
        }

        await ClearFiltersAsync().ConfigureAwait(true);
        var navigation = await coordinator.GetViewerNavigationContextAsync(paths, BuildCurrentCatalogQuery(0), assetId).ConfigureAwait(true);
        if (navigation.CurrentIndex <= 0)
        {
            StatusMessage = PearlText.Format(Strings.QuickView_RevealHidden, name);
            return;
        }

        await FocusAssetAfterViewerAsync(assetId, navigation.CurrentIndex - 1).ConfigureAwait(true);
        StatusMessage = PearlText.Format(Strings.QuickView_RevealSelected, name);
    }

    private async Task OfferFolderAsync(string filePath, string folder)
    {
        var shown = ShortenPathMiddle(folder, 72);
        if (!confirmationService.Confirm(
                Strings.QuickView_AddFolderTitle,
                Strings.QuickView_AddFolderMessage,
                Strings.QuickView_AddFolderButton,
                ConfirmationKind.Normal,
                PearlIconKind.FolderImport,
                [new ConfirmationLine(PearlIconKind.Folder, shown, folder)]))
        {
            StatusMessage = PearlText.Format(Strings.QuickView_RevealFolderNotAdded, Path.GetFileName(filePath));
            return;
        }

        await IndexFolderInPlaceCoreAsync(folder).ConfigureAwait(true);
        // The photo is in the library now: selected, as asked.
        await RevealFileCoreAsync(filePath, offerFolder: false).ConfigureAwait(true);
    }
}
