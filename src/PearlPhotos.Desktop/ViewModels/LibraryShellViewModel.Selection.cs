using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

/// <summary>
/// The selection is a set of photo ids, not of loaded tiles (T91): Select all (Ctrl+A) takes every photo of the grid's
/// query from the catalog, also the ones whose page is not loaded, and every action on the selection (Trash, favorite,
/// export, album) works on all of them. Tiles loaded later show as selected by themselves.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    /// <summary>Changes with every change of the selection: a Select all that comes back after one is not applied.</summary>
    private int selectionGeneration;

    /// <summary>
    /// While choosing photos for an album, the photo right-clicked outside the chosen ones (T104): its menu works on it
    /// alone, and the chosen photos stay chosen. Until the menu closes.
    /// </summary>
    private string? contextAssetOutsideSelection;

    /// <summary>The photo menu closed: what an action works on is the selection again.</summary>
    internal void EndContextMenu() => contextAssetOutsideSelection = null;

    /// <summary>
    /// Selects every photo of the grid: the loaded ones at once, then all the others of the same query from the catalog.
    /// </summary>
    public async Task SelectAllAsync()
    {
        SelectAllVisibleAssets();
        if (currentPaths is not { } paths
            || loadedCatalogQuery is not { } query
            || catalogPageOffset == 0 && !CanLoadMoreAssets)
        {
            return;
        }

        var generation = selectionGeneration;
        var ids = await coordinator.ListCatalogAssetIdsAsync(paths, query, CancellationToken.None).ConfigureAwait(true);
        if (generation != selectionGeneration || !ReferenceEquals(paths, currentPaths) || loadedCatalogQuery != query)
        {
            // The person changed the selection, the filters or the library meanwhile.
            return;
        }

        multiSelectedAssetIds.UnionWith(ids);
        UpdateSelectionCount();
    }

    /// <summary>
    /// What an action on the selection works on: every selected photo, loaded or not; without a selection, the photo
    /// that was clicked or right-clicked last.
    /// </summary>
    private IReadOnlyList<string> GetActionAssetIds()
    {
        if (contextAssetOutsideSelection is { } contextId)
        {
            return [contextId];
        }

        if (multiSelectedAssetIds.Count > 0)
        {
            return multiSelectedAssetIds.ToArray();
        }

        return SelectedAsset is null ? [] : [SelectedAsset.AssetId];
    }

    /// <summary>The selected photos' catalog rows: the loaded tile's where there is one, else read from the catalog.</summary>
    private async IAsyncEnumerable<LibraryAssetView> ReadActionAssetsAsync(LibraryPaths paths, IReadOnlyList<string> ids)
    {
        foreach (var id in ids)
        {
            if (FindLoadedTile(id) is { } tile)
            {
                yield return tile.Asset;
            }
            else if (SelectedAsset is { } selected && selected.AssetId == id)
            {
                yield return selected.Asset;
            }
            else if (await coordinator.GetAssetViewAsync(paths, id).ConfigureAwait(true) is { } view)
            {
                yield return view;
            }
        }
    }
}
