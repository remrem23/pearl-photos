using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using Xunit.Abstractions;

namespace PearlPhotos.Tests;

/// <summary>
/// T155 (break-ui): every screen with the worst data people have: names of 120 characters without a space, of one
/// character, Chinese, Arabic and emoji; nothing at all and one of each; 100 000 photos; a copy place 200 characters long;
/// an iPhone with a long name. In Russian and English, at 1280 × 720 and at 1920 × 1080. A text that does not fit is cut
/// with "…" and shows the whole of it on hover, or wraps; nothing is cut by its card or the window, no button is
/// squeezed. With PEARL_T155_SHOTS naming a folder every screen is also saved there, in both themes, with findings-*.md;
/// PEARL_T155_FINDINGS names a folder for findings-*.md alone.
/// </summary>
[Trait("Category", "Slow")]
public sealed class BreakUiT155Tests(ITestOutputHelper output)
{
    /// <summary>A name of 120 characters without a space.</summary>
    internal static readonly string Long = Repeat("ОченьДлинноеИмяБезЕдиногоПробела_", 120);

    internal const string OneLetter = "Я";
    internal const string Chinese = "家庭照片二零二四年夏天海边旅行";
    internal const string Arabic = "صور العائلة في الصيف على البحر";
    internal const string Emoji = "🙂🎉📸🏖️🐶 Отпуск";
    internal const string PhoneName = "Очень-длинное-имя-iPhone-владельца-🙂";

    public enum Data
    {
        Worst,
        Empty,
        One
    }

    private static readonly (string Name, double Width, double Height)[] Sizes = [("1280", 1280, 720), ("1920", 1920, 1080)];

    [Theory]
    [InlineData(Data.Worst)]
    [InlineData(Data.Empty)]
    [InlineData(Data.One)]
    public void Worst_cases_fit_on_every_screen(Data data)
    {
        var folder = Environment.GetEnvironmentVariable("PEARL_T155_SHOTS") is { Length: > 0 } shots ? shots : null;
        var findings = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        WalkthroughUiTests.RunUi(async () =>
        {
            if (folder is not null)
            {
                Directory.CreateDirectory(folder);
            }

            var themes = new ThemeManager(Application.Current.Resources, new BackupsPicturesT114Tests.LightSystem());
            var library = await WorstLibrary.CreateAsync(data);
            try
            {
                foreach (var language in new[] { UiLanguage.Russian, UiLanguage.English })
                {
                    PearlLanguage.Apply(language);
                    var themeList = folder is null ? new[] { AppTheme.Light } : new[] { AppTheme.Light, AppTheme.Dark };
                    await ScreensAsync(library, language, themes, themeList, folder, findings);
                }
            }
            finally
            {
                library.Delete();
                themes.Apply(AppTheme.Light);
                PearlLanguage.Apply(UiLanguage.English);
            }
        }, TimeSpan.FromMinutes(20));

        var report = new StringBuilder();
        foreach (var (finding, where) in findings)
        {
            report.AppendLine($"- {finding}  ({string.Join(", ", where.Take(6))}{(where.Count > 6 ? $", +{where.Count - 6}" : "")})");
        }

        output.WriteLine(report.Length == 0 ? "Nothing broke." : report.ToString());
        if ((folder ?? (Environment.GetEnvironmentVariable("PEARL_T155_FINDINGS") is { Length: > 0 } only ? only : null)) is { } notes)
        {
            Directory.CreateDirectory(notes);
            File.WriteAllText(Path.Combine(notes, $"findings-{data.ToString().ToLowerInvariant()}.md"), report.Length == 0 ? "Nothing broke.\n" : report.ToString(), Encoding.UTF8);
        }

        Assert.True(findings.Count == 0, report.ToString());
    }

    private static async Task ScreensAsync(
        WorstLibrary library,
        UiLanguage language,
        ThemeManager themes,
        AppTheme[] themeList,
        string? folder,
        SortedDictionary<string, SortedSet<string>> findings)
    {
        var settingsFile = Path.Combine(library.WorkRoot, $"settings-{language}.json");
        await new AppSettingsService(settingsFile).SaveAsync(new AppSettings { OnboardingCompleted = true });
        var phone = IPhoneFastRescanTests.CameraRoll(months: library.Kind == Data.Empty ? 1 : 2);
        phone.FriendlyName = PhoneName;
        var (scanner, executor) = phone.Pipeline(new IPhoneRememberingScanner(phone));
        var coordinator = new DesktopLibraryCoordinator(
            iphoneDeviceDetector: new WindowsIPhoneDeviceDetector(new WpdPortableDeviceEnumerator(phone)),
            iphoneMediaScanner: scanner,
            iphoneImportExecutor: executor);
        var viewModel = new LibraryShellViewModel(
            coordinator: coordinator,
            confirmationService: new IPhoneFastRescanPageTests.Yes(),
            appSettingsService: new AppSettingsService(settingsFile))
        {
            IPhonePresenceInterval = TimeSpan.FromHours(1)
        };
        // T160: Similar photos from a search that answers from memory (the worst names: camera, album, folder, file).
        viewModel.SimilarServiceOverride = FakeSimilarService.Mock(Path.Combine(library.WorkRoot, "similar-pictures"), worst: library.Kind == Data.Worst);
        var window = BackupsPicturesT114Tests.Show(viewModel, Sizes[0].Width, Sizes[0].Height);
        try
        {
            await viewModel.StartAsync(null);
            await viewModel.OpenLibraryAsync(library.Paths.Root);
            await SettleAsync();
            var tag = language == UiLanguage.Russian ? "ru" : "en";
            var data = library.Kind.ToString().ToLowerInvariant();
            foreach (var screen in Screens(library))
            {
                await screen.Show(viewModel, window);
                await SettleAsync();
                foreach (var theme in themeList)
                {
                    themes.Apply(theme);
                    foreach (var (sizeName, width, height) in Sizes)
                    {
                        window.Width = width;
                        window.Height = height;
                        await SettleAsync();
                        var variant = $"{data}/{tag}/{sizeName}";
                        foreach (var found in LayoutBreaks.Find(window))
                        {
                            var key = $"{screen.Name}: {found}";
                            if (!findings.TryGetValue(key, out var where))
                            {
                                findings[key] = where = new SortedSet<string>(StringComparer.Ordinal);
                            }

                            where.Add(variant);
                        }

                        if (folder is not null)
                        {
                            BackupsPicturesT114Tests.Save(window, Path.Combine(folder, $"{data}-{screen.Name}-{tag}-{theme.ToString().ToLowerInvariant()}-{sizeName}.png"), 0);
                        }
                    }
                }

                await screen.Leave(viewModel, window);
            }
        }
        finally
        {
            window.Close();
            await viewModel.ShutdownAsync();
        }
    }

    private sealed record Screen(string Name, Func<LibraryShellViewModel, MainWindow, Task> Show, Func<LibraryShellViewModel, MainWindow, Task> Leave);

    private static Task Nothing(LibraryShellViewModel viewModel, MainWindow window) => Task.CompletedTask;

    private static Screen Page(string name, string page, Func<LibraryShellViewModel, Task>? then = null)
        => new(name, async (viewModel, _) =>
        {
            viewModel.NavigateToPage(page);
            await SettleAsync();
            if (then is not null)
            {
                await then(viewModel);
            }
        }, Nothing);

    private static Screen Setting(string section)
        => new($"settings-{section.ToLowerInvariant()}", async (viewModel, _) =>
        {
            viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
            viewModel.SettingsSectionCommand.Execute(section);
            await SettleAsync();
        }, Nothing);

    private static IEnumerable<Screen> Screens(WorstLibrary library)
    {
        yield return Page("home", LibraryShellViewModel.HomeNavigation);
        yield return Page("all-photos", LibraryShellViewModel.AllPhotosNavigation);
        yield return new Screen("all-photos-details", async (viewModel, _) =>
        {
            viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
            viewModel.IsFilterRowOpen = true;
            await SettleAsync();
            if (viewModel.TimelineGroups.SelectMany(group => group.Items).FirstOrDefault() is { } first)
            {
                await viewModel.SelectAssetAsync(first);
            }
        }, (viewModel, _) =>
        {
            viewModel.IsFilterRowOpen = false;
            return Task.CompletedTask;
        });
        yield return Page("albums", LibraryShellViewModel.AlbumsNavigation, viewModel => viewModel.RefreshAlbumsAsync());
        yield return new Screen("album", async (viewModel, _) =>
        {
            viewModel.NavigateToPage(LibraryShellViewModel.AlbumsNavigation);
            await viewModel.RefreshAlbumsAsync();
            if ((viewModel.Albums.FirstOrDefault(album => album.AlbumId == WorstLibrary.LongAlbumId) ?? viewModel.Albums.FirstOrDefault()) is { } card)
            {
                await viewModel.OpenAlbumAsync(card);
            }
        }, Nothing);
        yield return Page("duplicates", LibraryShellViewModel.DuplicatesPage, viewModel => viewModel.RefreshDuplicatesCoreAsync(CancellationToken.None));
        yield return Page("trash", LibraryShellViewModel.TrashPage, async viewModel =>
        {
            await ((AsyncRelayCommand)viewModel.RefreshTrashCommand).ExecuteAsync();
            viewModel.SelectedTrashItem ??= viewModel.TrashItems.FirstOrDefault();
        });
        yield return Page("backups", LibraryShellViewModel.BackupsPage, viewModel => viewModel.RefreshBackupsScreenAsync());
        yield return Page("health", LibraryShellViewModel.LibraryHealthPage, viewModel => viewModel.LibraryHealthPageLoad);
        yield return Page("import-folder", LibraryShellViewModel.ImportFolderPage, async viewModel =>
        {
            if (library.ImportFolder is { } source)
            {
                viewModel.ImportSourcePath = source;
                await ((AsyncRelayCommand)viewModel.ScanImportFolderPreviewCommand).ExecuteAsync();
            }
        });
        yield return Page("iphone", LibraryShellViewModel.ImportIPhonePage, async viewModel =>
        {
            await viewModel.RefreshIPhoneDevicesAsync();
            await viewModel.ScanIPhoneAsync();
            await viewModel.IPhoneCheckTask;
        });
        // T161: the red bar "Some photos seem to be only in iCloud" on the page: the help stays one line, nothing is cut.
        yield return new Screen("iphone-icloud", async (viewModel, _) =>
        {
            viewModel.NavigateToPage(LibraryShellViewModel.ImportIPhonePage);
            await SettleAsync();
            viewModel.IPhoneICloudSuspected = true;
            await SettleAsync();
        }, (viewModel, _) =>
        {
            viewModel.IPhoneICloudSuspected = false;
            return Task.CompletedTask;
        });
        yield return Page("import-history", LibraryShellViewModel.RecentImportsPage);
        // T160: Similar photos: the first page, a group, comparing two, the end of a portion.
        yield return Page("similar", LibraryShellViewModel.SimilarPage, viewModel => viewModel.SimilarPageLoad);
        yield return new Screen("similar-group", async (viewModel, _) =>
        {
            viewModel.NavigateToPage(LibraryShellViewModel.SimilarPage);
            await viewModel.SimilarPageLoad;
            await viewModel.SimilarPhotos.OpenMonthAsync(viewModel.SimilarPhotos.StartMonth);
            viewModel.SimilarPhotos.HandleKey(System.Windows.Input.Key.Space, control: false);
        }, Nothing);
        yield return new Screen("similar-compare", (viewModel, _) =>
        {
            viewModel.SimilarPhotos.HandleKey(System.Windows.Input.Key.C, control: false);
            return Task.CompletedTask;
        }, (viewModel, _) =>
        {
            viewModel.SimilarPhotos.HandleKey(System.Windows.Input.Key.C, control: false);
            return Task.CompletedTask;
        });
        yield return new Screen("similar-copy", (viewModel, _) =>
        {
            viewModel.SimilarPhotos.HandleKey(System.Windows.Input.Key.Enter, control: false);
            viewModel.SimilarPhotos.HandleKey(System.Windows.Input.Key.Right, control: false);
            return Task.CompletedTask;
        }, Nothing);
        yield return new Screen("similar-removing", (viewModel, _) =>
        {
            var similar = viewModel.SimilarPhotos;
            for (var group = 0; similar.IsGroup && group < 30; group++)
            {
                similar.HandleKey(System.Windows.Input.Key.Space, control: false);
                similar.HandleKey(System.Windows.Input.Key.Enter, control: false);
            }

            return Task.CompletedTask;
        }, (viewModel, _) =>
        {
            viewModel.SimilarPhotos.ToMonthsCommand.Execute(null);
            return Task.CompletedTask;
        });
        foreach (var section in new[]
                 {
                     LibraryShellViewModel.SettingsGeneralSection, LibraryShellViewModel.SettingsLibrarySection,
                     LibraryShellViewModel.SettingsImportSection, LibraryShellViewModel.SettingsPrivacySection,
                     LibraryShellViewModel.SettingsBackupsSection, LibraryShellViewModel.SettingsAdvancedSection
                 })
        {
            yield return Setting(section);
        }
    }

    private static async Task SettleAsync()
    {
        await WalkthroughUiTests.SettleAsync();
        await Task.Delay(120);
        await WalkthroughUiTests.SettleAsync();
    }

    private static string Repeat(string part, int length)
    {
        var text = new StringBuilder();
        while (text.Length < length)
        {
            text.Append(part);
        }

        return text.ToString(0, length);
    }

    /// <summary>A throwaway library with the worst data, nothing, or one of each.</summary>
    internal sealed class WorstLibrary
    {
        public const string LongAlbumId = "t155-album-long";

        private WorstLibrary(Data kind, LibraryPaths paths, string workRoot, string? importFolder)
        {
            Kind = kind;
            Paths = paths;
            WorkRoot = workRoot;
            ImportFolder = importFolder;
        }

        public Data Kind { get; }

        public LibraryPaths Paths { get; }

        public string WorkRoot { get; }

        /// <summary>A folder with a few photos for Import from folder (null when there is nothing).</summary>
        public string? ImportFolder { get; }

        public void Delete() => TestLibraryFactory.DeleteTempLibrary(WorkRoot);

        public static async Task<WorstLibrary> CreateAsync(Data kind)
        {
            var workRoot = TestLibraryFactory.CreateTempLibraryPath();
            var root = Path.Combine(workRoot, "Library");
            if (kind == Data.Empty)
            {
                var empty = await new LibraryLayoutService().CreateLayoutAsync(root);
                await new LibraryManifestService().CreateManifestAsync(empty);
                await new LibraryDatabaseService().InitializeAsync(empty);
                return new WorstLibrary(kind, empty, workRoot, null);
            }

            var worst = kind == Data.Worst;
            await new SyntheticLibraryBuilder().CreateAsync(root, worst ? 100_000 : 2, options: new SyntheticLibraryOptions(TrashCount: worst ? 12_345 : 1));
            var paths = LibraryPaths.FromRoot(root);
            var now = DateTimeOffset.UtcNow.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

            // Folders on disk: library folders, a copy place 200 characters long, a folder to import.
            string Folder(params string[] parts)
            {
                var path = Path.Combine([workRoot, .. parts]);
                Directory.CreateDirectory(path);
                return path;
            }

            var folderNames = worst ? new[] { Long, Chinese, Arabic, Emoji } : new[] { "A" };
            var placeRoot = Folder("Copies");
            var place = placeRoot;
            if (worst)
            {
                while (place.Length < 200)
                {
                    place = Path.Combine(place, Repeat("ОченьДлинныйПуть", Math.Min(40, 200 - place.Length - 1)));
                }

                Directory.CreateDirectory(place);
            }

            var importFolder = Folder(worst ? Long : "B");
            var picture = 0;
            foreach (var name in worst ? new[] { Long + ".png", Chinese + ".png", Arabic + ".png", Emoji + ".png" } : new[] { "C.png" })
            {
                TestImageFactory.CreatePng(Path.Combine(importFolder, name), 20 + picture, 20 + picture++);
            }

            var albums = worst
                ? new[] { (LongAlbumId, Long, 99_999), ("t155-a1", OneLetter, 1), ("t155-a2", Chinese, 12), ("t155-a3", Arabic, 3), ("t155-a4", Emoji, 0) }
                : new[] { (LongAlbumId, OneLetter, 1) };

            var sql = new StringBuilder();
            foreach (var (id, name, count) in albums)
            {
                sql.Append($"INSERT INTO albums (id, name, created_at_utc, updated_at_utc) VALUES ({Quote(id)}, {Quote(name)}, '{now}', '{now}');\n");
                sql.Append($"INSERT INTO album_assets (album_id, asset_id, added_at_utc) SELECT {Quote(id)}, id, '{now}' FROM assets WHERE is_deleted = 0 ORDER BY id LIMIT {count};\n");
            }

            var index = 0;
            foreach (var name in folderNames)
            {
                var path = Folder("Folders", name);
                sql.Append($"""
                    INSERT INTO library_folders (id, display_name, root_path, root_path_key, kind, is_active, is_default_import_destination, availability, file_count, created_at_utc, updated_at_utc)
                    VALUES ('t155-folder-{index++}', {Quote(name)}, {Quote(path)}, {Quote(path.ToUpperInvariant())}, 'UserMedia', 1, 0, 'Available', {(worst ? 100_000 : 1)}, '{now}', '{now}');

                    """);
            }

            sql.Append($"""
                INSERT INTO backup_destinations (id, root_path, volume_label, is_enabled, previous_versions_name, created_at_utc)
                VALUES ('t155-place', {Quote(place)}, {Quote(worst ? Emoji + " " + Long : "A")}, 1, 'Previous versions', '{now}');

                """);

            if (worst)
            {
                // The newest photos: long, Chinese, Arabic and emoji file names and cameras; some with nothing at all.
                var names = new[] { Long + ".jpg", Chinese + ".jpg", Arabic + ".jpg", Emoji + ".jpg", "Я.jpg" };
                for (var n = 0; n < names.Length; n++)
                {
                    sql.Append($"""
                        UPDATE assets SET original_filename = {Quote(names[n])}
                        WHERE id = (SELECT id FROM assets WHERE is_deleted = 0 ORDER BY taken_at_utc DESC, id LIMIT 1 OFFSET {n});
                        INSERT OR REPLACE INTO asset_metadata (asset_id, camera_make, camera_model, lens_model)
                        SELECT id, {Quote(n == 4 ? "" : Long)}, {Quote(n switch { 0 => Long, 1 => Chinese, 2 => Arabic, 3 => Emoji, _ => "" })}, {Quote(Long)}
                        FROM assets WHERE is_deleted = 0 ORDER BY taken_at_utc DESC, id LIMIT 1 OFFSET {n};

                        """);
                }

                // 1 000 duplicate pairs, the first with the longest names.
                sql.Append("""
                    INSERT INTO asset_hashes (asset_id, hash_type, hash_value, created_at_utc)
                    SELECT id, 'SHA256', printf('%064d', (rn + 1) / 2), '2026-01-01T00:00:00.0000000Z'
                    FROM (SELECT id, ROW_NUMBER() OVER (ORDER BY taken_at_utc DESC, id) AS rn FROM assets WHERE is_deleted = 0) WHERE rn <= 2000;

                    """);
                sql.Append($"UPDATE trash_items SET reason = {Quote(Long)} WHERE asset_id IN (SELECT asset_id FROM trash_items LIMIT 3);\n");
                sql.Append($"UPDATE assets SET original_filename = {Quote(Long + ".heic")} WHERE id IN (SELECT asset_id FROM trash_items LIMIT 3);\n");
            }
            else
            {
                sql.Append("UPDATE assets SET original_filename = 'Я.jpg', taken_at_utc = NULL WHERE is_deleted = 0;\n");
            }

            await using (var connection = new SqliteConnectionFactory().CreateConnection(paths))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = sql.ToString();
                await command.ExecuteNonQueryAsync();
            }

            // Imports with long names, and one from the long-named iPhone.
            var sessions = new ImportSessionRepository(paths);
            var start = DateTimeOffset.UtcNow.AddDays(-30);
            var sources = worst ? new[] { Long, Chinese, Arabic, Emoji } : new[] { "D" };
            for (var n = 0; n < sources.Length; n++)
            {
                await sessions.AddAsync(new ImportSession(
                    Guid.NewGuid().ToString("N"), "Folder", ImportSessionStatus.Completed, start.AddDays(n),
                    SourcePath: Path.Combine(workRoot, sources[n]), FinishedAtUtc: start.AddDays(n).AddMinutes(3),
                    TotalFound: worst ? 100_000 : 1, ImportedCount: worst ? 99_999 : 1));
            }

            await sessions.AddAsync(new ImportSession(
                Guid.NewGuid().ToString("N"), "IPhone", ImportSessionStatus.Completed, DateTimeOffset.UtcNow.AddMinutes(-30),
                SourceName: PhoneName, SourcePath: Path.Combine(root, "Originals", "iPhone"),
                FinishedAtUtc: DateTimeOffset.UtcNow.AddMinutes(-25), TotalFound: worst ? 100_000 : 1, ImportedCount: worst ? 100_000 : 1));

            return new WorstLibrary(kind, paths, workRoot, importFolder);
        }

        private static string Quote(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
    }
}

/// <summary>
/// Finds text that does not fit (T155): cut without "…", cut with "…" but nothing shows the whole of it on hover, cut by
/// the card or panel around it, or past the window's edge. Scrolled-away text is not counted.
/// </summary>
internal static class LayoutBreaks
{
    public static IReadOnlyList<string> Find(Window window)
    {
        var root = (FrameworkElement)window.Content;
        root.UpdateLayout();
        var found = new List<string>();
        Walk(root, root, found);
        return found.Distinct(StringComparer.Ordinal).ToList();
    }

    private static void Walk(DependencyObject node, FrameworkElement root, List<string> found)
    {
        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var index = 0; index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(node, index);
            if (child is UIElement { IsVisible: false } || child is FrameworkElement { Opacity: 0 })
            {
                continue;
            }

            if (child is TextBlock text)
            {
                Check(text, root, found);
            }

            // T161: the import pages' top part (iPhone Import's red bar, help and iPhone line) fits: a scroll there cuts its
            // last line in half.
            if (child is ScrollViewer { Name: "ShowcaseScroller", ScrollableHeight: > 0.5 } showcase)
            {
                found.Add($"the top part scrolls ({showcase.ExtentHeight:0} of {showcase.ViewportHeight:0} px): a line cut in half");
            }

            Walk(child, root, found);
        }
    }

    private static void Check(TextBlock text, FrameworkElement root, List<string> found)
    {
        var words = text.Text;
        if (string.IsNullOrWhiteSpace(words) || text.ActualWidth < 1 || text.ActualHeight < 1)
        {
            return;
        }

        var label = $"«{Short(words)}» ({Where(text)})";
        // The same text, measured as the page measures it, with all the room it wants: on one line, or wrapped to the
        // width it has.
        var probe = new TextBlock
        {
            Text = words,
            FontFamily = text.FontFamily,
            FontSize = text.FontSize,
            FontWeight = text.FontWeight,
            FontStyle = text.FontStyle,
            FontStretch = text.FontStretch,
            Padding = text.Padding,
            TextWrapping = text.TextWrapping,
            LineHeight = text.LineHeight,
            LineStackingStrategy = text.LineStackingStrategy,
            FlowDirection = text.FlowDirection
        };
        TextOptions.SetTextFormattingMode(probe, TextOptions.GetTextFormattingMode(text));
        var cut = false;
        if (text.TextWrapping == TextWrapping.NoWrap)
        {
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            cut = probe.DesiredSize.Width > text.ActualWidth + 2;
        }
        else
        {
            probe.Measure(new Size(text.ActualWidth + 1, double.PositiveInfinity));
            cut = probe.DesiredSize.Height > text.ActualHeight + 2;
        }

        // A name wrapped letter by letter ("IMG_09 / 9369.JP / G"): a word wider than the text's own width.
        if (!cut && text.TextWrapping != TextWrapping.NoWrap && text.Inlines.Count <= 1)
        {
            var longest = words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).MaxBy(word => word.Length) ?? "";
            probe.Text = longest;
            probe.TextWrapping = TextWrapping.NoWrap;
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            // Chinese, Japanese and Korean go to the next line between any two characters: that is how they wrap.
            if (probe.DesiredSize.Width > text.ActualWidth + 2 && !longest.Any(letter => letter is >= '⺀' and <= '鿿' or >= '가' and <= '힯'))
            {
                found.Add($"a word broken letter by letter: {label}");
            }
        }

        // Several runs in their own weights and sizes ("All 1 000") are measured by the card around them only.
        if (cut && text.Inlines.Count <= 1)
        {
            if (text.TextTrimming == TextTrimming.None)
            {
                found.Add($"cut, no «…»: {label}");
                return;
            }

            if (!HasHover(text))
            {
                found.Add($"«…» with no hover text: {label}");
            }
        }

        // Cut by what is around it: a card, a row, a button, the window.
        var bounds = new Rect(0, 0, text.ActualWidth, text.ActualHeight);
        DependencyObject? child = text;
        for (var parent = VisualTreeHelper.GetParent(text); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is ScrollContentPresenter or VirtualizingPanel || parent is Popup)
            {
                return;
            }

            if (parent is not FrameworkElement around || around.ActualWidth < 1)
            {
                child = parent;
                continue;
            }

            var inside = text.TransformToAncestor(around).TransformBounds(bounds);
            var clip = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(around)?.Bounds
                       ?? (around.ClipToBounds ? new Rect(0, 0, around.ActualWidth, around.ActualHeight) : (Rect?)null);
            if (clip is { } visible && !visible.IsEmpty && (inside.Right > visible.Right + 1.5 || inside.Bottom > visible.Bottom + 1.5 || inside.Left < visible.Left - 1.5))
            {
                found.Add($"cut by {Describe(around)}: {label}");
                return;
            }

            if (ReferenceEquals(around, root) && (inside.Right > root.ActualWidth + 1.5 || inside.Bottom > root.ActualHeight + 1.5))
            {
                found.Add($"past the window: {label}");
                return;
            }

            child = parent;
        }
    }

    private static bool HasHover(FrameworkElement element)
    {
        DependencyObject? node = element;
        for (var level = 0; level < 6 && node is not null; level++, node = VisualTreeHelper.GetParent(node))
        {
            if (node is ScrollContentPresenter)
            {
                return false;
            }

            if (node is FrameworkElement { ToolTip: not null })
            {
                return true;
            }
        }

        return false;
    }

    private static string Where(FrameworkElement element)
    {
        var names = new List<string>();
        for (DependencyObject? node = element; node is not null && names.Count < 2; node = VisualTreeHelper.GetParent(node))
        {
            if (node is FrameworkElement { Name.Length: > 0 } named)
            {
                names.Add(named.Name);
            }
        }

        return names.Count == 0 ? element.GetType().Name : string.Join(" < ", names);
    }

    private static string Describe(FrameworkElement element)
        => element.Name.Length > 0 ? element.Name : element.GetType().Name;

    private static string Short(string text)
    {
        var line = text.ReplaceLineEndings(" ");
        return line.Length <= 48 ? line : line[..45] + "…";
    }
}
