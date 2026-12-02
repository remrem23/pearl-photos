using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T50 (2): restoring the catalog backup the person chooses. The catalog of now is kept first (Before restore), the
/// catalog is then as in the backup, files on disk are not touched, and cancelling changes nothing.
/// </summary>
[Trait("Category", "Slow")]
public sealed class RestoreBackupTests
{
    [Fact]
    public async Task A_chosen_backup_is_restored_after_the_current_catalog_is_kept()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => File.WriteAllText(Path.Combine(root, "a.jpg"), "a"));
        await AddAlbumAsync(fixture.Paths, "kept", "Kept");
        var chosen = await new CatalogBackupService().CreateAsync(fixture.Paths, CatalogBackupKind.Manual);
        await Task.Delay(1100);
        await AddAlbumAsync(fixture.Paths, "later", "Made later");
        var files = Snapshot(fixture.SourceRoot, fixture.Paths.Originals);

        var restore = await new CatalogRecoveryService().RestoreChosenAsync(fixture.Paths, chosen.Path);

        Assert.Equal(CatalogBackupKind.BeforeRestore, restore.BeforeRestore.Kind);
        Assert.Equal("Before restore", CatalogBackupRetention.Label(restore.BeforeRestore.Kind));
        Assert.Equal(1, await ScalarAsync(restore.BeforeRestore.Path, "SELECT COUNT(*) FROM albums WHERE id = 'later';"));
        Assert.Equal(1, await ScalarAsync(fixture.Paths.DatabaseFile, "SELECT COUNT(*) FROM albums WHERE id = 'kept';"));
        Assert.Equal(0, await ScalarAsync(fixture.Paths.DatabaseFile, "SELECT COUNT(*) FROM albums WHERE id = 'later';"));
        Assert.Equal(files, Snapshot(fixture.SourceRoot, fixture.Paths.Originals));

        // And back: restoring the Before restore backup returns the later album.
        await new CatalogRecoveryService().RestoreChosenAsync(fixture.Paths, restore.BeforeRestore.Path);
        Assert.Equal(1, await ScalarAsync(fixture.Paths.DatabaseFile, "SELECT COUNT(*) FROM albums WHERE id = 'later';"));
    }

    [Fact]
    public async Task A_file_that_is_not_a_valid_backup_of_the_library_is_refused_and_nothing_changes()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await AddAlbumAsync(paths, "now", "Now");
            var outside = Path.Combine(Path.GetDirectoryName(paths.Root)!, "not-a-backup-" + Guid.NewGuid().ToString("N") + ".sqlite");
            File.Copy(paths.DatabaseFile, outside);
            Directory.CreateDirectory(paths.DatabaseBackups);
            var damaged = Path.Combine(paths.DatabaseBackups, "library_20260101_120000.sqlite");
            await File.WriteAllTextAsync(damaged, "not a database");
            try
            {
                await Assert.ThrowsAsync<CatalogRecoveryException>(() => new CatalogRecoveryService().RestoreChosenAsync(paths, outside));
                await Assert.ThrowsAsync<CatalogRecoveryException>(() => new CatalogRecoveryService().RestoreChosenAsync(paths, damaged));
                Assert.Equal(1, await ScalarAsync(paths.DatabaseFile, "SELECT COUNT(*) FROM albums WHERE id = 'now';"));
                Assert.DoesNotContain(new CatalogBackupService().List(paths), file => file.Kind == CatalogBackupKind.BeforeRestore);
            }
            finally
            {
                File.Delete(outside);
            }
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Settings_restores_a_row_and_opens_the_library_again_and_cancel_changes_nothing()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var settings = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        var dialogs = new Dialogs(confirm: false);
        var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settings), restoreBackupDialogService: dialogs);
        try
        {
            await viewModel.OpenLibraryAsync(root);
            var paths = LibraryPaths.FromRoot(root);
            await AddAlbumAsync(paths, "kept", "Kept");
            await viewModel.BackupDatabaseAsync();
            await Task.Delay(1100);
            await AddAlbumAsync(paths, "later", "Made later");
            viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
            await viewModel.SettingsPageLoad;

            // The list: local time in words, the kind; the file name only in the tooltip.
            var row = Assert.Single(viewModel.DatabaseBackups);
            Assert.StartsWith("Today · ", row.CreatedAt, StringComparison.Ordinal);
            Assert.Equal("Manual", row.Kind);
            Assert.StartsWith("library_", row.ToolTip, StringComparison.Ordinal);
            Assert.DoesNotContain("library_", row.CreatedAt, StringComparison.Ordinal);
            Assert.Equal("", viewModel.BackupRecommendation);

            viewModel.RestoreBackupCommand.Execute(row);
            await viewModel.RestoreWork;
            Assert.NotNull(dialogs.Shown);
            Assert.Contains("goes back to how it was today at", dialogs.Shown!.WhatHappens, StringComparison.Ordinal);
            Assert.Contains("Before restore", dialogs.Shown.CanChangeMind, StringComparison.Ordinal);
            Assert.Equal("Nothing was restored.", viewModel.StatusMessage);
            Assert.Equal(1, await ScalarAsync(paths.DatabaseFile, "SELECT COUNT(*) FROM albums WHERE id = 'later';"));

            dialogs.ConfirmResult = true;
            viewModel.RestoreBackupCommand.Execute(row);
            await viewModel.RestoreWork;
            Assert.NotNull(viewModel.LastRestore);
            Assert.True(viewModel.HasLibrary);
            Assert.True(viewModel.IsBackupsPage);
            Assert.Equal(0, await ScalarAsync(paths.DatabaseFile, "SELECT COUNT(*) FROM albums WHERE id = 'later';"));
            Assert.Contains(viewModel.DatabaseBackups, backup => backup.Kind == "Before restore");
            Assert.True(LibrarySessionService.IsOpenElsewhere(paths), "the library is open again");
        }
        finally
        {
            await viewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(Path.GetDirectoryName(settings)!);
        }
    }

    [Fact]
    public async Task A_catalog_problem_offers_the_latest_backup()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var settings = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        var dialogs = new Dialogs(confirm: true);
        var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settings), restoreBackupDialogService: dialogs);
        try
        {
            await viewModel.OpenLibraryAsync(root);
            viewModel.ShowLibraryHealthSample(LibraryHealthSamples.Problem());
            Assert.False(viewModel.CanRestoreLatestBackup);

            await viewModel.BackupDatabaseAsync();
            viewModel.ShowLibraryHealthSample(LibraryHealthSamples.Problem());
            Assert.True(viewModel.CanRestoreLatestBackup);
            viewModel.ShowLibraryHealthSample(LibraryHealthSamples.Healthy());
            Assert.False(viewModel.CanRestoreLatestBackup);

            await viewModel.RestoreLatestBackupAsync();
            Assert.Equal("Manual", dialogs.Shown!.Kind);
            Assert.True(viewModel.LastRestore is not null, viewModel.StatusMessage);
        }
        finally
        {
            await viewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(Path.GetDirectoryName(settings)!);
        }
    }

    [Fact]
    public void Backup_times_are_local_and_in_words()
    {
        var plusThree = TimeZoneInfo.CreateCustomTimeZone("Test+03", TimeSpan.FromHours(3), "UTC+3", "UTC+3");
        var now = new DateTimeOffset(2026, 10, 24, 20, 0, 0, TimeSpan.Zero);
        // A backup named ..._20261024_223000 (UTC) is 25 October 01:30 at UTC+3: the list says the local day.
        var created = new DateTimeOffset(2026, 10, 24, 22, 30, 0, TimeSpan.Zero);
        Assert.Equal("Yesterday", DesktopMetadataFormatter.FormatDayWords(created, now.AddDays(2), plusThree));
        Assert.Equal("Today", DesktopMetadataFormatter.FormatDayWords(created, now.AddHours(3), plusThree));
        Assert.Equal("24 October 2026", DesktopMetadataFormatter.FormatDayWords(created, now.AddDays(5), TimeZoneInfo.Utc));
        var text = DesktopMetadataFormatter.FormatDayAndTime(created, now.AddDays(10), plusThree);
        Assert.StartsWith("25 October 2026 · ", text, StringComparison.Ordinal);
        Assert.Contains("1:30", text, StringComparison.Ordinal);
    }

    private static async Task AddAlbumAsync(LibraryPaths paths, string id, string name)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"INSERT INTO albums (id, name, created_at_utc, updated_at_utc) VALUES ('{id}', '{name}', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');";
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<int> ScalarAsync(string databaseFile, string sql)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databaseFile, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private static List<string> Snapshot(params string[] folders)
        => folders.Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            .Select(file => new FileInfo(file))
            .Select(info => $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}")
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private sealed class Dialogs(bool confirm) : IRestoreBackupDialogService
    {
        public bool ConfirmResult { get; set; } = confirm;

        public RestoreBackupDialogViewModel? Shown { get; private set; }

        public bool Confirm(RestoreBackupDialogViewModel dialog)
        {
            Shown = dialog;
            return ConfirmResult;
        }
    }
}
