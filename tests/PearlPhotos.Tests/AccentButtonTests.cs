using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace PearlPhotos.Tests;

/// <summary>
/// Solid primary buttons (T32a): the label of a filled button is its own colour (white), not the grey every TextBlock
/// gets from the app-wide text style, and white on the fill reads at 4.5:1 or better. The iPhone page's main button and
/// Trash's Delete Permanently, which had the grey label, use these styles.
/// </summary>
[Collection("WPF design captures")]
public sealed class AccentButtonTests
{
    [Theory]
    [InlineData("PearlAccentSolidBrush")]
    [InlineData("PearlAccentSolidHoverBrush")]
    [InlineData("PearlAccentSolidPressedBrush")]
    [InlineData("PearlDangerSolidBrush")]
    [InlineData("PearlDangerSolidHoverBrush")]
    public void White_text_on_a_solid_button_is_readable(string fillKey)
    {
        var brushes = ReadDesktop("Themes", "PearlGlassBrushes.xaml");
        var fill = Color(brushes, fillKey);
        var text = Color(brushes, "PearlOnAccentTextBrush");
        Assert.True(Contrast(fill, text) >= 4.5, $"{fillKey}: {Contrast(fill, text):0.00}:1");
    }

    [Fact]
    public void A_plain_label_takes_the_button_colour_over_the_app_text_style()
    {
        PearlProgressTests.RunOnSta(() =>
        {
            var resources = LoadStyles();
            var white = (SolidColorBrush)resources["PearlOnAccentTextBrush"];
            foreach (var key in new[] { "PearlAccentButtonStyle", "PearlBarPrimaryButtonStyle", "PearlDangerSolidButtonStyle" })
            {
                var button = new Button { Style = (Style)resources[key], Content = "Import 842 items" };
                var window = Host(resources, button);
                var label = FindText(button);
                Assert.Equal(white.Color, ((SolidColorBrush)label.Foreground).Color);

                // Disabled keeps its label (now muted), never the page's text grey.
                button.IsEnabled = false;
                button.UpdateLayout();
                Assert.Equal(((SolidColorBrush)button.Foreground).Color, ((SolidColorBrush)label.Foreground).Color);
                window.Close();
            }
        });
    }

    [Fact]
    public void The_buttons_that_had_a_grey_label_use_the_solid_styles()
    {
        // iPhone Import's primary buttons use the solid styles themselves (T32b), with no page style of their own.
        var iphone = ReadDesktop("Views", "IPhoneImportView.xaml");
        Assert.Matches(@"x:Name=""IPhoneStartButton""\s+Style=""\{StaticResource PearlAccentButtonStyle\}""", iphone);
        Assert.Matches(@"x:Name=""IPhoneImportButton""\s+Style=""\{StaticResource PearlBarPrimaryButtonStyle\}""", iphone);
        Assert.Matches(@"x:Name=""IPhoneShowPhotosButton""\s+Style=""\{StaticResource PearlAccentButtonStyle\}""", iphone);
        Assert.DoesNotContain("<Style x:Key=\"IPhonePrimaryCtaStyle\"", iphone, StringComparison.Ordinal);
        var main = ReadDesktop("MainWindow.xaml");
        Assert.Matches(@"<Button Content=""Delete""\s+Command=""\{Binding PermanentlyDeleteTrashItemCommand\}""\s+Style=""\{StaticResource PearlDangerSolidButtonStyle\}""", main);
        Assert.DoesNotContain("TextElement.Foreground=\"White\"", main, StringComparison.Ordinal);
        Assert.Contains("BasedOn=\"{StaticResource PearlAccentButtonStyle}\"", ReadDesktop("Themes", "PearlComponents.xaml"), StringComparison.Ordinal);
    }

    private static Window Host(ResourceDictionary resources, FrameworkElement content)
    {
        var window = new Window
        {
            Width = 400,
            Height = 120,
            Left = -20_000,
            Top = -20_000,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStyle = WindowStyle.None,
            Content = new Grid { Children = { content } }
        };
        window.Resources.MergedDictionaries.Add(resources);
        window.Show();
        PearlProgressTests.Pump(TimeSpan.FromMilliseconds(50));
        return window;
    }

    private static TextBlock FindText(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is TextBlock text)
            {
                return text;
            }

            if (FindTextOrNull(child) is { } found)
            {
                return found;
            }
        }

        throw new InvalidOperationException("No label.");
    }

    private static TextBlock? FindTextOrNull(DependencyObject root)
    {
        try
        {
            return FindText(root);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// The button styles from Themes/PearlComponents.xaml with the theme brushes and the app-wide text style
    /// (PearlTypography), which is what greyed the labels.
    /// </summary>
    private static ResourceDictionary LoadStyles()
    {
        var components = ReadDesktop("Themes", "PearlComponents.xaml");
        string Block(string key)
        {
            // Top-level styles close at four spaces of indentation.
            var from = components.IndexOf($"<Style x:Key=\"{key}\"", StringComparison.Ordinal);
            var to = components.IndexOf("\n    </Style>", from, StringComparison.Ordinal) + "\n    </Style>".Length;
            return components[from..to];
        }

        _ = System.IO.Packaging.PackUriHelper.UriSchemePack;
        const string theme = "pack://application:,,,/PearlPhotos.Desktop;component/Themes/";
        return (ResourceDictionary)XamlReader.Parse($"""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:desktop="clr-namespace:PearlPhotos.Desktop;assembly=PearlPhotos.Desktop">
                <ResourceDictionary.MergedDictionaries>
                    <ResourceDictionary Source="{theme}PearlGlassBrushes.xaml" />
                    <ResourceDictionary Source="{theme}PearlTypography.xaml" />
                </ResourceDictionary.MergedDictionaries>
                {Block("PearlFocusVisualStyle")}
                {Block("PearlAccentButtonStyle")}
                {Block("PearlDangerSolidButtonStyle")}
                {Block("PearlBarPrimaryButtonStyle")}
            </ResourceDictionary>
            """);
    }

    private static Color Color(string xaml, string key)
    {
        var match = Regex.Match(xaml, $@"<SolidColorBrush x:Key=""{key}"" Color=""#([0-9A-Fa-f]{{8}})"" />");
        Assert.True(match.Success, key);
        var argb = uint.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return System.Windows.Media.Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
    }

    private static double Contrast(Color a, Color b)
    {
        static double Channel(byte value)
        {
            var c = value / 255d;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        static double Luminance(Color color) => (0.2126 * Channel(color.R)) + (0.7152 * Channel(color.G)) + (0.0722 * Channel(color.B));
        var (light, dark) = (Math.Max(Luminance(a), Luminance(b)), Math.Min(Luminance(a), Luminance(b)));
        return (light + 0.05) / (dark + 0.05);
    }

    private static string ReadDesktop(params string[] parts)
        => SourceText.Read(Path.Combine([FindRepositoryRoot(), "src", "PearlPhotos.Desktop", .. parts])).Replace("\r\n", "\n", StringComparison.Ordinal);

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
