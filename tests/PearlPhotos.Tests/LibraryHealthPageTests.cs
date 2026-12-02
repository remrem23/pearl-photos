using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Ellipse = System.Windows.Shapes.Ellipse;
using System.Windows.Threading;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T27: Library Health replaces Diagnostics, and its Background work card replaces the Jobs page. The five states of the
/// status, Fix safe issues only when something can be fixed and only after a yes, the three cards, no lifetime log
/// counters and no Refresh, For support folded, nothing leading to Jobs, the sidebar's entry and its dot, and the
/// report showing what goes in and leaving paths out unless asked.
/// </summary>
[Collection("WPF design captures")]
public sealed class LibraryHealthPageTests
{
    [Fact]
    public void The_five_states_read_right_and_only_attention_and_problem_light_the_sidebar()
    {
        var viewModel = new LibraryShellViewModel();
        var cases = new (LibraryHealthSnapshot Snapshot, string Title, bool Alert, bool CanFix)[]
        {
            (LibraryHealthSamples.NotChecked(), "Not checked yet", false, false),
            (LibraryHealthSamples.Checking(), "Checking your library…", false, false),
            (LibraryHealthSamples.Healthy(), "Healthy", false, false),
            (LibraryHealthSamples.NeedsAttention(), "Needs attention", true, true),
            (LibraryHealthSamples.Problem(), "Problem", true, false)
        };
        foreach (var (snapshot, title, alert, canFix) in cases)
        {
            viewModel.ShowLibraryHealthSample(snapshot);
            Assert.Equal(title, viewModel.HealthStatusTitle);
            Assert.Equal(alert, viewModel.IsLibraryHealthAlert);
            Assert.Equal(canFix, viewModel.CanFixLibraryHealthSafely);
            Assert.False(string.IsNullOrWhiteSpace(viewModel.HealthStatusSentence));
        }

        viewModel.ShowLibraryHealthSample(LibraryHealthSamples.NotChecked());
        Assert.Equal("Never checked", viewModel.HealthStatusWhen);
        Assert.Contains("by itself", viewModel.HealthStatusSentence, StringComparison.Ordinal);
        viewModel.ShowLibraryHealthSample(LibraryHealthSamples.Healthy());
        Assert.StartsWith("Checked today ", viewModel.HealthStatusWhen, StringComparison.Ordinal);
        viewModel.ShowLibraryHealthSample(LibraryHealthSamples.NeedsAttention());
        Assert.Equal("2 issues can be fixed safely.", viewModel.HealthStatusSentence);
        // A problem says what to do, in one sentence.
        viewModel.ShowLibraryHealthSample(LibraryHealthSamples.Problem());
        Assert.Contains("restore the latest catalog backup", viewModel.HealthStatusSentence, StringComparison.Ordinal);
        Assert.True(viewModel.IsHealthProblem);
    }

    [Fact]
    public void Only_the_first_backup_still_to_come_is_healthy_on_the_page_and_in_the_sidebar()
    {
        var viewModel = new LibraryShellViewModel();
        viewModel.ShowLibraryHealthSample(LibraryHealthSamples.NoCatalogBackup());
        viewModel.ShowCatalogBackupSample(null, 0);
        Assert.Equal("Healthy", viewModel.HealthStatusTitle);
        Assert.False(viewModel.IsLibraryHealthAlert);
        Assert.False(viewModel.IsHealthBackupsAttention);
        Assert.Equal("No catalog copy yet", viewModel.HealthBackupsTitle);
        Assert.Contains("Pearl makes the first one when it closes", viewModel.HealthBackupsSentence, StringComparison.Ordinal);
        var row = viewModel.LibraryHealthAllCategories.Single(category => category.Title == "Catalog copies");
        Assert.False(row.NeedsAttention);
        Assert.Contains("Pearl makes the first one when it closes", row.Summary, StringComparison.Ordinal);

        // Page and sidebar agree in each of the cases that stay amber.
        foreach (var amber in new[]
                 {
                     // Pearl won't make one by itself.
                     LibraryHealthSamples.NoCatalogBackup(automaticBackupsOn: false),
                     // The last one failed.
                     LibraryHealthSamples.NoCatalogBackupAfterAFailure(),
                     // Something else as well.
                     LibraryHealthSamples.FolderAndBackupNeedALook()
                 })
        {
            viewModel.ShowLibraryHealthSample(amber);
            Assert.Equal("Needs attention", viewModel.HealthStatusTitle);
            Assert.True(viewModel.IsLibraryHealthAlert);
            Assert.True(viewModel.IsHealthBackupsAttention);
            Assert.DoesNotContain("Pearl makes the first one", viewModel.HealthBackupsSentence, StringComparison.Ordinal);
        }
    }

    private static async Task WaitForStateAsync(LibraryShellViewModel viewModel, LibraryHealthState state)
    {
        for (var wait = 0; wait < 250 && viewModel.LibraryHealth.State != state; wait++)
        {
            await Task.Delay(20);
        }

        Assert.Equal(state, viewModel.LibraryHealth.State);
    }

    [Fact]
    public async Task On_a_new_library_the_page_is_healthy_and_the_choice_in_Settings_changes_it_at_once()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var settings = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        try
        {
            var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settings));
            await viewModel.OpenLibraryAsync(root);
            await viewModel.RunLibraryHealthCheckAsync(HealthCheckDepth.Quick);

            Assert.Equal(LibraryHealthState.Healthy, viewModel.LibraryHealth.State);
            Assert.False(viewModel.IsLibraryHealthAlert);
            Assert.True(viewModel.BackupDatabaseCommand.CanExecute(null));

            viewModel.SettingsAutomaticCatalogBackup = false;
            await WaitForStateAsync(viewModel, LibraryHealthState.NeedsAttention);
            Assert.Equal("Needs attention", viewModel.HealthStatusTitle);
            Assert.True(viewModel.IsLibraryHealthAlert);

            viewModel.SettingsAutomaticCatalogBackup = true;
            await WaitForStateAsync(viewModel, LibraryHealthState.Healthy);
            Assert.False(viewModel.IsLibraryHealthAlert);
            await viewModel.ShutdownAsync();
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(Path.GetDirectoryName(settings)!);
        }
    }

    [Fact]
    public void The_samples_say_checked_today_at_any_time_of_day()
    {
        var report = LibraryHealthSamples.Healthy();
        var now = DateTimeOffset.Now;
        Assert.Equal(now.Date, report.LastCheckedAtUtc!.Value.ToLocalTime().Date);
    }

    [Trait("Category", "Slow")]
    [Fact]
    public void The_window_shows_each_state_with_its_button_its_indicator_and_the_sidebar_dot()
        => RunWindow(async (window, viewModel) =>
        {
            viewModel.NavigateToPage(LibraryShellViewModel.LibraryHealthPage);
            var fix = (Button)window.FindName("FixSafeIssuesButton");
            var spinner = (FrameworkElement)window.FindName("HealthCheckingIndicator");
            var dot = (Ellipse)window.FindName("LibraryHealthNavDot");
            var title = (TextBlock)window.FindName("HealthStatusTitle");
            foreach (var (snapshot, expectedTitle, showsFix, spins, showsDot) in new[]
                     {
                         (LibraryHealthSamples.NotChecked(), "Not checked yet", false, false, false),
                         (LibraryHealthSamples.Checking(), "Checking your library…", false, true, false),
                         (LibraryHealthSamples.Healthy(), "Healthy", false, false, false),
                         (LibraryHealthSamples.NeedsAttention(), "Needs attention", true, false, true),
                         (LibraryHealthSamples.Problem(), "Problem", false, false, true)
                     })
            {
                viewModel.ShowLibraryHealthSample(snapshot);
                await SettleAsync();
                Assert.Equal(expectedTitle, title.Text);
                Assert.Equal(showsFix, fix.IsVisible);
                Assert.Equal(spins, spinner.IsVisible);
                Assert.Equal(showsDot, dot.IsVisible);
            }

            // For support is folded when the page opens.
            Assert.False(((Expander)window.FindName("HealthForSupport")).IsExpanded);
            Assert.False(((FrameworkElement)window.FindName("DiagnosticsEventsGrid")).IsVisible);
        });

    [Fact]
    public async Task Fix_safe_issues_asks_first_with_the_plan_and_does_nothing_without_a_yes()
    {
        using var temp = new TempFolder();
        var confirmations = new AnsweringConfirmations { Answer = false };
        var viewModel = new LibraryShellViewModel(
            confirmationService: confirmations,
            appSettingsService: new AppSettingsService(Path.Combine(temp.Path, "settings.json")));
        await viewModel.OpenLibraryAsync(Path.Combine(temp.Path, "Library"));
        await viewModel.LibraryHealthLoad;

        // Nothing to fix: no question.
        viewModel.ShowLibraryHealthSample(LibraryHealthSamples.Healthy());
        Assert.False(viewModel.CanFixLibraryHealthSafely);
        await ((AsyncRelayCommand)viewModel.RepairSafeIssuesCommand).ExecuteAsync();
        Assert.Equal(0, confirmations.Count);

        // Two fixes: asked, with each of them; No changes nothing.
        viewModel.ShowLibraryHealthSample(LibraryHealthSamples.NeedsAttention());
        Assert.True(viewModel.CanFixLibraryHealthSafely);
        await ((AsyncRelayCommand)viewModel.RepairSafeIssuesCommand).ExecuteAsync();
        Assert.Equal(1, confirmations.Count);
        // A Pearl dialog (T66): the question, and its button says the action.
        Assert.Equal("Fix 2 issues?", confirmations.LastTitle);
        Assert.Equal(("Fix 2 issues", ConfirmationKind.Normal), confirmations.Verbs[^1]);
        Assert.Contains("Make 12 thumbnails again.", confirmations.LastMessage, StringComparison.Ordinal);
        Assert.Contains("leftover copies from unfinished imports", confirmations.LastMessage, StringComparison.Ordinal);
        Assert.Contains("not changed, moved or deleted", confirmations.LastMessage, StringComparison.Ordinal);
        Assert.Contains("Nothing was changed", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void The_cards_tell_folders_backups_and_background_work_plainly()
    {
        var viewModel = new LibraryShellViewModel();

        viewModel.ShowLibraryFoldersSample(LibraryHealthSamples.FoldersAllFound);
        Assert.Equal("3 folders, all found", viewModel.HealthFoldersTitle);
        Assert.False(viewModel.HasUnavailableFolders);
        viewModel.ShowLibraryFoldersSample(LibraryHealthSamples.FoldersWithOneUnavailable);
        Assert.Equal("1 unavailable: Drive E", viewModel.HealthFoldersTitle);
        Assert.True(viewModel.HasUnavailableFolders);
        viewModel.ShowLibraryFoldersSample([]);
        Assert.Equal("No folders added", viewModel.HealthFoldersTitle);

        viewModel.ShowCatalogBackupSample(null, 0);
        Assert.True(viewModel.HasNoCatalogBackup);
        Assert.Equal("No catalog copy yet", viewModel.HealthBackupsTitle);
        Assert.Contains("Originals aren't included", viewModel.HealthBackupsSentence, StringComparison.Ordinal);
        viewModel.ShowCatalogBackupSample(DateTimeOffset.UtcNow.AddDays(-2), 4);
        Assert.Equal("Last copy 2 days ago", viewModel.HealthBackupsTitle);
        Assert.Equal("4 copies kept. Originals aren't included.", viewModel.HealthBackupsSentence);

        viewModel.ShowLibraryHealthSample(LibraryHealthSamples.Healthy(LibraryHealthSamples.Working));
        Assert.True(viewModel.IsBackgroundWorking);
        Assert.False(viewModel.IsBackgroundAllDone);
        // As Pearl's language writes it (T151), as on every page.
        // Made or left out, of all: the same count as the Background work row (T53).
        Assert.Equal($"{PearlPhotos.Core.Localization.PearlFormat.Number(1242)} of {PearlPhotos.Core.Localization.PearlFormat.Number(1300)}", viewModel.HealthThumbnailsText);
        Assert.Equal($"{PearlPhotos.Core.Localization.PearlFormat.Number(1080)} of {PearlPhotos.Core.Localization.PearlFormat.Number(1300)}", viewModel.HealthDetailsText);
        Assert.InRange(viewModel.HealthBackgroundProgress, 0.85, 0.95);
        Assert.True(viewModel.HasBackgroundFailures);
        Assert.Equal("2 items could not be processed", viewModel.HealthFailuresText);
        Assert.False(viewModel.IsBackgroundDetailsVisible);
        viewModel.ToggleBackgroundDetailsCommand.Execute(null);
        Assert.True(viewModel.IsBackgroundDetailsVisible);
        Assert.False(string.IsNullOrWhiteSpace(viewModel.HealthBackgroundDetails));

        viewModel.ShowLibraryHealthSample(LibraryHealthSamples.Healthy(LibraryHealthSamples.Done));
        Assert.True(viewModel.IsBackgroundAllDone);
        Assert.Equal("All done", viewModel.HealthBackgroundTitle);
        Assert.False(viewModel.HasBackgroundFailures);
    }

    [Fact]
    public void The_page_has_no_lifetime_counters_no_Refresh_and_For_support_holds_the_tools()
    {
        var main = ReadDesktop("MainWindow.xaml");
        var page = Between(main, "<Grid Visibility=\"{Binding IsLibraryHealthPage, Converter={StaticResource BoolToVisibility}}\">", "<Grid Visibility=\"{Binding IsTrashPage");

        Assert.Matches(@"<desktop:PageHeader Grid.Row=""0""\s+Icon=""Gauge""\s+Title=""Library health""\s+Subtitle=""Checks the catalog, its copies and your folders. Your photos are never changed.""", page);
        Assert.Contains("Content=\"Check now\"", page, StringComparison.Ordinal);
        foreach (var gone in new[] { "DiagnosticErrorCount", "DiagnosticWarningCount", "DiagnosticAssetCount", "Text=\"Errors\"", "Text=\"Warnings\"", "Text=\"Assets\"", "Refresh", "Staging", "Diagnostics\"" })
        {
            Assert.DoesNotContain(gone, page, StringComparison.Ordinal);
        }

        // For support: folded, with the report, the deep check, the manifest, the event log and the counters.
        var support = page[page.IndexOf("<Expander x:Name=\"HealthForSupport\"", StringComparison.Ordinal)..];
        Assert.Contains("IsExpanded=\"False\"", support[..200], StringComparison.Ordinal);
        foreach (var inside in new[] { "ExportDiagnosticReportCommand", "RunDeepLibraryHealthCheckCommand", "ExportManifestCommand", "DiagnosticsEventsGrid", "DiagnosticFilters", "PerformanceDiagnosticsText" })
        {
            Assert.Contains(inside, support, StringComparison.Ordinal);
        }

        // "Staging" and "Cache" never reach the page: their rows are Unfinished imports and Thumbnails.
        Assert.Equal(
            ["Catalog database", "Library folders", "Unfinished imports", "Thumbnails", "Catalog copies", "Background work"],
            LibraryHealthSamples.Healthy().Areas.Select(area => area.Title));
        Assert.DoesNotContain(LibraryHealthSamples.NeedsAttention().SafeFixes, fix => fix.Description.Contains("Staging", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void There_is_no_Jobs_page_and_nothing_leads_to_it_and_the_sidebar_says_Library_Health()
    {
        var desktop = Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop");
        foreach (var xaml in Directory.EnumerateFiles(desktop, "*.xaml", SearchOption.AllDirectories).Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            var text = SourceText.Read(xaml);
            Assert.DoesNotContain("IsJobsPage", text, StringComparison.Ordinal);
            Assert.DoesNotContain("CommandParameter=\"Jobs\"", text, StringComparison.Ordinal);
            Assert.DoesNotContain("JobsPage", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Title=\"Jobs\"", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Content=\"Open Diagnostics\"", text, StringComparison.Ordinal);
        }

        Assert.Null(typeof(LibraryShellViewModel).GetField("JobsPage"));
        Assert.Null(typeof(LibraryShellViewModel).GetField("DiagnosticsPage"));
        var viewModel = new LibraryShellViewModel();
        Assert.DoesNotContain(viewModel.NavigationItems, item => item.Label is "Jobs" or "Diagnostics");
        Assert.Contains(viewModel.NavigationItems, item => item.Label == "Library health");
        viewModel.NavigateToPage("Jobs");
        Assert.False(viewModel.IsLibraryHealthPage);

        var main = SourceText.Read(Path.Combine(desktop, "MainWindow.xaml"));
        Assert.Contains("ConverterParameter=LibraryHealth, Mode=OneWay}\">", main, StringComparison.Ordinal);
        Assert.Contains("<TextBlock Text=\"Library health\" />", main, StringComparison.Ordinal);
        Assert.DoesNotContain("<TextBlock Text=\"Diagnostics\" />", main, StringComparison.Ordinal);
        // Settings → Advanced and the quick link come here.
        Assert.True(Regex.Matches(main, @"CommandParameter=""\{x:Static desktop:LibraryShellViewModel.LibraryHealthPage\}""").Count >= 3);
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task The_report_shows_what_goes_in_first_and_leaves_paths_out_unless_asked()
    {
        using var temp = new TempFolder();
        var library = Path.Combine(temp.Path, "Library");
        var dialogs = new AnsweringExportDialog { Answer = false };
        var viewModel = new LibraryShellViewModel(
            appSettingsService: new AppSettingsService(Path.Combine(temp.Path, "settings.json")),
            folderActionService: new RecordingFolderActions(),
            diagnosticExportDialogService: dialogs);
        await viewModel.OpenLibraryAsync(library);
        var paths = LibraryPaths.FromRoot(library);
        await new DiagnosticEventRepository(paths).AddAsync(new DiagnosticEvent(
            Id: AssetId.New().Value,
            Severity: DiagnosticSeverity.Warning,
            Module: DiagnosticModules.Library,
            EventCode: "TestEvent",
            Message: $@"The folder {library}\Scans could not be read. Also \\nas\photos\2024.",
            CreatedAtUtc: DateTimeOffset.UtcNow));

        // Cancelled: nothing saved.
        await ((AsyncRelayCommand)viewModel.ExportDiagnosticReportCommand).ExecuteAsync();
        Assert.Equal(1, dialogs.Count);
        Assert.NotEmpty(dialogs.Last!.Included);
        Assert.False(dialogs.Last.IncludeFolderPaths);
        Assert.Contains("Never included", dialogs.Last.NotIncluded, StringComparison.Ordinal);
        Assert.False(viewModel.HasDiagnosticReport);
        Assert.Empty(Directory.GetFiles(paths.Logs, "diagnostic_report_*.json"));

        // Without folder paths (the default): no path in the file.
        dialogs.Answer = true;
        await ((AsyncRelayCommand)viewModel.ExportDiagnosticReportCommand).ExecuteAsync();
        Assert.True(viewModel.HasDiagnosticReport);
        var withoutPaths = SourceText.Read(viewModel.DiagnosticExportPath);
        Assert.DoesNotContain(library.Replace(@"\", @"\\"), withoutPaths, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"nas\\photos", withoutPaths, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[path]", withoutPaths, StringComparison.Ordinal);
        Assert.Contains("\"IncludesFilePaths\": false", withoutPaths, StringComparison.Ordinal);

        // Open folder opens the folder the report is in.
        viewModel.OpenDiagnosticReportFolderCommand.Execute(null);

        // Ticked: the paths are in.
        dialogs.IncludePaths = true;
        await Task.Delay(1100);
        await ((AsyncRelayCommand)viewModel.ExportDiagnosticReportCommand).ExecuteAsync();
        var withPaths = SourceText.Read(viewModel.DiagnosticExportPath);
        Assert.Contains(library.Replace(@"\", @"\\"), withPaths, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"IncludesFilePaths\": true", withPaths, StringComparison.Ordinal);
    }

    // Helpers -----------------------------------------------------------------------------------------------------

    private static void RunWindow(Func<MainWindow, LibraryShellViewModel, Task> test)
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
                MainWindow? window = null;
                try
                {
                    EnsureApplicationResources();
                    var viewModel = new LibraryShellViewModel();
                    window = new MainWindow
                    {
                        DataContext = viewModel,
                        Width = 1500,
                        Height = 900,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -20_000,
                        Top = -20_000,
                        ShowActivated = false,
                        ShowInTaskbar = false
                    };
                    window.Show();
                    await SettleAsync();
                    await test(window, viewModel);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    window?.Close();
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "the window test did not finish");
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

    private static string Between(string text, string start, string end)
    {
        var from = text.IndexOf(start, StringComparison.Ordinal);
        var to = text.IndexOf(end, from + 1, StringComparison.Ordinal);
        Assert.True(from >= 0 && to > from);
        return text[from..to];
    }

    private static string ReadDesktop(params string[] parts)
        => SourceText.Read(Path.Combine([FindRepositoryRoot(), "src", "PearlPhotos.Desktop", .. parts]));

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PearlPhotos.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }

    private sealed class TempFolder : IDisposable
    {
        public TempFolder()
        {
            Directory.CreateDirectory(Path);
        }

        public string Path { get; } = TestLibraryFactory.CreateTempLibraryPath();

        public void Dispose()
        {
            foreach (var library in Directory.Exists(Path) ? Directory.GetDirectories(Path) : [])
            {
                LibrarySessionRegistry.Close(System.IO.Path.GetFullPath(library));
            }

            TestLibraryFactory.DeleteTempLibrary(Path);
        }
    }

    private sealed class AnsweringConfirmations : IUserConfirmationService
    {
        public bool Answer { get; set; }

        public int Count { get; private set; }

        public string LastTitle { get; private set; } = "";

        public string LastMessage { get; private set; } = "";

        public List<(string Text, ConfirmationKind Kind)> Verbs { get; } = [];

        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null)
        {
            message = TestConfirmation.Text(message, lines);
            Verbs.Add((confirmText, kind));
            Count++;
            LastTitle = title;
            LastMessage = message;
            return Answer;
        }
    }

    private sealed class AnsweringExportDialog : IDiagnosticExportDialogService
    {
        public bool Answer { get; set; }

        public bool IncludePaths { get; set; }

        public int Count { get; private set; }

        public DiagnosticExportDialogViewModel? Last { get; private set; }

        public bool Confirm(DiagnosticExportDialogViewModel dialog)
        {
            Count++;
            Last = dialog;
            Assert.False(dialog.IncludeFolderPaths);
            dialog.IncludeFolderPaths = IncludePaths;
            return Answer;
        }
    }

    private sealed class RecordingFolderActions : IFolderActionService
    {
        public List<string> OpenedFolders { get; } = [];

        public void OpenFolder(string absoluteFolderPath) => OpenedFolders.Add(absoluteFolderPath);

        public void OpenDocument(string absoluteFilePath)
        {
        }

        public void CopyText(string text)
        {
        }
    }
}
