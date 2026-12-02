using System.Windows.Controls;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// Keyboard use of the photo grid: arrows, Page Up/Down, Home/End, Shift and Ctrl selection, Ctrl+Space, Ctrl+A, Enter to
/// open the viewer and back to the same photo, and keys left to text fields.
/// </summary>
[Trait("Category", "Slow")]
public sealed class GridKeyboardTests
{
    [Fact]
    public async Task First_key_lands_on_the_first_photo_and_plain_arrows_select_like_a_click()
    {
        await using var library = await GridLibrary.CreateAsync(60);
        var viewModel = library.ViewModel;
        var order = library.LoadedIds();

        Assert.True(await viewModel.MoveGridFocusAsync(PhotoGridMove.Right));
        Assert.Equal(order[0], viewModel.FocusedAssetId);

        Assert.True(await viewModel.MoveGridFocusAsync(PhotoGridMove.Right));
        Assert.Equal(order[1], viewModel.FocusedAssetId);
        Assert.Equal(order[1], viewModel.SelectedAsset?.AssetId);
        Assert.Equal(0, viewModel.SelectedAssetCount);
        Assert.True(viewModel.FocusedAsset!.IsFocusRingVisible);
        Assert.Single(library.LoadedTiles(), tile => tile.IsFocusRingVisible);

        // Down goes to the row below, as the navigator reads the rows on screen (day headers included).
        var expected = PhotoGridNavigator.Move(viewModel.PhotoGridRows, order[1], PhotoGridMove.Down).Target!.AssetId;
        Assert.True(await viewModel.MoveGridFocusAsync(PhotoGridMove.Down));
        Assert.Equal(expected, viewModel.FocusedAssetId);
    }

    [Fact]
    public async Task Shift_extends_from_the_anchor_Ctrl_moves_only_the_focus_and_Ctrl_Space_toggles()
    {
        await using var library = await GridLibrary.CreateAsync(60);
        var viewModel = library.ViewModel;
        var tiles = library.LoadedTiles();
        await viewModel.HandleAssetClickAsync(tiles[2], controlPressed: false, shiftPressed: false);

        await viewModel.MoveGridFocusAsync(PhotoGridMove.Right, extendSelection: true);
        await viewModel.MoveGridFocusAsync(PhotoGridMove.Right, extendSelection: true);
        Assert.Equal(3, viewModel.SelectedAssetCount);
        Assert.Equal(tiles[4].AssetId, viewModel.FocusedAssetId);
        Assert.All(tiles.Skip(2).Take(3), tile => Assert.True(tile.IsMultiSelected));

        await viewModel.MoveGridFocusAsync(PhotoGridMove.Left, extendSelection: true);
        Assert.Equal(2, viewModel.SelectedAssetCount);                     // the range shrinks back towards the anchor

        await viewModel.MoveGridFocusAsync(PhotoGridMove.Right, keepSelection: true);
        await viewModel.MoveGridFocusAsync(PhotoGridMove.Right, keepSelection: true);
        Assert.Equal(tiles[5].AssetId, viewModel.FocusedAssetId);
        Assert.Equal(2, viewModel.SelectedAssetCount);                     // Ctrl: the selection did not move

        Assert.True(viewModel.ToggleFocusedSelection());
        Assert.Equal(3, viewModel.SelectedAssetCount);
        Assert.True(tiles[5].IsMultiSelected);
        Assert.True(viewModel.ToggleFocusedSelection());
        Assert.False(tiles[5].IsMultiSelected);

        Assert.True(viewModel.SelectAllInGrid());
        Assert.Equal(viewModel.CatalogLoadedCount, viewModel.SelectedAssetCount);
    }

    [Fact]
    public async Task Enter_opens_the_focused_photo_and_closing_the_viewer_focuses_the_photo_it_ended_on()
    {
        await using var library = await GridLibrary.CreateAsync(60);
        var viewModel = library.ViewModel;
        var order = library.LoadedIds();
        await viewModel.MoveGridFocusAsync(PhotoGridMove.Right);
        await viewModel.MoveGridFocusAsync(PhotoGridMove.Right);

        Assert.True(await viewModel.OpenFocusedAssetAsync());

        var viewer = Assert.Single(library.Viewers.Shown);
        Assert.Equal(order[1], viewer.CurrentAssetId);
        // In the viewer the user steps on three photos, then closes it.
        await viewer.LoadAsync(order[4]);
        viewer.NotifyClosed();

        Assert.True(await WaitUntilAsync(() => viewModel.FocusedAssetId == order[4]));
        Assert.Equal(order[4], viewModel.SelectedAsset?.AssetId);
        Assert.True(viewModel.FocusedAsset!.IsFocusRingVisible);
    }

    [Fact]
    public async Task Viewer_Home_and_End_go_to_the_first_and_last_photo_of_the_list()
    {
        await using var library = await GridLibrary.CreateAsync(60);
        var viewModel = library.ViewModel;
        var catalog = await library.CatalogIdsAsync();
        await viewModel.MoveGridFocusAsync(PhotoGridMove.Right);
        await viewModel.MoveGridFocusAsync(PhotoGridMove.Right);
        await viewModel.OpenFocusedAssetAsync();
        var viewer = Assert.Single(library.Viewers.Shown);
        Assert.Equal(1, viewer.CurrentCatalogIndex);

        await viewer.NavigateToEdgeAsync(last: true);
        Assert.Equal(catalog[^1], viewer.CurrentAssetId);
        Assert.Equal(catalog.Count - 1, viewer.CurrentCatalogIndex);

        await viewer.NavigateToEdgeAsync(last: false);
        Assert.Equal(catalog[0], viewer.CurrentAssetId);
        Assert.Equal(0, viewer.CurrentCatalogIndex);
    }

    [Fact]
    public async Task Home_and_End_reach_the_whole_list_beyond_the_loaded_window()
    {
        var count = LibraryShellViewModel.MaxCatalogWindowSize + 600;
        await using var library = await GridLibrary.CreateAsync(count);
        var viewModel = library.ViewModel;
        var catalog = await library.CatalogIdsAsync();

        Assert.True(await viewModel.MoveGridFocusToEdgeAsync(last: true));
        Assert.Equal(catalog[^1], viewModel.FocusedAssetId);
        Assert.True(viewModel.CatalogPageOffset > 0);
        Assert.True(viewModel.FocusedAsset!.IsFocusRingVisible);

        Assert.True(await viewModel.MoveGridFocusToEdgeAsync(last: false));
        Assert.Equal(catalog[0], viewModel.FocusedAssetId);
        Assert.Equal(0, viewModel.CatalogPageOffset);
    }

    [Fact]
    public async Task Moving_past_the_loaded_window_loads_the_next_page_and_keeps_the_focus()
    {
        await using var library = await GridLibrary.CreateAsync(500);
        var viewModel = library.ViewModel;
        var catalog = await library.CatalogIdsAsync();
        Assert.Equal(200, viewModel.CatalogLoadedCount);

        await viewModel.MoveGridFocusAsync(PhotoGridMove.Right);
        for (var step = 0; step < 230; step++)
        {
            Assert.True(await viewModel.MoveGridFocusAsync(PhotoGridMove.Right));
        }

        Assert.Equal(catalog[230], viewModel.FocusedAssetId);
        Assert.True(viewModel.CatalogLoadedCount > 200);
        Assert.Equal(catalog.Skip(viewModel.CatalogPageOffset).Take(viewModel.CatalogLoadedCount), library.LoadedIds());

        Assert.True(await viewModel.MoveGridFocusAsync(PhotoGridMove.PageDown, rowsPerPage: 5));
        Assert.True(viewModel.FocusedAsset!.IsFocusRingVisible);
        Assert.Single(library.LoadedTiles(), tile => tile.IsFocusRingVisible);
    }

    [Fact]
    public async Task The_focus_ring_survives_a_reload_and_a_click_hides_it()
    {
        await using var library = await GridLibrary.CreateAsync(60);
        var viewModel = library.ViewModel;
        await viewModel.MoveGridFocusAsync(PhotoGridMove.Right);
        await viewModel.MoveGridFocusAsync(PhotoGridMove.Right);
        var focusedId = viewModel.FocusedAssetId;

        await viewModel.RefreshCatalogAsync();

        Assert.Equal(focusedId, viewModel.FocusedAssetId);
        Assert.True(viewModel.FocusedAsset!.IsFocusRingVisible);       // a new tile object, the same photo

        var other = library.LoadedTiles()[5];
        await viewModel.HandleAssetClickAsync(other, controlPressed: false, shiftPressed: false);
        Assert.Equal(other.AssetId, viewModel.FocusedAssetId);
        Assert.DoesNotContain(library.LoadedTiles(), tile => tile.IsFocusRingVisible);
    }

    [Fact]
    public void Grid_keys_are_left_to_text_fields_lists_and_menus()
    {
        RunOnSta(() =>
        {
            var textBox = new TextBox();
            var combo = new ComboBox();
            var list = new ListBox();
            var button = new Button();

            foreach (var key in new[] { Key.Left, Key.Right, Key.Up, Key.Down, Key.Home, Key.End, Key.PageUp, Key.PageDown, Key.Enter })
            {
                Assert.Equal(GridKeyAction.None, MainWindow.ClassifyGridKey(key, ModifierKeys.None, textBox, focusInGrid: false).Action);
                Assert.Equal(GridKeyAction.None, MainWindow.ClassifyGridKey(key, ModifierKeys.None, combo, focusInGrid: false).Action);
                Assert.Equal(GridKeyAction.None, MainWindow.ClassifyGridKey(key, ModifierKeys.None, list, focusInGrid: false).Action);
            }

            Assert.Equal(GridKeyAction.None, MainWindow.ClassifyGridKey(Key.A, ModifierKeys.Control, textBox, focusInGrid: false).Action);

            // A button elsewhere keeps Enter and Ctrl+Space; the moving keys still go to the grid.
            Assert.Equal(GridKeyAction.None, MainWindow.ClassifyGridKey(Key.Enter, ModifierKeys.None, button, focusInGrid: false).Action);
            Assert.Equal(GridKeyAction.None, MainWindow.ClassifyGridKey(Key.Space, ModifierKeys.Control, button, focusInGrid: false).Action);
            Assert.Equal(GridKeyAction.Move, MainWindow.ClassifyGridKey(Key.Down, ModifierKeys.None, button, focusInGrid: false).Action);

            // In the grid.
            Assert.Equal(GridKeyAction.Open, MainWindow.ClassifyGridKey(Key.Enter, ModifierKeys.None, null, focusInGrid: true).Action);
            Assert.Equal(GridKeyAction.ToggleSelection, MainWindow.ClassifyGridKey(Key.Space, ModifierKeys.Control, null, focusInGrid: true).Action);
            Assert.Equal(GridKeyAction.SelectAll, MainWindow.ClassifyGridKey(Key.A, ModifierKeys.Control, null, focusInGrid: true).Action);
            Assert.Equal(GridKeyAction.MoveToLast, MainWindow.ClassifyGridKey(Key.End, ModifierKeys.None, null, focusInGrid: true).Action);
            var shiftDown = MainWindow.ClassifyGridKey(Key.Down, ModifierKeys.Shift, null, focusInGrid: true);
            Assert.True(shiftDown.ExtendSelection);
            Assert.False(shiftDown.KeepSelection);
            var ctrlRight = MainWindow.ClassifyGridKey(Key.Right, ModifierKeys.Control, null, focusInGrid: true);
            Assert.True(ctrlRight.KeepSelection);
            Assert.Equal(PhotoGridMove.Right, ctrlRight.Move);

            // Never taken: Esc (clears the selection), Ctrl+F (search), Alt combinations, Enter with modifiers.
            Assert.Equal(GridKeyAction.None, MainWindow.ClassifyGridKey(Key.Escape, ModifierKeys.None, null, focusInGrid: true).Action);
            Assert.Equal(GridKeyAction.None, MainWindow.ClassifyGridKey(Key.F, ModifierKeys.Control, null, focusInGrid: true).Action);
            Assert.Equal(GridKeyAction.None, MainWindow.ClassifyGridKey(Key.Left, ModifierKeys.Alt, null, focusInGrid: true).Action);
            Assert.Equal(GridKeyAction.None, MainWindow.ClassifyGridKey(Key.Enter, ModifierKeys.Shift, null, focusInGrid: true).Action);
        });
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 100 && !condition(); attempt++)
        {
            await Task.Delay(50);
        }

        return condition();
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }

    private sealed class GridLibrary : IAsyncDisposable
    {
        private GridLibrary(LibraryPaths paths, LibraryShellViewModel viewModel, RecordingViewerService viewers)
        {
            Paths = paths;
            ViewModel = viewModel;
            Viewers = viewers;
        }

        public LibraryPaths Paths { get; }

        public LibraryShellViewModel ViewModel { get; }

        public RecordingViewerService Viewers { get; }

        public static async Task<GridLibrary> CreateAsync(int count)
        {
            var root = TestLibraryFactory.CreateTempLibraryPath();
            await new SyntheticLibraryBuilder().CreateAsync(root, count);
            var viewers = new RecordingViewerService();
            var viewModel = new LibraryShellViewModel(viewerWindowService: viewers);
            await viewModel.OpenLibraryAsync(root);
            viewModel.UpdatePhotoGridWidth(1400);
            viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
            await viewModel.RefreshCatalogAsync();
            return new GridLibrary(LibraryPaths.FromRoot(root), viewModel, viewers);
        }

        public List<LibraryAssetTileViewModel> LoadedTiles()
            => ViewModel.TimelineGroups.SelectMany(group => group.Items).ToList();

        public List<string> LoadedIds() => LoadedTiles().Select(tile => tile.AssetId).ToList();

        public async Task<List<string>> CatalogIdsAsync()
            => (await new LibraryCatalogService().ListAssetsAsync(Paths, new LibraryCatalogQuery(Limit: 5000)))
                .Select(asset => asset.AssetId)
                .ToList();

        public ValueTask DisposeAsync()
        {
            TestLibraryFactory.DeleteTempLibrary(Paths.Root);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingViewerService : IViewerWindowService
    {
        public List<ViewerViewModel> Shown { get; } = [];

        public void ShowViewer(ViewerViewModel viewModel) => Shown.Add(viewModel);
    }
}
