using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T53 (P7, P9 of the pre-beta review): the first run is a card of its own (no Back on the first step, a step indicator,
/// no menu, search or Import until a library is open, Choose folder… with the same check as Create new library), and
/// Library health says one thing everywhere (status, cards and rows agree), Check now sits with the actions and is off
/// while a check runs, Fix N issues carries its number, and the page has one icon of its own.
/// </summary>
[Collection("WPF design captures")]
[Trait("Category", "Slow")]
public sealed class FirstRunAndHealthTests
{
    // First run ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_first_step_has_no_Back_and_the_steps_are_counted()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(Path.Combine(folder, "settings.json")));
            await viewModel.StartAsync(null);
            Assert.True(viewModel.IsOnboardingVisible);
            Assert.False(viewModel.IsOnboardingBackVisible);
            Assert.False(viewModel.OnboardingBackCommand.CanExecute(null));
            Assert.Equal("Step 1 of 2", viewModel.OnboardingStepText);
            Assert.Equal("Continue", viewModel.OnboardingContinueText);
            Assert.False(viewModel.HasOnboardingMessage);

            await viewModel.ContinueOnboardingAsync();
            Assert.True(viewModel.IsOnboardingBackVisible);
            Assert.Equal("Step 2 of 2", viewModel.OnboardingStepText);
            Assert.Equal("Start", viewModel.OnboardingContinueText);
            viewModel.OnboardingLibraryPath = Path.Combine(folder, "Library");
            await viewModel.ContinueOnboardingAsync();
            // D41 (T138): Start ends the first run; no step asks how to import first.
            Assert.False(viewModel.IsOnboardingVisible);
            Assert.True(viewModel.HasLibrary);
            Assert.Equal(LibraryShellViewModel.HomeNavigation, viewModel.ActiveNavigation);
            await viewModel.ShutdownAsync();
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }

        // Continue, then Start, is the main button; Back shows on the second step; no step chooses how to import (D41).
        var card = OnboardingCard();
        Assert.Matches(@"x:Name=""OnboardingContinueButton""[^>]*Content=""\{Binding OnboardingContinueText\}""", card);
        Assert.Matches(@"x:Name=""OnboardingContinueButton""[^>]*Style=""\{StaticResource PearlBarPrimaryButtonStyle\}""", card);
        Assert.Matches(@"x:Name=""OnboardingBackButton""[^>]*Visibility=""\{Binding IsOnboardingBackVisible", card);
        Assert.Contains("x:Name=\"OnboardingStepIndicator\"", card, StringComparison.Ordinal);
        foreach (var gone in new[] { "OnboardingStartStep", "OnboardingPrivacyStep", "OnboardingImportIPhone", "OnboardingImportFolder", "OnboardingOpenEmpty" })
        {
            Assert.DoesNotContain(gone, card, StringComparison.Ordinal);
        }
        foreach (var sentence in Regex.Matches(card, "Text=\"([^\"{]{12,})\"").Select(match => match.Groups[1].Value))
        {
            Assert.True(Regex.Matches(card, Regex.Escape($"Text=\"{sentence}\"")).Count == 1, $"said twice: {sentence}");
        }
    }

    [Fact]
    public void The_menu_search_and_Import_wait_for_a_library_and_the_card_stands_alone()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            RunWindow(Path.Combine(folder, "settings.json"), async (window, viewModel) =>
            {
                await viewModel.StartAsync(null);
                await SettleAsync();
                Assert.True(viewModel.IsSetupMode);
                Assert.False(((FrameworkElement)window.FindName("SidebarPanel")).IsVisible);
                Assert.False(((FrameworkElement)window.FindName("SearchTextBox")).IsVisible);
                Assert.True(((FrameworkElement)window.FindName("OnboardingCard")).IsVisible);
                // The card is in the middle of the window, not a strip at the top of the page.
                var card = (FrameworkElement)window.FindName("OnboardingCard");
                var host = (FrameworkElement)window.FindName("MainContentHost");
                var middle = card.TranslatePoint(new Point(card.ActualWidth / 2, card.ActualHeight / 2), host);
                Assert.InRange(middle.X, host.ActualWidth / 2 - 20, host.ActualWidth / 2 + 20);
                Assert.True(card.TranslatePoint(new Point(0, 0), host).Y > 20, "the card sits in the middle, not at the top");

                await viewModel.ContinueOnboardingAsync();
                viewModel.OnboardingLibraryPath = Path.Combine(folder, "Library");
                // Still on the steps: still no menu.
                Assert.True(viewModel.IsSetupMode);
                await viewModel.ContinueOnboardingAsync();
                await SettleAsync();
                // Start: Home, with the empty library's two ways in.
                Assert.True(((FrameworkElement)window.FindName("EmptyLibraryWelcome")).IsVisible);
                Assert.True(((FrameworkElement)window.FindName("EmptyLibraryIPhoneButton")).IsEnabled);
                Assert.True(((FrameworkElement)window.FindName("EmptyLibraryFolderButton")).IsEnabled);
                Assert.False(viewModel.IsSetupMode);
                Assert.True(((FrameworkElement)window.FindName("SidebarPanel")).IsVisible);
                Assert.True(((FrameworkElement)window.FindName("SearchTextBox")).IsVisible);
                await viewModel.ShutdownAsync();
            });
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    [Fact]
    public async Task Choose_folder_opens_the_picker_and_checks_the_place_like_Create_new_library()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        var notEmpty = Path.Combine(folder, "Photos");
        var empty = Path.Combine(folder, "Empty");
        Directory.CreateDirectory(notEmpty);
        Directory.CreateDirectory(empty);
        File.WriteAllText(Path.Combine(notEmpty, "notes.txt"), "not a library");
        var picker = new Picker();
        try
        {
            var viewModel = new LibraryShellViewModel(
                appSettingsService: new AppSettingsService(Path.Combine(folder, "settings.json")),
                folderPickerService: picker);
            await viewModel.StartAsync(null);
            await viewModel.ContinueOnboardingAsync();
            // T117: a new person is offered Pearl Photos Library at the root of the program's drive.
            Assert.Matches(@"^[A-Za-z]:\\Pearl Photos Library( \d+)?$", viewModel.OnboardingLibraryPath);
            Assert.False(viewModel.IsOnboardingLocationRefused);

            // A folder with other files: refused with the policy's own words, and Continue waits.
            picker.Next = notEmpty;
            viewModel.ChooseLibraryFolderCommand.Execute(null);
            Assert.Equal(1, picker.Count);
            Assert.Equal(notEmpty, viewModel.OnboardingLibraryPath);
            Assert.True(viewModel.IsOnboardingLocationRefused);
            Assert.Equal(LibraryLocationPolicy.NotEmptyMessage, viewModel.OnboardingLocationHint);
            Assert.False(viewModel.OnboardingContinueCommand.CanExecute(null));

            // An empty folder: a new library goes there.
            picker.Next = empty;
            viewModel.ChooseLibraryFolderCommand.Execute(null);
            Assert.False(viewModel.IsOnboardingLocationRefused);
            Assert.Contains("new library", viewModel.OnboardingLocationHint, StringComparison.Ordinal);
            Assert.True(viewModel.OnboardingContinueCommand.CanExecute(null));

            // Cancelling the picker keeps the folder.
            picker.Next = null;
            viewModel.ChooseLibraryFolderCommand.Execute(null);
            Assert.Equal(empty, viewModel.OnboardingLibraryPath);
            await viewModel.ShutdownAsync();
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }

        // The field has its button, on both screens that ask for a library.
        var main = ReadDesktop("MainWindow.xaml");
        var template = Between(main, "<DataTemplate x:Key=\"SetupLibraryFolderTemplate\">", "</DataTemplate>");
        Assert.Contains("Content=\"Choose folder…\" Command=\"{Binding ChooseLibraryFolderCommand}\"", template, StringComparison.Ordinal);
        Assert.Contains("Text=\"{Binding OnboardingLocationHint}\"", template, StringComparison.Ordinal);
        Assert.Contains("ContentTemplate=\"{StaticResource SetupLibraryFolderTemplate}\"", OnboardingCard(), StringComparison.Ordinal);
        Assert.Contains("ContentTemplate=\"{StaticResource SetupLibraryFolderTemplate}\"", WelcomeCard(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_screen_asking_for_a_library_uses_the_steps_words_and_comes_only_after_start_up()
    {
        // The old words of the screen are gone; it says what the library step says.
        var welcome = WelcomeCard();
        var card = OnboardingCard();
        foreach (var words in new[] { "Text=\"Choose a library location\"", "Text=\"Pearl keeps its catalog, thumbnails and logs here. Photo folders you add later stay where they are.\"" })
        {
            Assert.Contains(words, welcome, StringComparison.Ordinal);
            Assert.Contains(words, card, StringComparison.Ordinal);
        }

        foreach (var gone in new[] { "Originals, Database", "Sidecars", "No account, no cloud, no uploads", "LibraryPathInput" })
        {
            Assert.DoesNotContain(gone, welcome, StringComparison.Ordinal);
        }

        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var settings = Path.Combine(folder, "settings.json");
            await new AppSettingsService(settings).SaveAsync(new AppSettings { OnboardingCompleted = true });
            var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settings));
            // Before start-up decides, the window keeps its frame (opening the last library must not flash this screen).
            Assert.False(viewModel.WelcomeVisible);
            Assert.False(viewModel.IsSetupMode);
            await viewModel.StartAsync(null);
            Assert.True(viewModel.WelcomeVisible);
            Assert.True(viewModel.IsSetupMode);
            Assert.False(viewModel.IsAppChromeVisible);
            // The library page is not drawn over it.
            Assert.False(viewModel.IsLibraryPage);
            Assert.False(viewModel.IsLibraryHeroVisible);

            viewModel.OnboardingLibraryPath = Path.Combine(folder, "Library");
            await ((AsyncRelayCommand)viewModel.OpenChosenLibraryCommand).ExecuteAsync();
            Assert.True(viewModel.HasLibrary);
            Assert.False(viewModel.WelcomeVisible);
            Assert.True(viewModel.IsAppChromeVisible);
            await viewModel.ShutdownAsync();
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    // Library health ----------------------------------------------------------------------------------------------

    [Fact]
    public void The_status_the_cards_and_the_rows_agree()
    {
        var viewModel = new LibraryShellViewModel();
        var twoDaysAgo = DateTimeOffset.UtcNow.AddDays(-2);

        // Files not found in a folder, and two safe fixes: three amber rows, the status counts them the same way.
        Show(viewModel, LibraryHealthSamples.NeedsAttentionWithMissingFiles(), LibraryHealthSamples.FoldersAllFound, twoDaysAgo, 4);
        Assert.Equal(3, viewModel.LibraryHealthAllCategories.Count(row => row.NeedsAttention));
        Assert.Equal("3 areas need a look; 2 can be fixed safely.", viewModel.HealthStatusSentence);
        Assert.Equal("Fix 2 issues", viewModel.FixIssuesLabel);
        Assert.True(viewModel.IsHealthFoldersAttention);
        Assert.Equal("12 files not found", viewModel.HealthFoldersTitle);
        Assert.DoesNotContain("all found", viewModel.HealthFoldersTitle, StringComparison.Ordinal);
        // The Thumbnails row is amber: the background card does not say "All done" beside it, nor show "1 300 of 1 300",
        // and it keeps its own row's colour (T56: one model for the card and its row).
        Assert.False(viewModel.IsHealthBackgroundAttention);
        Assert.False(viewModel.ShowHealthThumbnailsCount);
        Assert.Equal("Some thumbnails to make again", viewModel.HealthBackgroundTitle);
        Assert.Equal("Fix 2 issues makes them again.", viewModel.HealthBackgroundSentence);
        AssertCardsFollowRows(viewModel);

        // A folder that can't be reached, no catalog backup.
        Show(viewModel, LibraryHealthSamples.FolderAndBackupNeedALook(LibraryHealthSamples.Done), LibraryHealthSamples.FoldersWithOneUnavailable, null, 0);
        Assert.Equal("1 unavailable: Drive E", viewModel.HealthFoldersTitle);
        Assert.True(viewModel.IsHealthFoldersAttention);
        Assert.True(viewModel.IsHealthBackupsAttention);
        Assert.Equal("No catalog copy yet", viewModel.HealthBackupsTitle);
        AssertCardsFollowRows(viewModel);

        // Background work running: one count of thumbnails, on the card and in the row.
        Show(viewModel, LibraryHealthSamples.Healthy(LibraryHealthSamples.Working), LibraryHealthSamples.FoldersAllFound, twoDaysAgo, 4);
        Assert.Equal("Working in the background", viewModel.HealthBackgroundTitle);
        var background = viewModel.LibraryHealthAllCategories.Single(row => row.Title == "Background work");
        Assert.Contains(viewModel.HealthThumbnailsText, background.Summary, StringComparison.Ordinal);
        AssertCardsFollowRows(viewModel);

        // No catalog backup, and Pearl won't make one by itself: the card and its row both say so.
        Show(viewModel, LibraryHealthSamples.NoCatalogBackup(automaticBackupsOn: false), LibraryHealthSamples.FoldersAllFound, null, 0);
        Assert.True(viewModel.IsHealthBackupsAttention);
        Assert.True(viewModel.LibraryHealthAllCategories.Single(row => row.Title == "Catalog copies").NeedsAttention);
        Assert.Equal("3 folders, all found", viewModel.HealthFoldersTitle);
        Assert.Equal("All done", viewModel.HealthBackgroundTitle);
        AssertCardsFollowRows(viewModel);

        // All well: nothing amber anywhere.
        Show(viewModel, LibraryHealthSamples.Healthy(), LibraryHealthSamples.FoldersAllFound, twoDaysAgo, 4);
        Assert.False(viewModel.IsHealthFoldersAttention || viewModel.IsHealthBackupsAttention || viewModel.IsHealthBackgroundAttention);
        AssertCardsFollowRows(viewModel);
    }

    [Fact]
    public async Task Check_now_is_with_the_actions_and_off_while_a_check_runs()
    {
        var page = HealthPage();
        var status = Between(page, "<Border x:Name=\"HealthStatusCard\"", "<!-- What the latest check found");
        Assert.Contains("x:Name=\"HealthCheckNowButton\" Content=\"Check now\"", status, StringComparison.Ordinal);
        Assert.DoesNotContain("PageHeader.Actions", page, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"FixSafeIssuesButton\" Content=\"{Binding FixIssuesLabel}\"", status, StringComparison.Ordinal);
        // While checking: one line, and what the last check found is dimmed.
        Assert.Contains("Visibility=\"{Binding IsHealthStatusDetailVisible", status, StringComparison.Ordinal);
        Assert.Contains("<DataTrigger Binding=\"{Binding IsHealthChecking}\" Value=\"True\">\n                                                <Setter Property=\"Opacity\" Value=\"0.5\" />",
            page.Replace("\r\n", "\n"), StringComparison.Ordinal);

        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(Path.Combine(folder, "settings.json")));
            await viewModel.OpenLibraryAsync(Path.Combine(folder, "Library"));
            await viewModel.LibraryHealthLoad;
            viewModel.ShowLibraryHealthSample(LibraryHealthSamples.Checking());
            Assert.False(viewModel.RunLibraryHealthCheckCommand.CanExecute(null));
            Assert.False(viewModel.IsHealthStatusDetailVisible);
            Assert.Equal("Checking your library…", viewModel.HealthStatusTitle);
            viewModel.ShowLibraryHealthSample(LibraryHealthSamples.Healthy());
            Assert.True(viewModel.RunLibraryHealthCheckCommand.CanExecute(null));
            Assert.True(viewModel.IsHealthStatusDetailVisible);
            await viewModel.ShutdownAsync();
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    [Fact]
    public void Fix_N_issues_carries_the_number_and_the_rows_say_it_right()
    {
        var viewModel = new LibraryShellViewModel();
        viewModel.ShowLibraryHealthSample(LibraryHealthSamples.NeedsAttention());
        Assert.Equal("Fix 2 issues", viewModel.FixIssuesLabel);
        Assert.Equal("2 issues can be fixed safely.", viewModel.HealthStatusSentence);
        Assert.Contains("Make 12 thumbnails again.", viewModel.LibraryHealthRepairPlan, StringComparison.Ordinal);

        // A row without details is a line (no chevron, nothing to open); every row ends like a sentence.
        Assert.All(viewModel.LibraryHealthAllCategories, row => Assert.Matches(@"[.!?…]$", row.Summary));
        var plain = viewModel.LibraryHealthAllCategories.First(row => row.Details.Count == 0);
        Assert.False(plain.HasDetails);
        Assert.True(viewModel.LibraryHealthAllCategories.Single(row => row.Title == "Thumbnails").HasDetails);
        Assert.Equal("Thumbnails are in order.", LibraryHealthRowViewModel.AsSentence("Thumbnails are in order"));
        Assert.DoesNotContain("Nothing more to show", ReadDesktop("ViewModels", "LibraryShellViewModel.Health.cs"), StringComparison.Ordinal);
        Assert.Contains("IsHitTestVisible=\"{Binding HasDetails}\"", HealthPage(), StringComparison.Ordinal);
        Assert.Matches(@"<DataTrigger Binding=""\{Binding HasDetails\}"" Value=""False"">\s+<Setter TargetName=""Caret"" Property=""Visibility"" Value=""Hidden"" />", HealthPage());

        // No "(s)" in what Library health says.
        Assert.DoesNotContain("(s)", ReadRepo("src", "PearlPhotos.Import", "Health", "LibraryHealthReportService.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public void Library_health_has_one_icon_of_its_own_and_its_buttons_one_height()
    {
        var main = ReadDesktop("MainWindow.xaml");
        var nav = Between(main, "CommandParameter=\"{x:Static desktop:LibraryShellViewModel.LibraryHealthPage}\"\n".Replace("\n", main.Contains("\r\n") ? "\r\n" : "\n"), "</RadioButton>");
        Assert.Contains("Kind=\"Gauge\"", nav, StringComparison.Ordinal);
        Assert.Contains("Icon=\"Gauge\"", HealthPage(), StringComparison.Ordinal);
        Assert.Matches(@"CommandParameter=""\{x:Static desktop:LibraryShellViewModel.LibraryHealthPage\}"" Tag=""Gauge"" Content=""Library health""", main);
        Assert.DoesNotContain("Kind=\"Privacy\"", nav, StringComparison.Ordinal);

        // Status, cards and rows: toolbar buttons and their primary twin, both 34 px.
        var page = HealthPage();
        var visible = page[..page.IndexOf("<Expander x:Name=\"HealthForSupport\"", StringComparison.Ordinal)];
        var styles = Regex.Matches(visible, @"<Button\b[^>]*Style=""\{StaticResource (\w+)\}""").Select(match => match.Groups[1].Value).Distinct().ToList();
        Assert.Subset(new HashSet<string> { "PearlToolbarButtonStyle", "PearlToolbarPrimaryButtonStyle", "PearlTextLinkButtonStyle" }, styles.ToHashSet());
        var components = ReadDesktop("Themes", "PearlComponents.xaml").Replace("\r\n", "\n");
        Assert.Matches(@"<Style x:Key=""PearlToolbarButtonStyle"" TargetType=""\{x:Type Button\}"">\n\s+<Setter Property=""Height"" Value=""34"" />", components);
        Assert.Matches(@"<Style x:Key=""PearlToolbarPrimaryButtonStyle""[^>]*>\n\s+<Setter Property=""Height"" Value=""34"" />", components);
        // T190: the catalog copies' folder is an icon button on the card (its words in the tooltip), so both fit on one row at 1280.
        Assert.Contains("ToolTip=\"Open catalog copies folder\" AutomationProperties.Name=\"Open catalog copies folder\"", page, StringComparison.Ordinal);

        // The report's Export report is the main button; Cancel is not.
        var export = ReadDesktop("DiagnosticExportWindow.xaml");
        Assert.Matches(@"x:Name=""ExportButton""[^>]*Style=""\{StaticResource PearlBarPrimaryButtonStyle\}""", export);
        Assert.Matches(@"x:Name=""CancelButton""[^>]*Style=""\{StaticResource PearlBarSecondaryButtonStyle\}""", export);
    }

    // Helpers -----------------------------------------------------------------------------------------------------

    private static void Show(LibraryShellViewModel viewModel, LibraryHealthSnapshot snapshot, IReadOnlyList<LibraryFolder> folders, DateTimeOffset? backup, int backups)
    {
        viewModel.ShowLibraryFoldersSample(folders);
        viewModel.ShowCatalogBackupSample(backup, backups);
        viewModel.ShowLibraryHealthSample(snapshot);
    }

    /// <summary>Each card is amber exactly when its own row is (T56).</summary>
    private static void AssertCardsFollowRows(LibraryShellViewModel viewModel)
    {
        bool Amber(string title) => viewModel.LibraryHealthAllCategories.Single(row => row.Title == title).NeedsAttention;
        Assert.Equal(Amber("Library folders") || viewModel.HasUnavailableFolders, viewModel.IsHealthFoldersAttention);
        Assert.Equal(Amber("Catalog copies") || (viewModel.HasNoCatalogBackup && !viewModel.IsHealthHealthy), viewModel.IsHealthBackupsAttention);
        Assert.Equal(Amber("Background work"), viewModel.IsHealthBackgroundAttention);
        if (!viewModel.IsHealthBackgroundAttention && !viewModel.IsBackgroundWorking && !Amber("Thumbnails"))
        {
            Assert.Equal("All done", viewModel.HealthBackgroundTitle);
        }
    }

    private static string OnboardingCard() => Between(ReadDesktop("MainWindow.xaml"), "<Border x:Name=\"OnboardingCard\"", "<Border Visibility=\"{Binding IsRecoveryVisible");

    private static string WelcomeCard() => Between(ReadDesktop("MainWindow.xaml"), "<Border x:Name=\"WelcomeCard\"", "<Border x:Name=\"OnboardingCard\"");

    private static string HealthPage() => Between(ReadDesktop("MainWindow.xaml"), "<Grid Visibility=\"{Binding IsLibraryHealthPage, Converter={StaticResource BoolToVisibility}}\">", "<Grid Visibility=\"{Binding IsTrashPage");

    private sealed class Picker : IFolderPickerService
    {
        public string? Next { get; set; }

        public int Count { get; private set; }

        public string? PickFolder(string? initialPath = null, string? title = null)
        {
            Count++;
            return Next;
        }
    }

    private static void RunWindow(string settingsPath, Func<MainWindow, LibraryShellViewModel, Task> test)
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
                    var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settingsPath));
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
        Assert.True(from >= 0, $"not found: {start}");
        var to = text.IndexOf(end, from + 1, StringComparison.Ordinal);
        Assert.True(to > from, $"not found after it: {end}");
        return text[from..to];
    }

    private static string ReadDesktop(params string[] parts) => ReadRepo(["src", "PearlPhotos.Desktop", .. parts]);

    private static string ReadRepo(params string[] parts) => SourceText.Read(Path.Combine([FindRepositoryRoot(), .. parts]));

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
