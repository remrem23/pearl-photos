using System.Xml.Linq;

namespace PearlPhotos.Tests;

public sealed class ShellPolishH55Tests
{
    [Fact]
    public void Details_scroll_host_reserves_a_gutter_outside_metadata_content()
    {
        var document = LoadMainWindow();
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var scrollViewer = document
            .Descendants(presentation + "ScrollViewer")
            .Single(element => (string?)element.Attribute(x + "Name") == "AssetDetailsScrollViewer");

        Assert.Equal("Auto", (string?)scrollViewer.Attribute("VerticalScrollBarVisibility"));
        Assert.Equal("Disabled", (string?)scrollViewer.Attribute("HorizontalScrollBarVisibility"));
        Assert.Equal("Stretch", (string?)scrollViewer.Attribute("HorizontalContentAlignment"));
        Assert.Equal("0,0,14,0", (string?)scrollViewer.Attribute("Padding"));
        Assert.Contains(
            scrollViewer.Descendants(presentation + "StackPanel"),
            element => (string?)element.Attribute(x + "Name") == "AssetDetailsScrollContent");
    }

    [Fact]
    public void Native_caption_owns_the_top_drag_region_and_controls_remain_interactive()
    {
        var root = FindRepositoryRoot();
        var xaml = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        var codeBehind = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "MainWindow.xaml.cs"));

        Assert.Contains("CaptionHeight=\"80\"", xaml);
        Assert.DoesNotContain("MouseLeftButtonDown=\"TitleBar_MouseLeftButtonDown\"", xaml);
        Assert.DoesNotContain("TitleBar_MouseLeftButtonDown", codeBehind);
        Assert.DoesNotContain("DragMove()", codeBehind);
        Assert.Contains("x:Name=\"SearchTextBox\"", xaml);
        Assert.True(CountOccurrences(xaml, "shell:WindowChrome.IsHitTestVisibleInChrome=\"True\"") >= 5);
        Assert.Contains("Click=\"MinimizeButton_Click\"", xaml);
        Assert.Contains("Click=\"MaximizeRestoreButton_Click\"", xaml);
        Assert.Contains("Click=\"CloseButton_Click\"", xaml);
    }

    [Fact]
    public void Taskbar_safe_maximize_hook_remains_wired()
    {
        var root = FindRepositoryRoot();
        var codeBehind = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "MainWindow.xaml.cs"));

        Assert.Contains("WmGetMinMaxInfo", codeBehind);
        Assert.Contains("WindowWorkAreaCalculator.Calculate", codeBehind);
        Assert.Contains("hwndSource?.AddHook(WindowProc)", codeBehind);
    }

    [Theory]
    [InlineData("PeopleNavItem", "PeoplePage")]
    [InlineData("PlacesNavItem", "PlacesPage")]
    public void People_and_Places_are_real_destinations_of_the_menu_now(string name, string page)
    {
        // T201, T206: the two menu items that said "Later" lead to their pages.
        var document = LoadMainWindow();
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace markup = "http://schemas.microsoft.com/winfx/2006/xaml";
        var item = document.Descendants(presentation + "RadioButton").Single(element => (string?)element.Attribute(markup + "Name") == name);
        Assert.Null(item.Attribute("IsEnabled"));
        Assert.Equal("{Binding NavigateCommand}", (string?)item.Attribute("Command"));
        Assert.Contains(page, (string?)item.Attribute("CommandParameter"), StringComparison.Ordinal);
    }

    [Fact]
    public void Unimplemented_actions_are_not_presented_as_active_buttons()
    {
        var document = LoadMainWindow();
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

        Assert.DoesNotContain(
            document.Descendants(presentation + "Button"),
            button => button.Descendants(presentation + "TextBlock")
                .Any(text => (string?)text.Attribute("Text") == "{Binding AssetDetails.LivePhotoPlaybackStatus}"));
        Assert.Contains(
            document.Descendants(presentation + "TextBlock"),
            text => (string?)text.Attribute("Text") == "{Binding AssetDetails.LivePhotoPlaybackStatus}");

        // T175: "?" works now: a short menu (the user guide, last "Support the author"), no longer a disabled "later".
        var helpButton = document.Descendants(presentation + "Button").Single(button => (string?)button.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) == "HelpButton");
        Assert.Null(helpButton.Attribute("IsEnabled"));
        var items = helpButton.Descendants(presentation + "MenuItem").ToList();
        Assert.Equal("{Binding OpenUserGuideCommand}", (string?)items[0].Attribute("Command"));
        Assert.Equal("{Binding SupportAuthorCommand}", (string?)items[^1].Attribute("Command"));
    }

    [Fact]
    public void Onboarding_and_panels_do_not_present_working_features_as_future()
    {
        var root = FindRepositoryRoot();
        var mainWindow = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        var shell = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "ViewModels", "LibraryShellViewModel.FirstRun.cs"));
        var details = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "ViewModels", "AssetDetailsPanelViewModel.cs"));

        // iPhone import and Live Photo playback are working parts of the product.
        Assert.DoesNotContain("iPhone import comes later", mainWindow, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("playback is not available", details, StringComparison.OrdinalIgnoreCase);
        // The empty library's Home offers it as a way to start (T53, D41: no longer a first-run step).
        Assert.Contains("Text=\"Import from iPhone\"", mainWindow, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"EmptyLibraryIPhoneButton\" Command=\"{Binding NavigateCommand}\" CommandParameter=\"{x:Static desktop:LibraryShellViewModel.ImportIPhonePage}\"", mainWindow, StringComparison.Ordinal);
        Assert.DoesNotContain("OnboardingImportIPhoneCommand", shell, StringComparison.Ordinal);

        // Only Pearl Light renders: the other themes are not offered at all until they work (T26; themes come in T14).
        Assert.DoesNotContain("remain safe stored preferences", mainWindow, StringComparison.Ordinal);
        Assert.Equal(0, CountOccurrences(mainWindow, "Coming later"));
        Assert.DoesNotContain("Graphite Glass", mainWindow, StringComparison.Ordinal);
        Assert.DoesNotContain("Midnight Pearl", mainWindow, StringComparison.Ordinal);
    }

    private static XDocument LoadMainWindow()
    {
        var root = FindRepositoryRoot();
        return XDocument.Parse(SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "MainWindow.xaml")));
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "PearlPhotos.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new InvalidOperationException("Could not locate PearlPhotos.sln.");
    }
}
