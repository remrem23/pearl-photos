using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T14a, T14b, T14c: every colour is a theme key (none written into the pages, components or code), every theme has every
/// key, text and accents are at least AA in every theme, a theme changes on the fly in every open window (main window,
/// viewer, dialogs), Match Windows follows Windows' app mode, and the choice is made in Settings and kept (old values
/// read).
/// </summary>
[Collection("WPF design captures")]
public sealed class ThemeTests
{
    private static readonly string[] ThemeFiles = ["PearlGlassBrushes.xaml", "PearlDarkBrushes.xaml", "PearlPhotoOverlays.xaml"];

    [Fact]
    public void Every_theme_has_every_key()
    {
        var light = Keys("PearlGlassBrushes.xaml");
        var dark = Keys("PearlDarkBrushes.xaml");
        Assert.True(light.Count > 300, $"{light.Count} keys");
        Assert.Equal(light.Order(), dark.Order());
        // Both merge the photo overlays (the same in every theme).
        foreach (var palette in new[] { "PearlGlassBrushes.xaml", "PearlDarkBrushes.xaml" })
        {
            Assert.Contains("<ResourceDictionary Source=\"PearlPhotoOverlays.xaml\" />", ReadTheme(palette), StringComparison.Ordinal);
        }

        // Every key a page or component asks for with DynamicResource is in the palette (or is a style or a size).
        var known = light.Concat(Keys("PearlPhotoOverlays.xaml")).Concat(Keys("PearlComponents.xaml")).Concat(Keys("PearlTypography.xaml")).ToHashSet();
        foreach (var file in DesktopXaml())
        {
            var text = SourceText.Read(file);
            var local = Regex.Matches(text, @"x:Key=""([A-Za-z0-9]+)""").Select(match => match.Groups[1].Value).ToHashSet();
            foreach (Match match in Regex.Matches(text, @"(?:\{DynamicResource |ResourceKey="")([A-Za-z0-9]+)"))
            {
                var key = match.Groups[1].Value;
                Assert.True(known.Contains(key) || local.Contains(key), $"{Path.GetFileName(file)}: {key} is not a theme key");
            }
        }
    }

    [Fact]
    public void No_colour_is_written_outside_the_theme_files()
    {
        var hex = new Regex(@"#[0-9A-Fa-f]{6}(?:[0-9A-Fa-f]{2})?\b");
        foreach (var file in DesktopXaml().Where(file => !ThemeFiles.Contains(Path.GetFileName(file))))
        {
            var offenders = File.ReadLines(file).Select((line, index) => (line, index)).Where(entry => hex.IsMatch(entry.line))
                .Select(entry => $"{Path.GetFileName(file)}:{entry.index + 1}: {entry.line.Trim()}").ToList();
            Assert.True(offenders.Count == 0, string.Join("\n", offenders));
        }

        // Code draws no colour of its own. Exempt: the scroller's heartbeat (two fully transparent brushes that only
        // make WPF draw a frame), the design capture's canvas (tooling, not the app), and WPF's own SystemColors (the
        // icon's default before a theme brush is set), and the hand cursors (T122): a cursor is white with a dark outline in
        // every theme, like Windows' own arrow, since it is drawn over photos of any colour.
        var code = new Regex(@"Color\.FromRgb|Color\.FromArgb|(?<!System)Colors\.[A-Z]|(?<!System)Brushes\.[A-Z]|""#[0-9A-Fa-f]{6}");
        var exempt = new[] { "SmoothScrollViewer.cs", "DesignCaptureRunner", "HandCursors.cs" };
        foreach (var file in Directory.EnumerateFiles(Desktop(), "*.cs", SearchOption.AllDirectories)
                     .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                     .Where(path => !exempt.Any(name => Path.GetFileName(path).StartsWith(name, StringComparison.Ordinal))))
        {
            var offenders = File.ReadLines(file).Select((line, index) => (line, index)).Where(entry => code.IsMatch(entry.line))
                .Select(entry => $"{Path.GetFileName(file)}:{entry.index + 1}: {entry.line.Trim()}").ToList();
            Assert.True(offenders.Count == 0, string.Join("\n", offenders));
        }

        // The background picture is a theme resource.
        foreach (var file in DesktopXaml().Where(file => !ThemeFiles.Contains(Path.GetFileName(file))))
        {
            Assert.DoesNotContain("background.png", SourceText.Read(file), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Menus_and_tooltips_share_one_themed_look_and_Trash_is_red()
    {
        var components = ReadTheme("PearlComponents.xaml");
        Assert.Contains("<Style TargetType=\"{x:Type ContextMenu}\" BasedOn=\"{StaticResource PearlContextMenuStyle}\" />", components, StringComparison.Ordinal);
        Assert.Contains("<Style TargetType=\"{x:Type MenuItem}\" BasedOn=\"{StaticResource PearlMenuItemStyle}\" />", components, StringComparison.Ordinal);
        Assert.Contains("<Style TargetType=\"{x:Type ToolTip}\">", components, StringComparison.Ordinal);
        var main = SourceText.Read(Path.Combine(Desktop(), "MainWindow.xaml"));
        Assert.Contains("<MenuItem Header=\"Trash\" Command=\"{Binding MoveSelectedToTrashCommand}\" Style=\"{StaticResource PearlDangerMenuItemStyle}\" />", main, StringComparison.Ordinal);

        RunUi(async () =>
        {
            EnsureApplicationResources();
            var menu = new ContextMenu();
            var trash = new MenuItem { Header = "Trash", Style = (Style)Application.Current.FindResource("PearlDangerMenuItemStyle") };
            menu.Items.Add(new MenuItem { Header = "Open" });
            menu.Items.Add(trash);
            var host = new Window { Width = 300, Height = 200, Left = -20_000, Top = -20_000, ShowActivated = false, ShowInTaskbar = false };
            host.Show();
            menu.PlacementTarget = host;
            menu.IsOpen = true;
            await SettleAsync();
            var header = FindAll<TextBlock>(trash).First(text => text.Text == "Trash");
            Assert.Equal(((SolidColorBrush)Application.Current.FindResource("PearlDangerTextBrush")).Color, ((SolidColorBrush)header.Foreground).Color);
            menu.IsOpen = false;
            host.Close();
        });
    }

    [Trait("Category", "Slow")]
    [Fact]
    public void A_theme_changes_on_the_fly_in_every_open_window()
        => RunUi(async () =>
        {
            EnsureApplicationResources();
            var app = Application.Current;
            var system = new FakeSystem();
            var themes = new ThemeManager(app.Resources, system);
            var windows = new Window[]
            {
                new MainWindow { DataContext = new LibraryShellViewModel() },
                new ViewerWindow(),
                new DiagnosticExportWindow(new DiagnosticExportDialogViewModel()),
                new ReportProblemWindow(new ReportProblemDialogViewModel(new ProblemReportService(() => null), "Home", _ => { }, _ => { })),
                new AlbumPickerWindow([]),
                new AlbumRenameWindow(new AlbumRenameViewModel("Summer", []), _ => Task.FromResult<string?>(null))
            };
            try
            {
                foreach (var window in windows)
                {
                    window.Width = 1200;
                    window.Height = 800;
                    window.WindowStartupLocation = WindowStartupLocation.Manual;
                    window.Left = -20_000;
                    window.Top = -20_000;
                    window.ShowActivated = false;
                    window.ShowInTaskbar = false;
                    window.Show();
                }

                await SettleAsync();
                var light = PaletteValues(themes, dark: false);
                foreach (var window in windows)
                {
                    Assert.True(BrushesIn(window).Any(light.Contains), $"{window.GetType().Name} draws with Pearl Light");
                }

                themes.Apply(AppTheme.Dark);
                await SettleAsync();
                Assert.True(themes.IsDark);
                var dark = PaletteValues(themes, dark: true);
                foreach (var window in windows)
                {
                    var used = BrushesIn(window).ToList();
                    Assert.DoesNotContain(used, light.Contains);
                    Assert.Contains(used, dark.Contains);
                    // The title bar too (DWMWA_USE_IMMERSIVE_DARK_MODE), dialogs included.
                    Assert.True(ThemeManager.IsTitleBarDark(window), $"{window.GetType().Name}: the title bar is not dark");
                }

                // A dialog that opens while Pearl is dark has a dark title bar from the start.
                var late = new AlbumRenameWindow(new AlbumRenameViewModel("Later", []), _ => Task.FromResult<string?>(null))
                {
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -20_000, Top = -20_000, ShowActivated = false, ShowInTaskbar = false
                };
                ThemeManager.UseForTests(themes);
                try
                {
                    late.Show();
                    await SettleAsync();
                    Assert.True(ThemeManager.IsTitleBarDark(late));
                }
                finally
                {
                    late.Close();
                    ThemeManager.UseForTests(null);
                }

                // The same window, back to Light: nothing of the dark palette is left.
                themes.Apply(AppTheme.Light);
                await SettleAsync();
                Assert.False(themes.IsDark);
                foreach (var window in windows)
                {
                    Assert.DoesNotContain(BrushesIn(window), dark.Contains);
                    Assert.False(ThemeManager.IsTitleBarDark(window), $"{window.GetType().Name}: the title bar is still dark");
                }

                // Match Windows follows Windows' app mode, also when it changes while Pearl runs.
                system.Dark = true;
                themes.Apply(AppTheme.MatchWindows);
                Assert.True(themes.IsDark);
                system.Dark = false;
                system.RaiseChanged();
                await SettleAsync();
                Assert.False(themes.IsDark);
                Assert.Equal(AppTheme.MatchWindows, themes.Choice);
                system.Dark = true;
                system.RaiseChanged();
                await SettleAsync();
                Assert.True(themes.IsDark);
            }
            finally
            {
                themes.Apply(AppTheme.Light);
                foreach (var window in windows)
                {
                    window.Close();
                }
            }
        });

    [Fact]
    public void Windows_telling_that_its_app_mode_changed_is_noticed()
    {
        // Settings → Personalization → Colors raises UserPreferenceChanged (General); Match Windows listens to it. Other
        // changes (the keyboard, the mouse) are not a theme change.
        using var source = new WindowsSystemThemeSource();
        var changes = 0;
        source.Changed += (_, _) => changes++;
        var handler = typeof(WindowsSystemThemeSource).GetMethod("OnUserPreferenceChanged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        foreach (var category in new[] { Microsoft.Win32.UserPreferenceCategory.General, Microsoft.Win32.UserPreferenceCategory.Color, Microsoft.Win32.UserPreferenceCategory.VisualStyle })
        {
            handler.Invoke(source, [null, new Microsoft.Win32.UserPreferenceChangedEventArgs(category)]);
        }

        Assert.Equal(3, changes);
        handler.Invoke(source, [null, new Microsoft.Win32.UserPreferenceChangedEventArgs(Microsoft.Win32.UserPreferenceCategory.Keyboard)]);
        Assert.Equal(3, changes);
        // It reads Windows' own setting (whatever it is on this computer).
        _ = source.AppsUseDarkTheme;
    }

    [Fact]
    public void Text_and_accents_are_at_least_AA_in_every_theme()
    {
        // The page behind the panels: the app background with the background picture over it (its mean colour).
        foreach (var (palette, page) in new[] { ("PearlGlassBrushes.xaml", "#FFF2F0F8"), ("PearlDarkBrushes.xaml", "#FF15131F") })
        {
            var brushes = SolidColours(palette);
            var behind = Parse(page);
            foreach (var (text, back) in new[]
                     {
                         ("HighTextBrush", "SurfaceBrush"), ("TextBrush", "SurfaceBrush"), ("TextBrush", "PearlCardBrush"),
                         ("MutedBrush", "SurfaceBrush"), ("MutedBrush", "PearlCardBrush"), ("MutedBrush", "PearlSidebarBackgroundBrush"),
                         ("MutedBrush", "PearlNeutralChipBrush"), ("MutedBrush", "PearlFilterChipBrush"),
                         ("PearlSidebarCountTextBrush", "PearlSidebarBackgroundBrush"), ("PlaceholderTextBrush", "PearlFilterTextBoxBrush"),
                         ("PearlSearchPlaceholderTextBrush", "PearlSearchBoxBrush"), ("AccentBrush", "SurfaceBrush"),
                         ("PearlLinkBrush", "SurfaceBrush"), ("PearlOnAccentTextBrush", "PearlAccentSolidBrush"), ("PearlOnAccentTextBrush", "PearlDangerSolidBrush"),
                         ("PearlFilterChipSelectedTextBrush", "PearlFilterChipSelectedBrush"), ("PearlSuccessTextBrush", "PearlSuccessChipBrush"),
                         ("PearlWarningTextBrush", "PearlWarningChipBrush"), ("PearlDangerTextBrush", "PearlDangerChipBrush"),
                         ("PearlNeutralTextBrush", "PearlNeutralChipBrush"), ("PearlHeroSubtitleTextBrush", "PearlHeroBackgroundBrush"),
                         ("TextBrush", "PearlMenuBackgroundBrush"), ("PearlDangerTextBrush", "PearlMenuBackgroundBrush")
                     })
            {
                var background = Over(brushes[back], behind);
                var ratio = Contrast(Over(brushes[text], background), background);
                Assert.True(ratio >= 4.5, $"{palette}: {text} on {back} is {ratio:0.00}:1");
            }
        }
    }

    [Fact]
    public async Task The_theme_chosen_in_Settings_is_saved_and_drawn_at_once()
    {
        var general = SourceText.Read(Path.Combine(Desktop(), "MainWindow.xaml"));
        foreach (var choice in new[] { "CommandParameter=\"Light\"", "CommandParameter=\"Dark\"", "CommandParameter=\"MatchWindows\"", "Content=\"Match Windows\"" })
        {
            Assert.Contains(choice, general, StringComparison.Ordinal);
        }

        var folder = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(folder);
        try
        {
            var file = Path.Combine(folder, "settings.json");
            Exception? failure = null;
            RunUi(async () =>
            {
                try
                {
                    EnsureApplicationResources();
                    var themes = new ThemeManager(Application.Current.Resources, new FakeSystem());
                    ThemeManager.UseForTests(themes);
                    var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(file));
                    await viewModel.StartAsync(null);
                    Assert.True(viewModel.IsLightTheme);

                    // Drawn at once (before the file is written), then saved, with "Saved" beside it.
                    viewModel.SetThemeCommand.Execute("Dark");
                    Assert.True(themes.IsDark);
                    await viewModel.SettingsSave;
                    Assert.True(viewModel.IsDarkTheme);
                    Assert.True(viewModel.IsThemeSaved);
                    Assert.Equal(AppTheme.Dark, (await new AppSettingsService(file).LoadAsync()).Theme);

                    // Match Windows: Windows is light here, so Pearl is too.
                    viewModel.SetThemeCommand.Execute("MatchWindows");
                    Assert.False(themes.IsDark);
                    await viewModel.SettingsSave;
                    Assert.Equal(AppTheme.MatchWindows, (await new AppSettingsService(file).LoadAsync()).Theme);
                    themes.Apply(AppTheme.Light);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    ThemeManager.UseForTests(null);
                }
            });
            if (failure is not null)
            {
                throw failure;
            }
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    [Fact]
    public async Task The_theme_is_kept_in_the_settings_and_old_values_read()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(folder);
        try
        {
            var file = Path.Combine(folder, "settings.json");
            foreach (var (written, expected) in new[]
                     {
                         ("PearlLight", AppTheme.Light), ("GraphiteGlass", AppTheme.Light), ("MidnightPearl", AppTheme.Light),
                         ("Light", AppTheme.Light), ("Dark", AppTheme.Dark), ("MatchWindows", AppTheme.MatchWindows)
                     })
            {
                File.WriteAllText(file, $$"""{ "onboarding_completed": true, "theme": "{{written}}" }""");
                Assert.Equal(expected, (await new AppSettingsService(file).LoadAsync()).Theme);
            }

            var service = new AppSettingsService(file);
            await service.SaveAsync((await service.LoadAsync()) with { Theme = AppTheme.MatchWindows });
            Assert.Contains("\"theme\": \"MatchWindows\"", SourceText.Read(file), StringComparison.Ordinal);
            Assert.Equal(AppTheme.MatchWindows, (await new AppSettingsService(file).LoadAsync()).Theme);

            // The view model hands the saved choice to the theme manager when the settings load.
            Exception? failure = null;
            RunUi(async () =>
            {
                try
                {
                    EnsureApplicationResources();
                    var themes = new ThemeManager(Application.Current.Resources, new FakeSystem());
                    ThemeManager.UseForTests(themes);
                    var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(file));
                    await viewModel.StartAsync(null);
                    Assert.Equal(AppTheme.MatchWindows, themes.Choice);
                    themes.Apply(AppTheme.Light);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    ThemeManager.UseForTests(null);
                }
            });
            if (failure is not null)
            {
                throw failure;
            }
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    // Helpers ---------------------------------------------------------------------------------------------------

    /// <summary>A palette's solid brushes as colours (a Color key it refers to resolved), read from its file.</summary>
    private static Dictionary<string, Color> SolidColours(string palette)
    {
        var text = ReadTheme(palette);
        var colours = Regex.Matches(text, @"<Color x:Key=""(\w+)"">(#[0-9A-Fa-f]{8})</Color>")
            .ToDictionary(match => match.Groups[1].Value, match => Parse(match.Groups[2].Value));
        return Regex.Matches(text, @"<SolidColorBrush x:Key=""(\w+)"" Color=""([^""]+)""")
            .ToDictionary(
                match => match.Groups[1].Value,
                match => match.Groups[2].Value.StartsWith('#')
                    ? Parse(match.Groups[2].Value)
                    : colours[Regex.Match(match.Groups[2].Value, @"StaticResource (\w+)").Groups[1].Value]);
    }

    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static Color Over(Color top, Color bottom)
    {
        var a = top.A / 255.0;
        byte Mix(byte up, byte down) => (byte)Math.Round(up * a + down * (1 - a));
        return Color.FromRgb(Mix(top.R, bottom.R), Mix(top.G, bottom.G), Mix(top.B, bottom.B));
    }

    private static double Contrast(Color one, Color other)
    {
        static double Channel(byte value)
        {
            var v = value / 255.0;
            return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        static double Luminance(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        var (a, b) = (Luminance(one), Luminance(other));
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    /// <summary>The brushes of a palette dictionary itself (not the photo overlays it merges).</summary>
    private static HashSet<Brush> PaletteValues(ThemeManager themes, bool dark)
    {
        var resources = Application.Current.Resources.MergedDictionaries;
        var palette = resources.First(dictionary => dictionary.Source is { } source
                                                    && source.OriginalString.EndsWith(dark ? "PearlDarkBrushes.xaml" : "PearlGlassBrushes.xaml", StringComparison.OrdinalIgnoreCase));
        return palette.Values.OfType<Brush>().ToHashSet();
    }

    private static IEnumerable<Brush> BrushesIn(DependencyObject root)
    {
        foreach (var element in FindAll<DependencyObject>(root).Prepend(root))
        {
            Brush?[] brushes = element switch
            {
                Border border => [border.Background, border.BorderBrush],
                Control control => [control.Background, control.Foreground, control.BorderBrush],
                TextBlock text => [text.Foreground],
                Panel panel => [panel.Background],
                System.Windows.Shapes.Shape shape => [shape.Fill, shape.Stroke],
                _ => []
            };
            foreach (var brush in brushes)
            {
                if (brush is not null)
                {
                    yield return brush;
                }
            }
        }
    }

    private static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        var count = root is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetChildrenCount(root) : 0;
        for (var index = 0; index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var descendant in FindAll<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private static void RunUi(Func<Task> test)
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
                try
                {
                    await test();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "the UI test did not finish");
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }

    private static async Task SettleAsync()
    {
        for (var pass = 0; pass < 3; pass++)
        {
            await Task.Delay(30);
            await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }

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

    private static HashSet<string> Keys(string themeFile)
        => Regex.Matches(ReadTheme(themeFile), @"x:Key=""([A-Za-z0-9]+)""").Select(match => match.Groups[1].Value).ToHashSet();

    private static string ReadTheme(string file) => SourceText.Read(Path.Combine(Desktop(), "Themes", file));

    private static IEnumerable<string> DesktopXaml()
        => Directory.EnumerateFiles(Desktop(), "*.xaml", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private static string Desktop() => Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop");

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PearlPhotos.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }

    private sealed class FakeSystem : ISystemThemeSource
    {
        public bool Dark { get; set; }

        public bool AppsUseDarkTheme => Dark;

        public event EventHandler? Changed;

        public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
    }
}
