using System.Windows.Controls;
using System.Windows.Input;
using PearlPhotos.Desktop;

namespace PearlPhotos.Tests;

/// <summary>
/// Ctrl+F focuses the search box from anywhere in the main window (the "Ctrl K" hint is gone); it never takes another
/// text field's Ctrl+F, and Esc, Enter and the other keys keep their meaning.
/// </summary>
public sealed class SearchShortcutTests
{
    [Fact]
    public void Ctrl_F_goes_to_search_unless_another_text_field_has_the_keyboard()
    {
        RunOnSta(() =>
        {
            var search = new TextBox();
            var otherField = new TextBox();
            var button = new Button();
            var editableCombo = new ComboBox { IsEditable = true };

            Assert.True(MainWindow.ShouldFocusSearch(Key.F, ModifierKeys.Control, null, search));
            Assert.True(MainWindow.ShouldFocusSearch(Key.F, ModifierKeys.Control, button, search));
            Assert.True(MainWindow.ShouldFocusSearch(Key.F, ModifierKeys.Control, new ListBoxItem(), search));
            // Already in the search box: Ctrl+F selects its text again.
            Assert.True(MainWindow.ShouldFocusSearch(Key.F, ModifierKeys.Control, search, search));

            Assert.False(MainWindow.ShouldFocusSearch(Key.F, ModifierKeys.Control, otherField, search));
            Assert.False(MainWindow.ShouldFocusSearch(Key.F, ModifierKeys.Control, new PasswordBox(), search));
            Assert.False(MainWindow.ShouldFocusSearch(Key.F, ModifierKeys.Control, editableCombo, search));
        });
    }

    [Theory]
    [InlineData(Key.F, ModifierKeys.None)]
    [InlineData(Key.F, ModifierKeys.Control | ModifierKeys.Shift)]
    [InlineData(Key.F, ModifierKeys.Alt)]
    [InlineData(Key.K, ModifierKeys.Control)]
    [InlineData(Key.Escape, ModifierKeys.None)]
    [InlineData(Key.Enter, ModifierKeys.None)]
    [InlineData(Key.Enter, ModifierKeys.Control)]
    [InlineData(Key.Down, ModifierKeys.None)]
    [InlineData(Key.A, ModifierKeys.Control)]
    public void Other_keys_are_never_taken_by_the_search_shortcut(Key key, ModifierKeys modifiers)
    {
        RunOnSta(() => Assert.False(MainWindow.ShouldFocusSearch(key, modifiers, null, new TextBox())));
    }

    [Fact]
    public void Main_window_has_no_Ctrl_K_hint_and_the_search_tooltip_names_Ctrl_F()
    {
        var root = FindRepositoryRoot();
        var xaml = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        var code = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "MainWindow.xaml.cs"));

        Assert.Contains("ToolTip=\"Search (Ctrl+F)\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Text=\"Ctrl\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Text=\"K\"", xaml, StringComparison.Ordinal);
        // The shortcut runs before the window's other key handling, and Esc keeps clearing the selection.
        Assert.Contains("ShouldFocusSearch(e.Key, Keyboard.Modifiers, Keyboard.FocusedElement, SearchTextBox)", code, StringComparison.Ordinal);
        Assert.Contains("if (e.Key == Key.Escape && DataContext is LibraryShellViewModel viewModel)", code, StringComparison.Ordinal);
        // Enter in the search box still applies the search; Enter elsewhere still opens the selected photo.
        Assert.Contains("<KeyBinding Key=\"Enter\" Command=\"{Binding ApplyFiltersCommand}\" />", xaml, StringComparison.Ordinal);
        Assert.Contains("Command=\"{Binding OpenSelectedViewerCommand}\"", xaml, StringComparison.Ordinal);
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task Searching_from_a_page_without_the_grid_shows_the_results_in_All_Photos()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var viewModel = new LibraryShellViewModel();
            await viewModel.OpenLibraryAsync(paths.Root);
            viewModel.NavigateToPage(LibraryShellViewModel.TrashPage);
            viewModel.SearchText = "IMG";

            await viewModel.ApplyFiltersAsync();

            Assert.True(viewModel.IsLibraryPage);
            Assert.Equal(LibraryShellViewModel.AllPhotosNavigation, viewModel.ActiveNavigation);
            Assert.Equal("IMG", viewModel.SearchText);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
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
