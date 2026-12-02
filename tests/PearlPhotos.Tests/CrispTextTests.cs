using System.Text.RegularExpressions;

namespace PearlPhotos.Tests;

/// <summary>
/// T43: one text mode in every window and style (Ideal formatting, Auto hinting, Auto rendering), moving text on whole
/// device pixels, and nothing clipped at the edges the owner pointed at (the tile-size toggles, the viewer's filmstrip
/// ring, the focus frame around the photo).
/// </summary>
public sealed class CrispTextTests
{
    private static readonly string Desktop = Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop");

    [Fact]
    public void Every_window_and_style_uses_the_one_text_mode()
    {
        var xamlFiles = Directory.EnumerateFiles(Desktop, "*.xaml", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(xamlFiles);
        foreach (var file in xamlFiles)
        {
            var xaml = SourceText.Read(file);
            var name = Path.GetFileName(file);
            // Display formatting rounds each letter to a whole pixel: uneven, ragged text at 125 and 150 %.
            Assert.DoesNotMatch(@"TextFormattingMode(=""|""\s+Value="")Display", xaml);
            Assert.DoesNotMatch(@"TextHintingMode(=""|""\s+Value="")(Fixed|Animated)", xaml);
            // No text forced to grayscale or ClearType next to text that follows Windows: one rendering everywhere.
            Assert.DoesNotMatch(@"TextRenderingMode(=""|""\s+Value="")(Grayscale|ClearType|Aliased)", xaml);
            if (Regex.IsMatch(xaml, @"^<Window\s", RegexOptions.Multiline))
            {
                Assert.True(xaml.Contains("TextOptions.TextFormattingMode=\"Ideal\"", StringComparison.Ordinal), $"{name}: Ideal formatting");
                Assert.True(xaml.Contains("TextOptions.TextRenderingMode=\"Auto\"", StringComparison.Ordinal), $"{name}: Auto rendering");
                Assert.True(xaml.Contains("TextOptions.TextHintingMode=\"Auto\"", StringComparison.Ordinal), $"{name}: Auto hinting");
            }
        }

        var typography = SourceText.Read(Path.Combine(Desktop, "Themes", "PearlTypography.xaml"));
        var baseStyle = typography[typography.IndexOf("<Style TargetType=\"{x:Type TextBlock}\">", StringComparison.Ordinal)..];
        baseStyle = baseStyle[..baseStyle.IndexOf("</Style>", StringComparison.Ordinal)];
        Assert.Contains("<Setter Property=\"TextOptions.TextFormattingMode\" Value=\"Ideal\" />", baseStyle, StringComparison.Ordinal);
        Assert.Contains("<Setter Property=\"TextOptions.TextRenderingMode\" Value=\"Auto\" />", baseStyle, StringComparison.Ordinal);
        Assert.Contains("<Setter Property=\"TextOptions.TextHintingMode\" Value=\"Auto\" />", baseStyle, StringComparison.Ordinal);

        // Code does not switch text back to Display (the design capture's text lab compares the modes on purpose).
        foreach (var file in Directory.EnumerateFiles(Desktop, "*.cs", SearchOption.AllDirectories)
                     .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                    && !path.EndsWith("DesignCaptureRunner.Text.cs", StringComparison.Ordinal)))
        {
            Assert.DoesNotContain("TextFormattingMode.Display", SourceText.Read(file), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Moving_text_is_placed_on_device_pixels_and_never_scaled()
    {
        var grid = SourceText.Read(Path.Combine(Desktop, "MainWindow.Grid.cs"));
        var gallery = SourceText.Read(Path.Combine(Desktop, "MainWindow.Gallery.cs"));
        var scrubber = SourceText.Read(Path.Combine(Desktop, "Controls", "PearlYearScrubber.cs"));
        Assert.Contains("StickyDayHeaderOffset.Y = SnapToDevicePixels(", grid, StringComparison.Ordinal);
        Assert.Contains("var y = SnapToDevicePixels(GalleryToolbarY(anchorTop));", gallery, StringComparison.Ordinal);
        // The scrubber's capsule and bubble: on the device grid, and the bubble only moved (a larger size of type while
        // dragging instead of a scale transform).
        Assert.Contains("var y = Snap(pendingThumbY - (thumb.ActualHeight / 2d));", scrubber, StringComparison.Ordinal);
        Assert.Contains("bubble.RenderTransform = bubbleShift;", scrubber, StringComparison.Ordinal);
        Assert.DoesNotContain("ScaleTransform", scrubber, StringComparison.Ordinal);
    }

    [Fact]
    public void The_tile_size_toggles_fit_in_the_toolbar_row()
    {
        var main = SourceText.Read(Path.Combine(Desktop, "MainWindow.xaml"));
        var components = SourceText.Read(Path.Combine(Desktop, "Themes", "PearlComponents.xaml"));
        var toggles = main[main.IndexOf("<DataTemplate x:Key=\"LibraryViewModeTogglesTemplate\">", StringComparison.Ordinal)..];
        toggles = toggles[..toggles.IndexOf("</DataTemplate>", StringComparison.Ordinal)];
        var padding = double.Parse(Regex.Match(toggles, @"Padding=""(\d+)""").Groups[1].Value);
        var borderMatch = Regex.Match(toggles[..toggles.IndexOf("<StackPanel", StringComparison.Ordinal)], @"BorderThickness=""(\d+)""");
        var border = borderMatch.Success ? double.Parse(borderMatch.Groups[1].Value) : 0;
        Assert.Contains("PearlSegmentToggleStyle", toggles, StringComparison.Ordinal);
        var toggle = components[components.IndexOf("<Style x:Key=\"PearlSegmentToggleStyle\"", StringComparison.Ordinal)..];
        var height = double.Parse(Regex.Match(toggle, @"Property=""Height"" Value=""(\d+)""").Groups[1].Value);
        var row = Regex.Match(main, @"x:Name=""GalleryHeaderRow""[^>]*?MinHeight=""(\d+)""");
        Assert.True(row.Success, "the toolbar row has a minimum height, not a fixed one");
        Assert.DoesNotMatch(@"x:Name=""GalleryHeaderRow""[^>]*?\sHeight=""", main);
        Assert.True(double.Parse(row.Groups[1].Value) >= height + (2 * padding) + (2 * border), "the row is at least as tall as the toggles' track");
    }

    [Fact]
    public void The_viewer_shows_the_whole_filmstrip_ring_and_no_focus_frame_on_the_photo()
    {
        var viewer = SourceText.Read(Path.Combine(Desktop, "ViewerWindow.xaml"));
        var ring = Regex.Match(viewer, @"x:Name=""CurrentRing""[^>]*?Margin=""-(\d+)""", RegexOptions.Singleline);
        Assert.True(ring.Success);
        var outset = double.Parse(ring.Groups[1].Value);
        var strip = Regex.Match(viewer, @"<ItemsControl ItemsSource=""\{Binding FilmstripItems\}"" Padding=""(\d+),(\d+),(\d+),(\d+)""");
        Assert.True(strip.Success, "the filmstrip leaves room for the ring");
        Assert.True(double.Parse(strip.Groups[1].Value) >= outset, "left");
        Assert.True(double.Parse(strip.Groups[2].Value) >= outset, "top");
        Assert.True(double.Parse(strip.Groups[4].Value) >= outset, "bottom");
        var gap = Regex.Match(viewer, @"Width=""176""\s+Height=""106""\s+Margin=""0,0,(\d+),0""");
        Assert.True(gap.Success && double.Parse(gap.Groups[1].Value) >= outset, "right: the gap after each thumbnail");

        var photo = viewer[viewer.IndexOf("<ScrollViewer PanningMode=\"Both\"", StringComparison.Ordinal)..];
        photo = photo[..photo.IndexOf('>')];
        Assert.Contains("Focusable=\"False\"", photo, StringComparison.Ordinal);
        Assert.Contains("FocusVisualStyle=\"{x:Null}\"", photo, StringComparison.Ordinal);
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
