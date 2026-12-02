using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T41: Home and All Photos are one page with two anchors (the hero on top, the grid of the whole library under it); the
/// gallery's toolbar sticks to the top with the tile sizes, the sort and the Filters row; filters apply at once.
/// </summary>
[Collection("WPF design captures")]
[Trait("Category", "Slow")]
public sealed class GalleryToolbarTests
{
    [Fact]
    public void The_toolbar_sticks_at_the_top_and_comes_loose_only_past_the_hysteresis()
    {
        // Scrolling down from Home: loose until its place reaches the top, then stuck; back up it stays stuck within the
        // hysteresis and comes loose a few pixels below the top; then it needs the top again.
        var stuck = false;
        foreach (var (anchorTop, expected) in new[]
                 {
                     (300d, false), (6d, false), (1d, false), (0d, true), (-500d, true), (2d, true), (4.9d, true), (1d, true),
                     (5d, false), (3d, false), (0.5d, false), (0d, true)
                 })
        {
            stuck = MainWindow.NextGalleryStuck(stuck, anchorTop, offset: 400);
            Assert.Equal(expected, stuck);
        }

        // At the very top of a page without the hero (Favorites at offset 0) it is not stuck.
        Assert.False(MainWindow.NextGalleryStuck(wasStuck: false, anchorTop: 0, offset: 0));
        Assert.False(MainWindow.NextGalleryStuck(wasStuck: true, anchorTop: 0, offset: 0));

        // It follows its place in the page and never goes higher than folded at the top.
        Assert.Equal(120, MainWindow.GalleryToolbarY(120));
        Assert.Equal(Math.Max(-3, -MainWindow.GalleryToolbarFold), MainWindow.GalleryToolbarY(-3));
        Assert.Equal(-MainWindow.GalleryToolbarFold, MainWindow.GalleryToolbarY(-50_000));
    }

    [Fact]
    public void A_view_trembling_on_the_threshold_switches_the_highlight_once()
    {
        var stuck = false;
        var switches = 0;
        for (var step = 0; step < 400; step++)
        {
            // Around the top: from -1 to +4 px (a slow glide, rounding to device pixels, a touchpad).
            var anchorTop = -1 + (5 * ((step * 7 % 11) / 10d));
            var next = MainWindow.NextGalleryStuck(stuck, step == 0 ? 0 : anchorTop, offset: 400);
            switches += next != stuck ? 1 : 0;
            stuck = next;
        }

        Assert.Equal(1, switches);
        Assert.True(stuck);
    }

    [Fact]
    public async Task Home_and_All_Photos_are_one_page_choosing_either_only_goes_to_its_anchor()
    {
        await using var library = await GalleryLibrary.CreateAsync();
        var viewModel = library.ViewModel;
        var requests = new List<LibraryScrollRequest>();
        viewModel.ScrollRequested += (_, request) => requests.Add(request);
        var groups = viewModel.TimelineGroups.ToList();
        var loads = 0;
        viewModel.TimelineGroups.CollectionChanged += (_, _) => loads++;

        Assert.True(viewModel.IsHomePage);
        Assert.True(viewModel.IsLibraryHeroVisible);
        Assert.True(viewModel.IsCatalogViewVisible);
        Assert.True(viewModel.IsCatalogFilterBarVisible);
        Assert.Equal("All photos", viewModel.LibraryGridTitle);
        Assert.Equal("Pearl Photos — Home", viewModel.WindowTitle);

        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        Assert.Equal(LibraryShellViewModel.AllPhotosNavigation, viewModel.ActiveNavigation);
        Assert.True(viewModel.IsLibraryHeroVisible);
        Assert.Equal("Pearl Photos — All photos", viewModel.WindowTitle);
        viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);

        // Glides to the anchors; the same catalog (no reload, the same groups).
        Assert.Equal(
            [new LibraryScrollRequest(LibraryShellViewModel.AllPhotosNavigation, Smoothly: true), new LibraryScrollRequest(LibraryShellViewModel.HomeNavigation, Smoothly: true)],
            requests);
        Assert.Equal(0, loads);
        Assert.Equal(groups, viewModel.TimelineGroups);

        // A filter stays on the page when the other anchor is chosen.
        viewModel.SelectedMediaFilter = MediaFilterOption.Defaults[2];
        await viewModel.WaitForFiltersAppliedAsync();
        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
        Assert.Equal(MediaFilterOption.Defaults[2], viewModel.SelectedMediaFilter);
        Assert.Equal(library.Count(new LibraryCatalogQuery(MediaType: MediaType.Video)), viewModel.PhotoTimelineTotalCount);

        // From another page: at once, on the anchor.
        requests.Clear();
        viewModel.NavigateToPage(LibraryShellViewModel.FavoritesNavigation);
        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        Assert.Contains(new LibraryScrollRequest(LibraryShellViewModel.AllPhotosNavigation, Smoothly: false), requests);
        Assert.DoesNotContain(requests, request => request.Smoothly);
    }

    [Fact]
    public async Task The_scroll_moves_the_highlight_both_ways_without_reloading()
    {
        await using var library = await GalleryLibrary.CreateAsync();
        var viewModel = library.ViewModel;
        var version = viewModel.CatalogLoadVersion;
        var groups = viewModel.TimelineGroups.ToList();
        var requests = 0;
        viewModel.ScrollRequested += (_, _) => requests++;

        viewModel.SetLibraryAnchor(atGallery: true);
        Assert.Equal(LibraryShellViewModel.AllPhotosNavigation, viewModel.ActiveNavigation);
        Assert.False(viewModel.IsHomePage);
        Assert.Equal("Pearl Photos — All photos", viewModel.WindowTitle);
        viewModel.SetLibraryAnchor(atGallery: false);
        Assert.Equal(LibraryShellViewModel.HomeNavigation, viewModel.ActiveNavigation);
        Assert.Equal("Pearl Photos — Home", viewModel.WindowTitle);

        // Only the highlight: no scroll request, no catalog load.
        Assert.Equal(0, requests);
        Assert.Equal(version, viewModel.CatalogLoadVersion);
        Assert.Equal(groups, viewModel.TimelineGroups);

        // Not on another page: the scroll of Favorites does not make it Home.
        viewModel.NavigateToPage(LibraryShellViewModel.FavoritesNavigation);
        await WaitForIdleAsync(viewModel);
        viewModel.SetLibraryAnchor(atGallery: false);
        Assert.Equal(LibraryShellViewModel.FavoritesNavigation, viewModel.ActiveNavigation);
    }

    [Fact]
    public async Task Filters_apply_at_once_narrow_the_grid_and_the_count_and_Clear_resets_them()
    {
        await using var library = await GalleryLibrary.CreateAsync();
        var viewModel = library.ViewModel;
        var all = library.Count(new LibraryCatalogQuery());
        Assert.Equal(all, viewModel.PhotoTimelineTotalCount);
        Assert.Equal($"{all:N0} items", viewModel.GalleryCountText);
        Assert.Equal(0, viewModel.ActiveFilterCount);
        Assert.False(viewModel.HasActiveFilterChoices);

        // Filters opens and closes the row.
        Assert.False(viewModel.IsFilterRowOpen);
        viewModel.ToggleFilterRowCommand.Execute(null);
        Assert.True(viewModel.IsFilterRowOpen);

        // Type chips with their counts (the other filters as they are).
        await viewModel.WaitForMediaFilterCountsAsync();
        var videos = library.Count(new LibraryCatalogQuery(MediaType: MediaType.Video));
        var photos = library.Count(new LibraryCatalogQuery(MediaType: MediaType.Photo));
        var live = library.Count(new LibraryCatalogQuery(IsLivePhoto: true));
        Assert.Equal(["All", "Photos", "Live", "Videos", "Raw"], viewModel.MediaFilterChips.Select(chip => chip.Label));
        Assert.Equal([all, photos, live, videos], viewModel.MediaFilterChips.Take(4).Select(chip => chip.Count ?? -1));
        Assert.True(viewModel.MediaFilterChips[0].IsSelected);

        // Each filter alone narrows the grid at once (no Apply) and the count says "N of M".
        var cases = new (string Name, Func<Task> Apply, LibraryCatalogQuery Expected)[]
        {
            ("type", async () => viewModel.SelectMediaFilterCommand.Execute(await ChipAsync(viewModel, "Videos")), new LibraryCatalogQuery(MediaType: MediaType.Video)),
            ("favorites", Set(() => viewModel.FavoriteOnly = true), new LibraryCatalogQuery(IsFavorite: true)),
            ("date", Set(() => viewModel.SelectedDateFilter = DateFilterOption.Defaults.Single(option => option.Kind == DateFilterKind.Today)), TodayQuery()),
            ("camera", Set(() => viewModel.CameraFilterText = "Canon"), new LibraryCatalogQuery(CameraMake: "Canon")),
            ("source", Set(() => viewModel.SelectedImportSessionFilter = viewModel.ImportSessionFilters.Single(option => option.ImportSessionId is not null)), new LibraryCatalogQuery(ImportSessionId: library.ImportSessionId)),
            ("GPS", Set(() => viewModel.HasGpsOnly = true), new LibraryCatalogQuery(HasGps: true))
        };
        foreach (var (name, apply, expected) in cases)
        {
            var count = library.Count(expected);
            Assert.InRange(count, 1, all - 1);
            await apply();
            await viewModel.WaitForFiltersAppliedAsync();
            Assert.True(count == viewModel.PhotoTimelineTotalCount, $"{name}: {viewModel.PhotoTimelineTotalCount} instead of {count}");
            Assert.Equal(Math.Min(count, 200), viewModel.TimelineGroups.Sum(group => group.Count));
            Assert.Equal($"{count:N0} of {all:N0} items", viewModel.GalleryCountText);
            Assert.Equal(1, viewModel.ActiveFilterCount);
            Assert.Equal("1", viewModel.ActiveFilterCountText);
            Assert.True(viewModel.HasActiveFilterChoices);

            viewModel.ClearFilterChoicesCommand.Execute(null);
            await viewModel.WaitForFiltersAppliedAsync();
            Assert.Equal(0, viewModel.ActiveFilterCount);
            Assert.Equal(all, viewModel.PhotoTimelineTotalCount);
        }

        // Together: the badge counts them; Clear takes them all off.
        viewModel.SelectMediaFilterCommand.Execute(await ChipAsync(viewModel, "Photos"));
        viewModel.HasGpsOnly = true;
        viewModel.CameraFilterText = "Canon";
        await viewModel.WaitForFiltersAppliedAsync();
        Assert.Equal(3, viewModel.ActiveFilterCount);
        Assert.Equal(library.Count(new LibraryCatalogQuery(MediaType: MediaType.Photo, HasGps: true, CameraMake: "Canon")), viewModel.PhotoTimelineTotalCount);
        // The chips count the type with the other filters.
        await viewModel.WaitForMediaFilterCountsAsync();
        Assert.Equal(library.Count(new LibraryCatalogQuery(MediaType: MediaType.Video, HasGps: true, CameraMake: "Canon")), (await ChipAsync(viewModel, "Videos")).Count);

        // Nothing matches: the empty state with Clear filters.
        viewModel.CameraFilterText = "Hasselblad";
        await viewModel.WaitForFiltersAppliedAsync();
        Assert.Equal(0, viewModel.PhotoTimelineTotalCount);
        Assert.True(viewModel.IsCatalogEmptyStateVisible);
        Assert.Equal("No photos match these filters", viewModel.CatalogEmptyTitle);
        Assert.Equal("Clear filters", viewModel.CatalogEmptyActionText);
        Assert.Equal($"0 of {all:N0} items", viewModel.GalleryCountText);

        viewModel.ClearFilterChoicesCommand.Execute(null);
        await viewModel.WaitForFiltersAppliedAsync();
        Assert.Equal(0, viewModel.ActiveFilterCount);
        Assert.False(viewModel.HasActiveFilterChoices);
        Assert.Equal(all, viewModel.PhotoTimelineTotalCount);
        Assert.False(viewModel.IsCatalogEmptyStateVisible);

        // The hero's numbers stay the whole library's.
        Assert.Equal(all, viewModel.AssetCount);
    }

    [Fact]
    public async Task Typing_a_camera_applies_once_after_the_pause_and_the_filter_row_hides_the_banner_but_the_import()
    {
        await using var library = await GalleryLibrary.CreateAsync();
        var viewModel = library.ViewModel;
        var loads = 0;
        viewModel.CatalogFiltered += (_, _) => loads++;

        foreach (var text in new[] { "C", "Ca", "Can", "Cano", "Canon" })
        {
            viewModel.CameraFilterText = text;
        }

        await Task.Delay(700);
        await viewModel.WaitForFiltersAppliedAsync();
        Assert.Equal(1, loads);
        Assert.Equal(library.Count(new LibraryCatalogQuery(CameraMake: "Canon")), viewModel.PhotoTimelineTotalCount);

        // The banner (T33) says what the toolbar does not show: with the Filters row closed the camera; open, only an import.
        Assert.True(viewModel.IsCatalogFilterBannerVisible);
        viewModel.IsFilterRowOpen = true;
        Assert.False(viewModel.IsCatalogFilterBannerVisible);
        viewModel.SelectedImportSessionFilter = viewModel.ImportSessionFilters.Single(option => option.ImportSessionId is not null);
        await viewModel.WaitForFiltersAppliedAsync();
        Assert.True(viewModel.IsCatalogFilterBannerVisible);
        Assert.StartsWith("Showing photos from", viewModel.CatalogFilterBannerText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Favorites_and_Recently_Added_have_the_toolbar_without_the_hero()
    {
        await using var library = await GalleryLibrary.CreateAsync();
        var viewModel = library.ViewModel;

        viewModel.NavigateToPage(LibraryShellViewModel.FavoritesNavigation);
        await WaitForIdleAsync(viewModel);
        var favorites = library.Count(new LibraryCatalogQuery(IsFavorite: true));
        Assert.False(viewModel.IsLibraryHeroVisible);
        Assert.True(viewModel.IsCatalogFilterBarVisible);
        Assert.Equal("Favorites", viewModel.LibraryGridTitle);
        Assert.Equal(favorites, viewModel.PhotoTimelineTotalCount);
        // The page's own filter is not a chosen filter: no badge, no "of", no Favorites chip.
        Assert.Equal(0, viewModel.ActiveFilterCount);
        Assert.Equal($"{favorites:N0} items", viewModel.GalleryCountText);
        Assert.False(viewModel.IsFavoritesFilterChipVisible);
        viewModel.SelectMediaFilterCommand.Execute(await ChipAsync(viewModel, "Photos"));
        await viewModel.WaitForFiltersAppliedAsync();
        Assert.Equal(library.Count(new LibraryCatalogQuery(IsFavorite: true, MediaType: MediaType.Photo)), viewModel.PhotoTimelineTotalCount);
        Assert.Equal(1, viewModel.ActiveFilterCount);
        viewModel.ClearFilterChoicesCommand.Execute(null);
        await viewModel.WaitForFiltersAppliedAsync();
        Assert.True(viewModel.FavoriteOnly);
        Assert.Equal(favorites, viewModel.PhotoTimelineTotalCount);

        viewModel.NavigateToPage(LibraryShellViewModel.RecentlyAddedNavigation);
        await WaitForIdleAsync(viewModel);
        Assert.False(viewModel.IsLibraryHeroVisible);
        Assert.True(viewModel.IsCatalogFilterBarVisible);
        Assert.Equal("Recently added", viewModel.LibraryGridTitle);
        Assert.True(viewModel.IsFavoritesFilterChipVisible);
        viewModel.SelectMediaFilterCommand.Execute(await ChipAsync(viewModel, "Videos"));
        await viewModel.WaitForFiltersAppliedAsync();
        Assert.Equal(library.Count(new LibraryCatalogQuery(MediaType: MediaType.Video)), viewModel.PhotoTimelineTotalCount);
    }

    [Fact]
    public void Window_toolbar_sticks_the_highlight_follows_the_scroll_and_the_anchors_are_exact()
        => GalleryWindow.Run(async (window, viewModel, library) =>
        {
            var scroller = window.LibraryScrollViewer;
            var groups = viewModel.TimelineGroups.ToList();
            var loads = 0;
            viewModel.TimelineGroups.CollectionChanged += (_, _) => loads++;
            Assert.True(window.GetGalleryAnchorOffset() is > 100, "the hero is above the gallery");
            var anchor = window.GetGalleryAnchorOffset()!.Value;
            var place = anchor - MainWindow.GalleryToolbarFold;

            // Down through the threshold: All Photos; back up through the hysteresis: Home.
            foreach (var (offset, expected) in new[]
                     {
                         (place - 40, LibraryShellViewModel.HomeNavigation),
                         (place - 1, LibraryShellViewModel.HomeNavigation),
                         (place, LibraryShellViewModel.AllPhotosNavigation),
                         (place + 300, LibraryShellViewModel.AllPhotosNavigation),
                         (place - 3, LibraryShellViewModel.AllPhotosNavigation),
                         (place - 1, LibraryShellViewModel.AllPhotosNavigation),
                         (place - 6, LibraryShellViewModel.HomeNavigation),
                         (place - 2, LibraryShellViewModel.HomeNavigation),
                         (0, LibraryShellViewModel.HomeNavigation)
                     })
            {
                scroller.JumpTo(offset);
                await GalleryWindow.SettleAsync();
                Assert.True(expected == viewModel.ActiveNavigation, $"at {offset:0.0} (anchor {anchor:0.0}): {viewModel.ActiveNavigation}");
                Assert.Equal(MainWindow.GalleryToolbarY(scroller.VerticalOffset is var v ? place - v : 0), window.GalleryToolbarOffset.Y, tolerance: 1);
            }

            Assert.Equal("Pearl Photos — Home", window.Title);

            // All Photos: the start of the grid right under the stuck toolbar; Home: the very top. No reload.
            viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
            await GalleryWindow.SettleAsync();
            Assert.Equal(anchor, scroller.VerticalOffset, tolerance: 1);
            Assert.True(window.IsGalleryToolbarStuck);
            Assert.Equal(LibraryShellViewModel.AllPhotosNavigation, viewModel.ActiveNavigation);
            Assert.Equal("Pearl Photos — All photos", window.Title);
            Assert.Equal(viewModel.CatalogPageOffset, GalleryWindow.TopPosition(window), tolerance: 0.5);
            var toolbarBottom = window.GalleryToolbar.TransformToVisual(scroller).Transform(new Point(0, window.GalleryToolbar.ActualHeight)).Y;
            var gridTop = window.TimelineGroupsControl.TransformToVisual(scroller).Transform(new Point(0, 0)).Y;
            Assert.Equal(toolbarBottom, gridTop, tolerance: 1);

            viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
            await GalleryWindow.SettleAsync();
            Assert.Equal(0, scroller.VerticalOffset, tolerance: 1);
            Assert.False(window.IsGalleryToolbarStuck);
            Assert.Equal(LibraryShellViewModel.HomeNavigation, viewModel.ActiveNavigation);
            Assert.Equal(0, loads);
            Assert.Equal(groups, viewModel.TimelineGroups);

            // A filter chosen while the toolbar is stuck: the start of the filtered grid under it (the hero stays away).
            viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
            await GalleryWindow.SettleAsync();
            scroller.JumpTo(anchor + 2000);
            await GalleryWindow.SettleAsync();
            viewModel.SelectMediaFilterCommand.Execute(await ChipAsync(viewModel, "Videos"));
            await viewModel.WaitForFiltersAppliedAsync();
            await GalleryWindow.SettleAsync();
            Assert.True(window.IsGalleryToolbarStuck);
            Assert.Equal(window.GetGalleryAnchorOffset()!.Value, scroller.VerticalOffset, tolerance: 1);
            Assert.Equal(LibraryShellViewModel.AllPhotosNavigation, viewModel.ActiveNavigation);
        });

    [Fact]
    public void Window_toolbar_stays_at_the_top_after_far_jumps_with_the_day_header_under_it()
        => GalleryWindow.Run(async (window, viewModel, library) =>
        {
            var scroller = window.LibraryScrollViewer;
            foreach (var position in new[] { viewModel.PhotoTimelineTotalCount / 2, viewModel.PhotoTimelineTotalCount - 1, 40 })
            {
                window.PerformanceJumpToIndex(position);
                await GalleryWindow.SettleAsync();
                // A far jump loads another part of the catalog: settled when the view's top stays put.
                for (var wait = 0; wait < 10 && Math.Abs(GalleryWindow.TopPosition(window) - position) > 8; wait++)
                {
                    await GalleryWindow.SettleAsync();
                }

                AssertStuckAtTop(window, $"position {position}");
                Assert.Equal(Visibility.Visible, window.StickyDayHeader.Visibility);
                var headerTop = window.StickyDayHeader.TransformToVisual(scroller).Transform(new Point(0, 0)).Y;
                // Under the toolbar: right below it, or (pushed up by the next day's header) going behind it, never over it.
                Assert.True(headerTop >= window.GalleryTopInset - window.StickyDayHeader.Height - 0.5, $"position {position}: the day header at {headerTop:0.0}, the toolbar's bottom at {window.GalleryTopInset:0.0}");
                Assert.True(Panel.GetZIndex(window.StickyDayHeader) < Panel.GetZIndex(window.GalleryToolbarHost));
                // The view's top (under the toolbar) is where the scrubber says.
                Assert.InRange(GalleryWindow.TopPosition(window), position - 8, position + 8);
            }

            // The Filters row and a selection bar make the stuck toolbar taller: it stays, and the grid rows under it too.
            var before = GalleryWindow.TopPosition(window);
            viewModel.IsFilterRowOpen = true;
            await GalleryWindow.SettleAsync();
            AssertStuckAtTop(window, "Filters open");
            Assert.Equal(before, GalleryWindow.TopPosition(window), tolerance: 0.5);
            Assert.True(window.StickyDayHeader.TransformToVisual(scroller).Transform(new Point(0, 0)).Y >= window.GalleryTopInset - window.StickyDayHeader.Height - 0.5);

            // Favorites: the same toolbar, without the hero.
            viewModel.IsFilterRowOpen = false;
            viewModel.NavigateToPage(LibraryShellViewModel.FavoritesNavigation);
            await GalleryWindow.SettleAsync();
            Assert.Equal(Visibility.Collapsed, window.LibraryHeroActionsPanel.IsVisible ? Visibility.Visible : Visibility.Collapsed);
            scroller.JumpTo(scroller.VerticalOffset + 400);
            await GalleryWindow.SettleAsync();
            AssertStuckAtTop(window, "Favorites");
            Assert.Equal(LibraryShellViewModel.FavoritesNavigation, viewModel.ActiveNavigation);

            // An open album: its header with Back to Albums sticks the same way.
            viewModel.NavigateToPage(LibraryShellViewModel.AlbumsNavigation);
            await viewModel.RefreshAlbumsAsync();
            await viewModel.OpenAlbumAsync(viewModel.Albums.Single());
            await GalleryWindow.SettleAsync();
            Assert.True(window.GalleryToolbarHost.IsVisible);
            Assert.True(window.OpenAlbumActionsButton.IsVisible);
            Assert.False(window.GalleryFiltersButton.IsVisible);
            scroller.JumpTo(600);
            await GalleryWindow.SettleAsync();
            AssertStuckAtTop(window, "album");
            Assert.True(window.OpenAlbumActionsButton.IsVisible);
        });

    [Fact]
    public void Window_capsule_floats_only_when_stuck_holds_the_filter_row_and_the_day_pill_stays_under_it()
        => GalleryWindow.Run(async (window, viewModel, library) =>
        {
            var scroller = window.LibraryScrollViewer;
            Rect Bounds(FrameworkElement element) => element.TransformToVisual(scroller).TransformBounds(new Rect(element.RenderSize));

            // Home under the hero: the same row, without the capsule (nothing floats yet).
            Assert.False(window.IsGalleryToolbarStuck);
            Assert.Equal(0, window.GalleryCapsuleLayer.Opacity, precision: 3);
            Assert.True(window.GalleryTitle.IsVisible && window.GallerySortBox.IsVisible && window.GalleryFiltersButton.IsVisible);

            // Stuck: the glass capsule, 10 px from the top, along the grid's edges, rounded 16, with a neutral shadow.
            window.PerformanceJumpToIndex(viewModel.PhotoTimelineTotalCount / 2);
            for (var wait = 0; wait < 10 && !window.IsGalleryToolbarStuck; wait++)
            {
                await GalleryWindow.SettleAsync();
            }

            await GalleryWindow.SettleAsync();
            Assert.True(window.IsGalleryToolbarStuck);
            Assert.Equal(1, window.GalleryCapsuleLayer.Opacity, precision: 3);
            var capsule = Bounds(window.GalleryCapsule);
            var grid = Bounds(window.TimelineGroupsControl);
            Assert.Equal(10, capsule.Top, tolerance: 0.5);
            Assert.Equal(grid.Left, capsule.Left, tolerance: 1);
            Assert.Equal(grid.Right, capsule.Right, tolerance: 1);
            Assert.Equal(new CornerRadius(16), window.GalleryCapsule.CornerRadius);
            // The shadow: neutral (black, faint) layers under the capsule, no effect to redraw in every scroll frame.
            var shades = window.GalleryCapsuleLayer.Children.OfType<Border>().Where(border => border != window.GalleryCapsule).ToList();
            Assert.NotEmpty(shades);
            Assert.All(shades, shade =>
            {
                var color = Assert.IsType<SolidColorBrush>(shade.Background).Color;
                Assert.True(color.R == 0 && color.G == 0 && color.B == 0 && color.A <= 0.05 * 255, $"shade {color}");
            });
            Assert.Null(window.GalleryCapsule.Effect);
            Assert.NotNull(window.GalleryToolbar.CacheMode);
            Assert.False(window.GalleryCapsule.Background is LinearGradientBrush or RadialGradientBrush);
            var fill = Assert.IsType<SolidColorBrush>(window.GalleryCapsule.Background).Color;
            Assert.InRange(fill.A / 255d, 0.78, 0.9);
            // The row inside it: the title, the count, the sizes, the sort and Filters, on one line.
            var title = Bounds(window.GalleryTitle);
            Assert.True(capsule.Contains(title) && capsule.Contains(Bounds(window.GallerySortBox)) && capsule.Contains(Bounds(window.GalleryFiltersButton)));
            Assert.Equal(title.Top + title.Height / 2, Bounds(window.GalleryFiltersButton).Top + window.GalleryFiltersButton.ActualHeight / 2, tolerance: 3);
            Assert.Equal(18, window.GalleryTitle.FontSize, precision: 1);

            // The day: a small pill under the capsule, not a band across the grid.
            Assert.True(window.StickyDayHeader.IsVisible);
            var pill = Bounds(window.StickyDayPill);
            Assert.True(pill.Width < grid.Width / 2, $"the day pill is {pill.Width:0} wide");
            Assert.True(pill.Top >= capsule.Bottom - 0.5 || Panel.GetZIndex(window.StickyDayHeader) < Panel.GetZIndex(window.GalleryToolbarHost), $"the day pill at {pill.Top:0.0}, the capsule's bottom at {capsule.Bottom:0.0}");

            // Filters open: the row opens inside the same capsule, which grows; the day pill stays under it.
            viewModel.IsFilterRowOpen = true;
            await GalleryWindow.SettleAsync();
            var open = Bounds(window.GalleryCapsule);
            Assert.True(open.Height > capsule.Height + 20);
            Assert.Equal(10, open.Top, tolerance: 0.5);
            Assert.True(open.Contains(Bounds(window.GalleryFilterRow)), "the filter row is inside the capsule");
            Assert.True(window.StickyDayHeader.TransformToVisual(scroller).Transform(new Point(0, 0)).Y >= window.GalleryTopInset - window.StickyDayHeader.Height - 0.5);
            viewModel.IsFilterRowOpen = false;

            // Back to the top: the capsule goes, the row stays where it was.
            scroller.JumpTo(0);
            await GalleryWindow.SettleAsync();
            Assert.False(window.IsGalleryToolbarStuck);
            Assert.Equal(0, window.GalleryCapsuleLayer.Opacity, precision: 3);
            Assert.Null(window.GalleryToolbar.CacheMode);
        });

    [Fact]
    public void Window_sent_to_the_top_stays_there_while_the_page_above_comes_in()
        => GalleryWindow.Run(async (window, viewModel, library) =>
        {
            // T178: the window loaded in the middle of the library (a jump on the scrubber), then the view sent to the very
            // top (Home, the start). The page above the loaded window comes in: the view stays at the top (the page grows
            // there, as T95 keeps the grid) instead of following the photo 40,000 px down; the capsule is not stuck.
            var scroller = window.LibraryScrollViewer;
            window.PerformanceJumpToIndex(viewModel.PhotoTimelineTotalCount / 2);
            for (var wait = 0; wait < 20 && (window.IsTimelineNavigationPending || !window.IsGalleryToolbarStuck); wait++)
            {
                await GalleryWindow.SettleAsync();
            }

            Assert.True(viewModel.CatalogPageOffset > 0, "the loaded window starts in the middle of the library");
            scroller.JumpTo(0);
            for (var wait = 0; wait < 30 && viewModel.CatalogPageOffset > 0; wait++)
            {
                await GalleryWindow.SettleAsync();
            }

            await GalleryWindow.SettleAsync();
            Assert.Equal(0, scroller.VerticalOffset, precision: 1);
            Assert.False(window.IsGalleryToolbarStuck);
            Assert.Equal(0, window.GalleryCapsuleLayer.Opacity, precision: 3);
        });

    /// <summary>
    /// T181: All Photos from another page (Duplicates, Settings) or from Home: the view lands on the grid's anchor and
    /// stays; the strip does not run up by itself while the pages above the loaded window come in. With the loaded window
    /// in the middle of the library (after a jump on the scrubber) and with a fresh one.
    /// </summary>
    [Theory]
    [InlineData(LibraryShellViewModel.DuplicatesPage, true)]
    [InlineData(LibraryShellViewModel.SettingsPage, true)]
    [InlineData(LibraryShellViewModel.HomeNavigation, true)]
    [InlineData(LibraryShellViewModel.DuplicatesPage, false)]
    [InlineData(LibraryShellViewModel.HomeNavigation, false)]
    public void Window_all_photos_lands_on_the_anchor_and_stands(string from, bool windowInTheMiddle)
        => GalleryWindow.Run(async (window, viewModel, library) =>
        {
            var scroller = window.LibraryScrollViewer;
            if (windowInTheMiddle)
            {
                window.PerformanceJumpToIndex(viewModel.PhotoTimelineTotalCount / 2);
                for (var wait = 0; wait < 20 && (window.IsTimelineNavigationPending || !window.IsGalleryToolbarStuck); wait++)
                {
                    await GalleryWindow.SettleAsync();
                }

                Assert.True(viewModel.CatalogPageOffset > 0, "the loaded window starts in the middle of the library");
            }

            viewModel.NavigateToPage(from);
            await GalleryWindow.SettleAsync();
            // The glide as the person sees it (the other window tests jump).
            var motion = SmoothScrollViewer.MotionAllowed;
            SmoothScrollViewer.MotionAllowed = () => true;
            var samples = new List<(double Offset, string? First, double? Anchor)>();
            try
            {
                viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);

            // Watched for 1.5 s: where the view is and the photo at the grid's top.
            for (var tick = 0; tick < 15; tick++)
            {
                await Task.Delay(100);
                await GalleryWindow.SettleAsync();
                samples.Add((scroller.VerticalOffset, window.PerformanceFirstVisible?.AssetId, window.GetGalleryAnchorOffset()));
            }
            }
            finally
            {
                SmoothScrollViewer.MotionAllowed = motion;
            }

            var story = string.Join(" | ", samples.Select(sample => $"{sample.Offset:0}/{sample.Anchor:0} {sample.First}"));

            var last = samples[^1];
            // On the anchor: the grid's first row under the stuck toolbar.
            Assert.True(last.Anchor is { } anchor && Math.Abs(last.Offset - anchor) <= 1, $"on the anchor: {story}");
            Assert.True(window.IsGalleryToolbarStuck, $"stuck at All Photos: {story}");
            // And standing: the last second shows the same photo at the same place.
            Assert.True(samples.Skip(5).All(sample => sample.First == last.First && Math.Abs(sample.Offset - last.Offset) <= 1), $"it stands: {story}");
        });

    [Fact]
    public void Window_filters_opened_at_All_photos_leave_the_first_day_whole_under_the_capsule()
        => GalleryWindow.Run(async (window, viewModel, library) =>
        {
            // T161: All Photos, then Filters opened (or a photo chosen with them open): the capsule grows, and the first
            // day's header is under it, not behind it ("29 March" showed through the glass).
            var scroller = window.LibraryScrollViewer;
            Rect Bounds(FrameworkElement element) => element.TransformToVisual(scroller).TransformBounds(new Rect(element.RenderSize));
            double FirstDayTop()
            {
                var tops = new List<double>();
                void Walk(DependencyObject node)
                {
                    for (var index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
                    {
                        var child = VisualTreeHelper.GetChild(node, index);
                        if (child is PhotoGridRowPresenter { DataContext: PhotoGridDateRow, IsVisible: true } row)
                        {
                            tops.Add(Bounds(row).Top);
                            continue;
                        }

                        Walk(child);
                    }
                }

                Walk(window.TimelineGroupsControl);
                return tops.Min();
            }

            viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
            for (var wait = 0; wait < 10 && !window.IsGalleryToolbarStuck; wait++)
            {
                await GalleryWindow.SettleAsync();
            }

            Assert.True(window.IsGalleryToolbarStuck);
            var closed = Bounds(window.GalleryCapsule);
            Assert.True(FirstDayTop() >= closed.Bottom - 0.5, $"closed: the first day at {FirstDayTop():0.0}, the capsule's bottom at {closed.Bottom:0.0}");

            viewModel.IsFilterRowOpen = true;
            await GalleryWindow.SettleAsync();
            await GalleryWindow.SettleAsync();
            var open = Bounds(window.GalleryCapsule);
            Assert.True(open.Height > closed.Height + 20);
            Assert.True(FirstDayTop() >= open.Bottom - 0.5, $"open: the first day at {FirstDayTop():0.0}, the capsule's bottom at {open.Bottom:0.0}");

            // A photo chosen with Filters open: still the same.
            if (viewModel.TimelineGroups.SelectMany(group => group.Items).FirstOrDefault() is { } first)
            {
                await viewModel.SelectAssetAsync(first);
                await GalleryWindow.SettleAsync();
                await GalleryWindow.SettleAsync();
                Assert.True(FirstDayTop() >= Bounds(window.GalleryCapsule).Bottom - 0.5, $"chosen: the first day at {FirstDayTop():0.0}");
            }

            viewModel.IsFilterRowOpen = false;

            // At 1280 x 720 from Home: All Photos with Filters opened at once, a photo chosen (the details narrow the grid).
            window.Width = 1280;
            window.Height = 720;
            viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
            await GalleryWindow.SettleAsync();
            viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
            viewModel.IsFilterRowOpen = true;
            await GalleryWindow.SettleAsync();
            await GalleryWindow.SettleAsync();
            Assert.True(FirstDayTop() >= Bounds(window.GalleryCapsule).Bottom - 0.5, $"1280, open at once: the first day at {FirstDayTop():0.0}, the capsule's bottom at {Bounds(window.GalleryCapsule).Bottom:0.0}");
            if (viewModel.TimelineGroups.SelectMany(group => group.Items).FirstOrDefault() is { } again)
            {
                await viewModel.SelectAssetAsync(again);
                await GalleryWindow.SettleAsync();
                await GalleryWindow.SettleAsync();
                Assert.True(FirstDayTop() >= Bounds(window.GalleryCapsule).Bottom - 0.5, $"1280, chosen: the first day at {FirstDayTop():0.0}, the capsule's bottom at {Bounds(window.GalleryCapsule).Bottom:0.0}");
            }

            // The window made wider and narrower again: the Filters row wraps or not, the capsule's height changes with it.
            foreach (var (width, height) in new[] { (1920d, 1080d), (1280d, 720d) })
            {
                window.Width = width;
                window.Height = height;
                await GalleryWindow.SettleAsync();
                await GalleryWindow.SettleAsync();
                Assert.True(FirstDayTop() >= Bounds(window.GalleryCapsule).Bottom - 0.5, $"{width}: the first day at {FirstDayTop():0.0}, the capsule's bottom at {Bounds(window.GalleryCapsule).Bottom:0.0}");
            }

            viewModel.IsFilterRowOpen = false;
        });

    [Fact]
    public void Window_month_bubble_never_covers_the_hero_the_toolbar_or_a_day_header()
        => GalleryWindow.Run(async (window, viewModel, library) =>
        {
            var scroller = window.LibraryScrollViewer;
            var scrubber = window.YearScrubber;
            var scale = System.Windows.Media.VisualTreeHelper.GetDpi(window).DpiScaleY;

            // Home at the top: the hero and the toolbar fill the top; the bubble is below them or not shown.
            scroller.JumpTo(0);
            await GalleryWindow.SettleAsync();
            scrubber.ShowPosition(window.PerformanceCatalogPosition, byUser: true);
            scrubber.FlushThumbMove();
            var toolbarBottom = window.GalleryToolbar.TransformToVisual(scroller).Transform(new Point(0, window.GalleryToolbar.ActualHeight)).Y;
            Assert.True(scrubber.IsBubbleHidden || BubbleRect(window).Top >= toolbarBottom - 0.5, $"bubble at {BubbleRect(window).Top:0.0}, toolbar bottom {toolbarBottom:0.0}");

            // Through the library: never over the sticky day header or a day header in the grid, always on whole pixels.
            window.PerformanceJumpToIndex(viewModel.PhotoTimelineTotalCount / 3);
            await GalleryWindow.SettleAsync();
            var checkedPlaces = 0;
            for (var step = 0; step < 40; step++)
            {
                scroller.JumpTo(scroller.VerticalOffset + 23);
                await GalleryWindow.SettleAsync();
                scrubber.ShowPosition(window.PerformanceCatalogPosition, byUser: true);
                scrubber.FlushThumbMove();
                if (scrubber.IsBubbleHidden)
                {
                    continue;
                }

                checkedPlaces++;
                var bubble = BubbleRect(window);
                Assert.True(Math.Abs((bubble.Top * scale) - Math.Round(bubble.Top * scale)) < 0.01, $"bubble at {bubble.Top} is off the device pixels");
                Assert.True(bubble.Top >= window.GalleryTopInset - 0.5, "under the toolbar");
                if (window.StickyDayHeader.IsVisible)
                {
                    var sticky = window.StickyDayHeader.TransformToVisual(scroller).TransformBounds(new Rect(window.StickyDayHeader.RenderSize));
                    Assert.False(bubble.IntersectsWith(Shrink(sticky)), $"step {step}: bubble {bubble} over the sticky header {sticky}");
                }

                foreach (var (element, item) in window.PhotoRowsPanel!.RealizedRows)
                {
                    if (item is PhotoGridDateRow && element.IsVisible)
                    {
                        var header = element.TransformToVisual(scroller).TransformBounds(new Rect(element.RenderSize));
                        Assert.False(bubble.IntersectsWith(Shrink(header)), $"step {step}: bubble {bubble} over the day header {header}");
                    }
                }
            }

            Assert.True(checkedPlaces > 20, $"the bubble showed only {checkedPlaces} times");
        });

    [Fact]
    public void Window_badges_and_tile_size_toggles_are_not_clipped()
        => GalleryWindow.Run(async (window, viewModel, library) =>
        {
            // A video's badge: inside its tile, its label at full width.
            viewModel.SelectMediaFilterCommand.Execute(await ChipAsync(viewModel, "Videos"));
            await viewModel.WaitForFiltersAppliedAsync();
            await GalleryWindow.SettleAsync();
            var badges = 0;
            foreach (var badge in FindAll<Border>(window.TimelineGroupsControl).Where(border => border.Name == "MediaBadge" && border.IsVisible))
            {
                var tile = FindAncestor<System.Windows.Controls.Button>(badge)!;
                var bounds = badge.TransformToVisual(tile).TransformBounds(new Rect(badge.RenderSize));
                Assert.True(bounds.Left >= 0 && bounds.Right <= tile.ActualWidth && bounds.Top >= 0, $"badge {bounds} on a {tile.ActualWidth}×{tile.ActualHeight} tile");
                foreach (var label in FindAll<TextBlock>(badge).Where(text => text.IsVisible))
                {
                    Assert.True(label.ActualWidth >= label.DesiredSize.Width - 0.5, $"'{label.Text}' is cut ({label.ActualWidth} of {label.DesiredSize.Width})");
                }

                badges++;
            }

            Assert.True(badges > 0, "no video badge on screen");

            // The tile-size toggles: the chosen pill and the track inside the toolbar's row.
            var row = window.GalleryHeaderRow;
            foreach (var toggle in FindAll<System.Windows.Controls.Primitives.ToggleButton>(row).Where(button => button.IsVisible && button.Parent is StackPanel))
            {
                var bounds = toggle.TransformToVisual(row).TransformBounds(new Rect(toggle.RenderSize));
                Assert.True(bounds.Top >= -0.5 && bounds.Bottom <= row.ActualHeight + 0.5, $"toggle {bounds} in a {row.ActualHeight} px row");
            }
        });

    /// <summary>The month bubble as drawn (its move included), in the photo scroller's coordinates.</summary>
    private static Rect BubbleRect(MainWindow window)
    {
        var bubble = (FrameworkElement)window.YearScrubber.Template.FindName("PART_Bubble", window.YearScrubber);
        return bubble.TransformToVisual(window.LibraryScrollViewer).TransformBounds(new Rect(bubble.RenderSize));
    }

    private static Rect Shrink(Rect rect) => new(rect.X, rect.Y + 1, Math.Max(0, rect.Width), Math.Max(0, rect.Height - 2));

    private static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var found in FindAll<T>(child))
            {
                yield return found;
            }
        }
    }

    private static T? FindAncestor<T>(DependencyObject element) where T : DependencyObject
    {
        for (var current = System.Windows.Media.VisualTreeHelper.GetParent(element); current is not null; current = System.Windows.Media.VisualTreeHelper.GetParent(current))
        {
            if (current is T match)
            {
                return match;
            }
        }

        return null;
    }

    private static void AssertStuckAtTop(MainWindow window, string where)
    {
        Assert.True(window.IsGalleryToolbarStuck, where);
        Assert.Equal(-MainWindow.GalleryToolbarFold, window.GalleryToolbarOffset.Y, tolerance: 0.01);
        var top = window.GalleryToolbar.TransformToVisual(window.LibraryScrollViewer).Transform(new Point(0, 0)).Y;
        Assert.Equal(-MainWindow.GalleryToolbarFold, top, tolerance: 0.5);
        Assert.True(window.GalleryToolbar.IsVisible, where);
    }

    /// <summary>
    /// A type chip once its counts are in (they come after a load and may add or take away the Raw chip; without a UI
    /// thread, as here, that happens on another thread).
    /// </summary>
    private static async Task<MediaFilterChipViewModel> ChipAsync(LibraryShellViewModel viewModel, string label)
    {
        await viewModel.WaitForMediaFilterCountsAsync();
        return viewModel.MediaFilterChips.ToArray().Single(chip => chip.Label == label);
    }

    private static Func<Task> Set(Action set) => () =>
    {
        set();
        return Task.CompletedTask;
    };

    private static LibraryCatalogQuery TodayQuery()
    {
        var (from, to) = DateFilterOption.Defaults.Single(option => option.Kind == DateFilterKind.Today).Resolve(DateTimeOffset.UtcNow);
        return new LibraryCatalogQuery(DateFromUtc: from, DateToUtc: to);
    }

    private static async Task WaitForIdleAsync(LibraryShellViewModel viewModel)
    {
        // A page's own load does not make Pearl busy (T91): it is waited for itself.
        await viewModel.PageLoad;
        for (var attempt = 0; attempt < 400 && viewModel.IsBusy; attempt++)
        {
            await Task.Delay(10);
        }

        await viewModel.WaitForFiltersAppliedAsync();
    }

    /// <summary>
    /// A synthetic library (photos, videos, raw files, Live Photos, favorites, one album, one import) with a few photos
    /// given a camera, a location and today's date, and one import's items partly skipped, so every filter narrows.
    /// </summary>
    private sealed class GalleryLibrary : IAsyncDisposable
    {
        private GalleryLibrary(LibraryPaths paths, LibraryShellViewModel viewModel, string importSessionId)
        {
            Paths = paths;
            ViewModel = viewModel;
            ImportSessionId = importSessionId;
        }

        public LibraryPaths Paths { get; }

        public LibraryShellViewModel ViewModel { get; }

        public string ImportSessionId { get; }

        public static async Task<GalleryLibrary> CreateAsync(bool open = true)
        {
            var root = TestLibraryFactory.CreateTempLibraryPath();
            await new SyntheticLibraryBuilder().CreateAsync(root, assetCount: 420, options: new SyntheticLibraryOptions(LivePhotoEvery: 9, AlbumSize: 60));
            var paths = LibraryPaths.FromRoot(root);
            string sessionId;
            await using (var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False"))
            {
                await connection.OpenAsync();
                var ids = new List<string>();
                await using (var command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT id FROM assets ORDER BY original_filename;";
                    await using var reader = await command.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        ids.Add(reader.GetString(0));
                    }
                }

                await using (var command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT id FROM import_sessions LIMIT 1;";
                    sessionId = (string)(await command.ExecuteScalarAsync())!;
                }

                var now = DateTimeOffset.UtcNow.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
                for (var index = 0; index < ids.Count; index++)
                {
                    var camera = index % 5 == 0;
                    var gps = index % 7 == 0;
                    if (camera || gps)
                    {
                        await using var insert = connection.CreateCommand();
                        insert.CommandText = "INSERT INTO asset_metadata (asset_id, camera_make, camera_model, gps_lat, gps_lon) VALUES ($id, $make, $model, $lat, $lon);";
                        insert.Parameters.AddWithValue("$id", ids[index]);
                        insert.Parameters.AddWithValue("$make", camera ? "Canon" : "Apple");
                        insert.Parameters.AddWithValue("$model", camera ? "EOS R6" : "iPhone 15 Pro");
                        insert.Parameters.AddWithValue("$lat", gps ? 52.37 : DBNull.Value);
                        insert.Parameters.AddWithValue("$lon", gps ? 4.89 : DBNull.Value);
                        await insert.ExecuteNonQueryAsync();
                    }

                    if (index % 11 == 3)
                    {
                        await using var update = connection.CreateCommand();
                        update.CommandText = "UPDATE assets SET taken_at_utc = $now WHERE id = $id;";
                        update.Parameters.AddWithValue("$now", now);
                        update.Parameters.AddWithValue("$id", ids[index]);
                        await update.ExecuteNonQueryAsync();
                    }

                    if (index % 3 == 1)
                    {
                        await using var skip = connection.CreateCommand();
                        skip.CommandText = "UPDATE import_session_items SET status = 'Skipped' WHERE asset_id = $id;";
                        skip.Parameters.AddWithValue("$id", ids[index]);
                        await skip.ExecuteNonQueryAsync();
                    }
                }
            }

            var viewModel = new LibraryShellViewModel();
            if (open)
            {
                await viewModel.OpenLibraryAsync(root);
                viewModel.UpdatePhotoGridWidth(1200);
                await viewModel.WaitForMediaFilterCountsAsync();
            }

            return new GalleryLibrary(paths, viewModel, sessionId);
        }

        /// <summary>How many the catalog shows for <paramref name="query"/> (straight from the catalog service).</summary>
        public long Count(LibraryCatalogQuery query)
            => new LibraryCatalogService().GetDateTimelineAsync(Paths, query with { Limit = 1 }).GetAwaiter().GetResult().Sum(entry => entry.ItemCount);

        public async ValueTask DisposeAsync()
        {
            await Task.Delay(50);
            TestLibraryFactory.DeleteTempLibrary(Paths.Root);
        }

        internal static Task<GalleryLibrary> CreateClosedAsync() => CreateAsync(open: false);
    }

    /// <summary>The main window with a real library, off screen, on its own STA thread (motion off: scrolls land at once).</summary>
    private static class GalleryWindow
    {
        public static void Run(Func<MainWindow, LibraryShellViewModel, GalleryLibrary, Task> test)
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                var frame = new DispatcherFrame();
                _ = RunAsync().ContinueWith(_ => frame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext());
                Dispatcher.PushFrame(frame);
                dispatcher.InvokeShutdown();

                async Task RunAsync()
                {
                    var motion = SmoothScrollViewer.MotionAllowed;
                    SmoothScrollViewer.MotionAllowed = () => false;
                    MainWindow? window = null;
                    GalleryLibrary? library = null;
                    try
                    {
                        EnsureApplicationResources();
                        library = await GalleryLibrary.CreateClosedAsync();
                        window = new MainWindow
                        {
                            DataContext = library.ViewModel,
                            Width = 1500,
                            Height = 900,
                            WindowStartupLocation = WindowStartupLocation.Manual,
                            Left = -20_000,
                            Top = -20_000,
                            ShowActivated = false,
                            ShowInTaskbar = false
                        };
                        window.Show();
                        await library.ViewModel.OpenLibraryAsync(library.Paths.Root);
                        await SettleAsync();
                        await library.ViewModel.WaitForMediaFilterCountsAsync();
                        await test(window, library.ViewModel, library);
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                    }
                    finally
                    {
                        window?.Close();
                        if (library is not null)
                        {
                            await library.DisposeAsync();
                        }

                        SmoothScrollViewer.MotionAllowed = motion;
                    }
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromMinutes(3)), "the window test did not finish");
            if (failure is not null)
            {
                throw new Xunit.Sdk.XunitException(failure.ToString());
            }
        }

        /// <summary>Layout, the window's queued work and the catalog's background loads are done.</summary>
        public static async Task SettleAsync()
        {
            for (var pass = 0; pass < 4; pass++)
            {
                await Task.Delay(40);
                await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            }
        }

        /// <summary>The catalog position at the top of the grid's visible part (under the toolbar).</summary>
        public static double TopPosition(MainWindow window) => window.PerformanceCatalogPosition;

        private static void EnsureApplicationResources()
        {
            var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            foreach (var (key, source) in new[]
                     {
                         ("HighTextBrush", "Themes/PearlGlassBrushes.xaml"),
                         ("PearlFontFamily", "Themes/PearlTypography.xaml"),
                         ("PearlLightCardStyle", "Themes/PearlComponents.xaml")
                     })
            {
                if (app.TryFindResource(key) is null)
                {
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/PearlPhotos.Desktop;component/{source}", UriKind.Relative) });
                }
            }

            app.Resources["BoolToVisibility"] = app.TryFindResource("BoolToVisibility") ?? new BooleanToVisibilityConverter();
            app.Resources["PageEqualsConverter"] = app.TryFindResource("PageEqualsConverter") ?? new PageEqualsConverter();
            app.Resources["PhotoTileWidthConverter"] = app.TryFindResource("PhotoTileWidthConverter") ?? new PhotoTileWidthConverter();
            app.Resources["FillWhenTrue"] = app.TryFindResource("FillWhenTrue") ?? new IconVariantConverter();
        }
    }
}
