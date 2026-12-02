using System.Text.RegularExpressions;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T26: Settings is one honest page of six sections. Every setting is saved the moment it changes and is the same after
/// a restart; nothing that does not work is shown (themes, the diagnostics switch, Save and Refresh buttons, Privacy
/// Center); the first run has no theme or diagnostics step; Explorer buttons only open folders; removing a library
/// folder asks first and leaves its files alone; an old settings file still reads.
/// </summary>
public sealed class SettingsPageTests
{
    // D45: Backups is a page of its own in the menu; T186: Settings has it as a short section of its own, leading there.
    // T206: People (on, battery, erasing what it found), after Privacy.
    private static readonly string[] Sections = ["General", "Library", "Import", "Privacy", "People", "Advanced", "Backups"];

    [Fact]
    public void The_page_has_seven_sections_and_nothing_that_does_not_work()
    {
        var main = ReadDesktop("MainWindow.xaml");
        var page = SettingsPageXaml(main);

        // Seven sections, in order, and one panel for each.
        var listed = Regex.Matches(page, @"Command=""\{Binding SettingsSectionCommand\}"" CommandParameter=""(\w+)""\s+IsChecked=")
            .Select(match => match.Groups[1].Value)
            .ToList();
        Assert.Equal(Sections, listed);
        foreach (var section in Sections)
        {
            Assert.Contains($"x:Name=\"Settings{section}\" Visibility=\"{{Binding IsSettings{section}Section,", page, StringComparison.Ordinal);
        }

        // The page header like every other page: "Settings", with its icon.
        Assert.Matches(@"<desktop:PageHeader Grid.Row=""0""\s+Icon=""Settings""\s+Title=""Settings""", page);

        // Gone: stubs, switches without an effect, Save and Refresh, and the mock's settings with no code behind them.
        foreach (var removed in new[]
                 {
                     "Graphite", "Midnight", "saved only", "Save Theme", "ThemeOptions",
                     "Enable local diagnostics", "SettingsDiagnosticsEnabled", "Not implemented", "Future scope", "Telemetry",
                     "Performance", "Open Job Queue", "Check Library Health", "CheckLibraryHealthCommand",
                     "Refresh", "Content=\"Save", "SaveImportSettingsCommand", "SaveViewingPreferencesCommand", "SavePrivacySettingsCommand",
                     "Your current defaults", "Back Up Library", "Preferences",
                     // "Language" was a stub here; since T86 it is a real setting (LocalizationTests). So is "Check for updates"
                     // since T119 (D42), below.
                     "Start with Windows", "Welcome screen", "Date format", "Default view"
                 })
        {
            Assert.DoesNotContain(removed, page, StringComparison.OrdinalIgnoreCase);
        }

        // T119: the update check is a real setting, saved at once, with "Check now".
        Assert.Contains("IsChecked=\"{Binding SettingsCheckForUpdates}\"", page, StringComparison.Ordinal);
        Assert.Contains("Command=\"{Binding CheckForUpdatesNowCommand}\"", page, StringComparison.Ordinal);

        // Back up catalog in the side column opens the Backups section; it does not run a backup.
        Assert.Contains("Command=\"{Binding SettingsSectionCommand}\" CommandParameter=\"Backups\" Tag=\"Backup\" Content=\"Backups\"", page, StringComparison.Ordinal);
        // T114: the Backups section is a view of its own (photo backups, and the catalog copies as before).
        Assert.DoesNotContain("BackupDatabaseCommand", page, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(ReadDesktop("Views", "BackupsView.xaml"), @"Command=""\{Binding BackupDatabaseCommand\}"""));

        // Only theme resources: no colour written into the page.
        Assert.DoesNotMatch("#[0-9A-Fa-f]{6,8}", page);
    }

    [Fact]
    public void The_menu_and_the_gear_say_Settings_and_there_is_no_Privacy_Center()
    {
        var main = ReadDesktop("MainWindow.xaml");
        Assert.DoesNotContain("Privacy Center", main, StringComparison.Ordinal);
        Assert.DoesNotContain("SettingsPrivacyNavigation", main, StringComparison.Ordinal);
        Assert.DoesNotContain("SettingsPreferencesNavigation", main, StringComparison.Ordinal);
        Assert.DoesNotContain(">Preferences<", main, StringComparison.Ordinal);
        Assert.DoesNotContain("Text=\"Preferences\"", main, StringComparison.Ordinal);
        Assert.Contains("ConverterParameter=Settings, Mode=OneWay}\">", main, StringComparison.Ordinal);
        Assert.Contains("<TextBlock Text=\"Settings\" />", main, StringComparison.Ordinal);
        // The gear in the title bar opens the same page.
        Assert.Matches(@"CommandParameter=""\{x:Static desktop:LibraryShellViewModel.SettingsPage\}""\s+Style=""\{StaticResource PearlTopbarIconButtonStyle\}""\s+ToolTip=""Settings""", main);

        var viewModel = new LibraryShellViewModel();
        viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
        Assert.True(viewModel.IsSettingsPage);
        Assert.Equal(LibraryShellViewModel.SettingsPage, viewModel.ActiveNavigation);
        Assert.True(viewModel.IsSettingsGeneralSection);
        foreach (var section in Sections)
        {
            viewModel.SettingsSectionCommand.Execute(section);
            Assert.Equal(section, viewModel.SettingsSectionTitle);
            Assert.False(string.IsNullOrWhiteSpace(viewModel.SettingsSectionSubtitle));
        }

        // The old section names lead nowhere (the last section chosen stays).
        viewModel.SettingsSectionCommand.Execute("Performance");
        Assert.Equal(Sections[^1], viewModel.SettingsSectionTitle);
    }

    [Fact]
    public async Task Each_setting_is_saved_when_it_changes_and_is_the_same_after_a_restart()
    {
        using var temp = new TempFolder();
        var settingsFile = Path.Combine(temp.Path, "settings.json");
        var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settingsFile));
        await viewModel.StartAsync(null);

        viewModel.SelectedThumbnailCornerStyle = ThumbnailCornerStyle.Square;
        await viewModel.SettingsSave;
        Assert.Equal(ThumbnailCornerStyle.Square, (await new AppSettingsService(settingsFile).LoadAsync()).ThumbnailCornerStyle);
        Assert.True(viewModel.IsTileCornersSaved);
        Assert.True(viewModel.IsSquareTileCorners);

        viewModel.SettingsDefaultSkipExactDuplicates = false;
        await viewModel.SettingsSave;
        var stored = await new AppSettingsService(settingsFile).LoadAsync();
        Assert.False(stored.DefaultSkipExactDuplicates);
        // The other values stay as they were.
        Assert.Equal(ThumbnailCornerStyle.Square, stored.ThumbnailCornerStyle);
        Assert.True(viewModel.IsSkipDuplicatesSaved);
        Assert.False(viewModel.IsTileCornersSaved);

        // A restart: the same values.
        var restarted = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settingsFile));
        await restarted.StartAsync(null);
        Assert.Equal(ThumbnailCornerStyle.Square, restarted.SelectedThumbnailCornerStyle);
        Assert.False(restarted.SettingsDefaultSkipExactDuplicates);
        Assert.False(restarted.SkipExactDuplicatesForImport);
        // Loading the stored values saved nothing ("Saved" shows only for a change).
        Assert.False(restarted.IsTileCornersSaved || restarted.IsSkipDuplicatesSaved);

        // The tile corners command (the Rounded / Square choice) does the same.
        restarted.SetTileCornersCommand.Execute("Rounded");
        await restarted.SettingsSave;
        Assert.Equal(ThumbnailCornerStyle.Rounded, (await new AppSettingsService(settingsFile).LoadAsync()).ThumbnailCornerStyle);
    }

    [Fact]
    public async Task A_setting_that_cannot_be_saved_goes_back_to_the_stored_value_and_says_so()
    {
        var settings = new FailingSettingsService();
        var viewModel = new LibraryShellViewModel(appSettingsService: settings);
        await viewModel.StartAsync(null);
        Assert.Equal(ThumbnailCornerStyle.Rounded, viewModel.SelectedThumbnailCornerStyle);

        settings.FailSaves = true;
        viewModel.SelectedThumbnailCornerStyle = ThumbnailCornerStyle.Square;
        await viewModel.SettingsSave;

        Assert.Equal(ThumbnailCornerStyle.Rounded, viewModel.SelectedThumbnailCornerStyle);
        Assert.False(viewModel.IsTileCornersSaved);
        Assert.Contains("not saved", viewModel.SettingsNotice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_page_reads_again_on_every_opening_and_Use_for_imports_is_saved()
    {
        using var temp = new TempFolder();
        var library = Path.Combine(temp.Path, "Library");
        var folder = Directory.CreateDirectory(Path.Combine(temp.Path, "Holidays")).FullName;
        File.WriteAllBytes(Path.Combine(folder, "keep.jpg"), [1, 2, 3]);
        var coordinator = new DesktopLibraryCoordinator();
        var viewModel = new LibraryShellViewModel(
            coordinator: coordinator,
            appSettingsService: new AppSettingsService(Path.Combine(temp.Path, "settings.json")),
            folderActionService: new RecordingFolderActions());
        await viewModel.OpenLibraryAsync(library);
        var paths = LibraryPaths.FromRoot(library);

        // A folder added behind the page's back appears when Settings opens (no Refresh button).
        await coordinator.AddOrReactivateLibraryFolderAsync(paths, folder, LibraryFolderKind.UserMedia, makeDefaultImportDestination: false);
        viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
        await viewModel.SettingsPageLoad;
        var row = Assert.Single(viewModel.LibraryFolders, candidate => candidate.AbsoluteRootPath == folder);
        Assert.True(row.CanUseForImports);
        Assert.Equal(Path.GetFullPath(library), Path.GetFullPath(viewModel.SettingsRootPath));
        Assert.NotEqual("—", viewModel.StorageCatalogText);
        Assert.NotEqual("—", viewModel.StorageMediaText);
        Assert.Contains(viewModel.SettingsDataLocations, location => location.Label == "Catalog" && location.Path == paths.Database);
        Assert.Contains(viewModel.SettingsDataLocations, location => location.Label == "Cache" && location.Path == paths.Cache);

        viewModel.UseFolderForImportsCommand.Execute(row);
        await viewModel.SettingsSave;
        Assert.Equal(folder, viewModel.ImportFolderPath);
        Assert.True(viewModel.IsImportFolderSaved);
        var stored = (await coordinator.GetLibraryFoldersAsync(paths, includeInactive: false)).Single(candidate => candidate.RootPath == folder);
        Assert.True(stored.IsDefaultImportDestination);

        // Opening the library again (a restart): the same folder.
        var restarted = new LibraryShellViewModel(appSettingsService: new AppSettingsService(Path.Combine(temp.Path, "settings.json")));
        await restarted.OpenLibraryAsync(library);
        restarted.NavigateToPage(LibraryShellViewModel.SettingsPage);
        await restarted.SettingsPageLoad;
        Assert.Equal(folder, restarted.ImportFolderPath);
        Assert.Equal("Used for imports", restarted.LibraryFolders.Single(candidate => candidate.AbsoluteRootPath == folder).DefaultLabel);
    }

    [Fact]
    public async Task Show_in_Explorer_and_Open_in_Explorer_only_open_folders()
    {
        using var temp = new TempFolder();
        var library = Path.Combine(temp.Path, "Library");
        var actions = new RecordingFolderActions();
        var viewModel = new LibraryShellViewModel(
            appSettingsService: new AppSettingsService(Path.Combine(temp.Path, "settings.json")),
            folderActionService: actions);
        await viewModel.OpenLibraryAsync(library);
        viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
        await viewModel.SettingsPageLoad;
        var paths = LibraryPaths.FromRoot(library);
        var before = Snapshot(library);

        viewModel.ShowLibraryInExplorerCommand.Execute(null);
        viewModel.OpenBackupsFolderCommand.Execute(null);
        foreach (var location in viewModel.SettingsDataLocations)
        {
            viewModel.OpenDataLocationCommand.Execute(location.Path);
            viewModel.CopyDataLocationCommand.Execute(location.Path);
        }

        viewModel.OpenFolderInExplorerCommand.Execute(viewModel.LibraryFolders.First());
        viewModel.OpenUserGuideCommand.Execute(null);

        Assert.Equal(Path.GetFullPath(paths.Root), Path.GetFullPath(actions.OpenedFolders[0]));
        Assert.Equal(paths.DatabaseBackups, actions.OpenedFolders[1]);
        Assert.Equal(viewModel.SettingsDataLocations.Select(location => location.Path), actions.OpenedFolders.Skip(2).Take(viewModel.SettingsDataLocations.Count));
        Assert.Equal(viewModel.SettingsDataLocations.Select(location => location.Path), actions.CopiedText);
        // Pearl Originals is stored relative to the library: Explorer gets the folder itself.
        Assert.True(Path.IsPathRooted(actions.OpenedFolders[^1]));
        Assert.True(Directory.Exists(actions.OpenedFolders[^1]));
        Assert.Equal([LibraryShellViewModel.UserGuidePath], actions.OpenedDocuments);
        // Nothing was created, moved or deleted.
        Assert.Equal(before, Snapshot(library));
    }

    [Fact]
    public async Task Removing_a_library_folder_asks_first_and_leaves_its_files_on_disk()
    {
        using var temp = new TempFolder();
        var library = Path.Combine(temp.Path, "Library");
        var folder = Directory.CreateDirectory(Path.Combine(temp.Path, "Scans")).FullName;
        var photo = Path.Combine(folder, "scan.jpg");
        TestImageFactory.CreateJpeg(photo);
        var confirmations = new AnsweringConfirmations { Answer = false };
        var coordinator = new DesktopLibraryCoordinator();
        var viewModel = new LibraryShellViewModel(
            coordinator: coordinator,
            confirmationService: confirmations,
            appSettingsService: new AppSettingsService(Path.Combine(temp.Path, "settings.json")),
            folderActionService: new RecordingFolderActions());
        await viewModel.OpenLibraryAsync(library);
        var paths = LibraryPaths.FromRoot(library);
        await coordinator.AddOrReactivateLibraryFolderAsync(paths, folder, LibraryFolderKind.UserMedia, makeDefaultImportDestination: false);
        viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
        await viewModel.SettingsPageLoad;
        var row = viewModel.LibraryFolders.Single(candidate => candidate.AbsoluteRootPath == folder);

        // Asked, and No: nothing changes.
        viewModel.RemoveFolderCommand.Execute(row);
        await viewModel.SettingsWork;
        Assert.Equal(1, confirmations.Count);
        // T126: how many items go, and that the files stay.
        // (the folder was added but not read yet: none of its items is in the library).
        Assert.Contains("0 items of this folder will leave the library.", confirmations.LastMessage, StringComparison.Ordinal);
        Assert.Contains("The files on disk stay.", confirmations.LastMessage, StringComparison.Ordinal);
        Assert.Contains(LibraryShellViewModel.ShortenPathMiddle(folder, 60), confirmations.LastMessage, StringComparison.Ordinal);
        Assert.Equal(("Remove folder", ConfirmationKind.Destructive), confirmations.Verbs[^1]);
        Assert.Contains((await coordinator.GetLibraryFoldersAsync(paths, includeInactive: false)), candidate => candidate.RootPath == folder);

        // Yes: out of the library, the files where they were.
        confirmations.Answer = true;
        viewModel.RemoveFolderCommand.Execute(viewModel.LibraryFolders.Single(candidate => candidate.AbsoluteRootPath == folder));
        await viewModel.SettingsWork;
        Assert.DoesNotContain((await coordinator.GetLibraryFoldersAsync(paths, includeInactive: false)), candidate => candidate.RootPath == folder);
        Assert.True(File.Exists(photo));
        Assert.True(Directory.Exists(folder));

        // Pearl Originals cannot be removed.
        Assert.False(viewModel.LibraryFolders.Single(candidate => candidate.IsPearlOriginals).CanRemove);
    }

    [Fact]
    public async Task The_first_run_has_no_theme_and_no_diagnostics_step()
    {
        var main = ReadDesktop("MainWindow.xaml");
        var onboarding = main[main.IndexOf("IsOnboardingVisible, Converter", StringComparison.Ordinal)..main.IndexOf("IsRecoveryVisible, Converter", StringComparison.Ordinal)];
        foreach (var removed in new[] { "Theme", "Diagnostics opt-in", "OnboardingDiagnosticsEnabled", "Not implemented", "Post-MVP", "Graphite", "Midnight" })
        {
            Assert.DoesNotContain(removed, onboarding, StringComparison.OrdinalIgnoreCase);
        }

        using var temp = new TempFolder();
        var settingsFile = Path.Combine(temp.Path, "settings.json");
        var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settingsFile));
        await viewModel.StartAsync(null);
        Assert.True(viewModel.IsOnboardingVisible);

        var steps = new List<string> { viewModel.OnboardingStepLabel };
        await viewModel.ContinueOnboardingAsync();
        viewModel.OnboardingLibraryPath = Path.Combine(temp.Path, "Library");
        steps.Add(viewModel.OnboardingStepLabel);
        // D41 (T138): two steps; Start ends the first run.
        Assert.Equal(["Welcome", "Choose library"], steps);
        await viewModel.ContinueOnboardingAsync();
        Assert.False(viewModel.IsOnboardingVisible);
        var stored = await new AppSettingsService(settingsFile).LoadAsync();
        Assert.True(stored.OnboardingCompleted);
        Assert.False(stored.DiagnosticsEnabled);
        Assert.Equal(AppTheme.Light, stored.Theme);
    }

    [Fact]
    public async Task An_old_settings_file_with_a_theme_and_the_diagnostics_switch_still_reads()
    {
        using var temp = new TempFolder();
        var settingsFile = Path.Combine(temp.Path, "settings.json");
        File.WriteAllText(settingsFile, """
            {
              "schema_version": 1,
              "onboarding_completed": true,
              "last_library_path": null,
              "theme": "MidnightPearl",
              "diagnostics_enabled": true,
              "local_first_mode": true,
              "default_skip_exact_duplicates": false,
              "thumbnail_corner_style": "Square"
            }
            """);

        var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settingsFile));
        await viewModel.StartAsync(null);
        Assert.Equal(ThumbnailCornerStyle.Square, viewModel.SelectedThumbnailCornerStyle);
        Assert.False(viewModel.SettingsDefaultSkipExactDuplicates);

        // A change keeps the old values it does not touch (they are read, not shown, and not broken).
        viewModel.SettingsDefaultSkipExactDuplicates = true;
        await viewModel.SettingsSave;
        var stored = await new AppSettingsService(settingsFile).LoadAsync();
        Assert.True(stored.DefaultSkipExactDuplicates);
        // Before T14 "MidnightPearl" was saved only, never drawn: it reads, and stays, Light.
        Assert.Equal(AppTheme.Light, stored.Theme);
        Assert.True(stored.DiagnosticsEnabled);
        Assert.True(stored.OnboardingCompleted);
    }

    [Fact]
    public void The_User_Guide_ships_with_the_app()
    {
        Assert.True(File.Exists(LibraryShellViewModel.UserGuidePath), LibraryShellViewModel.UserGuidePath);
        Assert.Contains("Settings", SourceText.Read(LibraryShellViewModel.UserGuidePath), StringComparison.Ordinal);
    }

    private static string SettingsPageXaml(string main)
    {
        var start = main.IndexOf("<Grid Visibility=\"{Binding IsSettingsPage, Converter={StaticResource BoolToVisibility}}\">", StringComparison.Ordinal);
        var end = main.IndexOf("<Grid Visibility=\"{Binding IsLibraryHealthPage, Converter={StaticResource BoolToVisibility}}\">", StringComparison.Ordinal);
        Assert.True(start > 0 && end > start);
        return main[start..end];
    }

    /// <summary>The library's folders and files, without what Pearl writes by itself meanwhile (the log, the cache, SQLite's own files).</summary>
    private static List<string> Snapshot(string root)
        => Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .Select(entry => Path.GetRelativePath(root, entry))
            .Where(entry => !entry.StartsWith("Logs", StringComparison.OrdinalIgnoreCase)
                            && !entry.StartsWith("Cache", StringComparison.OrdinalIgnoreCase)
                            && !entry.EndsWith("-wal", StringComparison.OrdinalIgnoreCase)
                            && !entry.EndsWith("-shm", StringComparison.OrdinalIgnoreCase)
                            && !entry.EndsWith("-journal", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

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
            // The libraries the tests opened inside it keep their session locks until closed.
            foreach (var library in Directory.Exists(Path) ? Directory.GetDirectories(Path) : [])
            {
                LibrarySessionRegistry.Close(System.IO.Path.GetFullPath(library));
            }

            TestLibraryFactory.DeleteTempLibrary(Path);
        }
    }

    private sealed class RecordingFolderActions : IFolderActionService
    {
        public List<string> OpenedFolders { get; } = [];

        public List<string> OpenedDocuments { get; } = [];

        public List<string> CopiedText { get; } = [];

        public void OpenFolder(string absoluteFolderPath) => OpenedFolders.Add(absoluteFolderPath);

        public void OpenDocument(string absoluteFilePath) => OpenedDocuments.Add(absoluteFilePath);

        public void CopyText(string text) => CopiedText.Add(text);
    }

    private sealed class AnsweringConfirmations : IUserConfirmationService
    {
        public bool Answer { get; set; }

        public int Count { get; private set; }

        public string LastMessage { get; private set; } = "";

        public List<(string Text, ConfirmationKind Kind)> Verbs { get; } = [];

        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null)
        {
            message = TestConfirmation.Text(message, lines);
            Verbs.Add((confirmText, kind));
            Count++;
            LastMessage = message;
            return Answer;
        }
    }

    private sealed class FailingSettingsService : IAppSettingsService
    {
        private AppSettings stored = AppSettings.CreateDefault() with { OnboardingCompleted = true };

        public bool FailSaves { get; set; }

        public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(stored);

        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
        {
            if (FailSaves)
            {
                throw new IOException("The settings file is read-only.");
            }

            stored = settings;
            return Task.CompletedTask;
        }

        public Task ResetOnboardingAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SetLastLibraryPathAsync(string libraryPath, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
