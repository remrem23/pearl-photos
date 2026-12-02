using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>T79: a catalog backup when the catalog is in use, and parallel starts of the same library.</summary>
[Trait("Category", "Slow")]
public sealed class CatalogBackupBusyTests
{
    private static SqliteConnection Open(LibraryPaths paths)
        => new(new SqliteConnectionStringBuilder { DataSource = paths.DatabaseFile, Pooling = false, DefaultTimeout = 5 }.ToString());

    private static async Task ExecuteAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> ScalarAsync(string databaseFile, string sql)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databaseFile, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Holds the catalog so that no other connection can even read it, until disposed (as a checkpoint or a recovery does for a moment).</summary>
    private static async Task<SqliteConnection> HoldExclusivelyAsync(LibraryPaths paths)
    {
        SqliteConnection.ClearAllPools();
        var holder = Open(paths);
        await holder.OpenAsync();
        await ExecuteAsync(holder, "PRAGMA locking_mode = EXCLUSIVE; BEGIN EXCLUSIVE; CREATE TABLE IF NOT EXISTS t79_hold (id INTEGER); INSERT INTO t79_hold VALUES (1); COMMIT; BEGIN EXCLUSIVE;");
        return holder;
    }

    private static void ReleaseAfter(SqliteConnection holder, TimeSpan delay)
        => _ = Task.Run(async () =>
        {
            await Task.Delay(delay);
            await holder.DisposeAsync();
        });

    [Fact]
    public async Task A_writer_in_progress_does_not_stop_a_backup_and_its_unfinished_write_stays_out()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await using var writer = Open(paths);
            await writer.OpenAsync();
            await ExecuteAsync(writer, "CREATE TABLE t79_rows (id INTEGER); BEGIN IMMEDIATE; INSERT INTO t79_rows VALUES (1);");

            var backup = await new CatalogBackupService().CreateAsync(paths, CatalogBackupKind.Manual);

            Assert.Equal(0, await ScalarAsync(backup.Path, "SELECT COUNT(*) FROM t79_rows;"));
            await ExecuteAsync(writer, "ROLLBACK;");
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task A_backup_waits_for_a_catalog_held_for_a_moment()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            ReleaseAfter(await HoldExclusivelyAsync(paths), TimeSpan.FromMilliseconds(800));

            var backup = await new CatalogBackupService().CreateAsync(paths, CatalogBackupKind.Manual);

            Assert.True((await new CatalogBackupService().ValidateAsync(backup.Path)).IsValid);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Backups_succeed_while_other_connections_open_write_and_close()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        using var stop = new CancellationTokenSource();
        try
        {
            await using (var setup = Open(paths))
            {
                await setup.OpenAsync();
                await ExecuteAsync(setup, "CREATE TABLE t79_rows (id INTEGER);");
            }

            // As Pearl works: a connection for each piece of work, and the last one to close checkpoints the catalog.
            var churn = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    await using var connection = Open(paths);
                    await connection.OpenAsync();
                    await ExecuteAsync(connection, "PRAGMA busy_timeout = 5000; PRAGMA journal_mode = WAL; INSERT INTO t79_rows VALUES (1);");
                }
            });

            var service = new CatalogBackupService(retention: new CatalogBackupRetention(1, 1, 1, 1, 1, 1));
            for (var round = 0; round < 40; round++)
            {
                await service.CreateAsync(paths, CatalogBackupKind.Manual);
            }

            stop.Cancel();
            await churn;
        }
        finally
        {
            stop.Cancel();
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task A_catalog_busy_for_too_long_is_said_in_plain_words_and_leaves_nothing_behind()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await using var holder = await HoldExclusivelyAsync(paths);
            var started = System.Diagnostics.Stopwatch.StartNew();

            var failure = await Assert.ThrowsAsync<CatalogBackupException>(
                () => new CatalogBackupService(busyWait: TimeSpan.FromMilliseconds(600)).CreateAsync(paths, CatalogBackupKind.Manual));

            Assert.True(started.Elapsed >= TimeSpan.FromMilliseconds(500), "It waited first.");
            Assert.Equal($"The catalog backup could not be created: {StorageErrors.CatalogBusyMessage}", failure.Message);
            Assert.DoesNotContain("SQLite", failure.Message, StringComparison.Ordinal);
            Assert.Empty(Directory.EnumerateFiles(paths.DatabaseBackups));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task A_restore_stops_with_the_catalog_unchanged_when_the_current_catalog_cannot_be_saved()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var chosen = await new CatalogBackupService().CreateAsync(paths, CatalogBackupKind.Manual);
            await using (var change = Open(paths))
            {
                await change.OpenAsync();
                await ExecuteAsync(change, "CREATE TABLE t79_since_the_backup (id INTEGER); INSERT INTO t79_since_the_backup VALUES (7);");
            }

            var holder = await HoldExclusivelyAsync(paths);
            CatalogRecoveryException failure;
            await using (holder)
            {
                var recovery = new CatalogRecoveryService(new CatalogBackupService(busyWait: TimeSpan.FromMilliseconds(300)));
                failure = await Assert.ThrowsAsync<CatalogRecoveryException>(() => recovery.RestoreChosenAsync(paths, chosen.Path));
            }

            Assert.StartsWith("The current catalog could not be saved first, so nothing was restored.", failure.Message, StringComparison.Ordinal);
            Assert.Contains(StorageErrors.CatalogBusyMessage, failure.Message, StringComparison.Ordinal);
            Assert.Equal(7, await ScalarAsync(paths.DatabaseFile, "SELECT id FROM t79_since_the_backup;"));
            Assert.Single(new CatalogBackupService().List(paths));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Back_up_now_and_the_automatic_backup_wait_for_a_catalog_held_for_a_moment()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            ReleaseAfter(await HoldExclusivelyAsync(paths), TimeSpan.FromMilliseconds(800));
            Assert.Equal("Manual", (await new LibraryBackupService().BackupDatabaseAsync(paths)).Kind);

            foreach (var old in new CatalogBackupService().List(paths))
            {
                File.Delete(old.Path);
            }

            ReleaseAfter(await HoldExclusivelyAsync(paths), TimeSpan.FromMilliseconds(800));
            var automatic = await new AutomaticCatalogBackup().RunIfDueAsync(paths, enabled: true);
            Assert.Equal(AutomaticBackupResult.Created, automatic.Result);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task The_snapshot_copy_for_the_manifest_waits_too()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var target = paths.DatabaseFile + ".t79-copy";
        try
        {
            ReleaseAfter(await HoldExclusivelyAsync(paths), TimeSpan.FromMilliseconds(800));
            await using (var source = Open(paths))
            await using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = target, Pooling = false }.ToString()))
            {
                await source.OpenAsync();
                await destination.OpenAsync();
                await CatalogSnapshotCopy.CopyAsync(source, destination, TimeSpan.FromSeconds(10));
            }

            Assert.True(new FileInfo(target).Length > 0);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public void Every_catalog_copy_goes_through_the_one_that_waits()
    {
        var src = Path.Combine(FindRepositoryRoot(), "src");
        var callers = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(path => SourceText.Read(path).Contains(".BackupDatabase(", StringComparison.Ordinal))
            .Select(Path.GetFileName);

        Assert.Equal(["CatalogSnapshotCopy.cs"], callers);
    }

    [Fact]
    public async Task A_failed_automatic_backup_makes_the_next_start_check_at_once_instead_of_a_day_later()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await using (var checkedToday = new LibraryHealthMonitor(paths, new LibraryHealthMonitorOptions { LowPriority = false }))
            {
                await checkedToday.CheckAsync(HealthCheckDepth.Quick);
            }

            await using (var nothingFailed = new LibraryHealthMonitor(paths, new LibraryHealthMonitorOptions { LowPriority = false }))
            {
                await nothingFailed.LoadAsync();
                Assert.False(nothingFailed.IsDue);
            }

            await Task.Delay(50);
            await AutomaticCatalogBackup.RecordFailureAsync(paths, StorageErrors.CatalogBusyMessage);

            await using (var nextStart = new LibraryHealthMonitor(paths, new LibraryHealthMonitorOptions { LowPriority = false }))
            {
                await nextStart.LoadAsync();
                Assert.True(nextStart.IsDue);
                Assert.True(await nextStart.CheckIfDueAsync());
                Assert.False(nextStart.IsDue);
            }

            var report = await new LibraryHealthReportService().RunAsync(paths);
            Assert.Equal(1, report.Category(LibraryHealthReportService.BackupsKey)!.Count(HealthFacts.AutomaticFailed));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    /// <summary>Stays in its migration until the second start has had time to get in (when nothing stops it).</summary>
    private sealed class GatedMigration(TaskCompletionSource running, TimeSpan hold) : IDatabaseMigration
    {
        public int Version => 1;

        public string Name => "Gated";

        public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
        {
            running.TrySetResult();
            await Task.Delay(hold, cancellationToken);
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "CREATE TABLE gated_table (id INTEGER);";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    [Fact]
    public async Task A_second_start_in_the_same_process_waits_for_the_migration_in_progress()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            await new LibraryManifestService().CreateManifestAsync(paths);
            var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var runner = new DatabaseMigrationRunner([new GatedMigration(running, TimeSpan.FromSeconds(1))]);
            var first = Task.Run(() => new LibraryDatabaseService(new SqliteConnectionFactory(), runner).InitializeAsync(paths));
            await running.Task.WaitAsync(TimeSpan.FromSeconds(20));

            await new LibraryDatabaseService(new SqliteConnectionFactory(), runner).InitializeAsync(paths);
            await first;

            Assert.Equal(1, await ScalarAsync(paths.DatabaseFile, "SELECT COUNT(*) FROM schema_migrations;"));
            Assert.Empty(new CatalogBackupService().List(paths));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Another_Pearl_holding_the_library_makes_a_start_wait_and_then_say_busy_with_nothing_changed()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var schema = "SELECT COUNT(*) FROM sqlite_master;";
            var before = await ScalarAsync(paths.DatabaseFile, schema);
            // What another process's migration holds: the lock file itself, opened without sharing.
            await using (new FileStream(LibraryLockService.GetLockFilePath(paths), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                await Assert.ThrowsAsync<LibraryLockException>(() => new LibraryDatabaseService().InitializeAsync(paths));
            }

            // Nothing but the note that the library was busy: no migration, no copy.
            Assert.Equal(before, await ScalarAsync(paths.DatabaseFile, schema));
            Assert.Empty(new CatalogBackupService().List(paths));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task A_catalog_cut_off_before_its_first_migration_opens_instead_of_failing_its_backup()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            await new LibraryManifestService().CreateManifestAsync(paths);
            // Pearl stopped right after creating the file: the migration table and nothing else.
            await using (var cut = Open(paths))
            {
                await cut.OpenAsync();
                await ExecuteAsync(cut, "PRAGMA journal_mode = WAL; CREATE TABLE schema_migrations (version INTEGER PRIMARY KEY, name TEXT NOT NULL, applied_at_utc TEXT NOT NULL);");
            }

            await new LibraryDatabaseService().InitializeAsync(paths);

            Assert.Equal(LibraryDatabaseService.CurrentMigrations[^1].Version, await new LibraryDatabaseService().GetSchemaVersionAsync(paths));
            Assert.Empty(new CatalogBackupService().List(paths));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "PearlPhotos.sln")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("The repository root was not found.");
    }
}
