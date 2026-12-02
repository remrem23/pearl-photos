using System.Windows;
using System.Windows.Controls;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T150, before Beta 6: the Backups page's catalog copies said once (no "Backups" in the block), the left menu's counts
/// as Pearl's language writes them ("1 500"), Settings → General's "Opening photos in Pearl" card with its buttons under
/// the words, and Library health's check names in a language applied after they were first made.
/// </summary>
[Trait("Category", "Slow")]
public sealed class BackupsPolishT150Tests
{
    private static string Repo([System.Runtime.CompilerServices.CallerFilePath] string here = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    private static string CatalogBlock()
    {
        var xaml = File.ReadAllText(Path.Combine(Repo(), "src", "PearlPhotos.Desktop", "Views", "BackupsView.xaml"));
        var start = xaml.IndexOf("<!-- Catalog copies (T150)", StringComparison.Ordinal);
        var end = xaml.IndexOf("<!-- How it works. -->", StringComparison.Ordinal);
        Assert.True(start > 0 && end > start);
        return xaml[start..end];
    }

    private static readonly string[] CatalogKeys =
    [
        nameof(Strings.BackupsScreen_CatalogTitle), nameof(Strings.BackupsScreen_CatalogNow), nameof(Strings.BackupsScreen_CatalogText),
        nameof(Strings.BackupsScreen_CatalogNone), nameof(Strings.BackupsScreen_CatalogNoneManual), nameof(Strings.BackupsScreen_CatalogLast),
        nameof(Strings.BackupsScreen_CatalogOld), nameof(Strings.BackupsScreen_CatalogOpenFolder), nameof(Strings.BackupsScreen_CatalogAuto),
        nameof(Strings.BackupsScreen_CatalogAutoText)
    ];

    // 1. Catalog copies ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Catalog_copies_say_their_state_in_one_line()
    {
        PearlLanguage.Apply(UiLanguage.English);
        await using var screen = await BackupsScreenT114Tests.Screen.CreateAsync();
        var viewModel = screen.ViewModel;

        // None yet: one sentence, no list and no folder's button.
        Assert.Empty(viewModel.DatabaseBackups);
        Assert.False(viewModel.HasDatabaseBackups);
        Assert.True(viewModel.SettingsAutomaticCatalogBackup);
        Assert.Equal(Strings.BackupsScreen_CatalogNone, viewModel.CatalogCopiesStatusText);
        Assert.Equal("No catalog copies yet — the first one appears when Pearl closes or with the button", viewModel.CatalogCopiesStatusText);
        Assert.False(viewModel.IsCatalogCopyOld);
        // With the automatic copy off, closing Pearl makes none: only the button is promised.
        viewModel.SettingsAutomaticCatalogBackup = false;
        Assert.Equal(Strings.BackupsScreen_CatalogNoneManual, viewModel.CatalogCopiesStatusText);
        viewModel.SettingsAutomaticCatalogBackup = true;

        // Make a copy now: "Last: today, 14:03 · 1 in all"; the list and the folder appear.
        var said = new List<string?>();
        viewModel.PropertyChanged += (_, e) => said.Add(e.PropertyName);
        await viewModel.BackupDatabaseAsync();
        var copy = Assert.Single(viewModel.DatabaseBackups);
        Assert.True(viewModel.HasDatabaseBackups);
        Assert.Contains(nameof(LibraryShellViewModel.CatalogCopiesStatusText), said);
        var when = DesktopMetadataFormatter.FormatDateInSentence(copy.CreatedAtUtc, DateTimeOffset.Now, separator: ", ");
        Assert.StartsWith("today, ", when, StringComparison.Ordinal);
        Assert.Equal($"Last: {when} · 1 in all", viewModel.CatalogCopiesStatusText);
        Assert.False(viewModel.IsCatalogCopyOld);
    }

    [Fact]
    public void The_catalog_block_says_each_thing_once_and_never_Backups()
    {
        var block = CatalogBlock();
        // The old lines that repeated "no copies yet" three times, and the row named like the whole page.
        foreach (var gone in new[]
                 {
                     "MainSettings_LastBackup", "MainSettings_BackupsCount", "MainSettings_NoBackups", "BackupRecommendation", "BackupLastBackup",
                     "BackupResult", "MainShared_OpenBackupsFolder", "MainSettings_AutomaticBackup"
                 })
        {
            Assert.DoesNotContain(gone, block, StringComparison.Ordinal);
        }

        Assert.Contains("Text=\"{Binding CatalogCopiesStatusText}\"", block, StringComparison.Ordinal);
        Assert.Contains("Content=\"{x:Static loc:Strings.BackupsScreen_CatalogNow}\"", block, StringComparison.Ordinal);
        Assert.Contains("IsChecked=\"{Binding SettingsAutomaticCatalogBackup}\"", block, StringComparison.Ordinal);
        // The list and Open catalog copies folder sit in one card shown only with copies.
        var list = block.IndexOf("x:Name=\"CatalogCopiesList\"", StringComparison.Ordinal);
        Assert.True(list > 0);
        var listCard = block[list..];
        Assert.Contains("Visibility=\"{Binding HasDatabaseBackups, Converter={StaticResource BoolToVisibility}}\"", listCard[..300], StringComparison.Ordinal);
        Assert.Contains("x:Name=\"OpenCatalogCopiesFolder\"", listCard, StringComparison.Ordinal);
        Assert.Equal("Создать копию сейчас", Strings.ResourceManager.GetString(nameof(Strings.BackupsScreen_CatalogNow), PearlLanguage.Russian));

        // Every word of the block: catalog copies, never "Backups" ("Резервные копии").
        foreach (var key in CatalogKeys)
        {
            var russian = Strings.ResourceManager.GetString(key, PearlLanguage.Russian)!;
            var english = Strings.ResourceManager.GetString(key, PearlLanguage.English)!;
            Assert.DoesNotContain("езервн", russian, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("backup", english, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal("Копий каталога пока нет — первая появится при закрытии Pearl или по кнопке",
            Strings.ResourceManager.GetString(nameof(Strings.BackupsScreen_CatalogNone), PearlLanguage.Russian));
        Assert.Equal("Последняя: вчера, 22:10 · всего 3",
            PearlText.Format(Strings.ResourceManager.GetString(nameof(Strings.BackupsScreen_CatalogLast), PearlLanguage.Russian)!, "вчера, 22:10", 3));
    }

    [Fact]
    public void A_day_and_time_can_be_joined_by_a_comma()
    {
        PearlLanguage.Apply(UiLanguage.English);
        var now = new DateTimeOffset(2026, 11, 11, 12, 0, 0, TimeSpan.Zero);
        var yesterday = now.AddDays(-1).AddHours(10).AddMinutes(10);
        var text = DesktopMetadataFormatter.FormatDateInSentence(yesterday, now, TimeZoneInfo.Utc, separator: ", ");
        Assert.StartsWith("yesterday, ", text, StringComparison.Ordinal);
        // Lists keep " · ".
        Assert.StartsWith("yesterday · ", DesktopMetadataFormatter.FormatDateInSentence(yesterday, now, TimeZoneInfo.Utc), StringComparison.Ordinal);
    }

    // 2. The left menu's counts ----------------------------------------------------------------------------------------

    [Fact]
    public void Counts_are_written_as_the_language_writes_them()
    {
        try
        {
            PearlLanguage.Apply(UiLanguage.Russian);
            var russian = PearlNumber.Format(1500);
            Assert.Equal("1" + PearlLanguage.Russian.NumberFormat.NumberGroupSeparator + "500", russian);
            Assert.True(char.IsWhiteSpace(russian[1]));
            Assert.Equal(russian, new PearlNumberConverter().Convert(1500, typeof(string), null, PearlLanguage.English));
            PearlLanguage.Apply(UiLanguage.English);
            Assert.Equal("1,500", PearlNumber.Format(1500));
            Assert.Equal("12", PearlNumber.Format(12));
        }
        finally
        {
            PearlLanguage.Apply(UiLanguage.English);
        }
    }

    [Fact]
    public void Every_count_in_the_left_menu_goes_through_PearlNumber()
    {
        var xaml = File.ReadAllText(Path.Combine(Repo(), "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        foreach (var count in new[] { "AssetCount", "FavoriteCount", "AlbumCount", "DuplicateGroupCount", "TrashCount" })
        {
            Assert.Contains($"Text=\"{{Binding {count}, Converter={{StaticResource PearlNumber}}}}\"", xaml, StringComparison.Ordinal);
        }

        // WPF's own N0 writes en-US (the element's language) whatever language Pearl speaks: none left in the menu.
        var menuStart = xaml.IndexOf("x:Name=\"AllPhotosNavCount\"", StringComparison.Ordinal);
        var menuEnd = xaml.IndexOf("x:Name=\"SidebarLibraryStatusCount\"", StringComparison.Ordinal);
        Assert.True(menuStart > 0 && menuEnd > menuStart);
        Assert.DoesNotContain("{0:N0}", xaml[menuStart..menuEnd], StringComparison.Ordinal);
    }

    [Fact]
    public void The_menu_says_1_500_in_Russian_and_after_the_language_changes_while_open()
        => WalkthroughUiTests.RunUi(async () =>
        {
            try
            {
                PearlLanguage.Apply(UiLanguage.English);
                await using var screen = await BackupsScreenT114Tests.Screen.CreateAsync();
                var viewModel = screen.ViewModel;
                var window = BackupsPicturesT114Tests.Show(viewModel, 1440, 900);
                try
                {
                    // The library's own reading of its counts done first (it would write its 2 over them).
                    await WalkthroughUiTests.SettleAsync();
                    await Task.Delay(1_500);
                    await WalkthroughUiTests.SettleAsync();
                    viewModel.ShowLibraryCountsForCapture(1500, 12_340, 3, 1001);
                    await WalkthroughUiTests.SettleAsync();
                    var count = (TextBlock)window.FindName("AllPhotosNavCount");
                    Assert.Equal("1,500", count.Text);

                    // A language applied while the window is open: the counts are written again.
                    PearlLanguage.Apply(UiLanguage.Russian);
                    await WalkthroughUiTests.SettleAsync();
                    Assert.Equal("1" + PearlLanguage.Russian.NumberFormat.NumberGroupSeparator + "500", count.Text);

                    PearlLanguage.Apply(UiLanguage.English);
                    await WalkthroughUiTests.SettleAsync();
                    Assert.Equal("1,500", count.Text);
                }
                finally
                {
                    window.Close();
                }
            }
            finally
            {
                PearlLanguage.Apply(UiLanguage.English);
            }
        });

    // 3. Settings → General, "Opening photos in Pearl" ----------------------------------------------------------------

    [Fact]
    public void The_open_with_card_keeps_its_words_wide_at_1440()
        => WalkthroughUiTests.RunUi(async () =>
        {
            try
            {
                PearlLanguage.Apply(UiLanguage.Russian);
                await using var screen = await BackupsScreenT114Tests.Screen.CreateAsync();
                var viewModel = screen.ViewModel;
                var window = BackupsPicturesT114Tests.Show(viewModel, 1440, 960);
                try
                {
                    viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
                    viewModel.SettingsSectionCommand.Execute(LibraryShellViewModel.SettingsGeneralSection);
                    await WalkthroughUiTests.SettleAsync();
                    var row = (FrameworkElement)window.FindName("SettingsOpenWithRow");
                    var status = (TextBlock)window.FindName("OpenWithStatus");
                    var buttons = (FrameworkElement)window.FindName("OpenWithButtons");
                    row.BringIntoView();
                    await WalkthroughUiTests.SettleAsync();
                    Assert.True(row.ActualWidth > 0);
                    // The words take the row's width (they had about a word's width beside the three buttons), and the
                    // buttons sit under them.
                    Assert.True(status.ActualWidth > row.ActualWidth * 0.6, $"{status.ActualWidth} of {row.ActualWidth}");
                    var statusBottom = status.TranslatePoint(new Point(0, status.ActualHeight), window).Y;
                    var buttonsTop = buttons.TranslatePoint(new Point(0, 0), window).Y;
                    Assert.True(buttonsTop >= statusBottom - 0.5, $"{buttonsTop} < {statusBottom}");
                    // Three lines at most for the status words.
                    Assert.True(status.ActualHeight < status.FontSize * status.FontFamily.LineSpacing * 3.5, $"{status.ActualHeight}");
                }
                finally
                {
                    window.Close();
                }
            }
            finally
            {
                PearlLanguage.Apply(UiLanguage.English);
            }
        });

    // 4. Library health's checks ---------------------------------------------------------------------------------------

    [Fact]
    public void Check_names_follow_a_language_applied_after_they_were_made()
    {
        try
        {
            PearlLanguage.Apply(UiLanguage.English);
            var english = LibraryHealthStatusBuilder.Build(null, isChecking: false, BackgroundWorkCounts.None, DateTimeOffset.UtcNow);
            Assert.Contains(english.Areas, area => area.Title == "Catalog database" || area.Title == Strings.Health_TitleCatalogDatabase);
            var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json")));
            viewModel.ShowLibraryHealthSample(english);
            var before = viewModel.LibraryHealthAllCategories.Select(row => row.Title).ToList();
            Assert.Contains(Strings.Health_TitleCatalogDatabase, before);

            PearlLanguage.Apply(UiLanguage.Russian);
            // A snapshot made now names its checks in Russian (the names were kept from the first language before).
            var russian = LibraryHealthStatusBuilder.Build(null, isChecking: false, BackgroundWorkCounts.None, DateTimeOffset.UtcNow);
            Assert.All(russian.Areas.Concat(russian.OtherChecks), area => Assert.Equal(LibraryHealthStatusBuilder.TitleFor(area.Key), area.Title));
            Assert.Contains(russian.Areas, area => area.Title == Strings.Health_TitleCatalogDatabase);
            Assert.DoesNotContain(russian.Areas, area => area.Title == "Catalog database");

            // The page already showing the English snapshot renames its rows.
            viewModel.FollowLanguage();
            var after = viewModel.LibraryHealthAllCategories.Select(row => row.Title).ToList();
            Assert.Equal(before.Count, after.Count);
            Assert.Contains(Strings.Health_TitleCatalogDatabase, after);
            Assert.DoesNotContain("Catalog database", after);
            Assert.Equal(viewModel.LibraryHealthRows.Select(row => row.Title), after.Take(viewModel.LibraryHealthRows.Count));
        }
        finally
        {
            PearlLanguage.Apply(UiLanguage.English);
        }
    }

    // Pictures for the owner (only when PEARL_T150_SHOTS names a folder) -----------------------------------------------

    [Fact]
    public void Pictures_of_the_catalog_block_and_the_menu()
    {
        if (Environment.GetEnvironmentVariable("PEARL_T150_SHOTS") is not { Length: > 0 } folder)
        {
            return;
        }

        WalkthroughUiTests.RunUi(async () =>
        {
            Directory.CreateDirectory(folder);
            var themes = new ThemeManager(Application.Current.Resources, new BackupsPicturesT114Tests.LightSystem());
            try
            {
                foreach (var language in new[] { UiLanguage.Russian, UiLanguage.English })
                {
                    PearlLanguage.Apply(language);
                    var tag = language == UiLanguage.Russian ? "ru" : "en";
                    foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
                    {
                        themes.Apply(theme);
                        await PicturesAsync(folder, $"{tag}-{theme.ToString().ToLowerInvariant()}");
                    }
                }
            }
            finally
            {
                themes.Apply(AppTheme.Light);
                PearlLanguage.Apply(UiLanguage.English);
            }
        });
    }

    private static async Task PicturesAsync(string folder, string tag)
    {
        var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        await new AppSettingsService(settingsFile).SaveAsync(new AppSettings { OnboardingCompleted = true });
        await using var screen = await BackupsScreenT114Tests.Screen.CreateAsync(settingsFile);
        var viewModel = screen.ViewModel;
        var window = BackupsPicturesT114Tests.Show(viewModel, 1440, 960);
        try
        {
            await viewModel.StartAsync(null);
            await viewModel.OpenLibraryAsync(screen.Paths.Root);
            await WalkthroughUiTests.SettleAsync();

            // Catalog copies: none yet.
            viewModel.NavigateToPage(LibraryShellViewModel.BackupsPage);
            await WalkthroughUiTests.SettleAsync();
            await viewModel.RefreshBackupsScreenAsync();
            await WalkthroughUiTests.SettleAsync();
            var scroller = (ScrollViewer)window.FindName("BackupsScroller");
            scroller.ScrollToEnd();
            await WalkthroughUiTests.SettleAsync();
            BackupsPicturesT114Tests.Save(window, Path.Combine(folder, $"catalog-none-{tag}.png"), 0);

            // Three copies.
            for (var index = 0; index < 3; index++)
            {
                await viewModel.BackupDatabaseAsync();
                await Task.Delay(1_100);
            }

            // The copies' own note goes after a few seconds; the picture is of the block.
            viewModel.DismissNotice();
            await WalkthroughUiTests.SettleAsync();
            scroller.ScrollToEnd();
            await WalkthroughUiTests.SettleAsync();
            BackupsPicturesT114Tests.Save(window, Path.Combine(folder, $"catalog-three-{tag}.png"), 0);
            scroller.ScrollToHome();

            // The menu with 1 500 (the counts shown as a large library has them).
            viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
            await WalkthroughUiTests.SettleAsync();
            viewModel.ShowLibraryCountsForCapture(1500, 12_340, 3, 1001);
            await WalkthroughUiTests.SettleAsync();
            SaveMenuTop(window, Path.Combine(folder, $"menu-counts-{tag}.png"));

            // Settings → General at 1440: Opening photos in Pearl.
            viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
            viewModel.SettingsSectionCommand.Execute(LibraryShellViewModel.SettingsGeneralSection);
            await WalkthroughUiTests.SettleAsync();
            var openWith = (FrameworkElement)window.FindName("SettingsOpenWithRow");
            DependencyObject? up = openWith;
            while (up is not null and not ScrollViewer)
            {
                up = System.Windows.Media.VisualTreeHelper.GetParent(up);
            }

            (up as ScrollViewer)?.ScrollToEnd();
            await WalkthroughUiTests.SettleAsync();
            BackupsPicturesT114Tests.Save(window, Path.Combine(folder, $"settings-open-with-{tag}.png"), 0);

            // Library health → All checks.
            viewModel.NavigateToPage(LibraryShellViewModel.LibraryHealthPage);
            await WalkthroughUiTests.SettleAsync();
            ((FrameworkElement)window.FindName("HealthAllChecks")).BringIntoView();
            await WalkthroughUiTests.SettleAsync();
            BackupsPicturesT114Tests.Save(window, Path.Combine(folder, $"health-all-checks-{tag}.png"), 0);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>The left menu from the top: the counts.</summary>
    private static void SaveMenuTop(Window window, string path)
    {
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(window);
        BackupsPicturesT114Tests.Write(new System.Windows.Media.Imaging.CroppedBitmap(bitmap, new Int32Rect(0, 0, 262, Math.Min(620, (int)window.ActualHeight))), path);
    }
}
