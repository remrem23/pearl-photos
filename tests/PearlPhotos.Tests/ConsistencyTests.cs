using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T51, before the beta: errors and results are seen (one notice bar), dates in words, numbers by Windows' regional
/// settings, one word per action, Windows 11 sentence case.
/// </summary>
public sealed class ConsistencyTests
{
    [Fact]
    public async Task A_failed_action_shows_in_the_notice_bar_without_the_exception_text()
    {
        var settingsFolder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(Path.Combine(settingsFolder, "settings.json")));
            Assert.False(viewModel.IsNoticeVisible);

            // No library is open: the action fails inside RunGuardedAsync ("Open a local library first.").
            await viewModel.ExportDiagnosticsAsync();
            Assert.True(viewModel.IsNoticeVisible);
            Assert.True(viewModel.IsNoticeError);
            // T135: the reason is said on screen (never "the details are in the log" alone); no exception type or stack.
            Assert.Equal("Diagnostics export failed: Open a local library first.", viewModel.NoticeText);
            Assert.DoesNotContain("Exception", viewModel.NoticeText, StringComparison.Ordinal);
            Assert.DoesNotContain("   at ", viewModel.NoticeText, StringComparison.Ordinal);

            // A failure stays until it is closed.
            await Task.Delay(50);
            Assert.True(viewModel.IsNoticeVisible);
            viewModel.DismissNoticeCommand.Execute(null);
            Assert.False(viewModel.IsNoticeVisible);

            // A result is neutral.
            viewModel.ShowResult("Moved 3 items to Trash.");
            Assert.True(viewModel.IsNoticeVisible);
            Assert.False(viewModel.IsNoticeError);
            Assert.Equal(TimeSpan.FromSeconds(4), LibraryShellViewModel.NoticeDuration);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(settingsFolder);
        }

        // The bar is in the window, over every page, with a close button.
        var main = ReadDesktop("MainWindow.xaml");
        Assert.Contains("x:Name=\"NoticeBar\"", main, StringComparison.Ordinal);
        Assert.Contains("Visibility=\"{Binding IsNoticeVisible, Converter={StaticResource BoolToVisibility}}\"", main, StringComparison.Ordinal);
        Assert.Contains("Command=\"{Binding DismissNoticeCommand}\"", main, StringComparison.Ordinal);
    }

    [Fact]
    public void Dates_are_in_words_without_seconds_in_local_time()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("Pearl+3", TimeSpan.FromHours(3), "Pearl+3", "Pearl+3");
        // 23:30 UTC on 30 April is 02:30 on 1 May at UTC+3: the local day counts.
        var moment = new DateTimeOffset(2024, 4, 30, 23, 30, 15, TimeSpan.Zero);
        var now = new DateTimeOffset(2026, 10, 24, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("1 May 2024", DesktopMetadataFormatter.FormatDayWords(moment, now, zone));
        var withTime = DesktopMetadataFormatter.FormatDayAndTime(moment, now, zone);
        Assert.StartsWith("1 May 2024 · ", withTime, StringComparison.Ordinal);
        Assert.DoesNotContain("15", withTime[^8..], StringComparison.Ordinal);
        Assert.Equal("Today", DesktopMetadataFormatter.FormatDayWords(now.AddHours(-2), now, zone));
        Assert.Equal("Yesterday", DesktopMetadataFormatter.FormatDayWords(now.AddDays(-1), now, zone));
        Assert.StartsWith("Today · ", DesktopMetadataFormatter.FormatDayAndTime(now.AddHours(-2), now, zone), StringComparison.Ordinal);

        // Day headers and the scrubber's month bubble.
        var today = new DateTime(2026, 10, 24);
        Assert.Equal("Today", DesktopMetadataFormatter.FormatCalendarDay(2026, 10, 24, today));
        Assert.Equal("Yesterday", DesktopMetadataFormatter.FormatCalendarDay(2026, 10, 23, today));
        Assert.Equal("1 May 2024", DesktopMetadataFormatter.FormatCalendarDay(2024, 5, 1, today));
        Assert.Equal("May 2024", DesktopMetadataFormatter.FormatMonth(2024, 5));

        // The details, Trash, Import history and folders: no seconds, no numeric day.
        var details = DesktopMetadataFormatter.FormatDate(DateTimeOffset.Now.AddDays(-400));
        Assert.Matches(@"^\d{1,2} [A-Z][a-z]+ \d{4} · ", details);
        Assert.Equal("Today", DesktopMetadataFormatter.FormatDateOnly(DateTimeOffset.Now));
        Assert.Equal("-", DesktopMetadataFormatter.FormatDate(null));
    }

    [Fact]
    public void The_list_view_leaves_room_for_the_month_bubble()
    {
        var viewModel = new LibraryShellViewModel();
        viewModel.UpdatePhotoGridWidth(1000);
        viewModel.SetLibraryDisplayModeCommand.Execute(LibraryDisplayModes.List);
        Assert.True(viewModel.PhotoGridTileWidth <= 1000 - LibraryShellViewModel.ListBubbleRoom + 0.5, $"{viewModel.PhotoGridTileWidth}");
        viewModel.SetLibraryDisplayModeCommand.Execute(LibraryDisplayModes.LargeGrid);
        Assert.True(viewModel.PhotoGridColumns > 1);
    }

    // T151: numbers follow Pearl's language, whatever Windows' region says (before, the region: D20).
    [Theory]
    [InlineData("en-US")]
    [InlineData("ru-RU")]
    public void Numbers_follow_the_language_whatever_the_region(string culture)
        => WithCulture(culture, () =>
        {
            Assert.Equal("1.5 KB", DesktopMetadataFormatter.FormatFileSize(1536));
            Assert.Equal("998.9 KB", DesktopMetadataFormatter.FormatFileSize(1_022_843));
            // One precision for every size; English units in English.
            Assert.Equal("512 B", DesktopMetadataFormatter.FormatFileSize(512));
            Assert.EndsWith(" MB", DesktopMetadataFormatter.FormatFileSize(3_500_000), StringComparison.Ordinal);
            Assert.Equal("50,000 items", new AlbumCardViewModel(new AlbumSummary("a", "Trip", 50_000, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch)).ItemCountLabel);
        });

    [Fact]
    public void Every_element_takes_the_language()
    {
        // WPF's bindings (a StringFormat with a date) write en-US unless the elements are told the culture: they are, at
        // start, after the language (T151; before, Windows' region, D20).
        RegionalSettings.Apply();
        Assert.NotNull(RegionalSettings.Language);
        Assert.Same(RegionalSettings.Language, FrameworkElement.LanguageProperty.GetMetadata(typeof(FrameworkElement)).DefaultValue);
        Assert.Contains(RegionalSettings.Language!.IetfLanguageTag.ToLowerInvariant(), new[] { "en-us", "ru-ru" });
        Assert.Contains("RegionalSettings.Apply();", ReadDesktop("App.xaml.cs"), StringComparison.Ordinal);

        // No visible number is written in the invariant culture any more.
        foreach (var file in new[] { "LibraryShellViewModel.LibraryHealthPage.cs", "DesktopMetadataFormatter.cs" })
        {
            var code = ReadDesktop("ViewModels", file);
            Assert.DoesNotContain("ToString(\"N0\", CultureInfo.InvariantCulture)", code, StringComparison.Ordinal);
            Assert.DoesNotContain("\"0.##\", CultureInfo.InvariantCulture", code, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_sidebar_library_card_and_its_bar_say_the_same()
    {
        var settingsFolder = TestLibraryFactory.CreateTempLibraryPath();
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var root = paths.Root;
        try
        {
            // First run: no library, an empty bar.
            var viewModel = new LibraryShellViewModel(appSettingsService: new PearlPhotos.Storage.AppSettingsService(Path.Combine(settingsFolder, "settings.json")));
            Assert.Equal("No library yet", viewModel.SidebarLibraryStatusText);
            Assert.Equal(0, viewModel.SidebarLibraryFraction);

            // A library: the drive's free space, and the bar is how full that drive is.
            await viewModel.OpenLibraryAsync(root);
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!);
            Assert.Equal($"{PearlPhotos.Core.Localization.PearlFormat.ShortSize(drive.AvailableFreeSpace)} free on {drive.Name.TrimEnd('\\')}", viewModel.SidebarLibraryStatusText);
            Assert.Equal((drive.TotalSize - drive.AvailableFreeSpace) / (double)drive.TotalSize, viewModel.SidebarLibraryFraction, 2);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(settingsFolder);
        }
    }

    [Fact]
    public void Buttons_titles_menus_and_labels_are_in_sentence_case()
    {
        // D20: Windows 11 sentence case. Capitals only for proper names, the names of places a sentence points to
        // (Trash, Favorites, Settings → Backups), keys and formats. The viewer (T54) and iPhone Import (P10) are later.
        var proper = new HashSet<string>(StringComparer.Ordinal)
        {
            "Pearl", "Pearl's", "iPhone", "Live", "Windows", "Explorer", "Apple", "Recycle", "Bin",
            "Trash", "Favorites", "Settings", "Backups", "Ctrl", "Shift", "Space", "Esc", "Enter", "WebP", "Telegram"
        };
        var attribute = new Regex(@"\b(Content|Text|Header|ToolTip|Title|Subtitle|ActionText|AutomationProperties\.Name)=""([^""{}]+)""");
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop"), "*.xaml", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || Path.GetFileName(file) is "ViewerWindow.xaml" or "IPhoneImportView.xaml")
            {
                continue;
            }

            foreach (var (line, number) in File.ReadLines(file).Select((line, index) => (line, index + 1)))
            {
                foreach (Match match in attribute.Matches(line))
                {
                    var text = match.Groups[2].Value;
                    var words = Regex.Matches(text, @"[A-Za-z][A-Za-z0-9'\-]*").Select(word => word.Value).ToList();
                    for (var i = 1; i < words.Count; i++)
                    {
                        var (word, before) = (words[i], words[i - 1]);
                        var fine = !char.IsUpper(word[0]) || word.All(c => !char.IsLower(c)) || proper.Contains(word)
                                   || (word is "Photos" or "Originals" && before is "Pearl" or "Pearl's")
                                   || (word is "Photo" or "Photos" && before == "Live")
                                   || (word == "Match" && i + 1 < words.Count && words[i + 1] == "Windows")
                                   // A new sentence, or a path or a named control quoted in one.
                                   || Regex.IsMatch(text, Regex.Escape(before) + @"[\])""']*[.!?:;\\]+\s*" + Regex.Escape(word))
                                   || Regex.IsMatch(text, @"(with|choose|marked|→) " + Regex.Escape(word))
                                   || (word is "Library" or "Use" && text.Contains('→', StringComparison.Ordinal))
                                   || (word == "Library" && i + 1 < words.Count && words[i + 1] == "health");
                        if (!fine)
                        {
                            offenders.Add($"{Path.GetFileName(file)}:{number}: {match.Groups[1].Value}=\"{text}\" ({word})");
                        }
                    }
                }
            }
        }

        Assert.True(offenders.Count == 0, string.Join("\n", offenders));
    }

    [Fact]
    public void One_word_for_one_action()
    {
        var main = ReadDesktop("MainWindow.xaml");
        // Moving to Trash is never called Delete; Trash is the place.
        Assert.DoesNotContain("Text=\"Delete\"", main, StringComparison.Ordinal);
        Assert.Contains("Header=\"Move to trash\"", main, StringComparison.Ordinal);
        Assert.Contains("Text=\"Move to trash\"", main, StringComparison.Ordinal);
        // One name for each import, Explorer and backups.
        foreach (var name in new[] { "Text=\"Import from iPhone\"", "Text=\"Import from folder\"", "Content=\"Make a copy\"", "Header=\"Show in Explorer\"" })
        {
            Assert.Contains(name, main, StringComparison.Ordinal);
        }

        foreach (var old in new[] { "Show in Folder", "Open in Explorer", "iPhone Import\"", "Folder Import\"", "Back up catalog now", "Exact SHA-256",
                     "Add to Favorites / Remove from Favorites", "Search your photos...", "Index a folder in place" })
        {
            Assert.DoesNotContain(old, main, StringComparison.Ordinal);
        }

        // No SHA-256 on a page people read (the For support log is technical).
        foreach (var file in new[] { "MainWindow.xaml", Path.Combine("Views", "DuplicatesView.xaml"), Path.Combine("Views", "IPhoneImportView.xaml") })
        {
            var visible = Regex.Replace(ReadDesktop(file), "<!--.*?-->", "", RegexOptions.Singleline);
            Assert.DoesNotContain("SHA-256", visible, StringComparison.Ordinal);
        }

        // The confirmation before moving to Trash, and the favorite item by the photo's state.
        var shell = ReadDesktop("ViewModels", "LibraryShellViewModel.cs");
        // The question (T86: its words in Strings.resx) names what goes to Trash and says it can come back.
        Assert.EndsWith("to Trash?", SourceText.English("Library_MoveNamedToTrashQuestion"), StringComparison.Ordinal);
        Assert.Contains("? \"You can restore it from Trash.\" : \"You can restore", shell, StringComparison.Ordinal);
        Assert.Contains("Header=\"{Binding ContextFavoriteHeader}\"", main, StringComparison.Ordinal);
        var viewModel = new LibraryShellViewModel();
        Assert.Equal("Add to favorites", viewModel.ContextFavoriteHeader);
    }

    // Helpers ---------------------------------------------------------------------------------------------------

    private static string ReadDesktop(params string[] parts)
        => SourceText.Read(Path.Combine([FindRepositoryRoot(), "src", "PearlPhotos.Desktop", .. parts])).Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PearlPhotos.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private static void WithCulture(string name, Action action)
    {
        var (culture, ui) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(name);
            action();
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = ui;
        }
    }
}
