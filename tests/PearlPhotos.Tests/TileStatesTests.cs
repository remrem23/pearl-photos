using System.ComponentModel;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// Photo tile states (T31, D18): each state shows its own layers over the photo (mat, selection ring, check circle, hover
/// gradient, focus ring) and none hides another; the heart is always there; selection mode, the check circle and F.
/// The template tests load the tile resources from MainWindow.xaml itself, with the theme dictionaries, into a resource
/// dictionary of their own (no Application or window is created).
/// </summary>
public sealed class TileStatesTests
{
    [Fact]
    public void Each_state_shows_its_own_layers()
    {
        RunOnSta(() =>
        {
            var resources = LoadTileResources(new FakeShell());

            var idle = Render(resources, Tile());
            AssertLayers(idle, mat: false, ring: false, check: false, scrim: false, focus: false);
            Assert.Equal(new Thickness(0), Part(idle, "PhotoLayer").Margin);
            Assert.Equal(new CornerRadius(13), Part<Border>(idle, "Photo").CornerRadius);

            var hover = Render(resources, Tile(), hover: true);
            AssertLayers(hover, mat: false, ring: false, check: true, scrim: true, focus: false);
            Assert.Equal(Visibility.Collapsed, Part(Check(hover), "Mark").Visibility);

            var current = Render(resources, Tile(selected: true));
            AssertLayers(current, mat: false, ring: true, check: false, scrim: false, focus: false);
            Assert.Equal(new Thickness(0), Part(current, "PhotoLayer").Margin);

            var multi = Render(resources, Tile(selected: true, multi: true));
            AssertLayers(multi, mat: true, ring: true, check: true, scrim: false, focus: false);
            Assert.Equal(Visibility.Visible, Part(Check(multi), "Mark").Visibility);
            Assert.Equal(new Thickness(6), Part(multi, "PhotoLayer").Margin);
            Assert.Equal(new CornerRadius(7), Part<Border>(multi, "Photo").CornerRadius);
            Assert.Equal(new CornerRadius(13), Part<Border>(multi, "Mat").CornerRadius);

            var focus = Render(resources, Tile(focused: true));
            AssertLayers(focus, mat: false, ring: false, check: false, scrim: false, focus: true);
            Assert.Equal(new CornerRadius(18), Part<Border>(focus, "FocusRing").CornerRadius);
            Assert.Equal(new Thickness(-5), Part(focus, "FocusRing").Margin);

            var focusSelected = Render(resources, Tile(selected: true, multi: true, focused: true));
            AssertLayers(focusSelected, mat: true, ring: true, check: true, scrim: false, focus: true);

            // One ring thickness in every state: no state moves the photo.
            foreach (var button in new[] { idle, hover, current, multi, focus, focusSelected })
            {
                Assert.Equal(new Thickness(2), Part<Border>(button, "SelectionRing").BorderThickness);
                Assert.Equal(new Thickness(2), Part<Border>(button, "FocusRing").BorderThickness);
                Assert.Equal(new Thickness(1), Part<Border>(button, "Hairline").BorderThickness);
            }
        });
    }

    [Fact]
    public void Hover_does_not_hide_a_selection()
    {
        RunOnSta(() =>
        {
            var resources = LoadTileResources(new FakeShell());
            var tile = Tile(selected: true, multi: true);
            var button = Render(resources, tile);
            PhotoTile.SetShowHoverState(button, true);
            button.UpdateLayout();

            AssertLayers(button, mat: true, ring: true, check: true, scrim: true, focus: false);
            Assert.Equal(Visibility.Visible, Part(Check(button), "Mark").Visibility);
            Assert.Equal(new Thickness(6), Part(button, "PhotoLayer").Margin);

            PhotoTile.SetShowHoverState(button, false);
            button.UpdateLayout();
            AssertLayers(button, mat: true, ring: true, check: true, scrim: false, focus: false);
        });
    }

    [Fact]
    public void Compact_and_square_tiles_take_their_geometry_from_one_place()
    {
        RunOnSta(() =>
        {
            var shell = new FakeShell();
            var resources = LoadTileResources(shell);
            var compact = Render(resources, Tile(selected: true, multi: true), compact: true);
            Assert.Equal(new CornerRadius(10), Part<Border>(compact, "Mat").CornerRadius);
            Assert.Equal(new CornerRadius(6), Part<Border>(compact, "Photo").CornerRadius);
            Assert.Equal(new Thickness(4), Part(compact, "PhotoLayer").Margin);
            Assert.Equal(new CornerRadius(15), Part<Border>(compact, "FocusRing").CornerRadius);
            Assert.Equal(20, Part(Check(compact), "Circle").Width);
            Assert.Equal(new Thickness(2), Check(compact).Margin);

            var large = Render(resources, Tile(selected: true, multi: true));
            Assert.Equal(22, Part(Check(large), "Circle").Width);
            Assert.Equal(new Thickness(5), Check(large).Margin);

            // Compact tiles show the media badge as its icon alone.
            Assert.Equal(Visibility.Visible, Part(Render(resources, Tile(video: true)), "MediaBadgeLabel").Visibility);
            var compactVideo = Render(resources, Tile(video: true), compact: true);
            Assert.Equal(Visibility.Collapsed, Part(compactVideo, "MediaBadgeLabel").Visibility);
            Assert.Equal(Visibility.Visible, Part(compactVideo, "MediaBadgeIcon").Visibility);

            shell.SelectedThumbnailCornerStyle = ThumbnailCornerStyle.Square;
            large.UpdateLayout();
            Assert.Equal(new CornerRadius(0), Part<Border>(large, "Mat").CornerRadius);
            Assert.Equal(new CornerRadius(0), Part<Border>(large, "Photo").CornerRadius);
            Assert.Equal(new CornerRadius(0), Part<Border>(large, "FocusRing").CornerRadius);
        });
    }

    [Fact]
    public void Selection_mode_shows_every_check_circle()
    {
        RunOnSta(() =>
        {
            var shell = new FakeShell();
            var resources = LoadTileResources(shell);
            var other = Render(resources, Tile());
            Assert.Equal(Visibility.Collapsed, Part(other, "Check").Visibility);

            shell.IsAssetSelectionMode = true;
            other.UpdateLayout();
            Assert.Equal(Visibility.Visible, Part(other, "Check").Visibility);
            Assert.Equal(Visibility.Collapsed, Part(Check(other), "Mark").Visibility); // empty: not selected
        });
    }

    [Fact]
    public void The_heart_is_always_there_and_filled_on_a_favorite()
    {
        RunOnSta(() =>
        {
            var resources = LoadTileResources(new FakeShell());
            var plain = Render(resources, Tile());
            var heart = (Button)Part(plain, "Heart");
            Assert.Equal(Visibility.Visible, heart.Visibility);
            Assert.Equal(0.45, heart.Opacity, 3);
            Assert.Equal(PearlIconVariant.Regular, Part<PearlIcon>(heart, "Glyph").Variant);
            Assert.Equal(HorizontalAlignment.Right, heart.HorizontalAlignment);
            Assert.Equal(VerticalAlignment.Bottom, heart.VerticalAlignment);
            Assert.Equal(28, heart.Width);

            PhotoTile.SetShowHoverState(plain, true);
            plain.UpdateLayout();
            Assert.Equal(1, heart.Opacity, 3);

            var favorite = Render(resources, Tile(favorite: true));
            var filled = (Button)Part(favorite, "Heart");
            Assert.Equal(Visibility.Visible, filled.Visibility);
            Assert.Equal(1, filled.Opacity, 3);
            Assert.Equal(PearlIconVariant.Fill, Part<PearlIcon>(filled, "Glyph").Variant);
            Assert.Same(resources["PearlFavoriteBrush"], Part<PearlIcon>(filled, "Glyph").Foreground);

            // Corners: media badge top left, duration bottom left, check top right.
            Assert.Equal((HorizontalAlignment.Left, VerticalAlignment.Top), Alignment(Part(plain, "MediaBadge")));
            Assert.Equal((HorizontalAlignment.Left, VerticalAlignment.Bottom), Alignment(Part(plain, "Duration")));
            Assert.Equal((HorizontalAlignment.Right, VerticalAlignment.Top), Alignment(Part(plain, "Check")));
        });
    }

    [Fact]
    public void List_rows_have_the_same_states_and_an_always_visible_heart()
    {
        RunOnSta(() =>
        {
            var shell = new FakeShell();
            var resources = LoadTileResources(shell);
            Button Row(LibraryAssetTileViewModel tile, bool hover = false)
            {
                var row = Render(resources, tile, hover, style: "PhotoListRowButtonStyle");
                Check(row);
                return row;
            }

            Brush Surface(Button row) => Part<Border>(row, "Frame").Background;

            var idle = Row(Tile());
            Assert.Equal(Visibility.Collapsed, Part(idle, "SelectionRing").Visibility);
            Assert.Equal(Visibility.Hidden, Part(idle, "Check").Visibility); // the column keeps its width
            Assert.Same(resources["PearlListRowBrush"], Surface(idle));

            var hover = Row(Tile(), hover: true);
            Assert.Equal(Visibility.Visible, Part(hover, "Check").Visibility);
            Assert.Equal(Visibility.Collapsed, Part(Check(hover), "Mark").Visibility);
            Assert.Same(resources["PearlListRowHoverBrush"], Surface(hover));

            var current = Row(Tile(selected: true));
            Assert.Equal(Visibility.Visible, Part(current, "SelectionRing").Visibility);
            Assert.Same(resources["PearlListRowBrush"], Surface(current));

            // Selected, also under the mouse: the mat, the ring and the filled check stay.
            var selected = Row(Tile(selected: true, multi: true), hover: true);
            Assert.Same(resources["PearlSelectionMatBrush"], Surface(selected));
            Assert.Equal(Visibility.Visible, Part(selected, "SelectionRing").Visibility);
            Assert.Equal(Visibility.Visible, Part(Check(selected), "Mark").Visibility);
            Assert.Equal(new Thickness(2), Part<Border>(selected, "SelectionRing").BorderThickness);

            var focus = Row(Tile(focused: true));
            Assert.Equal(Visibility.Visible, Part(focus, "FocusRing").Visibility);

            shell.IsAssetSelectionMode = true;
            idle.UpdateLayout();
            Assert.Equal(Visibility.Visible, Part(idle, "Check").Visibility);
        });

        // The row's heart has no visibility rule of its own: it is always there.
        var main = ReadDesktop("MainWindow.xaml");
        var row = main[main.IndexOf("<DataTemplate x:Key=\"PhotoGridListRowTemplate\"", StringComparison.Ordinal)..];
        row = row[..row.IndexOf("</DataTemplate>", StringComparison.Ordinal)];
        var heart = row[row.IndexOf("PhotoListHeartButtonStyle", StringComparison.Ordinal)..];
        Assert.DoesNotContain("Visibility", heart[..heart.IndexOf("</Button>", StringComparison.Ordinal)], StringComparison.Ordinal);
        Assert.Contains("Click=\"TileCheck_Click\"", main[main.IndexOf("x:Key=\"PhotoListRowButtonStyle\"", StringComparison.Ordinal)..], StringComparison.Ordinal);
    }

    [Fact]
    public void Home_shows_the_grid_tiles()
    {
        // Home is the top of the library page (T41): its photos are the grid's own tiles, not a separate recent-photos list.
        var main = ReadDesktop("MainWindow.xaml");
        Assert.DoesNotContain("DashboardRecentPhotosControl", main, StringComparison.Ordinal);
        Assert.Equal(1, Regex.Count(main, "x:Name=\"TimelineGroupsControl\""));
        Assert.Contains("Visibility=\"{Binding IsCatalogViewVisible, Converter={StaticResource BoolToVisibility}}\"", main[main.IndexOf("x:Name=\"TimelineGroupsControl\"", StringComparison.Ordinal)..], StringComparison.Ordinal);
    }

    [Fact]
    public void Tile_markup_uses_theme_resources_and_no_effects()
    {
        var main = ReadDesktop("MainWindow.xaml");
        foreach (var key in new[] { "PhotoTileCheckButtonStyle", "PhotoTileHeartButtonStyle", "PhotoTileButtonStyle", "PhotoListCheckButtonStyle", "PhotoListHeartButtonStyle", "PhotoListRowButtonStyle" })
        {
            var start = main.IndexOf($"x:Key=\"{key}\"", StringComparison.Ordinal);
            Assert.True(start > 0, key);
            var style = main[start..main.IndexOf("\n                            </Style>", start, StringComparison.Ordinal)];
            Assert.DoesNotContain("#", style, StringComparison.Ordinal);
            Assert.DoesNotContain("Effect", style, StringComparison.Ordinal);
        }

        // The check circle's click is a Ctrl+click; the heart's click pulses a heart being turned on.
        var code = ReadDesktop("MainWindow.xaml.cs");
        var check = code[code.IndexOf("private void TileCheck_Click", StringComparison.Ordinal)..];
        Assert.Contains("controlPressed: true", check[..check.IndexOf("\n    }", StringComparison.Ordinal)], StringComparison.Ordinal);
        Assert.Contains("PulseHeart(heart);", code, StringComparison.Ordinal);
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task A_click_in_selection_mode_selects_and_deselects()
    {
        await using var library = await TileLibrary.CreateAsync(8);
        var viewModel = library.ViewModel;
        var tiles = library.LoadedTiles();

        await viewModel.HandleAssetClickAsync(tiles[0], controlPressed: false, shiftPressed: false);
        Assert.False(viewModel.IsAssetSelectionMode);
        Assert.False(tiles[0].IsMultiSelected);

        // The check circle (a Ctrl+click) starts selection mode.
        await viewModel.HandleAssetClickAsync(tiles[1], controlPressed: true, shiftPressed: false);
        Assert.True(viewModel.IsAssetSelectionMode);

        // Now a plain click adds a photo, and takes a selected one out.
        await viewModel.HandleAssetClickAsync(tiles[2], controlPressed: false, shiftPressed: false);
        Assert.Equal(2, viewModel.SelectedAssetCount);
        Assert.True(tiles[1].IsMultiSelected);
        Assert.True(tiles[2].IsMultiSelected);
        await viewModel.HandleAssetClickAsync(tiles[1], controlPressed: false, shiftPressed: false);
        Assert.Equal(1, viewModel.SelectedAssetCount);
        Assert.False(tiles[1].IsMultiSelected);

        // Esc clears the selection; plain clicks select one photo again.
        viewModel.ClearAssetSelection();
        Assert.False(viewModel.IsAssetSelectionMode);
        await viewModel.HandleAssetClickAsync(tiles[3], controlPressed: false, shiftPressed: false);
        Assert.False(viewModel.IsAssetSelectionMode);
        Assert.Same(tiles[3], viewModel.SelectedAsset);
    }

    [Fact]
    public void F_is_a_grid_key_only_without_modifiers_and_outside_text_fields()
    {
        RunOnSta(() =>
        {
            Assert.Equal(GridKeyAction.ToggleFavorite, MainWindow.ClassifyGridKey(Key.F, ModifierKeys.None, null, focusInGrid: true).Action);
            // Ctrl+F is the search box's, and text fields keep their letters.
            Assert.Equal(GridKeyAction.None, MainWindow.ClassifyGridKey(Key.F, ModifierKeys.Control, null, focusInGrid: true).Action);
            Assert.Equal(GridKeyAction.None, MainWindow.ClassifyGridKey(Key.F, ModifierKeys.Shift, null, focusInGrid: true).Action);
            Assert.Equal(GridKeyAction.None, MainWindow.ClassifyGridKey(Key.F, ModifierKeys.None, new TextBox(), focusInGrid: true).Action);
            Assert.Equal(GridKeyAction.None, MainWindow.ClassifyGridKey(Key.F, ModifierKeys.None, null, focusInGrid: false).Action);
        });
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task F_toggles_the_focused_photo_or_the_selection_it_is_in()
    {
        await using var library = await TileLibrary.CreateAsync(8);
        var viewModel = library.ViewModel;
        var ids = library.LoadedTiles().Select(tile => tile.AssetId).ToList();
        bool IsFavorite(int index) => library.LoadedTiles().Single(tile => tile.AssetId == ids[index]).IsFavorite;

        // One photo: the focused one.
        Assert.True(await viewModel.MoveGridFocusAsync(PhotoGridMove.Right));
        Assert.True(await viewModel.ToggleFocusedFavoriteAsync());
        Assert.True(IsFavorite(0));
        Assert.True(await viewModel.ToggleFocusedFavoriteAsync());
        Assert.False(IsFavorite(0));

        // The focused photo is in the selection: the whole selection.
        await viewModel.HandleAssetClickAsync(library.LoadedTiles()[2], controlPressed: true, shiftPressed: false);
        await viewModel.HandleAssetClickAsync(library.LoadedTiles()[3], controlPressed: true, shiftPressed: false);
        Assert.True(await viewModel.ToggleFocusedFavoriteAsync());
        Assert.True(IsFavorite(2));
        Assert.True(IsFavorite(3));
        Assert.False(IsFavorite(0));

        // The focus moved off the selection (Ctrl+arrows): that photo only.
        Assert.True(await viewModel.MoveGridFocusAsync(PhotoGridMove.Right, keepSelection: true));
        Assert.Equal(ids[4], viewModel.FocusedAssetId);
        Assert.True(await viewModel.ToggleFocusedFavoriteAsync());
        Assert.True(IsFavorite(4));
        Assert.True(IsFavorite(2));
        Assert.Equal(2, viewModel.SelectedAssetCount);
    }

    private static void AssertLayers(Button tile, bool mat, bool ring, bool check, bool scrim, bool focus)
    {
        Assert.Equal(mat, Part(tile, "Mat").Visibility == Visibility.Visible);
        Assert.Equal(ring, Part(tile, "SelectionRing").Visibility == Visibility.Visible);
        Assert.Equal(check, Part(tile, "Check").Visibility == Visibility.Visible);
        Assert.Equal(scrim, Part(tile, "Scrim").Visibility == Visibility.Visible);
        Assert.Equal(focus, Part(tile, "FocusRing").Visibility == Visibility.Visible);
        Assert.Equal(Visibility.Visible, Part(tile, "Heart").Visibility);
    }

    private static (HorizontalAlignment, VerticalAlignment) Alignment(FrameworkElement element)
        => (element.HorizontalAlignment, element.VerticalAlignment);

    private static Button Check(Button tile)
    {
        var check = (Button)Part(tile, "Check");
        check.ApplyTemplate();
        return check;
    }

    private static FrameworkElement Part(Control control, string name)
        => Assert.IsAssignableFrom<FrameworkElement>(control.Template.FindName(name, control));

    private static T Part<T>(Control control, string name)
        where T : FrameworkElement
        => Assert.IsType<T>(control.Template.FindName(name, control));

    private static Button Render(ResourceDictionary resources, LibraryAssetTileViewModel tile, bool hover = false, bool compact = false, string style = "PhotoTileButtonStyle")
    {
        var button = new Button { Style = (Style)resources[style], DataContext = tile, Width = 220, Height = 147 };
        PhotoTile.SetShowHoverState(button, hover);
        PhotoTile.SetIsCompact(button, compact);
        var host = new Border { Resources = resources, Child = button };
        host.Measure(new Size(300, 300));
        host.Arrange(new Rect(0, 0, 300, 300));
        button.ApplyTemplate();
        button.UpdateLayout();
        if (button.Template.FindName("Heart", button) is Button heart)
        {
            heart.ApplyTemplate();
        }

        return button;
    }

    private static LibraryAssetTileViewModel Tile(bool selected = false, bool multi = false, bool focused = false, bool favorite = false, bool video = false)
    {
        var paths = LibraryPaths.FromRoot(Path.Combine(Path.GetTempPath(), "pearl-tile-state-tests"));
        var date = new DateTimeOffset(2024, 5, 1, 12, 0, 0, TimeSpan.Zero);
        var asset = new LibraryAssetView(
            "p", video ? MediaType.Video : MediaType.Photo, "p.jpg", "p.jpg", "Originals/p.jpg", null, 1024, date, date, 100, 100, null,
            null, null, null, null, null, null, null, null, null, favorite, false, false, null,
            ThumbnailStatus.Pending, null, ThumbnailStatus.Pending, null, date);
        return new LibraryAssetTileViewModel(asset, paths)
        {
            IsSelected = selected,
            IsMultiSelected = multi,
            IsFocusRingVisible = focused
        };
    }

    /// <summary>The library page's tile resources (StackPanel.Resources in MainWindow.xaml) with the app's themes.</summary>
    private static ResourceDictionary LoadTileResources(FakeShell shell)
    {
        var main = ReadDesktop("MainWindow.xaml");
        var start = main.IndexOf("<StackPanel.Resources>", StringComparison.Ordinal) + "<StackPanel.Resources>".Length;
        var end = main.IndexOf("</StackPanel.Resources>", start, StringComparison.Ordinal);
        // Event handlers belong to the window's code; the shell proxy gets the fake shell below.
        var body = Regex.Replace(main[start..end], @"\s(Click|Opened|Closed)=""[^""]*""", "")
            .Replace("<desktop:BindingProxy x:Key=\"ShellProxy\" Data=\"{Binding}\" />", "<desktop:BindingProxy x:Key=\"ShellProxy\" />", StringComparison.Ordinal);
        _ = System.IO.Packaging.PackUriHelper.UriSchemePack;
        var theme = "pack://application:,,,/PearlPhotos.Desktop;component/Themes/";
        var xaml = $"""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:desktop="clr-namespace:PearlPhotos.Desktop;assembly=PearlPhotos.Desktop">
                <ResourceDictionary.MergedDictionaries>
                    <ResourceDictionary Source="{theme}PearlGlassBrushes.xaml" />
                    <ResourceDictionary Source="{theme}PearlTypography.xaml" />
                    <ResourceDictionary Source="{theme}PearlComponents.xaml" />
                </ResourceDictionary.MergedDictionaries>
                <BooleanToVisibilityConverter x:Key="BoolToVisibility" />
                <desktop:IconVariantConverter x:Key="FillWhenTrue" />
                <ContextMenu x:Key="AlbumPhotoContextMenu" />
                {body}
            </ResourceDictionary>
            """;
        var resources = (ResourceDictionary)XamlReader.Parse(xaml);
        ((BindingProxy)resources["ShellProxy"]).Data = shell;
        return resources;
    }

    private static string ReadDesktop(params string[] parts)
        => SourceText.Read(Path.Combine([FindRepositoryRoot(), "src", "PearlPhotos.Desktop", .. parts]));

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PearlPhotos.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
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

    /// <summary>The shell properties the tile template reads through ShellProxy.</summary>
    private sealed class FakeShell : INotifyPropertyChanged
    {
        private bool isAssetSelectionMode;
        private ThumbnailCornerStyle selectedThumbnailCornerStyle = ThumbnailCornerStyle.Rounded;

        public event PropertyChangedEventHandler? PropertyChanged;

        public bool IsAssetSelectionMode
        {
            get => isAssetSelectionMode;
            set
            {
                isAssetSelectionMode = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAssetSelectionMode)));
            }
        }

        public ThumbnailCornerStyle SelectedThumbnailCornerStyle
        {
            get => selectedThumbnailCornerStyle;
            set
            {
                selectedThumbnailCornerStyle = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedThumbnailCornerStyle)));
            }
        }

        public bool IsAlbumSurfaceActive => false;

        public ICommand ToggleAssetFavoriteCommand { get; } = new RelayCommand(() => { });

        public ICommand OpenViewerCommand { get; } = new RelayCommand(() => { });
    }

    private sealed class TileLibrary : IAsyncDisposable
    {
        private TileLibrary(LibraryPaths paths, LibraryShellViewModel viewModel)
        {
            Paths = paths;
            ViewModel = viewModel;
        }

        public LibraryPaths Paths { get; }

        public LibraryShellViewModel ViewModel { get; }

        public static async Task<TileLibrary> CreateAsync(int count)
        {
            var root = TestLibraryFactory.CreateTempLibraryPath();
            await new SyntheticLibraryBuilder().CreateAsync(root, count);
            var viewModel = new LibraryShellViewModel();
            await viewModel.OpenLibraryAsync(root);
            viewModel.UpdatePhotoGridWidth(1400);
            viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
            await viewModel.RefreshCatalogAsync();
            return new TileLibrary(LibraryPaths.FromRoot(root), viewModel);
        }

        public List<LibraryAssetTileViewModel> LoadedTiles()
            => ViewModel.TimelineGroups.SelectMany(group => group.Items).ToList();

        public async ValueTask DisposeAsync()
        {
            await ViewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(Paths.Root);
        }
    }
}
