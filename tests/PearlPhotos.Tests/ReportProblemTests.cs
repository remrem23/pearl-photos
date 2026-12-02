using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T112 (D33): Report a problem. The button is in the title bar on every page and never runs into the search box or
/// Import; Save keeps what the person wrote; Send builds the report, shows it in Explorer and opens the developer's bot.
/// Pearl itself sends nothing. Services are fakes here: no Explorer, no browser.
/// </summary>
public sealed class ReportProblemTests
{
    private static readonly string[] Pages =
    [
        LibraryShellViewModel.HomeNavigation,
        LibraryShellViewModel.AllPhotosNavigation,
        LibraryShellViewModel.FavoritesNavigation,
        LibraryShellViewModel.RecentlyAddedNavigation,
        LibraryShellViewModel.AlbumsNavigation,
        LibraryShellViewModel.DuplicatesPage,
        LibraryShellViewModel.TrashPage,
        LibraryShellViewModel.ImportIPhonePage,
        LibraryShellViewModel.ImportFolderPage,
        LibraryShellViewModel.RecentImportsPage,
        LibraryShellViewModel.LibraryHealthPage,
        LibraryShellViewModel.SettingsPage
    ];

    [Trait("Category", "Slow")]
    [Fact]
    public void The_button_is_on_every_page_and_clear_of_search_and_Import_at_100_125_and_150_percent()
        => RunUi(async () =>
        {
            var root = TestLibraryFactory.CreateTempLibraryPath();
            var settingsFolder = TestLibraryFactory.CreateTempLibraryPath();
            // Its own settings: the real ones could open the person's own library.
            var settings = new AppSettingsService(Path.Combine(settingsFolder, "settings.json"));
            await settings.SaveAsync(new AppSettings { OnboardingCompleted = true });
            var viewModel = new LibraryShellViewModel(appSettingsService: settings);
            var window = Show(viewModel, 1920, 1000);
            try
            {
                // No library yet (first run): the button is there too.
                await viewModel.StartAsync(null);
                await SettleAsync();
                Assert.True(window.ReportProblemButton.IsVisible, "no library: the button is not shown");

                await viewModel.OpenLibraryAsync(root);
                Assert.False(viewModel.IsSetupMode);
                foreach (var page in Pages)
                {
                    viewModel.NavigateToPage(page);
                    await SettleAsync();
                    Assert.True(window.ReportProblemButton.IsVisible, $"{page}: the button is not shown");
                }

                // Favorites: the top bar has Import (T144: on an empty library's Home and All photos, the big buttons stand
                // for it and Import hides).
                viewModel.NavigateToPage(LibraryShellViewModel.FavoritesNavigation);
                // The widest window a 1920-pixel screen allows at 100, 125 and 150 % scaling, and Pearl's narrowest.
                foreach (var width in new[] { 1920d, 1536d, 1280d, 1120d })
                {
                    window.Width = width;
                    await SettleAsync();
                    var button = Bounds(window.ReportProblemButton, window);
                    var search = Bounds(FindAncestor<Border>(window.SearchTextBox)!, window);
                    var import = Bounds(FindImportButton(window.TopCommandBar), window);
                    var searchArea = FindAncestor<Grid>(FindAncestor<Border>(window.SearchTextBox)!)!;
                    var searchColumn = window.TopCommandBar.ColumnDefinitions[0].ActualWidth;
                    Assert.True(searchArea.ActualWidth + searchArea.Margin.Left + searchArea.Margin.Right <= searchColumn + 0.5,
                        $"{width}: the search box ({searchArea.ActualWidth:0} + margins) is cut off by its column ({searchColumn:0})");
                    var windowButtons = window.TopCommandBar.ColumnDefinitions[4];
                    Assert.True(Bounds(window.TopCommandBar, window).Right <= window.ActualWidth + 0.5 && windowButtons.ActualWidth >= 140,
                        $"{width}: the window's buttons are cut off ({windowButtons.ActualWidth:0})");
                    Assert.True(button.Left >= search.Right + 8, $"{width}: the button {button} runs into the search box {search}");
                    Assert.True(button.Right <= import.Left - 8, $"{width}: the button {button} runs into Import {import}; window {window.ActualWidth}, columns {string.Join(",", window.TopCommandBar.ColumnDefinitions.Select(c => c.ActualWidth.ToString("0")))}");
                    Assert.Equal(width >= MainWindow.ReportProblemLabelMinWindowWidth, window.ReportProblemLabel.IsVisible);
                    Assert.Equal("Report a problem", window.ReportProblemButton.ToolTip);
                }
            }
            finally
            {
                window.Close();
                await viewModel.ShutdownAsync();
                TestLibraryFactory.DeleteTempLibrary(root);
                TestLibraryFactory.DeleteTempLibrary(settingsFolder);
            }
        });

    [Fact]
    public async Task Save_keeps_the_text_with_the_section_and_can_be_pressed_again()
    {
        var service = new FakeReports();
        var dialog = new ReportProblemDialogViewModel(service, "Library / All Photos", _ => { }, _ => { });
        Assert.False(dialog.SaveCommand.CanExecute(null));

        dialog.Text = "The grid jumped when I scrolled.";
        Assert.True(dialog.SaveCommand.CanExecute(null));
        await dialog.SaveAsync();
        Assert.Equal([("The grid jumped when I scrolled.", "Library / All Photos")], service.Saved);
        Assert.Equal("Saved. You can write more any time.", dialog.Status);
        Assert.Equal("", dialog.Text);

        dialog.Text = "And again.";
        await dialog.SaveAsync();
        Assert.Equal(2, service.Saved.Count);
        Assert.Equal(0, service.Built);
    }

    [Fact]
    public async Task Send_builds_the_report_shows_it_in_Explorer_and_opens_the_bot()
    {
        var service = new FakeReports();
        var revealed = new List<string>();
        var opened = new List<string>();
        var dialog = new ReportProblemDialogViewModel(service, "Settings", revealed.Add, opened.Add) { Text = "Import stopped." };

        await dialog.SendAsync();

        Assert.Equal([("Import stopped.", "Settings")], service.Saved);
        Assert.Equal(1, service.Built);
        Assert.Equal([FakeReports.ReportPath], revealed);
        Assert.Equal(["https://t.me/PearlPhotosBot"], opened);
        Assert.Contains("Drag the file into the chat with the bot.", dialog.Status, StringComparison.Ordinal);

        // No browser (no internet does not matter: Pearl sends nothing): the file is ready, and the bot's link is said.
        var offline = new ReportProblemDialogViewModel(service, "Settings", _ => { }, _ => throw new System.ComponentModel.Win32Exception("no browser"));
        await offline.SendAsync();
        Assert.Contains("https://t.me/PearlPhotosBot", offline.Status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_shell_opens_the_window_from_any_page_with_its_section()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var dialogs = new FakeDialogs();
        var service = new FakeReports();
        var viewModel = new LibraryShellViewModel { ReportProblemDialogs = dialogs, ProblemReports = service };
        try
        {
            await viewModel.OpenLibraryAsync(root);
            viewModel.NavigateToPage(LibraryShellViewModel.TrashPage);
            viewModel.ReportProblemCommand.Execute(null);

            var shown = Assert.Single(dialogs.Shown);
            Assert.Same(viewModel.LastReportProblemDialog, shown);
            shown.Text = "Restore did nothing.";
            await shown.SaveAsync();
            Assert.Equal("Restore did nothing.", service.Saved.Single().Text);
            Assert.Contains("Trash", service.Saved.Single().Section, StringComparison.Ordinal);
        }
        finally
        {
            await viewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    /// <summary>
    /// T113: the window uses the Platform's real service (T110), not a stand-in: Save writes the note into Pearl's work log
    /// as feedback, with the part of Pearl it was written in. The zip itself is WorkLogTests'.
    /// </summary>
    [Fact]
    public async Task Save_writes_the_note_into_Pearls_work_log()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        PearlLog.FolderOverride = Path.Combine(root, "Logs");
        try
        {
            var viewModel = new LibraryShellViewModel();
            Assert.IsType<ProblemReportService>(viewModel.ProblemReports);
            var dialog = new ReportProblemDialogViewModel(viewModel.ProblemReports, "Import from folder", _ => { }, _ => { })
            {
                Text = "Import stopped at 40 %."
            };

            await dialog.SaveAsync();
            PearlLog.Flush();

            var log = File.ReadAllText(PearlLog.CurrentFile);
            Assert.Contains("FEEDBACK", log, StringComparison.Ordinal);
            Assert.Contains("section=Import from folder", log, StringComparison.Ordinal);
            Assert.Contains("Import stopped at 40 %.", log, StringComparison.Ordinal);
        }
        finally
        {
            PearlLog.FolderOverride = null;
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    /// <summary>
    /// T115 (6): the owner wrote a description and pressed Send without Save; the report must carry it. Send keeps what is in
    /// the box first, then gathers the report (the real service and builder, temporary log folders).
    /// </summary>
    [Fact]
    public async Task Send_without_Save_puts_the_description_into_the_report()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var viewModel = new LibraryShellViewModel(diagnosticExportDialogService: new NoDiagnosticReport());
        try
        {
            // As the owner had it: a library open, its Logs folder takes Pearl's work log.
            await viewModel.OpenLibraryAsync(root);
            var revealed = new List<string>();
            var dialog = new ReportProblemDialogViewModel(viewModel.ProblemReports, "Settings / Library", revealed.Add, _ => { })
            {
                Text = "Show in Explorer next to the library location says the folder is missing." + Environment.NewLine + "It is there."
            };

            await dialog.SendAsync();

            var zip = Assert.Single(revealed);
            using var archive = ZipFile.OpenRead(zip);
            using var reader = new StreamReader(archive.GetEntry("feedback.txt")!.Open());
            var feedback = await reader.ReadToEndAsync();
            Assert.Contains("Show in Explorer next to the library location says the folder is missing.", feedback, StringComparison.Ordinal);
            Assert.Contains("It is there.", feedback, StringComparison.Ordinal);
            Assert.Contains("section=Settings / Library", feedback, StringComparison.Ordinal);
            Assert.Equal("", dialog.Text);
        }
        finally
        {
            await viewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    private sealed class NoDiagnosticReport : IDiagnosticExportDialogService
    {
        public bool Confirm(DiagnosticExportDialogViewModel dialog) => false;
    }

    /// <summary>
    /// Pictures of the button and the window in light and dark at 100, 125 and 150 %, and of the first-run question "Open
    /// photos with Pearl Photos?" (T110), for a person to look at. Written only when PEARL_T112_SHOTS names a folder
    /// (nothing is written in a normal test run); PEARL_T112_SHOTS_LANGUAGE=Russian draws them in Russian (T113).
    /// </summary>
    [Fact]
    public void Pictures_of_the_button_and_the_window()
    {
        if (Environment.GetEnvironmentVariable("PEARL_T112_SHOTS") is not { Length: > 0 } folder)
        {
            return;
        }

        var russian = string.Equals(Environment.GetEnvironmentVariable("PEARL_T112_SHOTS_LANGUAGE"), "Russian", StringComparison.OrdinalIgnoreCase);
        RunUi(async () =>
        {
            Directory.CreateDirectory(folder);
            if (russian)
            {
                PearlPhotos.Core.Localization.PearlLanguage.Apply(PearlPhotos.Core.Localization.UiLanguage.Russian);
            }

            var themes = new ThemeManager(Application.Current.Resources, new LightSystem());
            var root = TestLibraryFactory.CreateTempLibraryPath();
            var viewModel = new LibraryShellViewModel();
            try
            {
                await viewModel.OpenLibraryAsync(root);
                foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
                {
                    themes.Apply(theme);
                    foreach (var (width, scale) in new[] { (1920d, 1.0), (1536d, 1.25), (1280d, 1.5), (1120d, 1.5) })
                    {
                        var window = Show(viewModel, width, 300);
                        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
                        await SettleAsync();
                        Save(window, new Rect(0, 0, width, 90), scale, Path.Combine(folder, $"titlebar-{theme}-{width:0}px-{scale * 100:0}pc.png"));
                        window.Close();
                    }

                    var dialog = new ReportProblemDialogViewModel(new FakeReports(), "Library", _ => { }, _ => { });
                    var dialogWindow = new ReportProblemWindow(dialog) { Left = -20_000, Top = -20_000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
                    dialogWindow.Show();
                    await SettleAsync();
                    Save(dialogWindow, new Rect(0, 0, dialogWindow.ActualWidth, dialogWindow.ActualHeight), 1.25, Path.Combine(folder, $"dialog-empty-{theme}.png"));
                    dialog.Text = "I added a folder of 2,000 photos and the grid stayed empty for a minute. I expected the photos to appear while it was reading.";
                    await dialog.SaveAsync();
                    dialog.Text = "One more thing.";
                    await SettleAsync();
                    Save(dialogWindow, new Rect(0, 0, dialogWindow.ActualWidth, dialogWindow.ActualHeight), 1.25, Path.Combine(folder, $"dialog-saved-{theme}.png"));
                    dialogWindow.Close();

                    var question = new PearlDialogWindow(PearlPhotos.Desktop.App.OpenPhotosQuestion()) { Left = -20_000, Top = -20_000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
                    question.Show();
                    await SettleAsync();
                    Save(question, new Rect(0, 0, question.ActualWidth, question.ActualHeight), 1.25, Path.Combine(folder, $"open-photos-question-{theme}.png"));
                    question.Close();
                }
            }
            finally
            {
                PearlPhotos.Core.Localization.PearlLanguage.Apply(PearlPhotos.Core.Localization.UiLanguage.English);
                themes.Apply(AppTheme.Light);
                await viewModel.ShutdownAsync();
                TestLibraryFactory.DeleteTempLibrary(root);
            }
        });
    }

    private static void Save(Window window, Rect area, double scale, string path)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth * scale), (int)Math.Ceiling(window.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var crop = new CroppedBitmap(bitmap, new Int32Rect(0, 0, (int)Math.Min(bitmap.PixelWidth, area.Width * scale), (int)Math.Min(bitmap.PixelHeight, area.Height * scale)));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(crop));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static MainWindow Show(LibraryShellViewModel viewModel, double width, double height)
    {
        var window = new MainWindow
        {
            DataContext = viewModel,
            Width = width,
            Height = height,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20_000,
            Top = -20_000,
            ShowActivated = false,
            ShowInTaskbar = false
        };
        window.Show();
        return window;
    }

    private static Rect Bounds(FrameworkElement element, Visual root)
        => element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));

    private static Button FindImportButton(DependencyObject root)
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is Button { ToolTip: "Import" } button)
            {
                return button;
            }

            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
            {
                stack.Push(VisualTreeHelper.GetChild(node, index));
            }
        }

        throw new InvalidOperationException("No Import button.");
    }

    private static T? FindAncestor<T>(DependencyObject node) where T : DependencyObject
    {
        for (var current = VisualTreeHelper.GetParent(node); current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is T match)
            {
                return match;
            }
        }

        return null;
    }

    private static async Task SettleAsync()
    {
        for (var pass = 0; pass < 3; pass++)
        {
            await Task.Delay(40);
            await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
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
                    ViewerLiveTests.EnsureApplicationResources();
                    var app = Application.Current!;
                    app.Resources["BoolToVisibility"] = app.TryFindResource("BoolToVisibility") ?? new BooleanToVisibilityConverter();
                    app.Resources["PageEqualsConverter"] = app.TryFindResource("PageEqualsConverter") ?? new PageEqualsConverter();
                    app.Resources["PhotoTileWidthConverter"] = app.TryFindResource("PhotoTileWidthConverter") ?? new PhotoTileWidthConverter();
                    app.Resources["FillWhenTrue"] = app.TryFindResource("FillWhenTrue") ?? new IconVariantConverter();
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(3)), "the window test did not finish");
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }

    private sealed class FakeReports : IProblemReportService
    {
        public const string ReportPath = @"C:\Reports\PearlPhotos-report.zip";

        public List<(string Text, string Section)> Saved { get; } = [];

        public int Built { get; private set; }

        public Task SaveFeedbackAsync(string text, string section, CancellationToken ct = default)
        {
            Saved.Add((text, section));
            return Task.CompletedTask;
        }

        public Task<string> BuildReportAsync(CancellationToken ct = default)
        {
            Built++;
            return Task.FromResult(ReportPath);
        }
    }

    private sealed class FakeDialogs : IReportProblemDialogService
    {
        public List<ReportProblemDialogViewModel> Shown { get; } = [];

        public void Show(ReportProblemDialogViewModel viewModel) => Shown.Add(viewModel);
    }

    private sealed class LightSystem : ISystemThemeSource
    {
        public bool AppsUseDarkTheme => false;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }
    }
}
