using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PearlPhotos.Desktop;

public static partial class DesignCaptureRunner
{
    private static readonly double[] TextScales = [1.0, 1.25, 1.5];

    /// <summary>
    /// Crisp text (text-*, T43), on the capture's own temporary library only. A lab of the same words in each text mode
    /// (what the screen shows, with ClearType, and the content laid out again at 100, 125 and 150 % and rendered), then the
    /// places the owner pointed at: the scrubber's bubble, the sticky day header, iPhone Import's steps, and the sidebar,
    /// the gallery's toolbar and the viewer. Every close-up is also saved four times larger without smoothing (*-x4.png).
    /// The screen grabs need ffmpeg (PEARL_PHOTOS_DESIGN_CAPTURE_VIDEO).
    /// </summary>
    private static async Task CaptureTextAsync(MainWindow window, LibraryShellViewModel viewModel, DesktopLibraryCoordinator coordinator, string libraryPath, string outputDirectory)
    {
        var ffmpeg = Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_VIDEO") is { Length: > 0 } path ? path : null;
        Console.WriteLine($"Text capture: DPI awareness {DpiAwareness()}, window DPI {VisualTreeHelper.GetDpi(window).PixelsPerDip:0.###}, " +
                          $"screen grabs {(ffmpeg is null ? "off" : "on")}");

        await CaptureTextLabAsync(ffmpeg, outputDirectory).ConfigureAwait(true);

        if (!await PrepareGalleryLibraryAsync(viewModel, coordinator, libraryPath).ConfigureAwait(true))
        {
            Console.WriteLine($"Text capture of the app skipped: not a capture library ({libraryPath}).");
            return;
        }

        window.Topmost = true;
        var scroller = window.LibraryScrollViewer;

        // The grid in the middle of the library, the toolbar stuck, the day header under it, the scrubber awake.
        window.PerformanceJumpToIndex(viewModel.PhotoTimelineTotalCount / 2);
        await SettleTextAsync(viewModel).ConfigureAwait(true);
        scroller.JumpTo(scroller.VerticalOffset + 150);
        await SettleTextAsync(viewModel).ConfigureAwait(true);
        WakeScrubber(window);
        await Task.Delay(500).ConfigureAwait(true);
        await SaveTextPlaceAsync(window, (FrameworkElement)window.YearScrubber.Template.FindName("PART_Bubble", window.YearScrubber), "bubble", ffmpeg, outputDirectory, new Thickness(10)).ConfigureAwait(true);
        await SaveTextPlaceAsync(window, window.StickyDayHeader, "day-header", ffmpeg, outputDirectory, new Thickness(6)).ConfigureAwait(true);
        await SaveTextPlaceAsync(window, window.GalleryToolbar, "gallery-toolbar", ffmpeg, outputDirectory, new Thickness(4)).ConfigureAwait(true);
        await SaveTextPlaceAsync(window, (FrameworkElement)window.FindName("SidebarNavigationPanel") ?? FindSidebar(window), "sidebar", ffmpeg, outputDirectory, new Thickness(4)).ConfigureAwait(true);

        // A tile's media badge (VIDEO, LIVE) and where it really is on its tile.
        scroller.JumpTo(0);
        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        viewModel.SelectMediaFilterCommand.Execute(viewModel.MediaFilterChips.First(chip => chip.Option.MediaType == PearlPhotos.Core.MediaType.Video));
        await SettleTextAsync(viewModel).ConfigureAwait(true);
        if (FindNamed<Border>(window.TimelineGroupsControl, "MediaBadge", border => border.IsVisible) is { } badge
            && FindAncestorOf<Button>(badge) is { } tile)
        {
            var bounds = badge.TransformToAncestor(tile).TransformBounds(new Rect(badge.RenderSize));
            var layer = FindNamed<Grid>(tile, "PhotoLayer", _ => true);
            var layerBounds = layer?.TransformToAncestor(tile).TransformBounds(new Rect(layer.RenderSize)) ?? Rect.Empty;
            Console.WriteLine($"Text capture: media badge at {bounds.Left:0.##},{bounds.Top:0.##} {bounds.Width:0.##}×{bounds.Height:0.##} on a {tile.ActualWidth:0.##}×{tile.ActualHeight:0.##} tile (desired {tile.DesiredSize.Width:0.##}); photo layer {layerBounds.Left:0.##}…{layerBounds.Right:0.##}");
            await SaveTextPlaceAsync(window, tile, "media-badge", ffmpeg, outputDirectory, new Thickness(6)).ConfigureAwait(true);
        }
        else
        {
            Console.WriteLine($"Text capture: no media badge on screen ({viewModel.TimelineGroups.SelectMany(group => group.Items).Count(item => item.ShowMediaBadge)} loaded tiles have one).");
        }

        viewModel.SelectMediaFilterCommand.Execute(viewModel.MediaFilterChips[0]);
        await SettleTextAsync(viewModel).ConfigureAwait(true);

        // iPhone Import's three steps (no iPhone connected).
        viewModel.NavigateToPage(LibraryShellViewModel.ImportIPhonePage);
        await SettleTextAsync(viewModel).ConfigureAwait(true);
        if (FindText(window, "Connect with a USB cable") is { } step && FindAncestorOf<Border>(step) is { } card)
        {
            await SaveTextPlaceAsync(window, card, "iphone-steps", ffmpeg, outputDirectory, new Thickness(6)).ConfigureAwait(true);
        }
        else
        {
            Console.WriteLine("Text capture: iPhone Import's steps are not on the page (an iPhone is connected?).");
        }

        // The viewer: its file name and the details.
        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        await SettleTextAsync(viewModel).ConfigureAwait(true);
        var asset = viewModel.TimelineGroups.SelectMany(group => group.Items).FirstOrDefault();
        if (asset is not null)
        {
            await viewModel.OpenViewerAsync(asset).ConfigureAwait(true);
            await Task.Delay(800).ConfigureAwait(true);
            if (Application.Current.Windows.OfType<ViewerWindow>().FirstOrDefault() is { } viewer)
            {
                viewer.Topmost = true;
                await SettleTextAsync(viewModel).ConfigureAwait(true);
                if (viewer.Content is FrameworkElement viewerRoot)
                {
                    var name = FindText(viewer, asset.OriginalFilename);
                    var camera = FindText(viewer, "Resolution");
                    if (name is not null)
                    {
                        await SaveTextPlaceAsync(viewer, (FrameworkElement)VisualTreeHelper.GetParent(name) ?? name, "viewer-title", ffmpeg, outputDirectory, new Thickness(6)).ConfigureAwait(true);
                    }

                    if (camera is not null && FindAncestorOf<Grid>(camera) is { } rows && VisualTreeHelper.GetParent(rows) is FrameworkElement panel)
                    {
                        await SaveTextPlaceAsync(viewer, panel, "viewer-details", ffmpeg, outputDirectory, new Thickness(6)).ConfigureAwait(true);
                    }

                    // The filmstrip with the current photo (the first: at the strip's left edge) and its ring.
                    if (FindNamed<Border>(viewer, "CurrentRing", _ => true) is { } ring && FindAncestorOf<ScrollViewer>(ring) is { } strip)
                    {
                        await SaveTextPlaceAsync(viewer, strip, "viewer-filmstrip", ffmpeg, outputDirectory, new Thickness(8)).ConfigureAwait(true);
                    }

                    _ = viewerRoot;
                }

                viewer.Close();
            }
        }
    }

    private static async Task SettleTextAsync(LibraryShellViewModel viewModel)
    {
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static void WakeScrubber(MainWindow window)
    {
        var scrubber = window.YearScrubber;
        scrubber.ShowPosition(window.PerformanceCatalogPosition + 0.5, byUser: true);
        scrubber.FlushThumbMove();
    }

    /// <summary>
    /// One place: the screen as it is (ClearType, the monitor's scale) and the window laid out again and rendered at 100,
    /// 125 and 150 %.
    /// </summary>
    private static async Task SaveTextPlaceAsync(Window window, FrameworkElement? target, string name, string? ffmpeg, string outputDirectory, Thickness pad)
    {
        if (target is null || !target.IsVisible)
        {
            Console.WriteLine($"Text capture: {name} is not on screen, skipped.");
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(window);
        if (ffmpeg is not null)
        {
            var topLeft = target.PointToScreen(new Point(-pad.Left, -pad.Top));
            var width = (int)Math.Ceiling((target.ActualWidth + pad.Left + pad.Right) * dpi.DpiScaleX);
            var height = (int)Math.Ceiling((target.ActualHeight + pad.Top + pad.Bottom) * dpi.DpiScaleY);
            var file = Path.Combine(outputDirectory, $"text-{name}-screen-{dpi.DpiScaleX * 100:0}.png");
            await GrabScreenAsync(ffmpeg, (int)Math.Round(topLeft.X), (int)Math.Round(topLeft.Y), width, height, file).ConfigureAwait(true);
            SaveEnlarged(file);
        }

        foreach (var scale in TextScales)
        {
            var file = Path.Combine(outputDirectory, $"text-{name}-dpi-{scale * 100:0}.png");
            if (RenderAtDpi(window, target, scale, pad) is { } bitmap)
            {
                WritePng(bitmap, file);
                SaveEnlarged(file);
            }
        }

        Console.WriteLine($"Design capture saved: text-{name}-*");
    }

    /// <summary>
    /// The window's content laid out again at <paramref name="scale"/> (VisualTreeHelper.SetRootDpi: layout rounding and
    /// text metrics as on a monitor at that scale) and rendered; the part around <paramref name="target"/>. A render keeps
    /// the text's shapes and positions; it draws in grayscale (ClearType is the screen's).
    /// </summary>
    private static BitmapSource? RenderAtDpi(Window window, FrameworkElement target, double scale, Thickness pad)
    {
        if (window.Content is not FrameworkElement root)
        {
            return null;
        }

        var size = new Size(root.ActualWidth, root.ActualHeight);
        window.Content = null;
        var host = new Border { Width = size.Width, Height = size.Height, Background = window.Background, DataContext = window.DataContext, Child = root };
        CopyInheritedProperties(window, host);
        VisualTreeHelper.SetRootDpi(host, new DpiScale(scale, scale));
        try
        {
            host.Measure(size);
            host.Arrange(new Rect(size));
            host.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)Math.Round(size.Width * scale), (int)Math.Round(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(host);
            if (!host.IsAncestorOf(target))
            {
                // A recycled row: not in the window laid out again.
                Console.WriteLine($"Text capture: {target.Name} is not laid out at {scale * 100:0} %, skipped.");
                return null;
            }

            var bounds = target.TransformToAncestor(host).TransformBounds(new Rect(target.RenderSize));
            var x = (int)Math.Max(0, Math.Floor((bounds.Left - pad.Left) * scale));
            var y = (int)Math.Max(0, Math.Floor((bounds.Top - pad.Top) * scale));
            var w = (int)Math.Min(bitmap.PixelWidth - x, Math.Ceiling((bounds.Width + pad.Left + pad.Right) * scale));
            var h = (int)Math.Min(bitmap.PixelHeight - y, Math.Ceiling((bounds.Height + pad.Top + pad.Bottom) * scale));
            return w <= 0 || h <= 0 ? null : new CroppedBitmap(bitmap, new Int32Rect(x, y, w, h));
        }
        finally
        {
            host.Child = null;
            window.Content = root;
            root.UpdateLayout();
        }
    }

    /// <summary>
    /// The lab: the same words (a day header, the scrubber's bubble, a step of iPhone Import, a muted count) in each text
    /// mode, at rest and 0.4 px off the pixel grid (as moving text was), on the surfaces they sit on.
    /// </summary>
    private static async Task CaptureTextLabAsync(string? ffmpeg, string outputDirectory)
    {
        var variable = (FontFamily)Application.Current.FindResource("PearlFontFamily");
        var section = (FontFamily)Application.Current.FindResource("PearlSectionFontFamily");
        var plainSegoe = new FontFamily("Segoe UI");
        var modes = new (string Name, bool Static, TextFormattingMode Formatting, TextHintingMode Hinting, TextRenderingMode Rendering)[]
        {
            ("Variable · Display · Fixed (before)", false, TextFormattingMode.Display, TextHintingMode.Fixed, TextRenderingMode.Auto),
            ("Variable · Display · Auto", false, TextFormattingMode.Display, TextHintingMode.Auto, TextRenderingMode.ClearType),
            ("Variable · Ideal · ClearType", false, TextFormattingMode.Ideal, TextHintingMode.Auto, TextRenderingMode.ClearType),
            ("Variable · Ideal · Grayscale", false, TextFormattingMode.Ideal, TextHintingMode.Auto, TextRenderingMode.Grayscale),
            ("Segoe UI (static) · Display · Fixed", true, TextFormattingMode.Display, TextHintingMode.Fixed, TextRenderingMode.Auto),
            ("Segoe UI (static) · Ideal · ClearType", true, TextFormattingMode.Ideal, TextHintingMode.Auto, TextRenderingMode.ClearType)
        };

        FrameworkElement BuildLab()
        {
            var lab = new StackPanel { Background = (Brush)Application.Current.FindResource("AppBackgroundBrush") };
            foreach (var mode in modes)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 6, 12, 6) };
                row.Children.Add(Sample(mode.Name, "PearlCaptionTextStyle", null, 270, mode, plain: true));
                row.Children.Add(Sample("21.02.2025", "PearlSectionTitleStyle", "PearlStickyHeaderBrush", 140, mode, sectionCut: true));
                row.Children.Add(Sample("February 2025", "PearlUiStrongTextStyle", "PearlScrubberBubbleBrush", 150, mode));
                row.Children.Add(Sample("Connect with a USB cable", "PearlBodyStrongTextStyle", "PearlCardBrush", 220, mode));
                row.Children.Add(Sample("Use the cable you charge with.", "PearlBodyTextStyle", "PearlCardBrush", 250, mode));
                row.Children.Add(Sample("17 items", "PearlUiTextStyle", "PearlGalleryCapsuleBrush", 90, mode));
                lab.Children.Add(row);
            }

            return lab;
        }

        Border Sample(string text, string style, string? surface, double width, (string Name, bool Static, TextFormattingMode Formatting, TextHintingMode Hinting, TextRenderingMode Rendering) mode, bool plain = false, bool sectionCut = false)
        {
            var block = new TextBlock { Text = text, Style = (Style)Application.Current.FindResource(style), TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };
            if (!plain)
            {
                TextOptions.SetTextFormattingMode(block, mode.Formatting);
                TextOptions.SetTextHintingMode(block, mode.Hinting);
                TextOptions.SetTextRenderingMode(block, mode.Rendering);
                block.FontFamily = mode.Static ? plainSegoe : sectionCut ? section : variable;
            }

            return new Border
            {
                Width = width,
                Height = 36,
                Margin = new Thickness(0, 0, 8, 0),
                Padding = new Thickness(10, 0, 10, 0),
                CornerRadius = new CornerRadius(plain ? 0 : 12),
                Background = surface is null ? Brushes.Transparent : (Brush)Application.Current.FindResource(surface),
                Child = block
            };
        }

        var labWindow = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            Left = 0,
            Top = 0,
            Topmost = true,
            ShowActivated = false,
            ShowInTaskbar = false,
            UseLayoutRounding = true,
            Content = BuildLab()
        };
        labWindow.Show();
        await Task.Delay(600).ConfigureAwait(true);
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var dpi = VisualTreeHelper.GetDpi(labWindow);
        if (ffmpeg is not null)
        {
            var origin = labWindow.PointToScreen(new Point(0, 0));
            var file = Path.Combine(outputDirectory, $"text-lab-screen-{dpi.DpiScaleX * 100:0}.png");
            await GrabScreenAsync(ffmpeg, (int)origin.X, (int)origin.Y, (int)(labWindow.ActualWidth * dpi.DpiScaleX), (int)(labWindow.ActualHeight * dpi.DpiScaleY), file).ConfigureAwait(true);
            SaveEnlarged(file);
        }

        labWindow.Close();
        foreach (var scale in TextScales)
        {
            var lab = BuildLab();
            VisualTreeHelper.SetRootDpi(lab, new DpiScale(scale, scale));
            lab.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            lab.Arrange(new Rect(lab.DesiredSize));
            lab.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(lab.ActualWidth * scale), (int)Math.Ceiling(lab.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(lab);
            var file = Path.Combine(outputDirectory, $"text-lab-dpi-{scale * 100:0}.png");
            WritePng(bitmap, file);
            SaveEnlarged(file);
        }

        Console.WriteLine("Design capture saved: text-lab-*");
    }

    private static async Task GrabScreenAsync(string ffmpeg, int x, int y, int width, int height, string file)
    {
        var grab = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var argument in new[]
                 {
                     "-y", "-hide_banner", "-loglevel", "error", "-f", "gdigrab", "-draw_mouse", "0", "-offset_x", $"{x}", "-offset_y", $"{y}",
                     "-video_size", $"{Math.Max(2, width)}x{Math.Max(2, height)}", "-i", "desktop", "-frames:v", "1", file
                 })
        {
            grab.ArgumentList.Add(argument);
        }

        using var process = Process.Start(grab)!;
        await process.WaitForExitAsync().ConfigureAwait(true);
    }

    /// <summary>The picture four times larger, every pixel a 4 × 4 square (no smoothing): file-x4.png.</summary>
    private static void SaveEnlarged(string file)
    {
        if (!File.Exists(file))
        {
            return;
        }

        BitmapSource source;
        using (var stream = File.OpenRead(file))
        {
            source = new FormatConvertedBitmap(BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad), PixelFormats.Bgra32, null, 0);
        }

        const int factor = 4;
        var width = source.PixelWidth;
        var height = source.PixelHeight;
        var pixels = new int[width * height];
        source.CopyPixels(pixels, width * 4, 0);
        var large = new int[width * factor * height * factor];
        for (var y = 0; y < height * factor; y++)
        {
            for (var x = 0; x < width * factor; x++)
            {
                large[(y * width * factor) + x] = pixels[((y / factor) * width) + (x / factor)];
            }
        }

        var enlarged = BitmapSource.Create(width * factor, height * factor, 96, 96, PixelFormats.Bgra32, null, large, width * factor * 4);
        WritePng(enlarged, Path.Combine(Path.GetDirectoryName(file)!, Path.GetFileNameWithoutExtension(file) + "-x4.png"));
    }

    private static TextBlock? FindText(DependencyObject root, string text)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is TextBlock { IsVisible: true } block && block.Text == text)
            {
                return block;
            }

            if (FindText(child, text) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static T? FindNamed<T>(DependencyObject root, string name, Func<T, bool> where) where T : FrameworkElement
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T element && element.Name == name && where(element))
            {
                return element;
            }

            if (FindNamed(child, name, where) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static T? FindAncestorOf<T>(DependencyObject element) where T : DependencyObject
    {
        for (var current = VisualTreeHelper.GetParent(element); current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is T match)
            {
                return match;
            }
        }

        return null;
    }

    private static FrameworkElement? FindSidebar(MainWindow window)
        => FindText(window, "Recently Added") is { } item ? FindAncestorOf<StackPanel>(item) is { } list ? FindAncestorOf<StackPanel>(list) ?? list : null : null;

    private static string DpiAwareness()
    {
        try
        {
            return GetAwarenessFromDpiAwarenessContext(GetThreadDpiAwarenessContext()) switch
            {
                0 => "unaware",
                1 => "system",
                2 => "per-monitor",
                var other => other.ToString()
            };
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return "unknown";
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetThreadDpiAwarenessContext();

    [DllImport("user32.dll")]
    private static extern int GetAwarenessFromDpiAwarenessContext(IntPtr context);
}
