using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

public sealed class LibraryDatabaseServiceTests
{
    private static readonly string[] RequiredTables =
    [
        "schema_migrations",
        "library_info",
        "assets",
        "asset_hashes",
        "asset_metadata",
        "import_sessions",
        "import_session_items",
        "thumbnail_status",
        "trash_items",
        "jobs",
        "live_photos",
        "library_folders",
        "albums",
        "album_assets",
        "diagnostic_events"
    ];

    [Fact]
    public async Task InitializeAsync_creates_database_tables_and_schema_version()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var service = new LibraryDatabaseService();

            await service.InitializeAsync(paths);

            Assert.True(File.Exists(paths.DatabaseFile));
            foreach (var table in RequiredTables)
            {
                Assert.True(await TableExistsAsync(paths, table), table);
            }

            Assert.Equal(LibraryDatabaseService.CurrentMigrations[^1].Version, await service.GetSchemaVersionAsync(paths));
            // T100 stage C: versions may skip numbers taken by other branches (22 after 19); one row for each migration.
            Assert.Equal(LibraryDatabaseService.CurrentMigrations.Count, await CountRowsAsync(paths, "schema_migrations"));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task InitializeAsync_is_idempotent_and_does_not_duplicate_migrations()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var service = new LibraryDatabaseService();

            await service.InitializeAsync(paths);
            await service.InitializeAsync(paths);

            Assert.Equal(LibraryDatabaseService.CurrentMigrations[^1].Version, await service.GetSchemaVersionAsync(paths));
            // T100 stage C: versions may skip numbers taken by other branches (22 after 19); one row for each migration.
            Assert.Equal(LibraryDatabaseService.CurrentMigrations.Count, await CountRowsAsync(paths, "schema_migrations"));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task InitializeAsync_concurrent_migrations_do_not_race_schema_migrations()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            await new LibraryManifestService().CreateManifestAsync(paths);
            var runner = new DatabaseMigrationRunner([new SlowMigration()]);
            var first = new LibraryDatabaseService(new SqliteConnectionFactory(), runner);
            var second = new LibraryDatabaseService(new SqliteConnectionFactory(), runner);

            Task firstTask;
            Task secondTask;
            using (ExecutionContext.SuppressFlow())
            {
                firstTask = Task.Run(() => first.InitializeAsync(paths));
                secondTask = Task.Run(() => second.InitializeAsync(paths));
            }

            await Task.WhenAll(firstTask, secondTask);

            Assert.True(await TableExistsAsync(paths, "slow_migration_table"));
            Assert.Equal(1, await CountRowsAsync(paths, "schema_migrations"));
            Assert.Equal(1, await first.GetSchemaVersionAsync(paths));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task InitializeAsync_creates_pre_migration_backup_for_existing_database_upgrade()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            await new LibraryManifestService().CreateManifestAsync(paths);
            var v1Only = new LibraryDatabaseService(
                new SqliteConnectionFactory(),
                new DatabaseMigrationRunner([new Migration001InitialSchema()]));
            await v1Only.InitializeAsync(paths);

            await new LibraryDatabaseService().InitializeAsync(paths);

            Assert.Equal(LibraryDatabaseService.CurrentMigrations[^1].Version, await new LibraryDatabaseService().GetSchemaVersionAsync(paths));
            Assert.Single(Directory.EnumerateFiles(paths.DatabaseBackups, $"pre_migration_v1_to_v{LibraryDatabaseService.CurrentMigrations[^1].Version}_*.sqlite"));
            var manifest = await new LibraryManifestService().ReadManifestAsync(paths);
            Assert.Equal(LibraryDatabaseService.CurrentMigrations[^1].Version, manifest?.SchemaVersion);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task InitializeAsync_failed_existing_database_migration_rolls_back_and_keeps_backup()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            await new LibraryManifestService().CreateManifestAsync(paths);
            var v1Only = new LibraryDatabaseService(
                new SqliteConnectionFactory(),
                new DatabaseMigrationRunner([new Migration001InitialSchema()]));
            await v1Only.InitializeAsync(paths);

            var failing = new LibraryDatabaseService(
                new SqliteConnectionFactory(),
                new DatabaseMigrationRunner([new Migration001InitialSchema(), new FailingMigration(version: 2)]));

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => failing.InitializeAsync(paths));

            Assert.Contains("Pre-migration backup", exception.Message);
            Assert.Equal(1, await v1Only.GetSchemaVersionAsync(paths));
            Assert.False(await TableExistsAsync(paths, "failed_migration_table"));
            Assert.Single(Directory.EnumerateFiles(paths.DatabaseBackups, "pre_migration_v1_to_v2_*.sqlite"));
            var manifest = await new LibraryManifestService().ReadManifestAsync(paths);
            Assert.NotEqual(2, manifest?.SchemaVersion);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task MigrationRunner_does_not_mark_failed_migration_as_applied()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var connectionFactory = new SqliteConnectionFactory();
            var runner = new DatabaseMigrationRunner([new FailingMigration()]);
            await using var connection = connectionFactory.CreateConnection(paths);
            await connection.OpenAsync();

            await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ApplyMigrationsAsync(connection));

            Assert.Equal(0, await CountRowsAsync(paths, "schema_migrations"));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task ValidateAsync_returns_valid_for_initialized_database()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var result = await new LibraryDatabaseService().ValidateAsync(paths);

            Assert.True(result.IsValid);
            Assert.Empty(result.Errors);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Migration004_creates_large_library_indexes()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            Assert.True(await IndexExistsAsync(paths, "idx_assets_catalog_newest"));
            Assert.True(await IndexExistsAsync(paths, "idx_assets_catalog_filename"));
            Assert.True(await IndexExistsAsync(paths, "idx_jobs_status_priority_created"));
            Assert.True(await IndexExistsAsync(paths, "idx_diagnostic_events_code_created"));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task ValidateAsync_fails_when_database_is_missing()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var result = await new LibraryDatabaseService().ValidateAsync(paths);

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.Contains("Database file is missing", StringComparison.Ordinal));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task ValidateAsync_fails_when_required_table_is_missing()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await ExecuteAsync(paths, "DROP TABLE diagnostic_events;");

            var result = await new LibraryDatabaseService().ValidateAsync(paths);

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.Contains("diagnostic_events", StringComparison.Ordinal));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    private static async Task<bool> TableExistsAsync(LibraryPaths paths, string tableName)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;";
        command.Parameters.AddWithValue("$name", tableName);
        var result = await command.ExecuteScalarAsync();
        return Convert.ToInt32(result) > 0;
    }

    private static async Task<int> CountRowsAsync(LibraryPaths paths, string tableName)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {tableName};";
        var result = await command.ExecuteScalarAsync();
        return Convert.ToInt32(result);
    }

    private static async Task<bool> IndexExistsAsync(LibraryPaths paths, string indexName)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = $name;";
        command.Parameters.AddWithValue("$name", indexName);
        var result = await command.ExecuteScalarAsync();
        return Convert.ToInt32(result) > 0;
    }

    private static async Task ExecuteAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private sealed class FailingMigration : IDatabaseMigration
    {
        private readonly int version;

        public FailingMigration(int version = 99)
        {
            this.version = version;
        }

        public int Version => version;

        public string Name => "Failing migration";

        public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE failed_migration_table (id TEXT PRIMARY KEY);";
            command.Transaction = transaction;
            await command.ExecuteNonQueryAsync(cancellationToken);
            throw new InvalidOperationException("Intentional migration failure.");
        }
    }

    private sealed class SlowMigration : IDatabaseMigration
    {
        public int Version => 1;

        public string Name => "Slow test migration";

        public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
        {
            await Task.Delay(250, cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE IF NOT EXISTS slow_migration_table (id TEXT PRIMARY KEY);";
            command.Transaction = transaction;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}
