using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T177 (the owner: the button on Settings' card was too easy to miss): "Support the author" as a link line on the
/// sidebar, right above the "Local library" card, in the accent of Pearl's links; it opens the T175 page in Pearl's
/// language. The "?" item stays; the Settings card's button went in T186 (one on that page). Pictures: PEARL_T177_SHOTS.
/// </summary>
[Collection("Pearl language")]
public sealed class SupportSidebarT177Tests
{
    private const string Page = "https://github.com/remrem23/pearl-photos-releases/blob/main/DONATE.md";

    [Fact]
    public void The_line_stands_right_above_the_library_card_and_the_other_two_stay()
    {
        var xaml = XDocument.Load(Path.Combine(WalkthroughUiTests.RepositoryRoot(), "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement Named(string name) => xaml.Descendants().Single(element => (string?)element.Attribute(x + "Name") == name);
        var line = Named("SidebarSupportButton");
        var card = Named("SidebarActivityButton");

        // The same sidebar grid; the line's row right before the card's; the menu's scroller above them.
        Assert.Same(line.Parent, card.Parent);
        Assert.Equal(int.Parse((string)card.Attribute("Grid.Row")!) - 1, int.Parse((string)line.Attribute("Grid.Row")!));
        Assert.Same(line, card.ElementsBeforeSelf().Last(element => element.Attribute(x + "Name") is not null));
        Assert.Equal("{Binding SupportAuthorCommand}", (string?)line.Attribute("Command"));
        Assert.Equal("{StaticResource PearlSidebarLinkButtonStyle}", (string?)line.Attribute("Style"));

        // The "?" menu's item stays; T186: Settings' card has no second button (the line is on every page, Settings too).
        Assert.Equal("{Binding SupportAuthorCommand}", (string?)Named("HelpMenuSupport").Attribute("Command"));
        Assert.DoesNotContain(xaml.Descendants(), element => (string?)element.Attribute(x + "Name") == "SupportAuthorButton");
        Assert.Equal(2, xaml.Descendants().Count(element => (string?)element.Attribute("Command") == "{Binding SupportAuthorCommand}"));
    }

    [Fact]
    public void The_line_opens_the_page_in_pearls_language()
        => WalkthroughUiTests.RunUi(async () =>
        {
            var opened = new List<string>();
            var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
            await new AppSettingsService(settingsFile).SaveAsync(new AppSettings { OnboardingCompleted = true, UpdateCheckConsent = false });
            await using var screen = await BackupsScreenT114Tests.Screen.CreateAsync(settingsFile);
            screen.ViewModel.OpenLink = opened.Add;
            var window = BackupsPicturesT114Tests.Show(screen.ViewModel, 1280, 720);
            try
            {
                await WalkthroughUiTests.SettleAsync();
                var line = (Button)window.FindName("SidebarSupportButton");
                Assert.True(line.IsVisible);
                PearlLanguage.Apply(UiLanguage.English);
                line.Command.Execute(line.CommandParameter);
                PearlLanguage.Apply(UiLanguage.Russian);
                line.Command.Execute(line.CommandParameter);
            }
            finally
            {
                PearlLanguage.Apply(UiLanguage.English);
                window.Close();
            }

            Assert.Equal([Page, Page + "#%D0%BF%D0%BE%D0%B4%D0%B4%D0%B5%D1%80%D0%B6%D0%B0%D1%82%D1%8C-pearl-photos"], opened);
        });

    [Fact]
    public void In_a_low_window_the_line_and_the_card_stay_at_the_bottom_and_nothing_overlaps()
        => WalkthroughUiTests.RunUi(async () =>
        {
            var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
            await new AppSettingsService(settingsFile).SaveAsync(new AppSettings { OnboardingCompleted = true, UpdateCheckConsent = false });
            await using var screen = await BackupsScreenT114Tests.Screen.CreateAsync(settingsFile);
            var window = BackupsPicturesT114Tests.Show(screen.ViewModel, 1280, 720);
            try
            {
                await screen.ViewModel.StartAsync(null);
                await WalkthroughUiTests.SettleAsync();
                var panel = (FrameworkElement)window.FindName("SidebarPanel");
                Rect Bounds(string name)
                {
                    var element = (FrameworkElement)window.FindName(name);
                    return element.TransformToAncestor(panel).TransformBounds(new Rect(element.RenderSize));
                }

                var line = Bounds("SidebarSupportButton");
                var card = Bounds("SidebarActivityButton");
                var menu = ((FrameworkElement)window.FindName("SidebarPanel")).FindName("SidebarMenuScroller") is FrameworkElement scroller
                    ? scroller.TransformToAncestor(panel).TransformBounds(new Rect(scroller.RenderSize))
                    : Rect.Empty;
                // The line right above the card, the card at the panel's bottom; the menu (it scrolls) ends above the line.
                Assert.True(line.Bottom <= card.Top + 0.5, $"line {line}, card {card}");
                Assert.True(card.Bottom <= panel.ActualHeight + 0.5, $"card {card}, panel {panel.ActualHeight}");
                // T190: a low window's menu items are 27 px (the whole menu fits); the line is as tall as they are.
                Assert.True(line.Height >= 27, $"line {line.Height} px high");
                Assert.True(menu.IsEmpty || menu.Bottom <= line.Top + 0.5, $"menu {menu}, line {line}");
            }
            finally
            {
                window.Close();
            }
        });

    // Pictures (only when PEARL_T177_SHOTS names a folder): the whole sidebar, RU light 1920 and EN dark 1280 x 720 ------

    [Fact]
    [Trait("Category", "Slow")]
    public void Pictures_of_the_sidebar()
    {
        if (Environment.GetEnvironmentVariable("PEARL_T177_SHOTS") is not { Length: > 0 } folder)
        {
            return;
        }

        WalkthroughUiTests.RunUi(async () =>
        {
            Directory.CreateDirectory(folder);
            var themes = new ThemeManager(Application.Current.Resources, new BackupsPicturesT114Tests.LightSystem());
            try
            {
                foreach (var (language, theme, width, height) in new[] { (UiLanguage.Russian, AppTheme.Light, 1920, 1080), (UiLanguage.English, AppTheme.Dark, 1280, 720) })
                {
                    PearlLanguage.Apply(language);
                    themes.Apply(theme);
                    var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
                    await new AppSettingsService(settingsFile).SaveAsync(new AppSettings { OnboardingCompleted = true, UpdateCheckConsent = false, SimilarPhotosOpened = true });
                    await using var screen = await BackupsScreenT114Tests.Screen.CreateAsync(settingsFile);
                    var window = BackupsPicturesT114Tests.Show(screen.ViewModel, width, height);
                    try
                    {
                        await screen.ViewModel.StartAsync(null);
                        await WalkthroughUiTests.SettleAsync();
                        await Task.Delay(400);
                        await WalkthroughUiTests.SettleAsync();
                        var tag = $"{(language == UiLanguage.Russian ? "ru" : "en")}-{theme.ToString().ToLowerInvariant()}-{width}x{height}";
                        BackupsPicturesT114Tests.Save(window, Path.Combine(folder, $"window-{tag}.png"), 0);
                        // The sidebar whole, cut out of the window.
                        var panel = (FrameworkElement)window.FindName("SidebarPanel");
                        var bounds = panel.TransformToAncestor(window).TransformBounds(new Rect(panel.RenderSize));
                        var full = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                        full.Render(window);
                        var cut = new System.Windows.Media.Imaging.CroppedBitmap(full, new Int32Rect((int)bounds.X, (int)bounds.Y, (int)Math.Min(bounds.Width, window.ActualWidth - bounds.X), (int)Math.Min(bounds.Height, window.ActualHeight - bounds.Y)));
                        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(cut));
                        await using var file = File.Create(Path.Combine(folder, $"sidebar-{tag}.png"));
                        encoder.Save(file);
                    }
                    finally
                    {
                        window.Close();
                    }
                }
            }
            finally
            {
                themes.Apply(AppTheme.Light);
                PearlLanguage.Apply(UiLanguage.English);
            }
        }, TimeSpan.FromMinutes(4));
    }
}
