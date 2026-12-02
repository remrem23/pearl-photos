using System.Security.Cryptography;
using ImageMagick;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// Failure injection for Data Integrity / Recovery / Library Health. Every test runs on a temporary library; the rule
/// they all share is that no automatic path changes, moves or deletes a user original.
/// </summary>
[Trait("Category", "Slow")]
public sealed class LibraryHealthRecoveryTests
{
    // 1 ---------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Clean_database_passes_quick_health()
    {
        var paths = await CreateLibraryWithImportAsync(2);
        try
        {
            var quick = await new DatabaseHealthChecker().QuickCheckAsync(paths.DatabaseFile, runQuickCheck: true);
            Assert.Equal(DatabaseHealthStatus.Healthy, quick.Status);
            Assert.Equal(LibraryDatabaseService.CurrentMigrations[^1].Version, quick.SchemaVersion);

            var report = await new LibraryHealthReportService().RunAsync(paths, LibraryHealthOptions.Quick);
            Assert.Equal(HealthStatus.Healthy, report.Category(LibraryHealthReportService.DatabaseKey)!.Status);
            Assert.Equal(HealthCheckDepth.Quick, report.Depth);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // 2 ---------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Foreign_key_inconsistency_is_detected_by_the_full_check()
    {
        var paths = await CreateLibraryWithImportAsync(1);
        try
        {
            await ExecuteAsync(paths, "PRAGMA foreign_keys = OFF; INSERT INTO asset_hashes (asset_id, hash_type, hash_value, created_at_utc) VALUES ('no-such-asset', 'SHA256', 'abc', '2024-01-01T00:00:00Z');");

            var full = await new DatabaseHealthChecker().FullCheckAsync(paths.DatabaseFile);
            Assert.True(full.ForeignKeyViolations > 0);

            var report = await new LibraryHealthReportService().RunAsync(paths, LibraryHealthOptions.Deep);
            var database = report.Category(LibraryHealthReportService.DatabaseKey)!;
            Assert.Equal(HealthStatus.Attention, database.Status);
            Assert.Empty(database.SafeActions);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // 3 ---------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Corrupted_database_is_detected()
    {
        var paths = await CreateLibraryWithImportAsync(2);
        try
        {
            CorruptPagesAfterHeader(paths.DatabaseFile);

            var result = await new DatabaseHealthChecker().QuickCheckAsync(paths.DatabaseFile, runQuickCheck: true);
            Assert.True(result.IsDamaged, result.Summary);

            var assessment = await new CatalogRecoveryService().AssessAsync(paths, PreviousShutdown.Abnormal);
            Assert.Equal(LibraryOpenState.NeedsRecovery, assessment.State);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // 4 ---------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Truncated_database_is_detected_even_by_the_cheap_header_check()
    {
        var paths = await CreateLibraryWithImportAsync(2);
        try
        {
            await using (var stream = new FileStream(paths.DatabaseFile, FileMode.Open, FileAccess.ReadWrite))
            {
                stream.SetLength(stream.Length / 2);
            }

            var result = await new DatabaseHealthChecker().QuickCheckAsync(paths.DatabaseFile);
            Assert.Equal(DatabaseHealthStatus.Truncated, result.Status);
            Assert.Equal(LibraryOpenState.NeedsRecovery, (await new CatalogRecoveryService().AssessAsync(paths, PreviousShutdown.Clean)).State);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // 5, 8, 9 ---------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task A_damaged_catalog_opens_the_recovery_screen_and_not_the_library_page()
    {
        var paths = await CreateLibraryWithImportAsync(2);
        var settingsFolder = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(settingsFolder);
        try
        {
            await using (var stream = new FileStream(paths.DatabaseFile, FileMode.Open, FileAccess.ReadWrite))
            {
                stream.SetLength(stream.Length / 2);
            }

            var viewModel = new PearlPhotos.Desktop.LibraryShellViewModel(appSettingsService: new AppSettingsService(Path.Combine(settingsFolder, "settings.json")));
            await viewModel.StartAsync(paths.Root);
            Assert.True(viewModel.IsRecoveryVisible);
            // The empty library page is not drawn over it.
            Assert.False(viewModel.IsLibraryPage);
            Assert.False(viewModel.IsHomePage);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(settingsFolder);
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Recovery_restores_the_latest_valid_backup_and_preserves_the_damaged_catalog_byte_for_byte()
    {
        var paths = await CreateLibraryWithImportAsync(2);
        try
        {
            var backup = await new CatalogBackupService().CreateAsync(paths, CatalogBackupKind.Manual);
            var originalsBefore = SnapshotFiles(paths.Originals);
            CorruptPagesAfterHeader(paths.DatabaseFile);
            var damagedHash = Sha256(paths.DatabaseFile);

            var result = await new CatalogRecoveryService().RestoreLatestValidBackupAsync(paths, "test");

            // 8: the catalog works again and has the backed-up content.
            var health = await new DatabaseHealthChecker().FullCheckAsync(paths.DatabaseFile);
            Assert.Equal(DatabaseHealthStatus.Healthy, health.Status);
            Assert.Equal(2, await ScalarAsync(paths, "SELECT COUNT(*) FROM assets;"));
            Assert.Equal(backup.Path, result.RestoredBackupPath);

            // 5 + 9: the damaged file is kept, unchanged, in Database/Recovery; the backup itself is untouched.
            Assert.NotNull(result.PreservedCatalogPath);
            Assert.StartsWith(CatalogRecoveryService.GetRecoveryRoot(paths), result.PreservedCatalogPath!, StringComparison.Ordinal);
            Assert.Equal(damagedHash, Sha256(result.PreservedCatalogPath!));
            Assert.True(File.Exists(Path.Combine(result.RecoveryFolder, "RECOVERY.json")));
            Assert.True(File.Exists(backup.Path));
            Assert.False(File.Exists(paths.DatabaseFile + ".restoring"));
            AssertSameFiles(originalsBefore, SnapshotFiles(paths.Originals));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Theory]
    [InlineData("preserved")]
    [InlineData("copied")]
    [InlineData("switch")]
    public async Task Recovery_interrupted_at_any_step_leaves_the_current_catalog_untouched(string failAt)
    {
        var paths = await CreateLibraryWithImportAsync(1);
        try
        {
            await new CatalogBackupService().CreateAsync(paths, CatalogBackupKind.Manual);
            CorruptPagesAfterHeader(paths.DatabaseFile);
            var damagedHash = Sha256(paths.DatabaseFile);
            var service = new CatalogRecoveryService(faultHook: stage => stage == failAt ? throw StorageErrors.CreateDiskFullException() : Task.CompletedTask);

            var error = await Assert.ThrowsAsync<CatalogRecoveryException>(() => service.RestoreLatestValidBackupAsync(paths, "test"));

            Assert.Contains("Not enough disk space", error.Message, StringComparison.Ordinal);
            Assert.True(File.Exists(paths.DatabaseFile));
            if (failAt != "switch")
            {
                Assert.Equal(damagedHash, Sha256(paths.DatabaseFile));
            }

            Assert.False(File.Exists(paths.DatabaseFile + ".restoring"));
            var preserved = Directory.EnumerateFiles(CatalogRecoveryService.GetRecoveryRoot(paths), "library.sqlite", SearchOption.AllDirectories).Single();
            Assert.Equal(damagedHash, Sha256(preserved));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Recovery_goes_on_when_the_last_connection_closes_while_the_catalog_is_preserved()
    {
        var paths = await CreateLibraryWithImportAsync(1);
        try
        {
            await new CatalogBackupService().CreateAsync(paths, CatalogBackupKind.Manual);
            var wal = paths.DatabaseFile + "-wal";
            var connection = new SqliteConnectionFactory().CreateConnection(paths);
            await connection.OpenAsync();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "PRAGMA journal_mode = WAL; INSERT INTO albums (id, name, created_at_utc, updated_at_utc) VALUES ('late', 'Late', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');";
                await command.ExecuteNonQueryAsync();
            }

            Assert.True(File.Exists(wal), "the album is still only in the -wal");
            var closed = false;
            // The connection lets go just as its companions are being copied: SQLite folds the -wal in and deletes it.
            var service = new CatalogRecoveryService(faultHook: async stage =>
            {
                if (stage == "preserving companion" && !closed)
                {
                    closed = true;
                    await connection.DisposeAsync();
                    Assert.False(File.Exists(wal));
                }
            });

            var result = await service.RestoreLatestValidBackupAsync(paths, "test");

            Assert.True(closed);
            Assert.Equal(0, await ScalarAsync(paths, "SELECT COUNT(*) FROM albums WHERE id = 'late';"));
            Assert.Equal(
                new[] { "library.sqlite", "RECOVERY.json" },
                Directory.EnumerateFiles(result.RecoveryFolder).Select(file => Path.GetFileName(file)).Order(StringComparer.OrdinalIgnoreCase).ToArray());
            // The preserved catalog was copied again after the -wal went, so it still has what the -wal held.
            await using var preserved = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = result.PreservedCatalogPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            await preserved.OpenAsync();
            await using var count = preserved.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM albums WHERE id = 'late';";
            Assert.Equal(1, Convert.ToInt32(await count.ExecuteScalarAsync()));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Without_any_backup_recovery_refuses_and_changes_nothing()
    {
        var paths = await CreateLibraryWithImportAsync(1);
        try
        {
            CorruptPagesAfterHeader(paths.DatabaseFile);
            var damagedHash = Sha256(paths.DatabaseFile);

            await Assert.ThrowsAsync<CatalogRecoveryException>(() => new CatalogRecoveryService().RestoreLatestValidBackupAsync(paths, "test"));

            Assert.Equal(damagedHash, Sha256(paths.DatabaseFile));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Missing_catalog_with_existing_library_content_is_never_replaced_by_an_empty_catalog()
    {
        var paths = await CreateLibraryWithImportAsync(1);
        try
        {
            File.Delete(paths.DatabaseFile);

            await Assert.ThrowsAsync<CatalogMissingException>(() => new LibraryDatabaseService().InitializeAsync(paths));
            Assert.False(File.Exists(paths.DatabaseFile));
            Assert.Equal(LibraryOpenState.NeedsRecovery, (await new CatalogRecoveryService().AssessAsync(paths, PreviousShutdown.Clean)).State);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // 6, 7 ------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Valid_backup_is_found_and_invalid_backup_is_rejected_but_kept()
    {
        var paths = await CreateLibraryWithImportAsync(1);
        try
        {
            var service = new CatalogBackupService();
            var valid = await service.CreateAsync(paths, CatalogBackupKind.Manual);
            Assert.True((await service.ValidateAsync(valid.Path)).IsValid);

            // A newer file with a backup name but garbage content.
            var bogus = Path.Combine(paths.DatabaseBackups, "library_29991231_235959.sqlite");
            await File.WriteAllTextAsync(bogus, "not a database");

            var validation = await service.ValidateAsync(bogus);
            Assert.False(validation.IsValid);
            var latest = await service.FindLatestValidAsync(paths);
            Assert.Equal(valid.Path, latest!.Value.Backup.Path);
            Assert.True(File.Exists(bogus));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Theory]
    [InlineData(CatalogBackupStage.BeforeCopy)]
    [InlineData(CatalogBackupStage.AfterCopy)]
    [InlineData(CatalogBackupStage.BeforeFinalize)]
    public async Task Backup_that_fails_is_never_reported_as_created(CatalogBackupStage stage)
    {
        var paths = await CreateLibraryWithImportAsync(1);
        try
        {
            var service = new CatalogBackupService(faultHook: current => current == stage ? throw StorageErrors.CreateDiskFullException() : Task.CompletedTask);

            var error = await Assert.ThrowsAsync<CatalogBackupException>(() => service.CreateAsync(paths, CatalogBackupKind.Manual));

            Assert.Contains("Not enough disk space", error.Message, StringComparison.Ordinal);
            Assert.Empty(service.List(paths));
            Assert.Empty(Directory.EnumerateFiles(paths.DatabaseBackups, "*.tmp"));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Backup_rotation_is_bounded_per_kind_and_keeps_the_newest()
    {
        var paths = await CreateLibraryWithImportAsync(1);
        try
        {
            var service = new CatalogBackupService(retention: new CatalogBackupRetention(Manual: 2, PreMigration: 1, PreRecovery: 1));
            CatalogBackupFile? newest = null;
            for (var index = 0; index < 4; index++)
            {
                newest = await service.CreateAsync(paths, CatalogBackupKind.Manual);
            }

            var manual = service.List(paths).Where(file => file.Kind == CatalogBackupKind.Manual).ToList();
            Assert.Equal(2, manual.Count);
            Assert.Contains(manual, file => file.Path == newest!.Path);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // 10, 11, 12 ------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Migration_creates_a_validated_backup_first()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var older = LibraryDatabaseService.CurrentMigrations.Take(LibraryDatabaseService.CurrentMigrations.Count - 1).ToList();
            await new LibraryDatabaseService(new SqliteConnectionFactory(), new DatabaseMigrationRunner(older)).InitializeAsync(paths);

            await new LibraryDatabaseService().InitializeAsync(paths);

            var backups = new CatalogBackupService().List(paths).Where(file => file.Kind == CatalogBackupKind.PreMigration).ToList();
            var backup = Assert.Single(backups);
            var validation = await new CatalogBackupService().ValidateAsync(backup.Path);
            Assert.True(validation.IsValid);
            Assert.Equal(older[^1].Version, validation.SchemaVersion);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Theory]
    [InlineData(FailPoint.BeforeChanges)]
    [InlineData(FailPoint.HalfwayThrough)]
    [InlineData(FailPoint.BeforeVersionRecorded)]
    public async Task Failed_migration_rolls_back_and_the_library_stays_recoverable(FailPoint failPoint)
    {
        var paths = await CreateLibraryWithImportAsync(1);
        try
        {
            var before = await ScalarAsync(paths, "SELECT MAX(version) FROM schema_migrations;");
            var migrations = LibraryDatabaseService.CurrentMigrations.Append(new InjectedFailureMigration(before + 1, failPoint)).ToList();
            var failing = new LibraryDatabaseService(new SqliteConnectionFactory(), new DatabaseMigrationRunner(migrations));

            await Assert.ThrowsAsync<InvalidOperationException>(() => failing.InitializeAsync(paths));

            // 11: nothing of the failed migration is left; no half-migrated N+1 schema.
            Assert.Equal(before, await ScalarAsync(paths, "SELECT MAX(version) FROM schema_migrations;"));
            Assert.Equal(0, await ScalarAsync(paths, "SELECT COUNT(*) FROM sqlite_master WHERE name LIKE 'injected_%';"));
            Assert.Equal(0, await ScalarAsync(paths, "SELECT COUNT(*) FROM pragma_table_info('assets') WHERE name = 'injected_column';"));

            // 12: the catalog was not deleted, still opens, has its data and a validated pre-migration backup.
            Assert.True(File.Exists(paths.DatabaseFile));
            Assert.Equal(DatabaseHealthStatus.Healthy, (await new DatabaseHealthChecker().FullCheckAsync(paths.DatabaseFile)).Status);
            Assert.Equal(1, await ScalarAsync(paths, "SELECT COUNT(*) FROM assets;"));
            var backup = new CatalogBackupService().List(paths).Single(file => file.Kind == CatalogBackupKind.PreMigration);
            Assert.True((await new CatalogBackupService().ValidateAsync(backup.Path)).IsValid);
            await new LibraryDatabaseService().InitializeAsync(paths);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Migration_does_not_start_when_its_backup_cannot_be_created()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var older = LibraryDatabaseService.CurrentMigrations.Take(LibraryDatabaseService.CurrentMigrations.Count - 1).ToList();
            await new LibraryDatabaseService(new SqliteConnectionFactory(), new DatabaseMigrationRunner(older)).InitializeAsync(paths);
            var service = new LibraryDatabaseService(
                new SqliteConnectionFactory(),
                new DatabaseMigrationRunner(LibraryDatabaseService.CurrentMigrations),
                backupFaultHook: stage => stage == CatalogBackupStage.AfterCopy ? throw StorageErrors.CreateDiskFullException() : Task.CompletedTask);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.InitializeAsync(paths));

            Assert.Contains("backup failed", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(older[^1].Version, await ScalarAsync(paths, "SELECT MAX(version) FROM schema_migrations;"));
            Assert.Empty(new CatalogBackupService().List(paths));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Migration_waits_for_and_then_reports_a_locked_database()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var older = LibraryDatabaseService.CurrentMigrations.Take(LibraryDatabaseService.CurrentMigrations.Count - 1).ToList();
            await new LibraryDatabaseService(new SqliteConnectionFactory(), new DatabaseMigrationRunner(older)).InitializeAsync(paths);
            await using var blocker = new SqliteConnectionFactory().CreateConnection(paths);
            await blocker.OpenAsync();
            await using (var begin = blocker.CreateCommand())
            {
                begin.CommandText = "BEGIN EXCLUSIVE;";
                await begin.ExecuteNonQueryAsync();
            }

            await Assert.ThrowsAnyAsync<Exception>(() => new LibraryDatabaseService().InitializeAsync(paths));

            await using (var rollback = blocker.CreateCommand())
            {
                rollback.CommandText = "ROLLBACK;";
                await rollback.ExecuteNonQueryAsync();
            }

            await blocker.CloseAsync();
            Assert.Equal(older[^1].Version, await ScalarAsync(paths, "SELECT MAX(version) FROM schema_migrations;"));
            await new LibraryDatabaseService().InitializeAsync(paths);
            Assert.Equal(LibraryDatabaseService.CurrentMigrations[^1].Version, await ScalarAsync(paths, "SELECT MAX(version) FROM schema_migrations;"));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // 13, 14 ----------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Crash_marker_is_detected_and_a_normal_close_is_not_a_crash()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var service = new LibrarySessionService();
            using (var first = service.Begin(paths))
            {
                Assert.Equal(PreviousShutdown.Unknown, first.PreviousShutdown);
                first.Abandon();
            }

            using (var afterCrash = service.Begin(paths))
            {
                Assert.Equal(PreviousShutdown.Abnormal, afterCrash.PreviousShutdown);
                // A crash alone is not damage: a healthy catalog opens normally.
                Assert.Equal(LibraryOpenState.Ready, (await new CatalogRecoveryService().AssessAsync(paths, afterCrash.PreviousShutdown)).State);
                afterCrash.CloseCleanly();
            }

            using var afterNormalClose = service.Begin(paths);
            Assert.Equal(PreviousShutdown.Clean, afterNormalClose.PreviousShutdown);
            Assert.Equal(LibraryOpenState.Ready, (await new CatalogRecoveryService().AssessAsync(paths, afterNormalClose.PreviousShutdown)).State);
        }
        finally
        {
            LibrarySessionRegistry.Close(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // 15, 16 ----------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Interrupted_staging_copy_is_detected_and_never_becomes_an_asset()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = CreateSourceFolder(1);
        try
        {
            var plan = await new FolderImportPlanner().PlanAsync(paths, source);
            var item = (await new ImportSessionItemRepository(paths).ListBySessionIdAsync(plan.ImportSession.Id)).Single();
            await ExecuteAsync(paths, $"UPDATE import_sessions SET status = 'Running' WHERE id = '{plan.ImportSession.Id}';");
            var partial = Path.Combine(paths.Staging, plan.ImportSession.Id, item.Id + ".jpg");
            Directory.CreateDirectory(Path.GetDirectoryName(partial)!);
            await File.WriteAllTextAsync(partial, "half a fi");

            var during = await new StagingRecoveryService().ScanAsync(paths);
            Assert.Equal(StagingEntryKind.Active, Assert.Single(during.Entries).Kind);

            var report = await new ImportRecoveryService().RecoverAsync(paths);

            Assert.Equal(1, report.MarkedInterrupted);
            Assert.Equal(1, report.SessionsClosed);
            Assert.Equal(0, await ScalarAsync(paths, "SELECT COUNT(*) FROM assets;"));
            Assert.Empty(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));
            Assert.Equal("Interrupted", await TextAsync(paths, $"SELECT status FROM import_sessions WHERE id = '{plan.ImportSession.Id}';"));
            var after = await new StagingRecoveryService().ScanAsync(paths);
            Assert.Equal(StagingEntryKind.SafeToClean, Assert.Single(after.Entries).Kind);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    // 17, 18 ----------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task File_moved_but_catalog_commit_missing_is_completed_once_and_never_duplicated()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = CreateSourceFolder(1);
        try
        {
            var result = await new FolderImportExecutor(finalizationFaultHook: CrashAfterMove(paths)).PlanAndExecuteAsync(paths, source);

            Assert.Equal(0, result.ImportedCount);
            Assert.Equal("FINALIZATION_PENDING_RECOVERY", Assert.Single(result.Errors).ErrorCode);
            Assert.Equal(0, await ScalarAsync(paths, "SELECT COUNT(*) FROM assets;"));
            Assert.Single(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));

            var first = await new ImportRecoveryService().RecoverAsync(paths);
            Assert.Equal(1, first.CompletedFromDestination);
            Assert.Equal(1, await ScalarAsync(paths, "SELECT COUNT(*) FROM assets;"));
            Assert.Equal(1, await ScalarAsync(paths, "SELECT COUNT(*) FROM asset_hashes;"));
            Assert.Equal(1, await ScalarAsync(paths, "SELECT COUNT(*) FROM jobs WHERE job_type = 'ExtractMetadata';"));
            Assert.Equal(1, await ScalarAsync(paths, "SELECT COUNT(*) FROM import_session_items WHERE status = 'Imported';"));

            // 18: running recovery again, and importing the same folder again, create nothing new.
            var second = await new ImportRecoveryService().RecoverAsync(paths);
            Assert.Equal(0, second.Total);
            var again = await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);
            Assert.Equal(1, again.SkippedDuplicates);
            Assert.Equal(1, await ScalarAsync(paths, "SELECT COUNT(*) FROM assets;"));
            Assert.Single(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Different_file_at_the_planned_destination_is_left_untouched()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = CreateSourceFolder(1);
        try
        {
            await new FolderImportExecutor(finalizationFaultHook: CrashAfterMove(paths)).PlanAndExecuteAsync(paths, source);
            var destination = Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories).Single();
            await File.WriteAllTextAsync(destination, "someone else's file");
            var hash = Sha256(destination);

            var report = await new ImportRecoveryService().RecoverAsync(paths);

            Assert.Equal(1, report.Conflicts);
            Assert.Equal(hash, Sha256(destination));
            Assert.Equal(0, await ScalarAsync(paths, "SELECT COUNT(*) FROM assets;"));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task A_copy_to_another_disk_cut_off_by_a_crash_is_finished_from_Staging_and_its_partial_file_removed()
    {
        // T92 (T85 review, 7): the copy goes to IMG.pearl-partial and is renamed only when whole; recovery deletes the
        // partial file and finishes the import from the whole copy still in Staging.
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = CreateSourceFolder(1);
        try
        {
            await new FolderImportExecutor(finalizationFaultHook: CrashAfterMove(paths)).PlanAndExecuteAsync(paths, source);
            var destination = Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories).Single();
            var staged = Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories).Single();
            var whole = await File.ReadAllBytesAsync(destination);
            // As the crash left it: the whole file in Staging, half of it next to the destination, nothing under the name.
            await File.WriteAllBytesAsync(staged, whole);
            await File.WriteAllBytesAsync(destination + ManagedImportFinalizer.PartialSuffix, whole[..(whole.Length / 2)]);
            File.Delete(destination);

            var report = await new ImportRecoveryService().RecoverAsync(paths);

            Assert.Equal(1, report.CompletedFromStaging);
            Assert.Equal(whole, await File.ReadAllBytesAsync(destination));
            Assert.False(File.Exists(destination + ManagedImportFinalizer.PartialSuffix));
            Assert.Equal(1, await ScalarAsync(paths, "SELECT COUNT(*) FROM assets;"));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task A_move_to_another_disk_copies_whole_then_renames_and_never_replaces_a_file()
    {
        var root = Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests", $"t92-move-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var staged = Path.Combine(root, "staged.bin");
            var destination = Path.Combine(root, "IMG_0001.JPG");
            var bytes = Enumerable.Range(0, 3_000_000).Select(i => (byte)(i * 7)).ToArray();
            await File.WriteAllBytesAsync(staged, bytes);

            await ManagedImportFinalizer.MoveIntoPlaceAsync(staged, destination, copy: true);

            Assert.Equal(bytes, await File.ReadAllBytesAsync(destination));
            Assert.False(File.Exists(staged));
            Assert.False(File.Exists(destination + ManagedImportFinalizer.PartialSuffix));

            // A file already in the place is never replaced, and the staged file stays.
            await File.WriteAllTextAsync(staged, "another");
            await Assert.ThrowsAsync<IOException>(() => ManagedImportFinalizer.MoveIntoPlaceAsync(staged, destination, copy: true));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(destination));
            Assert.True(File.Exists(staged));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // 19, 20 ----------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Unavailable_root_keeps_the_catalog_and_a_returning_root_is_present_again()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            File.WriteAllText(Path.Combine(root, "a.jpg"), "a");
            File.WriteAllText(Path.Combine(root, "b.jpg"), "b");
        });
        var offline = fixture.SourceRoot + "-offline";
        await ExecuteAsync(fixture.Paths, "INSERT INTO albums (id, name, created_at_utc, updated_at_utc) VALUES ('album1', 'Kept', '2024-01-01T00:00:00Z', '2024-01-01T00:00:00Z');");
        var assetId = await fixture.AssetIdAsync("a.jpg");
        await ExecuteAsync(fixture.Paths, $"INSERT INTO album_assets (album_id, asset_id, added_at_utc) VALUES ('album1', '{assetId}', '2024-01-01T00:00:00Z');");

        Directory.Move(fixture.SourceRoot, offline);
        var gone = await fixture.ReconcileAsync();
        Assert.False(gone.IsAvailable);
        Assert.Equal(2, await ScalarAsync(fixture.Paths, "SELECT COUNT(*) FROM assets WHERE is_deleted = 0;"));
        Assert.Equal(1, await ScalarAsync(fixture.Paths, "SELECT COUNT(*) FROM album_assets;"));
        var report = await new LibraryHealthReportService().RunAsync(fixture.Paths);
        Assert.Equal(HealthStatus.Unavailable, report.Category(LibraryHealthReportService.FoldersKey)!.Status);

        // An empty folder in its place (unmounted drive, re-created folder) is not treated as "everything deleted".
        Directory.CreateDirectory(fixture.SourceRoot);
        var empty = await fixture.ReconcileAsync();
        Assert.False(empty.IsAvailable);
        Assert.Equal(0, await ScalarAsync(fixture.Paths, "SELECT COUNT(*) FROM assets WHERE source_state = 'Missing';"));
        Directory.Delete(fixture.SourceRoot);

        Directory.Move(offline, fixture.SourceRoot);
        var back = await fixture.ReconcileAsync();
        Assert.True(back.IsAvailable);
        Assert.Equal(2, back.PresentAssets);
        Assert.Equal(1, await ScalarAsync(fixture.Paths, "SELECT COUNT(*) FROM album_assets;"));
    }

    // 21 --------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Read_only_indexed_folder_is_indexed_and_never_written()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            WriteJpeg(Path.Combine(root, "ro.jpg"));
            File.SetAttributes(Path.Combine(root, "ro.jpg"), FileAttributes.ReadOnly);
        });
        try
        {
            var before = SnapshotFiles(fixture.SourceRoot);
            await fixture.ReconcileAsync();
            await using (var service = new ThumbnailService(fixture.Paths, options: new ThumbnailServiceOptions { EnableBacklog = false }))
            {
                await service.StartAsync();
                var update = await service.RequestAsync(await fixture.AssetIdAsync("ro.jpg"), ThumbnailVariant.Small, ThumbnailPriority.Visible)
                    .WaitAsync(TimeSpan.FromSeconds(60));
                Assert.Equal(ThumbnailStatus.Completed, update.Status);
            }

            await new SafeRepairService().ApplyAsync(fixture.Paths, Enum.GetValues<SafeRepairKind>());
            AssertSameFiles(before, SnapshotFiles(fixture.SourceRoot));
            Assert.True(File.GetAttributes(Path.Combine(fixture.SourceRoot, "ro.jpg")).HasFlag(FileAttributes.ReadOnly));
        }
        finally
        {
            File.SetAttributes(Path.Combine(fixture.SourceRoot, "ro.jpg"), FileAttributes.Normal);
        }
    }

    // 22, 23, 24 ------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Missing_corrupt_and_dead_thumbnails_are_requeued_and_regenerated()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            WriteJpeg(Path.Combine(root, "missing.jpg"));
            WriteJpeg(Path.Combine(root, "corrupt.jpg"));
            WriteJpeg(Path.Combine(root, "dead.jpg"));
        });
        var ids = new[] { "missing.jpg", "corrupt.jpg", "dead.jpg" }.ToDictionary(name => name, name => fixture.AssetIdAsync(name).Result);
        await using (var service = new ThumbnailService(fixture.Paths, options: new ThumbnailServiceOptions { EnableBacklog = false }))
        {
            await service.StartAsync();
            foreach (var id in ids.Values)
            {
                Assert.Equal(ThumbnailStatus.Completed, (await service.RequestAsync(id, ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(TimeSpan.FromSeconds(60))).Status);
            }
        }

        File.Delete(SmallThumbnailFile(fixture.Paths, await TextAsync(fixture.Paths, $"SELECT small_path FROM thumbnail_status WHERE asset_id = '{ids["missing.jpg"]}';")));
        await File.WriteAllTextAsync(SmallThumbnailFile(fixture.Paths, await TextAsync(fixture.Paths, $"SELECT small_path FROM thumbnail_status WHERE asset_id = '{ids["corrupt.jpg"]}';")), "not a jpeg");
        await ExecuteAsync(fixture.Paths, $"UPDATE thumbnail_status SET small_status = 'Running' WHERE asset_id = '{ids["dead.jpg"]}';");

        var report = await new LibraryHealthReportService().RunAsync(fixture.Paths, LibraryHealthOptions.Deep);
        var cache = report.Category(LibraryHealthReportService.CacheKey)!;
        Assert.Equal(HealthStatus.Repairable, cache.Status);
        Assert.DoesNotContain("Corrupted", cache.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(cache.SafeActions, action => action.Kind == SafeRepairKind.RequeueThumbnails && action.Count == 3);

        var repair = await new SafeRepairService().ApplyAsync(fixture.Paths, [SafeRepairKind.RequeueThumbnails]);
        Assert.True(repair.Succeeded);
        Assert.Equal(3, await ScalarAsync(fixture.Paths, "SELECT COUNT(*) FROM thumbnail_status WHERE small_status = 'Pending';"));

        await using (var service = new ThumbnailService(fixture.Paths, options: new ThumbnailServiceOptions { EnableBacklog = false }))
        {
            await service.StartAsync();
            foreach (var id in ids.Values)
            {
                Assert.Equal(ThumbnailStatus.Completed, (await service.RequestAsync(id, ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(TimeSpan.FromSeconds(60))).Status);
            }
        }

        var after = await new LibraryHealthReportService().RunAsync(fixture.Paths, LibraryHealthOptions.Deep);
        Assert.Equal(HealthStatus.Healthy, after.Category(LibraryHealthReportService.CacheKey)!.Status);
    }

    [Fact]
    public async Task Startup_recovery_returns_dead_processing_thumbnails_and_jobs_to_the_queue()
    {
        var paths = await CreateLibraryWithImportAsync(1);
        try
        {
            await ExecuteAsync(paths, "UPDATE thumbnail_status SET small_status = 'Running', medium_status = 'Running';");
            await ExecuteAsync(paths, "UPDATE jobs SET status = 'Running', updated_at_utc = strftime('%Y-%m-%dT%H:%M:%fZ', 'now');");
            var running = await ScalarAsync(paths, "SELECT COUNT(*) FROM jobs WHERE status = 'Running';");
            Assert.True(running > 0);

            var afterCleanClose = await new LibraryStartupRecoveryService().RunAsync(paths, PreviousShutdown.Clean);
            Assert.Equal(1, afterCleanClose.ThumbnailsRequeued);
            // A fresh Running job may belong to another process after a clean close; it is left alone.
            Assert.Equal(0, afterCleanClose.JobsRequeued);

            var afterCrash = await new LibraryStartupRecoveryService().RunAsync(paths, PreviousShutdown.Abnormal);
            Assert.Equal(running, afterCrash.JobsRequeued);
            Assert.Equal(0, await ScalarAsync(paths, "SELECT COUNT(*) FROM jobs WHERE status = 'Running';"));
            Assert.Equal(0, await ScalarAsync(paths, "SELECT COUNT(*) FROM thumbnail_status WHERE small_status = 'Running' OR medium_status = 'Running';"));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // 25 --------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Malformed_media_fails_in_a_bounded_way()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => File.WriteAllBytes(Path.Combine(root, "broken.jpg"), [0xFF, 0xD8, 0xFF, 0x00, 0x13, 0x37]));
        var id = await fixture.AssetIdAsync("broken.jpg");
        await using (var service = new ThumbnailService(fixture.Paths, options: new ThumbnailServiceOptions { EnableBacklog = false, MaxAttempts = 2 }))
        {
            await service.StartAsync();
            var statuses = new List<ThumbnailStatus>();
            for (var attempt = 0; attempt < 4; attempt++)
            {
                statuses.Add((await service.RequestAsync(id, ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(TimeSpan.FromSeconds(60))).Status);
            }

            Assert.Equal(ThumbnailStatus.Failed, statuses[^1]);
            Assert.True((await new ThumbnailStateStore(fixture.Paths).GetAsync(id, ThumbnailVariant.Small))!.Attempts <= 2);
        }

        // Metadata: an asset whose job failed is not queued again by the health repair (no endless retry loop).
        await ExecuteAsync(fixture.Paths, $"INSERT INTO jobs (id, job_type, asset_id, status, priority, attempt_count, last_error, created_at_utc, updated_at_utc) VALUES ('j1', 'ExtractMetadata', '{id}', 'Failed', 0, 3, 'unreadable', '2024-01-01T00:00:00Z', '2024-01-01T00:00:00Z');");
        await ExecuteAsync(fixture.Paths, $"UPDATE jobs SET status = 'Failed', attempt_count = 3 WHERE asset_id = '{id}' AND job_type = 'ExtractMetadata';");
        var queries = new CatalogHealthQueries(fixture.Paths);
        var before = await ScalarAsync(fixture.Paths, $"SELECT COUNT(*) FROM jobs WHERE asset_id = '{id}' AND job_type = 'ExtractMetadata';");
        for (var round = 0; round < 3; round++)
        {
            await queries.QueueMissingMetadataAsync(500);
            await new SafeRepairService().ApplyAsync(fixture.Paths, [SafeRepairKind.QueueMissingMetadata, SafeRepairKind.ResetDeadJobs]);
        }

        Assert.Equal(before, await ScalarAsync(fixture.Paths, $"SELECT COUNT(*) FROM jobs WHERE asset_id = '{id}' AND job_type = 'ExtractMetadata';"));
        Assert.Equal(0, await ScalarAsync(fixture.Paths, $"SELECT COUNT(*) FROM jobs WHERE asset_id = '{id}' AND status <> 'Failed';"));
    }

    // 26, 27 ----------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Live_photo_with_missing_motion_or_still_is_reported_and_never_repaired()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            File.WriteAllText(Path.Combine(root, "IMG_1.HEIC"), "still1");
            File.WriteAllText(Path.Combine(root, "IMG_1.MOV"), "motion1");
            File.WriteAllText(Path.Combine(root, "IMG_2.HEIC"), "still2");
            File.WriteAllText(Path.Combine(root, "IMG_2.MOV"), "motion2");
        });
        async Task PairAsync(string pairId, string still, string motion)
            => await ExecuteAsync(fixture.Paths, $"""
                INSERT INTO live_photos (id, still_asset_id, motion_asset_id, pairing_method, pairing_confidence_score, status, created_at_utc, updated_at_utc)
                VALUES ('{pairId}', '{await fixture.AssetIdAsync(still)}', '{await fixture.AssetIdAsync(motion)}', 'Test', 100, 'Complete', '2024-01-01T00:00:00Z', '2024-01-01T00:00:00Z');
                """);
        // T106: the walk paired them by name already; this test sets its own pairs.
        await ExecuteAsync(fixture.Paths, "DELETE FROM live_photos;");
        await PairAsync("p1", "IMG_1.HEIC", "IMG_1.MOV");
        await PairAsync("p2", "IMG_2.HEIC", "IMG_2.MOV");
        File.Delete(Path.Combine(fixture.SourceRoot, "IMG_1.MOV"));
        File.Delete(Path.Combine(fixture.SourceRoot, "IMG_2.HEIC"));
        await fixture.ReconcileAsync();
        var filesBefore = SnapshotFiles(fixture.SourceRoot);

        var counts = await new CatalogHealthQueries(fixture.Paths).CountLivePhotoIssuesAsync();
        var report = await new LibraryHealthReportService().RunAsync(fixture.Paths);
        var live = report.Category(LibraryHealthReportService.LivePhotosKey)!;

        Assert.Equal(1, counts.CompleteWithMotionFileMissing);
        Assert.Equal(1, counts.CompleteWithStillFileMissing);
        Assert.NotEqual(HealthStatus.Healthy, live.Status);
        Assert.Empty(live.SafeActions);
        await new SafeRepairService().ApplyAsync(fixture.Paths, Enum.GetValues<SafeRepairKind>());
        Assert.Equal(2, await ScalarAsync(fixture.Paths, "SELECT COUNT(*) FROM live_photos;"));
        AssertSameFiles(filesBefore, SnapshotFiles(fixture.SourceRoot));
        Assert.False(File.Exists(Path.Combine(fixture.SourceRoot, "IMG_1.MOV")));
    }

    // 28 --------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Trash_relationships_are_checked_and_repair_only_touches_empty_records()
    {
        var paths = await CreateLibraryWithImportAsync(2);
        try
        {
            var assetId = await TextAsync(paths, "SELECT id FROM assets ORDER BY id LIMIT 1;");
            await new TrashService().MoveToTrashAsync(paths, assetId);
            await ExecuteAsync(paths, "PRAGMA foreign_keys = OFF; INSERT INTO trash_items (id, asset_id, deleted_at_utc) VALUES ('orphan', 'no-such-asset', '2024-01-01T00:00:00Z');");
            var originals = SnapshotFiles(paths.Originals);

            var report = await new LibraryHealthReportService().RunAsync(paths);
            var trash = report.Category(LibraryHealthReportService.TrashKey)!;
            Assert.Equal(HealthStatus.Repairable, trash.Status);

            await new SafeRepairService().ApplyAsync(paths, [SafeRepairKind.RemoveOrphanTrashRecords]);

            Assert.Equal(0, await ScalarAsync(paths, "SELECT COUNT(*) FROM trash_items WHERE id = 'orphan';"));
            Assert.Equal(1, await ScalarAsync(paths, $"SELECT COUNT(*) FROM trash_items WHERE asset_id = '{assetId}';"));
            Assert.Equal(1, await ScalarAsync(paths, $"SELECT is_deleted FROM assets WHERE id = '{assetId}';"));
            AssertSameFiles(originals, SnapshotFiles(paths.Originals));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Crash_during_permanent_delete_is_repeatable_and_never_touches_other_originals()
    {
        var paths = await CreateLibraryWithImportAsync(2);
        try
        {
            var ids = await ListAsync(paths, "SELECT id FROM assets ORDER BY id;");
            await new TrashService().MoveToTrashAsync(paths, ids[0]);
            var keptOriginal = Path.Combine(paths.Root, (await TextAsync(paths, $"SELECT library_path FROM assets WHERE id = '{ids[1]}';")).Replace('/', Path.DirectorySeparatorChar));
            var keptHash = Sha256(keptOriginal);
            var deletedOriginal = Path.Combine(paths.Root, (await TextAsync(paths, $"SELECT library_path FROM assets WHERE id = '{ids[0]}';")).Replace('/', Path.DirectorySeparatorChar));

            // The file went away but the catalog update never happened (process died in between).
            File.Delete(deletedOriginal);
            await new TrashService().PermanentlyDeleteAsync(paths, ids[0], confirmPermanentDelete: true);
            await new SafeRepairService().ApplyAsync(paths, Enum.GetValues<SafeRepairKind>());

            Assert.Equal(keptHash, Sha256(keptOriginal));
            Assert.Equal(1, await ScalarAsync(paths, $"SELECT COUNT(*) FROM assets WHERE id = '{ids[1]}' AND is_deleted = 0;"));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // 29, 30 ----------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Disk_full_while_staging_reports_not_enough_space_and_imports_nothing()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = CreateSourceFolder(2);
        try
        {
            var executor = new FolderImportExecutor(copyFile: async (from, to, token) =>
            {
                await File.WriteAllTextAsync(to, "par", token);
                throw StorageErrors.CreateDiskFullException();
            });

            var result = await executor.PlanAndExecuteAsync(paths, source);

            Assert.Equal(0, result.ImportedCount);
            Assert.Equal(2, result.FailedCount);
            Assert.All(result.Errors, error => Assert.Equal("DISK_FULL", error.ErrorCode));
            Assert.All(result.Errors, error => Assert.Contains("Not enough disk space", error.Message, StringComparison.Ordinal));
            Assert.Equal(0, await ScalarAsync(paths, "SELECT COUNT(*) FROM assets;"));
            Assert.Empty(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Disk_full_during_the_catalog_write_moves_the_file_back_and_reports_no_success()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = CreateSourceFolder(1);
        try
        {
            var executor = new FolderImportExecutor(finalizationFaultHook: stage => stage == "moved" ? throw new SqliteException("database or disk is full", 13) : Task.CompletedTask);

            var result = await executor.PlanAndExecuteAsync(paths, source);

            Assert.Equal(0, result.ImportedCount);
            var error = Assert.Single(result.Errors);
            Assert.Equal("DISK_FULL", error.ErrorCode);
            Assert.Equal(0, await ScalarAsync(paths, "SELECT COUNT(*) FROM assets;"));
            Assert.Empty(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));
            Assert.Equal(0, (await new ImportRecoveryService().RecoverAsync(paths)).CompletedFromDestination);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    // 31 --------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Read_only_catalog_is_reported_as_read_only_not_as_damage()
    {
        var paths = await CreateLibraryWithImportAsync(1);
        try
        {
            File.SetAttributes(paths.DatabaseFile, FileAttributes.ReadOnly);
            var assessment = await new CatalogRecoveryService().AssessAsync(paths, PreviousShutdown.Abnormal);
            Assert.NotEqual(LibraryOpenState.NeedsRecovery, assessment.State);

            // Writing either fails with a clear access message, or (when running as an administrator that ignores the
            // attribute) succeeds; it never reports damage.
            try
            {
                await ExecuteAsync(paths, "UPDATE library_info SET last_opened_at_utc = 'x';");
            }
            catch (SqliteException ex)
            {
                Assert.True(StorageErrors.IsAccessDenied(ex), ex.Message);
                Assert.Equal(StorageErrors.AccessDeniedMessage, StorageErrors.Describe(ex));
            }

            Assert.True(StorageErrors.IsAccessDenied(new SqliteException("attempt to write a readonly database", 8)));
            Assert.True(StorageErrors.IsAccessDenied(new UnauthorizedAccessException()));
        }
        finally
        {
            File.SetAttributes(paths.DatabaseFile, FileAttributes.Normal);
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // 32 --------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Second_instance_cannot_open_the_library_while_it_is_open()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            using var first = new LibrarySessionService().Begin(paths);

            var error = Assert.Throws<LibraryInUseException>(() => new LibrarySessionService().Begin(paths));
            Assert.Contains("already open in another Pearl Photos window", error.Message, StringComparison.Ordinal);

            first.CloseCleanly();
            using var afterClose = new LibrarySessionService().Begin(paths);
            Assert.Equal(PreviousShutdown.Clean, afterClose.PreviousShutdown);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Same_process_reopening_shares_one_session()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var first = LibrarySessionRegistry.Acquire(paths);
            var second = LibrarySessionRegistry.Acquire(paths);
            Assert.Same(first, second);
            LibrarySessionRegistry.Release(paths);
            Assert.Throws<LibraryInUseException>(() => new LibrarySessionService().Begin(paths));
            LibrarySessionRegistry.Release(paths);
            using var next = new LibrarySessionService().Begin(paths);
            Assert.Equal(PreviousShutdown.Clean, next.PreviousShutdown);
        }
        finally
        {
            LibrarySessionRegistry.Close(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // 33, 34 ----------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Staging_cleanup_removes_only_pearl_leftovers_and_keeps_everything_unknown()
    {
        var paths = await CreateLibraryWithImportAsync(1);
        var outside = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var sessionId = await TextAsync(paths, "SELECT id FROM import_sessions LIMIT 1;");
            var itemId = await TextAsync(paths, "SELECT id FROM import_session_items LIMIT 1;");
            var sessionDir = Path.Combine(paths.Staging, sessionId);
            Directory.CreateDirectory(sessionDir);
            var leftover = Path.Combine(sessionDir, itemId + ".jpg");
            await File.WriteAllTextAsync(leftover, "leftover");
            var unknownInSession = Path.Combine(sessionDir, "notes.txt");
            await File.WriteAllTextAsync(unknownInSession, "keep");
            var unknownFolder = Path.Combine(paths.Staging, "Pictures");
            Directory.CreateDirectory(unknownFolder);
            await File.WriteAllTextAsync(Path.Combine(unknownFolder, "family.jpg"), "keep");
            var loose = Path.Combine(paths.Staging, "loose.jpg");
            await File.WriteAllTextAsync(loose, "keep");

            // A link planted in Staging that points at a user folder is never followed.
            Directory.CreateDirectory(outside);
            await File.WriteAllTextAsync(Path.Combine(outside, "precious.jpg"), "precious");
            var link = Path.Combine(paths.Staging, "link-to-pictures");
            var linked = TryCreateDirectoryLink(link, outside);

            var report = await new StagingRecoveryService().ScanAsync(paths);
            Assert.Equal(1, report.Count(StagingEntryKind.SafeToClean));

            var removed = await new StagingRecoveryService().CleanSafeAsync(paths);
            await new SafeRepairService().ApplyAsync(paths, Enum.GetValues<SafeRepairKind>());

            Assert.Equal(1, removed);
            Assert.False(File.Exists(leftover));
            Assert.True(File.Exists(unknownInSession));
            Assert.True(File.Exists(Path.Combine(unknownFolder, "family.jpg")));
            Assert.True(File.Exists(loose));
            Assert.True(File.Exists(Path.Combine(outside, "precious.jpg")));
            if (linked)
            {
                Assert.True(Directory.Exists(link));
            }
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(outside);
        }
    }

    [Fact]
    public async Task Orphan_thumbnail_cleanup_stays_inside_the_thumbnail_cache()
    {
        var paths = await CreateLibraryWithImportAsync(1);
        try
        {
            Directory.CreateDirectory(Path.Combine(paths.ThumbnailCache, "small", "ab"));
            var orphan = Path.Combine(paths.ThumbnailCache, "small", "ab", "0123456789abcdef0123456789abcdef_0123456789ab.jpg");
            await File.WriteAllBytesAsync(orphan, [0xFF, 0xD8, 0xFF, 0xE0]);
            var notAThumbnail = Path.Combine(paths.ThumbnailCache, "readme.txt");
            await File.WriteAllTextAsync(notAThumbnail, "keep");
            var originals = SnapshotFiles(paths.Originals);

            var report = await new LibraryHealthReportService().RunAsync(paths, LibraryHealthOptions.Deep);
            Assert.Contains(report.SafeActions, action => action.Kind == SafeRepairKind.RemoveOrphanThumbnails);
            await new SafeRepairService().ApplyAsync(paths, [SafeRepairKind.RemoveOrphanThumbnails]);

            Assert.False(File.Exists(orphan));
            Assert.True(File.Exists(notAThumbnail));
            AssertSameFiles(originals, SnapshotFiles(paths.Originals));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // 35 --------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Legacy_thumbnail_jobs_stay_retired_through_every_recovery_path()
    {
        var paths = await CreateLibraryWithImportAsync(1);
        try
        {
            var assetId = await TextAsync(paths, "SELECT id FROM assets LIMIT 1;");
            var old = "2020-01-01T00:00:00Z";
            await ExecuteAsync(paths, $"""
                INSERT INTO jobs (id, job_type, asset_id, status, priority, attempt_count, last_error, created_at_utc, updated_at_utc) VALUES
                ('legacy1', 'GenerateSmallThumbnail', '{assetId}', 'Running', 0, 0, NULL, '{old}', '{old}'),
                ('legacy2', 'GenerateMediumThumbnail', '{assetId}', 'Pending', 0, 0, NULL, '{old}', '{old}');
                """);

            await new LibraryStartupRecoveryService().RunAsync(paths, PreviousShutdown.Abnormal);
            await new SafeRepairService().ApplyAsync(paths, Enum.GetValues<SafeRepairKind>());
            await new JobRepository(paths).RecoverInterruptedAsync(TimeSpan.Zero);

            Assert.Equal(2, await ScalarAsync(paths, "SELECT COUNT(*) FROM jobs WHERE id IN ('legacy1', 'legacy2') AND status = 'Cancelled';"));
            var report = await new LibraryHealthReportService().RunAsync(paths);
            Assert.DoesNotContain("still open", string.Join(" ", report.Category(LibraryHealthReportService.BackgroundKey)!.Details), StringComparison.Ordinal);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // 36 --------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task User_originals_are_unchanged_after_every_automatic_repair()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            WriteJpeg(Path.Combine(root, "indexed.jpg"));
            File.WriteAllText(Path.Combine(root, "IMG_9.MOV"), "motion");
        });
        var source = CreateSourceFolder(2);
        try
        {
            await new FolderImportExecutor().PlanAndExecuteAsync(fixture.Paths, source);
            await new FolderImportExecutor(finalizationFaultHook: CrashAfterMove(fixture.Paths)).PlanAndExecuteAsync(fixture.Paths, CreateSourceFolder(1, source + "-b"));
            await new CatalogBackupService().CreateAsync(fixture.Paths, CatalogBackupKind.Manual);

            // Every kind of problem the repairs handle.
            await ExecuteAsync(fixture.Paths, "UPDATE thumbnail_status SET small_status = 'Running';");
            await ExecuteAsync(fixture.Paths, "UPDATE jobs SET status = 'Running', updated_at_utc = '2020-01-01T00:00:00Z';");
            await ExecuteAsync(fixture.Paths, "PRAGMA foreign_keys = OFF; INSERT INTO trash_items (id, asset_id, deleted_at_utc) VALUES ('orphan', 'none', '2024-01-01T00:00:00Z');");
            Directory.CreateDirectory(Path.Combine(fixture.Paths.ThumbnailCache, "zz"));
            await File.WriteAllBytesAsync(Path.Combine(fixture.Paths.ThumbnailCache, "zz", "0123456789abcdef0123456789abcdef_0123456789ab.jpg"), [0xFF, 0xD8, 0xFF]);
            await File.WriteAllTextAsync(Path.Combine(fixture.Paths.DatabaseBackups, CatalogBackupService.TempPrefix + "old.tmp"), "x");
            File.SetLastWriteTimeUtc(Path.Combine(fixture.Paths.DatabaseBackups, CatalogBackupService.TempPrefix + "old.tmp"), DateTime.UtcNow.AddHours(-2));

            var userFiles = SnapshotFiles(fixture.SourceRoot);
            var importSources = SnapshotFiles(source);
            // Managed originals may gain the file recovery completes; none may change or disappear.
            var managedBefore = SnapshotFiles(fixture.Paths.Originals);

            await new LibraryStartupRecoveryService().RunAsync(fixture.Paths, PreviousShutdown.Abnormal);
            var report = await new LibraryHealthReportService().RunAsync(fixture.Paths, LibraryHealthOptions.Deep with { VerifyManagedOriginalHashes = true });
            Assert.All(report.Categories, category => Assert.DoesNotContain("delete original", category.Summary, StringComparison.OrdinalIgnoreCase));
            var repair = await new SafeRepairService().ApplyAsync(fixture.Paths, SafeRepairService.Plan(report).Select(action => action.Kind).ToList());
            Assert.True(repair.Succeeded, string.Join("; ", repair.Outcomes.Select(outcome => outcome.Error)));
            await new SafeRepairService().ApplyAsync(fixture.Paths, Enum.GetValues<SafeRepairKind>());
            await new StagingRecoveryService().CleanSafeAsync(fixture.Paths);

            AssertSameFiles(userFiles, SnapshotFiles(fixture.SourceRoot));
            AssertSameFiles(importSources, SnapshotFiles(source));
            var managedAfter = SnapshotFiles(fixture.Paths.Originals);
            foreach (var (path, hash) in managedBefore)
            {
                Assert.True(managedAfter.TryGetValue(path, out var now), $"Managed original disappeared: {path}");
                Assert.Equal(hash, now);
            }

            Assert.Equal(0, await ScalarAsync(fixture.Paths, "SELECT COUNT(*) FROM assets WHERE deleted_permanently_at_utc IS NOT NULL;"));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(source);
            TestLibraryFactory.DeleteTempLibrary(source + "-b");
        }
    }

    // Extra safety: relink and manifest -------------------------------------------------------------------------------
    [Fact]
    public async Task Relink_accepts_the_same_folder_elsewhere_and_refuses_an_empty_or_different_folder()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            Directory.CreateDirectory(Path.Combine(root, "2024"));
            File.WriteAllText(Path.Combine(root, "2024", "a.jpg"), "aaaa");
            File.WriteAllText(Path.Combine(root, "b.jpg"), "bbbbbb");
        });
        var moved = fixture.SourceRoot + "-offline";
        var empty = fixture.SourceRoot + "-empty";
        var other = fixture.SourceRoot + "-other";
        try
        {
            Directory.Move(fixture.SourceRoot, moved);
            Directory.CreateDirectory(empty);
            Directory.CreateDirectory(other);
            File.WriteAllText(Path.Combine(other, "b.jpg"), "different size");
            var validator = new LibraryRootRelinkValidator();

            Assert.Equal(RelinkConfidence.None, (await validator.AssessAsync(fixture.Paths, fixture.Folder.Id, empty)).Confidence);
            Assert.Equal(RelinkConfidence.None, (await validator.AssessAsync(fixture.Paths, fixture.Folder.Id, other)).Confidence);
            Assert.Equal(RelinkConfidence.None, (await validator.AssessAsync(fixture.Paths, fixture.Folder.Id, fixture.Paths.Originals)).Confidence);
            await Assert.ThrowsAsync<InvalidOperationException>(() => validator.RelinkAsync(fixture.Paths, fixture.Folder.Id, other, confirmedByUser: true));

            var assessment = await validator.AssessAsync(fixture.Paths, fixture.Folder.Id, moved);
            Assert.Equal(RelinkConfidence.High, assessment.Confidence);
            var assetsBefore = await ListAsync(fixture.Paths, "SELECT id FROM assets ORDER BY id;");
            var (folder, _) = await validator.RelinkAsync(fixture.Paths, fixture.Folder.Id, moved, confirmedByUser: false);
            var result = await new LibraryRootReconciler().ReconcileAsync(fixture.Paths, folder.Id);

            Assert.True(result.IsAvailable);
            Assert.Equal(0, result.Added);
            Assert.Equal(assetsBefore, await ListAsync(fixture.Paths, "SELECT id FROM assets ORDER BY id;"));
        }
        finally
        {
            if (Directory.Exists(moved) && !Directory.Exists(fixture.SourceRoot))
            {
                Directory.Move(moved, fixture.SourceRoot);
            }

            TestLibraryFactory.DeleteTempLibrary(empty);
            TestLibraryFactory.DeleteTempLibrary(other);
        }
    }

    [Fact]
    public async Task Catalog_manifest_has_versions_counts_and_checksum_but_no_private_paths()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => File.WriteAllText(Path.Combine(root, "a.jpg"), "a"));
        await new CatalogBackupService().CreateAsync(fixture.Paths, CatalogBackupKind.Manual);
        var output = Path.Combine(fixture.Paths.Logs, "manifest.json");

        await new CatalogManifestExporter().ExportAsync(fixture.Paths, output);
        var json = await File.ReadAllTextAsync(output);

        Assert.Contains("\"manifest_version\": 1", json, StringComparison.Ordinal);
        Assert.Contains("\"schema_version\"", json, StringComparison.Ordinal);
        Assert.Contains("\"library_id\"", json, StringComparison.Ordinal);
        Assert.Contains("\"catalog_sha256\"", json, StringComparison.Ordinal);
        Assert.Contains("\"backups\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain(Path.GetFileName(fixture.SourceRoot), json, StringComparison.Ordinal);
        Assert.DoesNotContain("a.jpg", json, StringComparison.Ordinal);

        var withPaths = await new CatalogManifestExporter().BuildAsync(fixture.Paths, includePaths: true);
        Assert.Contains(withPaths.Roots, root => root.Path is not null);
    }

    // Helpers ---------------------------------------------------------------------------------------------------------

    public enum FailPoint
    {
        BeforeChanges,
        HalfwayThrough,
        BeforeVersionRecorded
    }

    private sealed class InjectedFailureMigration(int version, FailPoint failPoint) : IDatabaseMigration
    {
        public int Version => version;

        public string Name => "Injected failure";

        public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
        {
            if (failPoint == FailPoint.BeforeChanges)
            {
                throw new InvalidOperationException("Injected failure before any change.");
            }

            await using (var create = connection.CreateCommand())
            {
                create.Transaction = transaction;
                create.CommandText = "CREATE TABLE injected_table (id TEXT PRIMARY KEY); ALTER TABLE assets ADD COLUMN injected_column TEXT NULL;";
                await create.ExecuteNonQueryAsync(cancellationToken);
            }

            if (failPoint == FailPoint.HalfwayThrough)
            {
                throw new InvalidOperationException("Injected failure halfway through.");
            }

            await using (var more = connection.CreateCommand())
            {
                more.Transaction = transaction;
                more.CommandText = "CREATE INDEX injected_index ON injected_table(id); UPDATE assets SET injected_column = 'x';";
                await more.ExecuteNonQueryAsync(cancellationToken);
            }

            // BeforeVersionRecorded: every change is done, the schema_migrations row is not yet written.
            throw new InvalidOperationException("Injected failure before the schema version is recorded.");
        }
    }

    private static async Task<LibraryPaths> CreateLibraryWithImportAsync(int files)
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = CreateSourceFolder(files);
        try
        {
            var result = await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);
            Assert.Equal(files, result.ImportedCount);
            return paths;
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    private static string CreateSourceFolder(int files, string? path = null)
    {
        var source = path ?? TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(source);
        for (var index = 0; index < files; index++)
        {
            File.WriteAllText(Path.Combine(source, $"photo{index}.jpg"), $"photo content {index} {Guid.NewGuid():N}");
        }

        return source;
    }

    /// <summary>
    /// Simulates the process dying right after the staged file reached its destination: the catalog commit never runs
    /// and the file cannot be moved back (something now occupies its staging name).
    /// </summary>
    private static Func<string, Task> CrashAfterMove(LibraryPaths paths)
    {
        var staged = new List<string>();
        return stage =>
        {
            if (stage == "planned")
            {
                staged.Clear();
                staged.AddRange(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));
                return Task.CompletedTask;
            }

            if (stage == "moved")
            {
                foreach (var path in staged.Where(path => !File.Exists(path)))
                {
                    File.WriteAllText(path, "");
                }

                throw new IOException("Simulated crash after the move.");
            }

            return Task.CompletedTask;
        };
    }

    private static void CorruptPagesAfterHeader(string databaseFile)
    {
        using var stream = new FileStream(databaseFile, FileMode.Open, FileAccess.ReadWrite);
        var header = new byte[18];
        stream.ReadExactly(header);
        var pageSize = (header[16] << 8) | header[17];
        pageSize = pageSize == 1 ? 65536 : pageSize;
        var garbage = new byte[stream.Length - pageSize];
        new Random(42).NextBytes(garbage);
        stream.Position = pageSize;
        stream.Write(garbage);
    }

    private static void WriteJpeg(string path)
    {
        using var image = new MagickImage(MagickColors.CornflowerBlue, 320, 240);
        image.Format = MagickFormat.Jpeg;
        image.Write(path);
    }

    private static string SmallThumbnailFile(LibraryPaths paths, string relative)
        => Path.Combine(paths.Root, relative.Replace('/', Path.DirectorySeparatorChar));

    private static bool TryCreateDirectoryLink(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private static Dictionary<string, string> SnapshotFiles(string root)
        => Directory.Exists(root)
            ? Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .ToDictionary(path => Path.GetRelativePath(root, path), Sha256, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);

    private static void AssertSameFiles(Dictionary<string, string> before, Dictionary<string, string> after)
    {
        Assert.Equal(before.Keys.Order(StringComparer.Ordinal), after.Keys.Order(StringComparer.Ordinal));
        foreach (var (path, hash) in before)
        {
            Assert.Equal(hash, after[path]);
        }
    }

    private static string Sha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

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

    private static async Task<string> TextAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(await command.ExecuteScalarAsync()) ?? "";
    }

    private static async Task<List<string>> ListAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var values = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }
}
