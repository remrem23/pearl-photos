using System.Globalization;
using System.Xml.Linq;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T55 (P10): imports say honestly what happened and what to do next — and T60 (Windows' own messages from the iPhone
/// helper keep their letters), T63 (the quick viewer's leftovers).
/// </summary>
public sealed class ImportHonestTests
{
    // T60 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_helper_s_messages_arrive_in_their_own_letters()
    {
        var helper = Path.Combine(AppContext.BaseDirectory, "PearlPhotos.App.exe");
        Assert.True(File.Exists(helper), helper);
        var missing = Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests", "Нет такой папки «T60» ё");

        var result = await new IPhoneWpdHelperProcessRunner().RunAsync(helper, ["--list-backups", missing], TimeSpan.FromSeconds(60));

        var text = result.StandardOutput + result.StandardError;
        Assert.Contains("Нет такой папки «T60» ё", text, StringComparison.Ordinal);
        Assert.DoesNotContain('�', text);
    }

    // T63 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_main_window_saving_its_settings_keeps_the_quick_viewer_s_place()
    {
        var folder = Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests", "Settings " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "settings.json");
            var main = new AppSettingsService(path);
            await main.SaveAsync(AppSettings.CreateDefault());
            // Pearl's main window read its settings, then the quick viewer closed and kept its place.
            var mainCopy = await main.LoadAsync();
            await new AppSettingsService(path).SaveQuickViewerWindowAsync(new WindowPlacement { Left = 40, Top = 30, Width = 900, Height = 640, IsMaximized = true });

            // The main window saves its own copy (a new theme): the quick viewer's place stays.
            await main.SaveAsync(mainCopy with { Theme = AppTheme.Dark });

            var stored = await main.LoadAsync();
            Assert.Equal(AppTheme.Dark, stored.Theme);
            Assert.NotNull(stored.QuickViewerWindow);
            Assert.Equal((40d, 30d, 900d, 640d, true), (stored.QuickViewerWindow!.Left, stored.QuickViewerWindow.Top, stored.QuickViewerWindow.Width, stored.QuickViewerWindow.Height, stored.QuickViewerWindow.IsMaximized));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("PearlGlassBrushes.xaml")]
    [InlineData("PearlDarkBrushes.xaml")]
    public void The_quick_viewer_s_panel_text_reads_on_a_white_or_a_black_photo(string palette)
    {
        var resources = XDocument.Load(Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop", "Themes", palette));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        string Color(string key) => resources.Descendants().Single(element => (string?)element.Attribute(x + "Key") == key).Attribute("Color")!.Value;
        var bar = resources.Descendants().Single(element => (string?)element.Attribute(x + "Key") == "PearlQuickViewBarBrush");
        var stops = bar.Elements().Where(element => element.Name.LocalName == "GradientStop")
            .Select(stop => (Offset: double.Parse(stop.Attribute("Offset")!.Value, CultureInfo.InvariantCulture), Color: Argb(stop.Attribute("Color")!.Value)))
            .OrderBy(stop => stop.Offset)
            .ToList();

        // The panel's text ends at about 65 % of its height (name, then "6 of 6" and the library line).
        foreach (var offset in new[] { 0.0, 0.3, 0.65 })
        {
            var scrim = Interpolate(stops, offset);
            foreach (var photo in new[] { (1.0, 1.0, 1.0), (0.0, 0.0, 0.0) })
            {
                var background = Over(scrim, photo);
                foreach (var key in new[] { "PearlQuickViewTextBrush", "PearlQuickViewMutedTextBrush" })
                {
                    var text = Over(Argb(Color(key)), background);
                    var contrast = Contrast(text, background);
                    Assert.True(contrast >= 4.5, $"{palette} {key} at {offset:0.00} over {(photo.Item1 > 0 ? "white" : "black")}: {contrast:0.00}");
                }
            }
        }
    }

    // T55: what is left, the pictures' rows ---------------------------------------------------------------------------

    [Fact]
    public void What_is_left_says_items_and_size_and_the_time_only_once_the_pace_is_steady()
    {
        var now = TimeSpan.Zero;
        var remaining = new ImportRemaining(() => now);
        const long total = 1_288_490_189;
        var size = DesktopMetadataFormatter.FormatFileSize(total);
        Assert.Equal($"{143:N0} left · {size}", remaining.Describe(143, total, 0, 0));

        // The first files: no guess at the time yet.
        now = TimeSpan.FromSeconds(2);
        Assert.Equal($"140 left · {DesktopMetadataFormatter.FormatFileSize(total - 30_000_000)}", remaining.Describe(140, total - 30_000_000, 30_000_000, 3));
        now = TimeSpan.FromSeconds(8);
        Assert.DoesNotContain("about", remaining.Describe(135, total - 60_000_000, 60_000_000, 8), StringComparison.Ordinal);

        // Ten seconds of copying later: 5 MB a second, about 4 min for the 1,1 GB left.
        now = TimeSpan.FromSeconds(12);
        var text = remaining.Describe(130, 1_180_000_000, 80_000_000, 13);
        Assert.EndsWith(" · about 4 min", text, StringComparison.Ordinal);
        Assert.Equal("", remaining.Describe(0, 0, total, 143));

        Assert.Equal("less than a minute", ImportRemaining.DescribeTime(TimeSpan.FromSeconds(40)));
        Assert.Equal("about 5 min", ImportRemaining.DescribeTime(TimeSpan.FromMinutes(4.2)));
        Assert.Equal("about 1 h 20 min", ImportRemaining.DescribeTime(TimeSpan.FromMinutes(80)));
    }

    [Theory]
    [InlineData(16, 16, 16)]
    [InlineData(5, 5, 5)]
    [InlineData(16, 24, 15)]
    [InlineData(8, 24, 7)]
    [InlineData(10, 30, 7)]
    [InlineData(3, 24, 3)]
    public void The_result_s_pictures_end_a_whole_row_with_their_more_tile(int available, int added, int shown)
    {
        Assert.Equal(shown, LibraryShellViewModel.ImportSampleCount(available, added));
        if (added > shown && shown >= 7)
        {
            // With "+N" after them they fill rows of eight: the tile is never alone on a row (I18).
            Assert.Equal(0, (shown + 1) % 8);
        }
    }

    [Fact]
    public void Scanning_shows_the_check_s_bar_with_no_amount_until_files_are_read()
    {
        var view = SourceText.Read(Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop", "Views", "IPhoneImportView.xaml"));
        Assert.Contains("x:Name=\"IPhoneScanBar\"", view, StringComparison.Ordinal);
        Assert.Contains("IsIndeterminate=\"{Binding IsIPhoneCheckBarRunning, Mode=OneWay}\"", view, StringComparison.Ordinal);
    }

    // Helpers ---------------------------------------------------------------------------------------------------------

    private static (double A, double R, double G, double B) Argb(string hex)
    {
        var value = uint.Parse(hex.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return ((value >> 24 & 0xFF) / 255.0, (value >> 16 & 0xFF) / 255.0, (value >> 8 & 0xFF) / 255.0, (value & 0xFF) / 255.0);
    }

    private static (double A, double R, double G, double B) Interpolate(List<(double Offset, (double A, double R, double G, double B) Color)> stops, double offset)
    {
        for (var index = 1; index < stops.Count; index++)
        {
            if (offset <= stops[index].Offset)
            {
                var (from, to) = (stops[index - 1], stops[index]);
                var t = to.Offset - from.Offset < 1e-9 ? 0 : (offset - from.Offset) / (to.Offset - from.Offset);
                return (from.Color.A + (to.Color.A - from.Color.A) * t, from.Color.R + (to.Color.R - from.Color.R) * t,
                    from.Color.G + (to.Color.G - from.Color.G) * t, from.Color.B + (to.Color.B - from.Color.B) * t);
            }
        }

        return stops[^1].Color;
    }

    private static (double R, double G, double B) Over((double A, double R, double G, double B) top, (double R, double G, double B) under)
        => (top.R * top.A + under.R * (1 - top.A), top.G * top.A + under.G * (1 - top.A), top.B * top.A + under.B * (1 - top.A));

    private static double Contrast((double R, double G, double B) a, (double R, double G, double B) b)
    {
        static double Channel(double c) => c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        static double Luminance((double R, double G, double B) c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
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
