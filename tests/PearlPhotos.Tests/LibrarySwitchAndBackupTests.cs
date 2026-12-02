using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T47: open another library or create a new one from Settings, closing the open one cleanly and leaving it as it was.
/// T28: the weekly automatic catalog backup when Pearl closes, its own retention, its setting and its failures.
/// </summary>
[Trait("Category", "Slow")]
public sealed class LibrarySwitchAndBackupTests : IAsyncLifetime
{
    private readonly string work = TestLibraryFactory.CreateTempLibraryPath();
    private readonly List<LibraryShellViewModel> viewModels = [];

    private string SettingsPath => Path.Combine(work, "settings.json");

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(work);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        foreach (var viewModel in viewModels)
        {
            await viewModel.ShutdownAsync();
        }

        TestLibraryFactory.DeleteTempLibrary(work);
    }

    // Where a library may go ------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_chosen_folder_is_a_library_an_empty_or_new_folder_or_refused()
    {
        var library = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var empty = Directory.CreateDirectory(Path.Combine(work, "Empty")).FullName;
            var withFiles = Directory.CreateDirectory(Path.Combine(work, "Photos")).FullName;
            File.WriteAllText(Path.Combine(withFiles, "a.jpg"), "a");
            var file = Path.Combine(withFiles, "a.jpg");

            Assert.Equal(LibraryLocationKind.ExistingLibrary, LibraryLocationPolicy.Check(library.Root).Kind);
            Assert.True(LibraryLocationPolicy.Check(empty).CanCreate);
            Assert.Equal(LibraryLocationKind.NewFolder, LibraryLocationPolicy.Check(Path.Combine(work, "Not yet")).Kind);

            var notEmpty = LibraryLocationPolicy.Check(withFiles);
            Assert.Equal(LibraryLocationKind.NotEmpty, notEmpty.Kind);
            Assert.Equal("This folder has other files. Choose an empty folder or an existing Pearl library.", notEmpty.Problem);

            var insideLibrary = LibraryLocationPolicy.Check(Path.Combine(library.Root, "Nested"));
            Assert.Equal(LibraryLocationKind.InsideLibrary, insideLibrary.Kind);
            Assert.Equal(LibraryLocationKind.InsideLibrary, LibraryLocationPolicy.Check(Path.Combine(library.Root, "Cache", "x")).Kind);

            var insideFolder = LibraryLocationPolicy.Check(Path.Combine(withFiles, "New library"), [withFiles]);
            Assert.Equal(LibraryLocationKind.InsideLibraryFolder, insideFolder.Kind);
            Assert.Equal(LibraryLocationKind.InsideLibraryFolder, LibraryLocationPolicy.Check(withFiles, [withFiles]).Kind);
            Assert.Contains("photo folders", insideFolder.Problem, StringComparison.Ordinal);

            Assert.Equal(LibraryLocationKind.Invalid, LibraryLocationPolicy.Check(file).Kind);
            Assert.Throws<InvalidOperationException>(() => LibraryLocationPolicy.EnsureCanCreateOrOpen(withFiles));
            Assert.Throws<InvalidOperationException>(() => LibraryLocationPolicy.EnsureCanCreateOrOpen(Path.Combine(library.Root, "Nested")));
            Assert.Throws<IOException>(() => LibraryLocationPolicy.EnsureCanCreateOrOpen(file));
            LibraryLocationPolicy.EnsureCanCreateOrOpen(empty);
            Assert.False(Directory.Exists(Path.Combine(library.Root, "Nested")), "checking never creates anything");
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(library.Root);
        }
    }

    // Switching -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Opening_another_library_closes_the_open_one_cleanly_and_leaves_it_as_it_was()
    {
        var first = Path.Combine(work, "First");
        var second = Path.Combine(work, "Second");
        var confirm = new Confirmations(true);
        var viewModel = Track(new LibraryShellViewModel(confirmationService: confirm, appSettingsService: new AppSettingsService(SettingsPath)));
        await viewModel.OpenLibraryAsync(second);
        await viewModel.ShutdownAsync();
        await viewModel.OpenLibraryAsync(first);
        var firstPaths = LibraryPaths.FromRoot(first);
        await ExecuteAsync(firstPaths, "INSERT INTO albums (id, name, created_at_utc, updated_at_utc) VALUES ('kept', 'Kept', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');");
        var oldMonitor = viewModel.LibraryHealthMonitor!;
        Assert.True(LibrarySessionService.IsOpenElsewhere(firstPaths));
        var filesBefore = UserVisibleFiles(first);

        await viewModel.SwitchToLibraryAsync(second, create: false);

        Assert.Equal("Open the library “Second”?", confirm.LastTitle);
        Assert.Equal(("Switch library", ConfirmationKind.Normal), confirm.Verbs[^1]);
        Assert.Contains(LibraryShellViewModel.SwitchLibraryReassurance, confirm.LastMessage, StringComparison.Ordinal);
        Assert.Equal(Path.GetFullPath(second), Path.GetFullPath(viewModel.CurrentLibraryPath!));
        Assert.Equal(Path.GetFullPath(second), Path.GetFullPath((await new AppSettingsService(SettingsPath).LoadAsync()).LastLibraryPath!));

        // The first library: its session (the lock) ended, its background work and health check stopped, nothing changed.
        Assert.False(LibrarySessionService.IsOpenElsewhere(firstPaths));
        Assert.True(LibrarySessionService.IsOpenElsewhere(LibraryPaths.FromRoot(second)));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => oldMonitor.CheckAsync(HealthCheckDepth.Quick));
        Assert.NotSame(oldMonitor, viewModel.LibraryHealthMonitor);
        Assert.Equal(filesBefore, UserVisibleFiles(first));
        Assert.Equal(1, await ScalarAsync(firstPaths, "SELECT COUNT(*) FROM albums WHERE id = 'kept';"));
        Assert.True(LibraryLocationPolicy.IsPearlLibrary(firstPaths));

        // And back again.
        await viewModel.SwitchToLibraryAsync(first, create: false);
        Assert.Equal(Path.GetFullPath(first), Path.GetFullPath(viewModel.CurrentLibraryPath!));
        Assert.False(LibrarySessionService.IsOpenElsewhere(LibraryPaths.FromRoot(second)));
    }

    [Fact]
    public async Task Creating_a_new_library_opens_its_empty_state_with_add_folder()
    {
        var first = Path.Combine(work, "First");
        var fresh = Directory.CreateDirectory(Path.Combine(work, "Fresh")).FullName;
        var confirm = new Confirmations(true);
        var viewModel = Track(new LibraryShellViewModel(confirmationService: confirm, appSettingsService: new AppSettingsService(SettingsPath)));
        await viewModel.OpenLibraryAsync(first);

        await viewModel.SwitchToLibraryAsync(fresh, create: true);

        Assert.Equal("Create the library “Fresh”?", confirm.LastTitle);
        Assert.Equal(("Create library", ConfirmationKind.Normal), confirm.Verbs[^1]);
        Assert.Contains("new, empty library", confirm.LastMessage, StringComparison.Ordinal);
        Assert.True(LibraryLocationPolicy.IsPearlLibrary(LibraryPaths.FromRoot(fresh)));
        Assert.Equal(Path.GetFullPath(fresh), Path.GetFullPath(viewModel.CurrentLibraryPath!));
        Assert.Equal(0, viewModel.AssetCount);
        Assert.True(viewModel.IsCatalogEmptyStateVisible);
        Assert.True(viewModel.IsNewLibraryEmptyState);
        Assert.Equal("Add folder…", viewModel.CatalogEmptyActionText);
        Assert.Same(viewModel.AddLibraryFolderCommand, viewModel.CatalogEmptyActionCommand);
        Assert.False(LibrarySessionService.IsOpenElsewhere(LibraryPaths.FromRoot(first)));

        // A library that is not new keeps the usual empty state.
        await viewModel.SwitchToLibraryAsync(first, create: false);
        Assert.False(viewModel.IsNewLibraryEmptyState);
    }

    [Fact]
    public async Task A_refused_or_cancelled_choice_changes_nothing()
    {
        var first = Path.Combine(work, "First");
        var photos = Directory.CreateDirectory(Path.Combine(work, "Photos")).FullName;
        File.WriteAllText(Path.Combine(photos, "a.jpg"), "a");
        var empty = Directory.CreateDirectory(Path.Combine(work, "Empty")).FullName;
        var confirm = new Confirmations(true);
        var viewModel = Track(new LibraryShellViewModel(confirmationService: confirm, appSettingsService: new AppSettingsService(SettingsPath)));
        await viewModel.OpenLibraryAsync(first);
        await new LibraryFolderService().AddOrReactivateAsync(LibraryPaths.FromRoot(first), photos);

        async Task Refused(string path, bool create, string expected)
        {
            await viewModel.SwitchToLibraryAsync(path, create);
            Assert.Contains(expected, viewModel.SettingsNotice, StringComparison.Ordinal);
            Assert.Equal(Path.GetFullPath(first), Path.GetFullPath(viewModel.CurrentLibraryPath!));
            Assert.True(LibrarySessionService.IsOpenElsewhere(LibraryPaths.FromRoot(first)));
        }

        var other = Directory.CreateDirectory(Path.Combine(work, "Other files")).FullName;
        File.WriteAllText(Path.Combine(other, "notes.txt"), "keep");
        await Refused(other, create: true, LibraryLocationPolicy.NotEmptyMessage);
        await Refused(Path.Combine(first, "Nested"), create: true, LibraryLocationPolicy.InsideLibraryMessage);
        await Refused(Path.Combine(photos, "Library"), create: true, "inside one of the library's photo folders");
        await Refused(empty, create: false, "This folder is not a Pearl library.");
        await Refused(first, create: false, "This library is already open.");
        Assert.Equal(0, confirm.Count);
        Assert.False(Directory.Exists(Path.Combine(first, "Nested")));
        Assert.False(Directory.Exists(Path.Combine(photos, "Library")));
        Assert.Single(Directory.EnumerateFileSystemEntries(other));

        confirm.Result = false;
        await Refused(empty, create: true, "Nothing was changed.");
        Assert.Empty(Directory.EnumerateFileSystemEntries(empty));
    }

    [Fact]
    public async Task When_the_chosen_library_cannot_be_opened_the_previous_one_opens_again()
    {
        var first = Path.Combine(work, "First");
        var busy = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var viewModel = Track(new LibraryShellViewModel(confirmationService: new Confirmations(true), appSettingsService: new AppSettingsService(SettingsPath)));
            await viewModel.OpenLibraryAsync(first);

            // Another Pearl window holds the chosen library.
            using (new FileStream(Path.Combine(busy.Database, LibrarySessionService.LockFileName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                await viewModel.SwitchToLibraryAsync(busy.Root, create: false);
            }

            Assert.Contains("The previous library is open again.", viewModel.SettingsNotice, StringComparison.Ordinal);
            Assert.Equal(Path.GetFullPath(first), Path.GetFullPath(viewModel.CurrentLibraryPath!));
            Assert.True(viewModel.HasLibrary);
            Assert.True(LibrarySessionService.IsOpenElsewhere(LibraryPaths.FromRoot(first)));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(busy.Root);
        }
    }

    // Automatic backup ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_automatic_backup_is_made_when_there_is_none_or_it_is_a_week_old_and_not_when_fresh_or_off()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var clock = new FakeClock(DateTimeOffset.UtcNow);
            var automatic = new AutomaticCatalogBackup(clock: clock);

            Assert.Equal(AutomaticBackupResult.Disabled, (await automatic.RunIfDueAsync(paths, enabled: false)).Result);
            Assert.Empty(new CatalogBackupService().List(paths));

            var first = await automatic.RunIfDueAsync(paths, enabled: true);
            Assert.Equal(AutomaticBackupResult.Created, first.Result);
            var backup = Assert.Single(new CatalogBackupService().List(paths));
            Assert.Equal(CatalogBackupKind.Automatic, backup.Kind);
            Assert.StartsWith("automatic_", backup.FileName, StringComparison.Ordinal);
            Assert.True((await new CatalogBackupService().ValidateAsync(backup.Path)).IsValid);

            clock.Advance(TimeSpan.FromDays(6));
            Assert.Equal(AutomaticBackupResult.NotDue, (await automatic.RunIfDueAsync(paths, enabled: true)).Result);

            clock.Advance(TimeSpan.FromDays(1.5));
            Assert.Equal(AutomaticBackupResult.Created, (await automatic.RunIfDueAsync(paths, enabled: true)).Result);
            Assert.Equal(2, new CatalogBackupService().List(paths).Count);

            // A manual backup counts as fresh too.
            await new LibraryBackupService().BackupDatabaseAsync(paths);
            Assert.False(new AutomaticCatalogBackup(clock: new FakeClock(DateTimeOffset.UtcNow.AddDays(3))).IsDue(paths));
            Assert.True(new AutomaticCatalogBackup(clock: new FakeClock(DateTimeOffset.UtcNow.AddDays(30))).IsDue(paths));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Automatic_backups_are_rotated_on_their_own_and_never_push_out_manual_ones()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var service = new CatalogBackupService(retention: CatalogBackupRetention.Default with { Manual = 3 });
            for (var index = 0; index < 3; index++)
            {
                await service.CreateAsync(paths, CatalogBackupKind.Manual);
            }

            for (var index = 0; index < 6; index++)
            {
                await service.CreateAsync(paths, CatalogBackupKind.Automatic);
            }

            var all = service.List(paths);
            Assert.Equal(4, all.Count(file => file.Kind == CatalogBackupKind.Automatic));
            Assert.Equal(3, all.Count(file => file.Kind == CatalogBackupKind.Manual));
            Assert.Equal(4, CatalogBackupRetention.Default.Automatic);

            var listed = await new LibraryBackupService().ListDatabaseBackupsAsync(paths);
            Assert.Equal(7, listed.Count);
            Assert.Equal(["Automatic", "Manual"], listed.Select(backup => backup.Kind).Distinct().Order());
            Assert.Equal("Before update", CatalogBackupRetention.Label(CatalogBackupKind.PreMigration));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task A_failed_automatic_backup_is_recorded_and_shown_by_library_health_until_a_backup_works()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var outcome = await new AutomaticCatalogBackup(new FailingBackups()).RunIfDueAsync(paths, enabled: true);
            Assert.Equal(AutomaticBackupResult.Failed, outcome.Result);
            Assert.Contains("disk is full", outcome.Problem, StringComparison.Ordinal);

            var events = await new DiagnosticService().ListRecentAsync(paths, 50);
            Assert.Contains(events, item => item.EventCode == DiagnosticEventCodes.CatalogAutomaticBackupFailed);

            var report = await new LibraryHealthReportService().RunAsync(paths);
            var backups = report.Category(LibraryHealthReportService.BackupsKey)!;
            Assert.Equal(HealthStatus.Attention, backups.Status);
            Assert.Equal(1, backups.Count(HealthFacts.AutomaticFailed));
            var status = LibraryHealthStatusBuilder.Build(report, isChecking: false, BackgroundWorkCounts.None, DateTimeOffset.UtcNow);
            Assert.StartsWith("The automatic catalog copy made when Pearl last closed didn't finish.", status.Area(LibraryHealthReportService.BackupsKey)!.Sentence, StringComparison.Ordinal);

            // A backup that works afterwards clears it.
            await Task.Delay(1100);
            await new AutomaticCatalogBackup().RunIfDueAsync(paths, enabled: true);
            var after = (await new LibraryHealthReportService().RunAsync(paths)).Category(LibraryHealthReportService.BackupsKey)!;
            Assert.Equal(0, after.Count(HealthFacts.AutomaticFailed));
            Assert.Equal(HealthStatus.Healthy, after.Status);
            Assert.StartsWith("Last automatic copy today", LibraryHealthStatusBuilder.Build(
                (await new LibraryHealthReportService().RunAsync(paths)), false, BackgroundWorkCounts.None, DateTimeOffset.UtcNow)
                .Area(LibraryHealthReportService.BackupsKey)!.Sentence, StringComparison.Ordinal);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Closing_Pearl_makes_the_weekly_backup_and_ends_the_session()
    {
        var library = Path.Combine(work, "Library");
        var viewModel = Track(new LibraryShellViewModel(appSettingsService: new AppSettingsService(SettingsPath)));
        await viewModel.OpenLibraryAsync(library);
        var paths = LibraryPaths.FromRoot(library);
        Assert.Empty(new CatalogBackupService().List(paths));

        await viewModel.ExitAsync();

        Assert.Equal(AutomaticBackupResult.Created, viewModel.LastAutomaticBackup!.Result);
        Assert.Equal(CatalogBackupKind.Automatic, Assert.Single(new CatalogBackupService().List(paths)).Kind);
        Assert.False(LibrarySessionService.IsOpenElsewhere(paths));

        // Opened and closed again the same week: no second copy.
        var again = Track(new LibraryShellViewModel(appSettingsService: new AppSettingsService(SettingsPath)));
        await again.OpenLibraryAsync(library);
        await again.ExitAsync();
        Assert.Equal(AutomaticBackupResult.NotDue, again.LastAutomaticBackup!.Result);
        Assert.Single(new CatalogBackupService().List(paths));
    }

    [Fact]
    public async Task The_automatic_backup_setting_is_saved_at_once_and_respected()
    {
        var library = Path.Combine(work, "Library");
        var viewModel = Track(new LibraryShellViewModel(appSettingsService: new AppSettingsService(SettingsPath)));
        await viewModel.OpenLibraryAsync(library);
        Assert.True(viewModel.SettingsAutomaticCatalogBackup);

        viewModel.SettingsAutomaticCatalogBackup = false;
        await viewModel.SettingsSave;
        Assert.False((await new AppSettingsService(SettingsPath).LoadAsync()).AutomaticCatalogBackup);
        Assert.True(viewModel.IsAutomaticBackupSaved);

        await viewModel.ExitAsync();
        Assert.Equal(AutomaticBackupResult.Disabled, viewModel.LastAutomaticBackup!.Result);
        Assert.Empty(new CatalogBackupService().List(LibraryPaths.FromRoot(library)));

        // Missing in an older settings file: on.
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{}")!.AutomaticCatalogBackup);
    }

    [Fact]
    public async Task A_failed_backup_does_not_stop_Pearl_from_closing()
    {
        var library = Path.Combine(work, "Library");
        var coordinator = new DesktopLibraryCoordinator(backupService: new FailingBackups());
        var viewModel = Track(new LibraryShellViewModel(coordinator: coordinator, appSettingsService: new AppSettingsService(SettingsPath)));
        await viewModel.OpenLibraryAsync(library);
        var paths = LibraryPaths.FromRoot(library);

        await viewModel.ExitAsync().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(AutomaticBackupResult.Failed, viewModel.LastAutomaticBackup!.Result);
        Assert.False(LibrarySessionService.IsOpenElsewhere(paths));
        Assert.Contains(await new DiagnosticService().ListRecentAsync(paths, 50), item => item.EventCode == DiagnosticEventCodes.CatalogAutomaticBackupFailed);
        Assert.Equal(1, (await new LibraryHealthReportService().RunAsync(paths)).Category(LibraryHealthReportService.BackupsKey)!.Count(HealthFacts.AutomaticFailed));
    }

    // Helpers ---------------------------------------------------------------------------------------------------------

    private LibraryShellViewModel Track(LibraryShellViewModel viewModel)
    {
        viewModels.Add(viewModel);
        return viewModel;
    }

    /// <summary>Files a person keeps in the library (everything except Pearl's session marker and logs).</summary>
    private static List<string> UserVisibleFiles(string root)
        => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(root, file))
            .Where(file => !file.StartsWith("Database", StringComparison.OrdinalIgnoreCase) && !file.StartsWith("Logs", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static async Task ExecuteAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<int> ScalarAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private sealed class Confirmations(bool result) : IUserConfirmationService
    {
        public bool Result { get; set; } = result;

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
            return Result;
        }
    }

    private sealed class FailingBackups : ILibraryBackupService
    {
        private readonly LibraryBackupService real = new();

        public Task<DatabaseBackupInfo> BackupDatabaseAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
            => BackupDatabaseAsync(paths, CatalogBackupKind.Manual, cancellationToken);

        public Task<DatabaseBackupInfo> BackupDatabaseAsync(LibraryPaths paths, CatalogBackupKind kind, CancellationToken cancellationToken = default)
            => throw new CatalogBackupException("Not enough disk space: the disk is full.");

        public Task<IReadOnlyList<DatabaseBackupInfo>> ListDatabaseBackupsAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
            => real.ListDatabaseBackupsAsync(paths, cancellationToken);

        public Task<BackupStatusView> GetBackupStatusAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
            => real.GetBackupStatusAsync(paths, cancellationToken);

        public Task<LibraryManifest> RefreshManifestAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
            => real.RefreshManifestAsync(paths, cancellationToken);

        public Task<string> ExportManifestAsync(LibraryPaths paths, string? outputPath = null, CancellationToken cancellationToken = default)
            => real.ExportManifestAsync(paths, outputPath, cancellationToken);
    }

    private sealed class FakeClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset now = start;

        public override DateTimeOffset GetUtcNow() => now;

        public void Advance(TimeSpan by) => now += by;
    }
}
