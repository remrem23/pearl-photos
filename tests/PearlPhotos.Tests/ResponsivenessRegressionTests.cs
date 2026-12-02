using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// Stale work never wins: rapid clicks leave the details of the last clicked photo, fast next/previous in the viewer
/// ends on the last requested photo, and switching between Home and All Photos keeps the loaded grid.
/// </summary>
public sealed class ResponsivenessRegressionTests
{
    [Fact]
    public async Task Rapid_clicks_leave_the_details_of_the_last_clicked_photo()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            await new SyntheticLibraryBuilder().CreateAsync(root, assetCount: 40);
            var viewModel = new LibraryShellViewModel();
            await viewModel.OpenLibraryAsync(root);
            var tiles = viewModel.TimelineGroups.SelectMany(group => group.Items).Take(10).ToList();

            var clicks = tiles.Select(tile => viewModel.HandleAssetClickAsync(tile, controlPressed: false, shiftPressed: false)).ToList();
            await Task.WhenAll(clicks);

            Assert.Same(tiles[^1], viewModel.SelectedAsset);
            Assert.Equal(tiles[^1].OriginalFilename, viewModel.AssetDetails.Title);
            Assert.False(viewModel.IsBusy);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Fast_viewer_navigation_ends_on_the_last_requested_photo()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            await new SyntheticLibraryBuilder().CreateAsync(root, assetCount: 30);
            var paths = LibraryPaths.FromRoot(root);
            var ids = (await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(Limit: 30))).Select(asset => asset.AssetId).ToList();
            var viewer = new ViewerViewModel(new DesktopLibraryCoordinator(), paths, new LibraryCatalogQuery());

            var loads = ids.Take(8).Select(id => viewer.LoadAsync(id)).ToList();
            await Task.WhenAll(loads);

            Assert.Equal(ids[7], viewer.Asset?.AssetId);
            Assert.Equal(8, viewer.Navigation?.CurrentIndex);
            Assert.Equal(ids[8], viewer.Navigation?.NextAssetId);
            Assert.Equal(ids[6], viewer.Navigation?.PreviousAssetId);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task Home_and_All_Photos_share_the_loaded_grid_without_reloading()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            await new SyntheticLibraryBuilder().CreateAsync(root, assetCount: 50);
            var viewModel = new LibraryShellViewModel();
            await viewModel.OpenLibraryAsync(root);
            viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
            await WaitUntilAsync(() => !viewModel.IsBusy);
            var groups = viewModel.TimelineGroups.ToList();

            viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
            viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
            viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);

            Assert.False(viewModel.IsBusy);
            Assert.Equal(groups, viewModel.TimelineGroups.ToList());

            // A different view (Favorites) still loads its own catalog.
            viewModel.NavigateToPage(LibraryShellViewModel.FavoritesNavigation);
            await WaitUntilAsync(() => !viewModel.IsBusy && !ReferenceEquals(groups.FirstOrDefault(), viewModel.TimelineGroups.FirstOrDefault()));
            Assert.True(viewModel.FavoriteOnly);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        Assert.True(condition());
    }
}
