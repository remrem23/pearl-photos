using System.Text.RegularExpressions;
using PearlPhotos.Desktop;

namespace PearlPhotos.Tests;

/// <summary>
/// One page shell (D15, T24): every page starts with PageHeader at the same left edge, the right-hand panel has one width
/// (a theme resource), and pages with nothing to show use EmptyState.
/// </summary>
public sealed class PageShellTests
{
    [Fact]
    public void Every_page_starts_with_a_page_header()
    {
        var main = ReadDesktop("MainWindow.xaml");
        foreach (var title in new[]
                 {
                     "Albums", "Trash", "Import history", "Library health", "Settings"
                 })
        {
            Assert.Matches($@"<desktop:PageHeader[^>]*\sTitle=""{Regex.Escape(title)}""", main);
        }

        // Home, All Photos, Recently Added, Favorites, search and an open album: the gallery's capsule (T41, T44), with the
        // page's title at 18 px and no icon tile.
        Assert.Matches(@"x:Name=""GalleryTitle""\s+Style=""\{StaticResource PearlSectionTitleStyle\}""\s+Text=""\{Binding LibraryGridTitle\}""", main);
        Assert.Matches(@"x:Name=""AlbumTitle""\s+Style=""\{StaticResource PearlSectionTitleStyle\}""\s+Text=""\{Binding AlbumsPageTitle\}""", main);
        Assert.DoesNotContain("GalleryIconTile", main, StringComparison.Ordinal);

        // Import pages start with ImportPageLayout, whose template is a PageHeader (T32a, T32b).
        Assert.Matches(@"<desktop:ImportPageLayout[^>]*\sTitle=""Import from folder""", main);
        Assert.Matches(@"<desktop:ImportPageLayout[^>]*\sTitle=""Import from iPhone""", ReadDesktop("Views", "IPhoneImportView.xaml"));

        // No page builds its own title any more: what is left of the page title style is the sidebar's app name, the
        // recovery card. Settings (T26) and Library Health (T27) have their PageHeader.
        var ownTitles = Regex.Matches(main, @"<TextBlock Style=""\{StaticResource PearlPageTitleStyle\}"" Text=""([^""]+)""")
            .Select(match => match.Groups[1].Value)
            .ToList();
        Assert.Equal(["Pearl Photos", "{Binding RecoveryTitle}"], ownTitles);
        Assert.Matches(@"<desktop:PageHeader Grid.Row=""0""\s+Icon=""Settings""\s+Title=""Settings""", main);
    }

    [Fact]
    public void Pages_have_one_left_edge_and_one_side_panel_width()
    {
        var main = ReadDesktop("MainWindow.xaml");
        var iphone = ReadDesktop("Views", "IPhoneImportView.xaml");
        var components = ReadDesktop("Themes", "PearlComponents.xaml");

        Assert.Contains("<GridLength x:Key=\"PearlSidePanelWidth\">308</GridLength>", components);
        // Library (details) and Trash (item). The import pages have no side panel (Folder Import since T32a, iPhone Import
        // since T32b): their few facts are in the action bar.
        // (The library's column folds away on an empty page, T54: its width is set by a style.)
        Assert.Equal(2, Regex.Matches(main, @"<ColumnDefinition Width=""\{StaticResource PearlSidePanelWidth\}"" />|<Setter Property=""Width"" Value=""\{StaticResource PearlSidePanelWidth\}"" />").Count);
        Assert.DoesNotContain("PearlSidePanelWidth", iphone, StringComparison.Ordinal);
        // The panels' old widths (Library 308, Folder Import 290, Trash 300, iPhone Import 300) are gone. Settings keeps
        // its own side column (narrowed by code at compact widths); iPhone Import's 270 px Source Status column is a card.
        Assert.DoesNotMatch(@"<ColumnDefinition Width=""(290|300|308)"" />", main);
        foreach (var xaml in new[] { main, iphone })
        {
            // No page centred in a MaxWidth column (Albums was, at 1180; iPhone Import at 1480).
            Assert.DoesNotMatch(@"MaxWidth=""\d{4}""", xaml);
        }

        Assert.DoesNotContain("new GridLength(300)", ReadDesktop("Views", "IPhoneImportView.xaml.cs"), StringComparison.Ordinal);
        // Content starts at the page's left edge (Trash and Folder Import had 4 px of their own).
        Assert.DoesNotContain("<Grid Grid.Column=\"0\" Margin=\"4,0,32,0\">", main);
        Assert.DoesNotContain("<StackPanel Margin=\"4,0,14,0\">", main);
    }

    [Fact]
    public void Empty_pages_and_panels_use_the_empty_state()
    {
        var main = ReadDesktop("MainWindow.xaml");
        var iphone = ReadDesktop("Views", "IPhoneImportView.xaml");
        foreach (var title in new[]
                 {
                     "{Binding CatalogEmptyTitle}", // empty library, no favorites, nothing recent, no search results
                     "This album is empty", "No albums yet", "Trash is empty", "No imports yet"
                 })
        {
            Assert.Matches($@"<desktop:EmptyState[^>]*\sTitle=""{Regex.Escape(title)}""", main);
        }

        // Folder Import starts with a small hero instead (the folder illustration, Choose Folder, the library's folders):
        // the page is a task's first step, not a list with nothing in it (T32a).
        Assert.Contains("Text=\"Add a folder of photos\"", main, StringComparison.Ordinal);
        Assert.Contains("Source=\"{StaticResource PearlFolderIllustration}\"", main, StringComparison.Ordinal);

        // iPhone Import too: its start shows how to connect as three step cards, with one button (T32b).
        Assert.Contains("Text=\"Connect with a USB cable\"", iphone, StringComparison.Ordinal);
        Assert.DoesNotContain("<desktop:EmptyState", iphone, StringComparison.Ordinal);
        // The large duotone icon belongs to EmptyState only (its template); pages do not draw their own.
        foreach (var xaml in new[] { main, iphone })
        {
            Assert.DoesNotMatch(@"<desktop:PearlIcon[^>]*Variant=""Duotone""[^>]*Size=""40""", xaml);
        }

        Assert.DoesNotContain("CatalogPageStatus", main);
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task The_grid_empty_state_says_what_is_missing_and_what_to_do()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var viewModel = new LibraryShellViewModel();
        try
        {
            await viewModel.OpenLibraryAsync(root);
            viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
            Assert.True(viewModel.IsCatalogEmptyStateVisible);
            Assert.Equal("No photos yet", viewModel.CatalogEmptyTitle);
            Assert.Equal("Import from folder", viewModel.CatalogEmptyActionText);
            Assert.Same(viewModel.NavigateCommand, viewModel.CatalogEmptyActionCommand);
            Assert.Equal(PearlIconKind.Photos, viewModel.CatalogEmptyIcon);
            Assert.Equal(PearlIconKind.Photos, viewModel.LibraryGridIcon);

            viewModel.NavigateToPage(LibraryShellViewModel.FavoritesNavigation);
            Assert.False(viewModel.IsCatalogNarrowedByUser);
            Assert.Equal("No favorites yet", viewModel.CatalogEmptyTitle);
            Assert.Null(viewModel.CatalogEmptyActionText);
            Assert.Equal(PearlIconKind.Heart, viewModel.LibraryGridIcon);

            viewModel.SearchText = "beach";
            Assert.True(viewModel.IsCatalogNarrowedByUser);
            Assert.Equal("No photos match these filters", viewModel.CatalogEmptyTitle);
            Assert.Contains("beach", viewModel.CatalogEmptyText, StringComparison.Ordinal);
            Assert.Equal("Clear filters", viewModel.CatalogEmptyActionText);
            Assert.Same(viewModel.ClearFiltersCommand, viewModel.CatalogEmptyActionCommand);
            Assert.Equal(PearlIconKind.Search, viewModel.CatalogEmptyIcon);

            // Home is the top of the same page (T41): the search stays, and so does its empty state under the hero.
            viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
            Assert.True(viewModel.IsCatalogEmptyStateVisible);
            Assert.Equal("No photos match these filters", viewModel.CatalogEmptyTitle);
            viewModel.SearchText = "";
            Assert.Equal("No photos yet", viewModel.CatalogEmptyTitle);
            Assert.True(viewModel.HasNoImportSourcePath);
            Assert.True(viewModel.HasNoImportHistory);
        }
        finally
        {
            await viewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public void The_viewer_shows_scrollbars_only_when_zoomed_in_past_fit()
    {
        var viewer = ReadDesktop("ViewerWindow.xaml");
        Assert.Contains("<DataTrigger Binding=\"{Binding IsZoomedBeyondFit}\" Value=\"True\">", viewer);
        Assert.Contains("<Setter Property=\"VerticalScrollBarVisibility\" Value=\"Disabled\" />", viewer);
        Assert.DoesNotContain("<ScrollViewer HorizontalScrollBarVisibility=\"Auto\"\n                              VerticalScrollBarVisibility=\"Auto\"", viewer.Replace("\r\n", "\n"), StringComparison.Ordinal);

        var viewModel = new ViewerViewModel(new DesktopLibraryCoordinator(), PearlPhotos.Core.LibraryPaths.FromRoot(Path.GetTempPath()), new PearlPhotos.Core.LibraryCatalogQuery());
        Assert.False(viewModel.IsZoomedBeyondFit);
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
}
