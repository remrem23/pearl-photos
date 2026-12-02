using System.Resources;
using System.Security.Cryptography;

namespace PearlPhotos.Tests;

/// <summary>
/// Typography (D15, D53): the bundled Inter (Regular, Medium, SemiBold) for interface text, the bundled Inter Display for
/// large headings, and one named type scale instead of sizes scattered through the XAML.
/// </summary>
public sealed class TypographyTests
{
    private const string InterDisplaySha256 = "0310d7a325896129730c6c8cf9a6e0f81ee258bedf77b1ff059b2a7b75f74e02";

    /// <summary>T190: the static Inter files from the official rsms/inter 4.1 release (Inter-4.1.zip → extras/ttf).</summary>
    private static readonly (string File, string Sha256)[] Bundled =
    [
        ("Inter-Medium.ttf", "97ad806f526e41546d46365bb3a393145f75b7b1568913db74549ad8b8dba872"),
        ("Inter-Regular.ttf", "40d692fce188e4471e2b3cba937be967878f631ad3ebbbdcd587687c7ebe0c82"),
        ("Inter-SemiBold.ttf", "78a843fade9d4612a5567302fb595b56976eb5fcebf4fea5a5912d638bafcde3"),
        ("InterDisplay-SemiBold.ttf", InterDisplaySha256)
    ];

    [Fact]
    public void Bundled_Inter_Display_is_the_recorded_official_file_and_its_license_ships()
    {
        var root = FindRepositoryRoot();
        var fonts = Path.Combine(root, "src", "PearlPhotos.Desktop", "Assets", "Fonts");
        // Only the weights in use are bundled (no Bold), and only static TTFs (WPF cannot select variable-font axes).
        Assert.Equal(Bundled.Select(font => font.File), Directory.GetFiles(fonts).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        var notices = SourceText.Read(Path.Combine(root, "docs", "THIRD_PARTY_NOTICES.md"));
        var policy = SourceText.Read(Path.Combine(root, "docs", "LICENSES.md"));
        foreach (var (file, sha256) in Bundled)
        {
            Assert.Equal(sha256, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(fonts, file)))).ToLowerInvariant());
            Assert.Contains(sha256, notices, StringComparison.Ordinal);
            Assert.Contains(sha256, policy, StringComparison.Ordinal);
        }

        Assert.Contains("SIL OPEN FONT LICENSE Version 1.1", SourceText.Read(Path.Combine(root, "docs", "INTER_FONT_LICENSE.txt")), StringComparison.Ordinal);
    }

    [Fact]
    public void Inter_Display_is_compiled_into_the_app_as_a_WPF_resource()
    {
        var assembly = typeof(PearlPhotos.Desktop.App).Assembly;
        using var stream = assembly.GetManifestResourceStream("PearlPhotos.Desktop.g.resources");
        Assert.NotNull(stream);
        using var reader = new ResourceReader(stream!);
        var keys = reader.Cast<System.Collections.DictionaryEntry>().Select(entry => (string)entry.Key).ToList();
        foreach (var (file, _) in Bundled)
        {
            Assert.Contains("assets/fonts/" + file.ToLowerInvariant(), keys);
        }
    }

    [Fact]
    public void Interface_text_is_drawn_with_the_bundled_Inter_not_a_fallback_and_has_every_character_Pearl_writes()
    {
        WalkthroughUiTests.RunUi(() =>
        {
            var resources = System.Windows.Application.Current.Resources;
            foreach (var key in new[] { "PearlFontFamily", "PearlSectionFontFamily" })
            {
                var family = (System.Windows.Media.FontFamily)resources[key];
                foreach (var (weight, file) in new[]
                         {
                             (System.Windows.FontWeights.Normal, "Inter-Regular.ttf"),
                             (System.Windows.FontWeights.Medium, "Inter-Medium.ttf"),
                             (System.Windows.FontWeights.SemiBold, "Inter-SemiBold.ttf")
                         })
                {
                    var typeface = new System.Windows.Media.Typeface(family, System.Windows.FontStyles.Normal, weight, System.Windows.FontStretches.Normal);
                    Assert.True(typeface.TryGetGlyphTypeface(out var glyphs), $"{key} {weight}: no glyph typeface");
                    // From the app's own resources (a pack URI to the file), not Segoe UI from Windows.
                    Assert.EndsWith(file, glyphs.FontUri.ToString(), StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("Inter", glyphs.FamilyNames.Values);
                    Assert.False(typeface.IsBoldSimulated, $"{key} {weight}: bold simulated");
                    // Russian with «ё», the rouble and number signs, guillemets, dashes and the ellipsis.
                    foreach (var character in "АБВГДЕЁЖЗИЙКЛМНОПРСТУФХЦЧШЩЪЫЬЭЮЯабвгдеёжзийклмнопрстуфхцчшщъыьэюя₽№«»„“—–…0123456789")
                    {
                        Assert.True(glyphs.CharacterToGlyphMap.ContainsKey(character), $"{file} has no '{character}'");
                    }
                }
            }

            // The headings: Inter Display SemiBold, also from the resources.
            var heading = new System.Windows.Media.Typeface((System.Windows.Media.FontFamily)resources["PearlHeadingFontFamily"],
                System.Windows.FontStyles.Normal, System.Windows.FontWeights.SemiBold, System.Windows.FontStretches.Normal);
            Assert.True(heading.TryGetGlyphTypeface(out var display));
            Assert.EndsWith("InterDisplay-SemiBold.ttf", display.FontUri.ToString(), StringComparison.OrdinalIgnoreCase);

            // Tabular digits: every digit as wide as every other, so a count that changes keeps its width.
            var regular = new System.Windows.Media.Typeface((System.Windows.Media.FontFamily)resources["PearlFontFamily"],
                System.Windows.FontStyles.Normal, System.Windows.FontWeights.Medium, System.Windows.FontStretches.Normal);
            var widths = "0123456789".Select(digit => Width(digit.ToString(), regular, tabular: true)).Distinct().ToList();
            Assert.Single(widths);
            return Task.CompletedTask;
        });
    }

    private static double Width(string text, System.Windows.Media.Typeface typeface, bool tabular)
    {
        var block = new System.Windows.Controls.TextBlock
        {
            Text = text, FontFamily = typeface.FontFamily, FontWeight = typeface.Weight, FontSize = 12,
            TextWrapping = System.Windows.TextWrapping.NoWrap
        };
        if (tabular)
        {
            System.Windows.Documents.Typography.SetNumeralAlignment(block, System.Windows.FontNumeralAlignment.Tabular);
        }

        block.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        return Math.Round(block.DesiredSize.Width, 2);
    }

    [Fact]
    public void No_text_size_is_hard_coded_outside_the_type_scale()
    {
        var desktop = Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop");
        var typography = Path.Combine(desktop, "Themes", "PearlTypography.xaml");
        var literal = new System.Text.RegularExpressions.Regex(
            @"FontSize=""\d|Property=""FontSize""\s+Value=""\d|FontSize\s*=\s*\d");
        var offenders = Directory.EnumerateFiles(desktop, "*.*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(path => !string.Equals(path, typography, StringComparison.OrdinalIgnoreCase))
            .SelectMany(path => File.ReadLines(path).Select((line, index) => (path, line, index)))
            .Where(entry => literal.IsMatch(entry.line))
            .Select(entry => $"{Path.GetFileName(entry.path)}:{entry.index + 1}: {entry.line.Trim()}")
            .ToList();
        Assert.True(offenders.Count == 0, "Use a named style or a PearlFontSize* token:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void Type_scale_has_whole_sizes_and_nothing_under_12_but_tile_badges()
    {
        var xaml = SourceText.Read(Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop", "Themes", "PearlTypography.xaml"));
        var sizes = System.Text.RegularExpressions.Regex.Matches(xaml, @"<sys:Double x:Key=""(PearlFontSize\w+)"">([\d.]+)</sys:Double>")
            .ToDictionary(match => match.Groups[1].Value, match => double.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(36, sizes["PearlFontSizeDisplay"]);
        Assert.Equal(24, sizes["PearlFontSizePageTitle"]);
        Assert.Equal(24, sizes["PearlFontSizeStatNumber"]);
        Assert.Equal(18, sizes["PearlFontSizeSectionTitle"]);
        Assert.Equal(15, sizes["PearlFontSizeCardTitle"]);
        Assert.Equal(14, sizes["PearlFontSizeBody"]);
        Assert.Equal(13, sizes["PearlFontSizeUi"]);
        Assert.Equal(12, sizes["PearlFontSizeCaption"]);
        // Allowlist: the only text under 12 is the tiny badge on photo tiles and thumbnails (LIVE, VIDEO, durations).
        Assert.Equal(11, sizes["PearlFontSizeTileBadge"]);
        Assert.All(sizes, size => Assert.Equal(Math.Round(size.Value), size.Value));
        Assert.All(sizes.Where(size => size.Key != "PearlFontSizeTileBadge"), size => Assert.True(size.Value >= 12, size.Key));

        Assert.Contains("<FontFamily x:Key=\"PearlFontFamily\">/PearlPhotos.Desktop;component/Assets/Fonts/#Inter, Segoe UI</FontFamily>", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Segoe UI Variable", xaml, StringComparison.Ordinal);
        Assert.Contains("/PearlPhotos.Desktop;component/Assets/Fonts/#Inter Display", xaml, StringComparison.Ordinal);
        Assert.Contains("<Setter Property=\"Typography.NumeralAlignment\" Value=\"Tabular\" />", xaml, StringComparison.Ordinal);
        Assert.Contains("<Setter Property=\"TextOptions.TextFormattingMode\" Value=\"Ideal\" />", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_page_and_dialog_title_uses_the_page_title_style()
    {
        var desktop = Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop");
        var main = SourceText.Read(Path.Combine(desktop, "MainWindow.xaml"));
        // Pages draw their title through PageHeader (T24), whose template uses the page title style; Library Health
        // too since it replaced Diagnostics (T27).
        var components = SourceText.Read(Path.Combine(desktop, "Themes", "PearlComponents.xaml"));
        var pageHeaderStyle = components[components.IndexOf("<Style TargetType=\"{x:Type desktop:PageHeader}\">", StringComparison.Ordinal)..];
        Assert.Contains("<TextBlock Style=\"{StaticResource PearlPageTitleStyle}\"", pageHeaderStyle[..pageHeaderStyle.IndexOf("</Style>", StringComparison.Ordinal)], StringComparison.Ordinal);
        foreach (var title in new[] { "Import history", "Library health", "Trash", "Albums", "Settings" })
        {
            Assert.Matches($@"<desktop:PageHeader[^>]*\sTitle=""{title}""", main);
        }

        // Folder Import is an import page (ImportPageLayout, T32a), whose template is a PageHeader.
        Assert.Matches(@"<desktop:ImportPageLayout[^>]*\sTitle=""Import from folder""", main);
        var importLayout = components[components.IndexOf("<Style TargetType=\"{x:Type desktop:ImportPageLayout}\">", StringComparison.Ordinal)..];
        Assert.Contains("<desktop:PageHeader Icon=\"{TemplateBinding Icon}\"", importLayout[..importLayout.IndexOf("</Style>", StringComparison.Ordinal)], StringComparison.Ordinal);

        Assert.DoesNotContain("Text=\"Diagnostics\"", main, StringComparison.Ordinal);

        // Home, All Photos, Favorites and Recently Added share the gallery's capsule (T44): its title at the section size,
        // the same stuck or not.
        Assert.Matches(@"x:Name=""GalleryTitle""\s+Style=""\{StaticResource PearlSectionTitleStyle\}""\s+Text=""\{Binding LibraryGridTitle\}""", main);
        // iPhone Import is an import page (T32b): ImportPageLayout, whose template is a PageHeader.
        Assert.Matches(@"<desktop:ImportPageLayout[^>]*\sTitle=""Import from iPhone""", SourceText.Read(Path.Combine(desktop, "Views", "IPhoneImportView.xaml")));
        Assert.Contains("<TextBlock Style=\"{StaticResource PearlPageTitleStyle}\" Text=\"Add to album\"", SourceText.Read(Path.Combine(desktop, "AlbumPickerWindow.xaml")), StringComparison.Ordinal);
        Assert.Contains("<TextBlock Style=\"{StaticResource PearlPageTitleStyle}\" Text=\"{Binding Title}\"", SourceText.Read(Path.Combine(desktop, "AlbumRenameWindow.xaml")), StringComparison.Ordinal);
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
