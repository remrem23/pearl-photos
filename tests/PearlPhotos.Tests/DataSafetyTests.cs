using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T90: the data-loss findings of the T85 review. Each test reproduces what went wrong before the fix.
/// </summary>
[Trait("Category", "Slow")]
public sealed class DataSafetyTests
{
    // Finding 1: restoring the oldest of five "Before restore" copies removed that very copy first.
    [Fact]
    public async Task Restoring_the_oldest_before_restore_copy_keeps_it_and_restores_it()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var backups = new CatalogBackupService();
            var copies = new List<CatalogBackupFile>();
            for (var index = 0; index < 5; index++)
            {
                await ExecuteAsync(paths.DatabaseFile, $"INSERT INTO albums (id, name, created_at_utc, updated_at_utc) VALUES ('a{index}', 'A{index}', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');");
                copies.Add(await backups.CreateAsync(paths, CatalogBackupKind.BeforeRestore));
            }

            var oldest = backups.List(paths).Where(file => file.Kind == CatalogBackupKind.BeforeRestore).Last();
            Assert.Equal(copies[0].Path, oldest.Path);

            var restore = await new CatalogRecoveryService().RestoreChosenAsync(paths, oldest.Path);

            Assert.True(File.Exists(oldest.Path));
            Assert.True(File.Exists(restore.BeforeRestore.Path));
            Assert.Equal(1, await ScalarAsync(paths.DatabaseFile, "SELECT COUNT(*) FROM albums;"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // Finding 7: with the clock behind, a new copy sorted as the oldest and its own rotation removed it at once; with five
    // "Before update" copies the migration then stopped because its backup "disappeared after it was written".
    [Fact]
    public async Task A_new_backup_is_never_removed_by_its_own_rotation_when_the_clock_is_behind()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var made = await new CatalogBackupService().CreateAsync(paths, CatalogBackupKind.Manual);
            var ahead = DateTime.UtcNow.AddMinutes(30);
            for (var index = 0; index < 5; index++)
            {
                File.Copy(made.Path, Path.Combine(paths.DatabaseBackups, $"pre_migration_v1_to_v2_{ahead.AddSeconds(index):yyyyMMdd_HHmmss}.sqlite"));
            }

            var created = await new CatalogBackupService().CreateAsync(paths, CatalogBackupKind.PreMigration, "v17_to_v18");

            Assert.True(File.Exists(created.Path));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // Finding 7: a copy named with a clock that was far ahead stayed "newest" for ever and the weekly copies stopped.
    [Fact]
    public async Task A_copy_named_in_the_future_does_not_stop_the_weekly_copies()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var made = await new CatalogBackupService().CreateAsync(paths, CatalogBackupKind.Manual);
            var future = Path.Combine(paths.DatabaseBackups, "library_20991231_120000.sqlite");
            File.Move(made.Path, future);
            File.SetLastWriteTimeUtc(future, DateTime.UtcNow.AddDays(-10));

            var listed = Assert.Single(new CatalogBackupService().List(paths));
            Assert.True(listed.TimeUnknown);
            Assert.True(listed.CreatedAtUtc <= DateTimeOffset.UtcNow);
            Assert.True(new AutomaticCatalogBackup().IsDue(paths));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // Finding 2: publish-dev.ps1 removed whatever -ArtifactRoot named under artifacts, the owner's library included.
    [Fact]
    public void The_publish_script_refuses_artifacts_the_owner_library_and_neighbours()
    {
        var repo = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var artifacts = Path.Combine(repo, "artifacts");
            var owner = Path.Combine(artifacts, "design-qa-h57");
            Directory.CreateDirectory(owner);
            File.WriteAllText(Path.Combine(owner, "library_manifest.json"), "{}");
            Directory.CreateDirectory(Path.Combine(repo, "artifacts-old"));

            foreach (var target in new[] { artifacts, owner, Path.Combine(owner, "Desktop"), Path.Combine(repo, "artifacts-old"), repo })
            {
                Assert.NotEqual("", RunSafety(repo, target, remove: false));
            }

            // A library inside the parts a publish replaces is refused too.
            var gate = Path.Combine(artifacts, "gate-build", "publish");
            Directory.CreateDirectory(Path.Combine(gate, "Desktop", "Lib", "Database"));
            File.WriteAllText(Path.Combine(gate, "Desktop", "Lib", "Database", "library.sqlite"), "x");
            Assert.NotEqual("", RunSafety(repo, gate, remove: false));

            Assert.True(File.Exists(Path.Combine(owner, "library_manifest.json")));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(repo);
        }
    }

    [Fact]
    public void The_publish_script_removes_only_its_own_output_and_keeps_the_folder()
    {
        var repo = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var dev = Path.Combine(repo, "artifacts", "PearlPhotos-dev-win-x64");
            Directory.CreateDirectory(Path.Combine(dev, "Desktop"));
            Directory.CreateDirectory(Path.Combine(dev, "Cli"));
            File.WriteAllText(Path.Combine(dev, "Desktop", "PearlPhotos.Desktop.exe"), "old");
            File.WriteAllText(Path.Combine(dev, "Cli", "PearlPhotos.App.exe"), "old");
            File.WriteAllText(Path.Combine(dev, "README_RUN.md"), "old");
            Directory.CreateDirectory(Path.Combine(dev, "My library"));
            File.WriteAllText(Path.Combine(dev, "My library", "library_manifest.json"), "{}");

            Assert.Equal("", RunSafety(repo, dev, remove: true));

            Assert.False(Directory.Exists(Path.Combine(dev, "Desktop")));
            Assert.False(Directory.Exists(Path.Combine(dev, "Cli")));
            Assert.False(File.Exists(Path.Combine(dev, "README_RUN.md")));
            Assert.True(File.Exists(Path.Combine(dev, "My library", "library_manifest.json")));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(repo);
        }
    }

    // Finding 3: the iPhone import folder was not checked against the library and the other folders.
    [Fact]
    public async Task The_iphone_import_folder_may_not_lie_inside_the_library_or_another_folder()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var photos = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(photos);
            var service = new LibraryFolderService();
            await service.AddOrReactivateAsync(paths, photos);

            // D40 (T135): only Pearl's own folders in the library and the library's folder itself are refused; the
            // person's folder inside the library's folder may take imports.
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.AddOrReactivateAsync(paths, paths.Root, LibraryFolderKind.IPhoneImportDestination, makeDefaultImportDestination: true));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.AddOrReactivateAsync(paths, Path.Combine(paths.ThumbnailCache, "iPhone"), LibraryFolderKind.IPhoneImportDestination, makeDefaultImportDestination: true));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.AddOrReactivateAsync(paths, Path.Combine(photos, "iPhone"), LibraryFolderKind.IPhoneImportDestination, makeDefaultImportDestination: true));

            // A destination an earlier build saved inside one of Pearl's own folders is refused before each import.
            var now = DateTimeOffset.UtcNow;
            await new LibraryFolderRepository(paths).UpsertAsync(new LibraryFolder(
                AssetId.New().Value, "iPhone", LibraryPathKeys.NormalizeRoot(Path.Combine(paths.Trash, "iPhone")), LibraryFolderKind.IPhoneImportDestination,
                IsActive: true, IsDefaultImportDestination: true, now, now));
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.ResolveImportDestinationAsync(paths, null, null));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(photos);
        }
    }

    // Finding 3 (b): "remove unused thumbnails" removed any .jpg inside the cache folder, a person's photo too.
    [Fact]
    public async Task Removing_unused_thumbnails_never_touches_a_photo_with_its_own_name()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var photo = Path.Combine(paths.ThumbnailCache, "iPhone", "IMG_0001.jpg");
            var unused = Path.Combine(paths.ThumbnailCache, "v3", "small", "ab", "ab0123456789abcdef0123456789abcd_0123456789ab.jpg");
            Directory.CreateDirectory(Path.GetDirectoryName(photo)!);
            Directory.CreateDirectory(Path.GetDirectoryName(unused)!);
            File.WriteAllBytes(photo, [0xFF, 0xD8, 0xFF]);
            File.WriteAllBytes(unused, [0xFF, 0xD8, 0xFF]);

            var orphans = LibraryHealthReportService.FindOrphanThumbnails(paths, []);

            Assert.Equal(Path.GetFullPath(unused), Path.GetFullPath(Assert.Single(orphans)));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // Finding 6: a catalog from before v8 lacks the tables of later migrations and was called damaged before it could be
    // migrated, so it never opened (and its backups were skipped as invalid).
    [Fact]
    public async Task A_catalog_of_an_earlier_version_is_not_damaged_and_is_migrated()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            await new LibraryManifestService().CreateManifestAsync(paths);
            var early = new DatabaseMigrationRunner(LibraryDatabaseService.CurrentMigrations.Take(2).ToList());
            await new LibraryDatabaseService(new SqliteConnectionFactory(), early).InitializeAsync(paths);
            Assert.Equal(0, await ScalarAsync(paths.DatabaseFile, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'library_folders';"));

            var assessment = await new CatalogRecoveryService().AssessAsync(paths, PreviousShutdown.Clean);
            Assert.Equal(LibraryOpenState.Ready, assessment.State);

            await new LibraryDatabaseService().InitializeAsync(paths);
            Assert.Equal(LibraryDatabaseService.LatestSchemaVersion, await ScalarAsync(paths.DatabaseFile, "SELECT MAX(version) FROM schema_migrations;"));
            Assert.True((await new LibraryDatabaseService().ValidateAsync(paths)).IsValid);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // Finding 11 (T90 item 7): a catalog written by a newer Pearl was opened as if it were current.
    [Fact]
    public async Task A_catalog_from_a_newer_pearl_is_refused_and_left_unchanged()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var newer = LibraryDatabaseService.LatestSchemaVersion + 1;
            await ExecuteAsync(paths.DatabaseFile, $"INSERT INTO schema_migrations (version, name, applied_at_utc) VALUES ({newer}, 'From the future', '2027-01-01T00:00:00Z'); PRAGMA wal_checkpoint(TRUNCATE);");
            var manifest = (await new LibraryManifestService().ReadManifestAsync(paths))!;
            await new LibraryManifestService().WriteManifestAsync(paths, manifest with { SchemaVersion = newer });
            SqliteConnection.ClearAllPools();
            var before = Hash(paths.DatabaseFile);

            var refused = await Assert.ThrowsAsync<CatalogFromNewerVersionException>(() => new LibraryDatabaseService().InitializeAsync(paths));

            Assert.Contains("newer version of Pearl Photos", refused.Message, StringComparison.Ordinal);
            Assert.Equal(before, Hash(paths.DatabaseFile));
            Assert.Equal(newer, (await new LibraryManifestService().ReadManifestAsync(paths))!.SchemaVersion);
            // A copy of it is not offered for restore either.
            Assert.False((await new CatalogBackupService().ValidateAsync(paths.DatabaseFile)).IsValid);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // Finding 8: the manifest was rewritten in place; cut off, it stopped the library from opening.
    [Fact]
    public async Task A_cut_off_manifest_is_rebuilt_from_the_catalog_and_kept_aside()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var original = (await new LibraryManifestService().ReadManifestAsync(paths))!;
            var text = await File.ReadAllTextAsync(paths.ManifestFile);
            await File.WriteAllTextAsync(paths.ManifestFile, text[..(text.Length / 2)]);

            var rebuilt = await new LibraryManifestService().CreateManifestAsync(paths);

            Assert.Equal(original.LibraryId, rebuilt.LibraryId);
            Assert.Equal(original.LibraryId, (await new LibraryManifestService().ReadManifestAsync(paths))!.LibraryId);
            Assert.Single(Directory.EnumerateFiles(paths.Root, "library_manifest.json.unreadable-*"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task A_manifest_being_rewritten_is_always_read_whole()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var service = new LibraryManifestService();
            var manifest = (await service.ReadManifestAsync(paths))!;
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var writer = Task.Run(async () =>
            {
                for (var index = 0; !stop.IsCancellationRequested; index++)
                {
                    await service.WriteManifestAsync(paths, manifest with { AssetCount = index });
                }
            });

            var reads = 0;
            while (!writer.IsCompleted)
            {
                Assert.Equal(manifest.LibraryId, (await service.ReadManifestAsync(paths))?.LibraryId);
                reads++;
            }

            await writer;
            Assert.True(reads > 10);
            Assert.Empty(Directory.EnumerateFiles(paths.Root, ".library_manifest.json.*.tmp"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // T109: the flaky test above failed in the writer: File.Move over the manifest was refused ten times in a row
    // (2.25 s) while something held the file without sharing it for delete, as the antivirus does with a file just
    // written, and slower under load. Here the old manifest is held that way for 3 s.
    [Fact]
    public async Task A_manifest_write_waits_while_another_program_holds_the_file()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var service = new LibraryManifestService();
            var manifest = (await service.ReadManifestAsync(paths))!;
            var held = new FileStream(paths.ManifestFile, FileMode.Open, FileAccess.Read, FileShare.Read);
            var release = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(3));
                held.Dispose();
            });

            var clock = Stopwatch.StartNew();
            await service.WriteManifestAsync(paths, manifest with { AssetCount = 42 });
            await release;

            Assert.True(clock.Elapsed >= TimeSpan.FromSeconds(2.5), $"written after {clock.Elapsed}");
            Assert.Equal(42, (await service.ReadManifestAsync(paths))!.AssetCount);
            Assert.Empty(Directory.EnumerateFiles(paths.Root, ".library_manifest.json.*.tmp"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }
    // Finding 9 / Interface finding 5: the settings were written in place, and a read during the write gave the defaults.
    [Fact]
    public async Task Settings_written_by_one_window_are_never_read_as_defaults_by_the_other()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var path = Path.Combine(folder, "settings.json");
            var main = new AppSettingsService(path);
            var viewer = new AppSettingsService(path);
            await main.SetLastLibraryPathAsync(Path.Combine(folder, "Library"));
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var writer = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    await main.SetLastLibraryPathAsync(Path.Combine(folder, "Library"));
                }
            });

            while (!writer.IsCompleted)
            {
                Assert.NotNull((await viewer.LoadAsync()).LastLibraryPath);
            }

            await writer;
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    [Fact]
    public async Task Damaged_settings_fall_back_to_the_last_good_copy()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var path = Path.Combine(folder, "settings.json");
            var service = new AppSettingsService(path);
            await service.SetLastLibraryPathAsync(Path.Combine(folder, "Library"));
            await service.SetLastLibraryPathAsync(Path.Combine(folder, "Library"));
            await File.WriteAllTextAsync(path, "{ \"LastLibraryPath\": ");

            Assert.Equal(Path.Combine(folder, "Library"), (await service.LoadAsync()).LastLibraryPath);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    // Finding 10: Move to Trash marked the photo deleted, then wrote its Trash row separately; a failure in between left
    // a photo hidden from the grid and missing from Trash.
    [Fact]
    public async Task Moving_to_trash_is_all_or_nothing()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => TestImageFactory.CreatePng(Path.Combine(root, "a.png"), 40, 30));
        var id = await fixture.AssetIdAsync("a.png");
        await ExecuteAsync(fixture.Paths.DatabaseFile, "CREATE TRIGGER t90_fail BEFORE INSERT ON trash_items BEGIN SELECT RAISE(ABORT, 'disk full'); END;");

        await Assert.ThrowsAsync<SqliteException>(() => new TrashService().MoveToTrashAsync(fixture.Paths, id));

        Assert.Equal(0, await ScalarAsync(fixture.Paths.DatabaseFile, $"SELECT is_deleted FROM assets WHERE id = '{id}';"));
        await ExecuteAsync(fixture.Paths.DatabaseFile, "DROP TRIGGER t90_fail;");
        await new TrashService().MoveToTrashAsync(fixture.Paths, id);
        Assert.Equal(1, await ScalarAsync(fixture.Paths.DatabaseFile, $"SELECT COUNT(*) FROM trash_items WHERE asset_id = '{id}';"));
        await new TrashService().RestoreAsync(fixture.Paths, id);
        Assert.Equal(0, await ScalarAsync(fixture.Paths.DatabaseFile, $"SELECT COUNT(*) FROM trash_items WHERE asset_id = '{id}';"));
        Assert.Equal(0, await ScalarAsync(fixture.Paths.DatabaseFile, $"SELECT is_deleted FROM assets WHERE id = '{id}';"));
    }

    private static string RunSafety(string repo, string target, bool remove)
    {
        var script = Path.Combine(FindRepositoryRoot(), "scripts", "publish-output-safety.ps1");
        var call = remove
            ? $"Remove-PublishOutput -RepoRoot '{repo}' -ArtifactRoot '{target}'; ''"
            : $"Get-PublishOutputProblem -RepoRoot '{repo}' -ArtifactRoot '{target}'";
        var start = new ProcessStartInfo("powershell.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", $"$ErrorActionPreference = 'Stop'; . '{script}'; {call}" })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error);
        return output.Trim();
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PearlPhotos.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }

    private static string Hash(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));

    private static async Task ExecuteAsync(string databaseFile, string sql)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databaseFile, Pooling = false }.ToString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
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
}
