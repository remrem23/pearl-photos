using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using PearlPhotos.Workers;
using AppProgram = PearlPhotos.App.Program;

namespace PearlPhotos.Tests;

/// <summary>
/// Background SHA-256 of duplicate candidates (files whose size matches another file). Every test checks that the
/// user's folder is byte-for-byte unchanged by Pearl.
/// </summary>
[Trait("Category", "Slow")]
public sealed class DuplicateHashBackfillTests
{
    private static readonly byte[] SharedContent = Content(1000, seed: 1);

    [Fact]
    public async Task Candidates_are_only_files_whose_size_matches_another_eligible_file()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            Write(root, "a.jpg", SharedContent);
            Write(root, "Sub/b.jpg", SharedContent);
            Write(root, "same-size-other.jpg", Content(1000, seed: 2));
            Write(root, "unique.jpg", Content(777, seed: 3));
            Write(root, "empty-1.jpg", []);
            Write(root, "empty-2.jpg", []);
            Write(root, "trashed.jpg", Content(1234, seed: 4));
            Write(root, "trashed-twin.jpg", Content(1234, seed: 5));
            Write(root, "deleted.jpg", Content(1500, seed: 6));
            Write(root, "deleted-twin.jpg", Content(1500, seed: 7));
            Write(root, "missing.jpg", Content(1800, seed: 8));
            Write(root, "missing-twin.jpg", Content(1800, seed: 9));
        });
        await new TrashService().MoveToTrashAsync(fixture.Paths, await fixture.AssetIdAsync("trashed.jpg"));
        var deletedId = await fixture.AssetIdAsync("deleted.jpg");
        await new TrashService().MoveToTrashAsync(fixture.Paths, deletedId);
        await new TrashService().PermanentlyDeleteAsync(fixture.Paths, deletedId, confirmPermanentDelete: true);
        File.Delete(Path.Combine(fixture.SourceRoot, "missing.jpg"));
        await fixture.ReconcileAsync();
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);

        var pending = await new HashBackfillStore(fixture.Paths).ListPendingAsync();

        Assert.Equal(["a.jpg", "b.jpg", "same-size-other.jpg"], await NamesAsync(fixture, pending));
        Assert.Equal((3, 0), await new HashBackfillStore(fixture.Paths).CountAsync());
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
    }

    [Fact]
    public async Task Hashes_are_recorded_with_the_file_fingerprint_and_group_exact_duplicates()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            Write(root, "a.jpg", SharedContent);
            Write(root, "Sub/b.jpg", SharedContent);
            Write(root, "same-size-other.jpg", Content(1000, seed: 2));
        });
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);

        var result = await new HashBackfillRunner(fixture.Paths).RunAsync();

        Assert.Equal(3, result.Hashed);
        Assert.False(result.HasMore);
        var a = await HashRowAsync(fixture.Paths, await fixture.AssetIdAsync("a.jpg"));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(SharedContent)).ToLowerInvariant(), a.Hash);
        Assert.Equal(1000, a.Size);
        Assert.Equal(File.GetLastWriteTimeUtc(Path.Combine(fixture.SourceRoot, "a.jpg")).Ticks, a.Mtime);
        Assert.Empty(await new HashBackfillStore(fixture.Paths).ListPendingAsync());

        var page = await new DuplicateGroupService(fixture.Paths, new FakeRecycleBin()).ListAsync();
        var group = Assert.Single(page.Groups);
        Assert.Equal(["Sub/b.jpg", "a.jpg"], group.Copies.Select(copy => copy.RelativePath).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(1000, group.ExtraBytesInLibraryFolders);
        Assert.Equal(0, group.ReclaimableBytesInOriginals);
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
    }

    [Fact]
    public async Task A_file_that_changes_while_it_is_read_is_not_recorded()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            Write(root, "a.jpg", SharedContent);
            Write(root, "b.jpg", SharedContent);
        });
        var changing = await fixture.AssetIdAsync("a.jpg");
        var runner = new HashBackfillRunner(fixture.Paths, afterRead: candidate =>
        {
            if (candidate.AssetId == changing)
            {
                // Another program saves the file while Pearl is reading it.
                var path = Path.Combine(fixture.SourceRoot, "a.jpg");
                File.WriteAllBytes(path, Content(1000, seed: 42));
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(3));
            }

            return Task.CompletedTask;
        });
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);

        var result = await runner.RunAsync();

        Assert.Equal(1, result.Discarded);
        Assert.Equal(1, result.Hashed);
        Assert.Null(await TryHashRowAsync(fixture.Paths, changing));
        Assert.Equal(before.Keys, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot).Keys);
        Assert.Equal(before["b.jpg"], LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot)["b.jpg"]);
    }

    [Fact]
    public async Task A_file_changed_later_loses_its_hash_and_is_hashed_again()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            Write(root, "a.jpg", SharedContent);
            Write(root, "b.jpg", SharedContent);
        });
        await new HashBackfillRunner(fixture.Paths).RunAsync();
        Assert.Single((await new DuplicateGroupService(fixture.Paths, new FakeRecycleBin()).ListAsync()).Groups);

        // The user edits b.jpg: same size, other content, newer time.
        var path = Path.Combine(fixture.SourceRoot, "b.jpg");
        File.WriteAllBytes(path, Content(1000, seed: 9));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));
        Assert.Equal(1, (await fixture.ReconcileAsync()).Changed);
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);

        Assert.Equal((2, 1), await new HashBackfillStore(fixture.Paths).CountAsync());
        Assert.Empty((await new DuplicateGroupService(fixture.Paths, new FakeRecycleBin()).ListAsync()).Groups);
        var again = await new HashBackfillRunner(fixture.Paths).RunAsync();

        Assert.Equal(1, again.Hashed);
        var b = await HashRowAsync(fixture.Paths, await fixture.AssetIdAsync("b.jpg"));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant(), b.Hash);
        Assert.Equal(File.GetLastWriteTimeUtc(path).Ticks, b.Mtime);
        Assert.Empty((await new DuplicateGroupService(fixture.Paths, new FakeRecycleBin()).ListAsync()).Groups);
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
    }

    [Fact]
    public async Task An_import_hash_of_a_library_folder_file_is_pinned_stale_when_the_file_is_edited()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            Write(root, "imported.jpg", SharedContent);
            Write(root, "twin.jpg", SharedContent);
        });
        // As an iPhone import into a library folder leaves it: a hash from the verified staged copy, no fingerprint.
        var importedId = await fixture.AssetIdAsync("imported.jpg");
        var sha = Convert.ToHexString(SHA256.HashData(SharedContent)).ToLowerInvariant();
        await ExecuteAsync(fixture.Paths, $"INSERT INTO asset_hashes (asset_id, hash_type, hash_value, created_at_utc) VALUES ('{importedId}', 'SHA256', '{sha}', '2026-01-01T00:00:00.0000000Z');");
        Assert.Equal([importedId], await new AssetHashRepository(fixture.Paths).FindAssetsByHashAsync("SHA256", sha));
        Assert.Equal((2, 1), await new HashBackfillStore(fixture.Paths).CountAsync());

        var path = Path.Combine(fixture.SourceRoot, "imported.jpg");
        File.WriteAllBytes(path, Content(1000, seed: 77));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));
        Assert.Equal(1, (await fixture.ReconcileAsync()).Changed);
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);

        var pinned = await HashRowAsync(fixture.Paths, importedId);
        Assert.Equal(sha, pinned.Hash);
        Assert.Equal(1000, pinned.Size);
        Assert.NotEqual(File.GetLastWriteTimeUtc(path).Ticks, pinned.Mtime);
        Assert.Empty(await new AssetHashRepository(fixture.Paths).FindAssetsByHashAsync("SHA256", sha));
        Assert.Equal((2, 0), await new HashBackfillStore(fixture.Paths).CountAsync());

        await new HashBackfillRunner(fixture.Paths).RunAsync();
        Assert.Empty((await new DuplicateGroupService(fixture.Paths, new FakeRecycleBin()).ListAsync()).Groups);
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
    }

    [Fact]
    public async Task Cloud_only_placeholders_and_unreachable_folders_are_skipped_without_reading()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            Write(root, "a.jpg", SharedContent);
            Write(root, "b.jpg", SharedContent);
            Write(root, "online-only.jpg", SharedContent);
        });
        var cloud = Path.Combine(fixture.SourceRoot, "online-only.jpg");
        File.SetAttributes(cloud, File.GetAttributes(cloud) | FileAttributes.Offline);
        var read = new List<string>();
        try
        {
            var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);
            var result = await new HashBackfillRunner(fixture.Paths, beforeRead: candidate => { lock (read) { read.Add(candidate.AssetId); } return Task.CompletedTask; }).RunAsync();

            Assert.Equal(1, result.SkippedCloudOnly);
            Assert.Equal(2, result.Hashed);
            Assert.DoesNotContain(await fixture.AssetIdAsync("online-only.jpg"), read);
            Assert.Null(await TryHashRowAsync(fixture.Paths, await fixture.AssetIdAsync("online-only.jpg")));
            Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
        }
        finally
        {
            File.SetAttributes(cloud, FileAttributes.Normal);
        }

        // A folder that is gone (drive unplugged) before the reconciler noticed: its files are skipped, nothing fails.
        await ExecuteAsync(fixture.Paths, "DELETE FROM asset_hashes;");
        var parked = fixture.SourceRoot + "-offline";
        Directory.Move(fixture.SourceRoot, parked);
        try
        {
            var offline = await new HashBackfillRunner(fixture.Paths).RunAsync();
            Assert.Equal(0, offline.Hashed);
            Assert.Equal(3, offline.SkippedUnavailable);

            // Once the reconciler marked it unavailable, its files are not candidates at all.
            await fixture.ReconcileAsync();
            Assert.Empty(await new HashBackfillStore(fixture.Paths).ListPendingAsync());
        }
        finally
        {
            Directory.Move(parked, fixture.SourceRoot);
        }
    }

    [Fact]
    public async Task Pearl_originals_and_library_folder_copies_group_together_and_import_duplicate_check_is_unchanged()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => Write(root, "beach.jpg", SharedContent));
        var importSource = TestLibraryFactory.CreateTempLibraryPath();
        var otherSource = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Write(importSource, "beach copy.jpg", SharedContent);
            await new FolderImportExecutor().PlanAndExecuteAsync(fixture.Paths, importSource);
            var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);

            // The imported copy already has its import hash; only the folder file needs reading.
            var pending = await new HashBackfillStore(fixture.Paths).ListPendingAsync();
            Assert.Equal([await fixture.AssetIdAsync("beach.jpg")], pending.Select(candidate => candidate.AssetId).ToArray());
            await new HashBackfillRunner(fixture.Paths).RunAsync();

            var group = Assert.Single((await new DuplicateGroupService(fixture.Paths, new FakeRecycleBin()).ListAsync()).Groups);
            Assert.Contains(group.Copies, copy => copy.Location == DuplicateCopyLocation.PearlOriginals);
            Assert.Contains(group.Copies, copy => copy.Location == DuplicateCopyLocation.LibraryFolder && copy.RelativePath == "beach.jpg");
            Assert.Equal(DuplicateCopyLocation.LibraryFolder, group.Copies.Single(copy => copy.AssetId == group.SuggestedKeeperId).Location);
            Assert.Equal(1000, group.ReclaimableBytesInOriginals);
            Assert.Equal(0, group.ExtraBytesInLibraryFolders);

            // "Skip exact duplicates" still compares with imported copies only: a file that matches only a library
            // folder file (hashed in the background) is imported as before.
            Write(otherSource, "only-in-folder.jpg", Content(2000, seed: 11));
            Write(fixture.SourceRoot, "only-in-folder.jpg", Content(2000, seed: 11));
            Write(fixture.SourceRoot, "only-in-folder-2.jpg", Content(2000, seed: 11));
            await fixture.ReconcileAsync();
            await new HashBackfillRunner(fixture.Paths).RunAsync();
            var import = await new FolderImportExecutor().PlanAndExecuteAsync(fixture.Paths, otherSource);
            Assert.Equal(1, import.ImportedCount);
            Assert.Equal(0, import.SkippedDuplicates);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(importSource);
            TestLibraryFactory.DeleteTempLibrary(otherSource);
        }
    }

    [Fact]
    public async Task Live_photo_copies_group_by_their_photo_and_compare_their_movies()
    {
        var identifier = LivePhotoFixtures.NewIdentifier();
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_9930.JPG"), identifier);
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_9930.MOV"), identifier);
        });
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        Directory.CreateDirectory(Path.Combine(fixture.SourceRoot, "Backup"));
        File.Copy(Path.Combine(fixture.SourceRoot, "IMG_9930.JPG"), Path.Combine(fixture.SourceRoot, "Backup", "IMG_9930 (1).JPG"));
        File.Copy(Path.Combine(fixture.SourceRoot, "IMG_9930.MOV"), Path.Combine(fixture.SourceRoot, "Backup", "IMG_9930 (1).MOV"));
        await fixture.ReconcileAsync();
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);

        await new HashBackfillRunner(fixture.Paths).RunAsync();
        var page = await new DuplicateGroupService(fixture.Paths, new FakeRecycleBin()).ListAsync();

        // One group for the photo (the movies are hashed too, but a Live Photo's movie is not a separate item).
        var group = Assert.Single(page.Groups);
        Assert.Equal(2, group.CopyCount);
        Assert.All(group.Copies, copy => Assert.True(copy.IsLivePhoto));
        Assert.Equal(DuplicateGroupMotion.AllSame, group.Motion);
        Assert.True(group.CanKeepOneRemoveOthers);
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
    }

    [Fact]
    public async Task At_most_two_files_are_read_at_once_and_one_per_folder()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            for (var index = 0; index < 4; index++)
            {
                Write(root, $"a{index}.jpg", SharedContent);
            }
        });
        var second = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            for (var index = 0; index < 4; index++)
            {
                Write(second, $"b{index}.jpg", SharedContent);
            }

            var folder = await new LibraryFolderService().AddOrReactivateAsync(fixture.Paths, second);
            await new LibraryRootReconciler().ReconcileAsync(fixture.Paths, folder.Id);
            var active = 0;
            var maxActive = 0;
            var perRoot = new Dictionary<string, int>(StringComparer.Ordinal);
            var maxPerRoot = 0;
            var gate = new object();
            var runner = new HashBackfillRunner(
                fixture.Paths,
                beforeRead: async candidate =>
                {
                    lock (gate)
                    {
                        maxActive = Math.Max(maxActive, ++active);
                        perRoot[candidate.RootKey] = perRoot.GetValueOrDefault(candidate.RootKey) + 1;
                        maxPerRoot = Math.Max(maxPerRoot, perRoot[candidate.RootKey]);
                    }

                    await Task.Delay(40);
                },
                afterRead: candidate =>
                {
                    lock (gate)
                    {
                        active--;
                        perRoot[candidate.RootKey]--;
                    }

                    return Task.CompletedTask;
                });

            var result = await runner.RunAsync();

            Assert.Equal(8, result.Hashed);
            Assert.Equal(1, maxPerRoot);
            Assert.InRange(maxActive, 1, 2);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(second);
        }
    }

    [Fact]
    public async Task Pass_waits_while_an_import_runs_and_while_the_user_scrolls()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            Write(root, "a.jpg", SharedContent);
            Write(root, "b.jpg", SharedContent);
        });
        var importRunning = true;
        var pauseChecks = 0;
        var reads = 0;
        var runner = new HashBackfillRunner(
            fixture.Paths,
            isPaused: () => { Interlocked.Increment(ref pauseChecks); return Volatile.Read(ref importRunning); },
            beforeRead: _ => { Interlocked.Increment(ref reads); return Task.CompletedTask; });

        var pass = runner.RunAsync();
        await WaitUntilAsync(() => Volatile.Read(ref pauseChecks) >= 3);
        Assert.Equal(0, Volatile.Read(ref reads));
        Assert.Null(await TryHashRowAsync(fixture.Paths, await fixture.AssetIdAsync("a.jpg")));

        // The user scrolls as the import finishes: the pass steps aside for input before reading.
        var deferrals = InteractionGovernor.Deferrals;
        InteractionGovernor.NotifyInteraction();
        Volatile.Write(ref importRunning, false);
        var result = await pass;

        Assert.Equal(2, result.Hashed);
        Assert.True(InteractionGovernor.Deferrals > deferrals);
    }

    [Fact]
    public async Task Cancelled_pass_keeps_finished_hashes_and_the_next_pass_completes()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            for (var index = 0; index < 4; index++)
            {
                Write(root, $"f{index}.jpg", SharedContent);
            }
        });
        using var cancellation = new CancellationTokenSource();
        var reads = 0;
        var runner = new HashBackfillRunner(fixture.Paths, maxParallel: 1, beforeRead: _ =>
        {
            if (Interlocked.Increment(ref reads) == 3)
            {
                cancellation.Cancel();
            }

            return Task.CompletedTask;
        });
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(cancellationToken: cancellation.Token));

        Assert.Equal((4, 2), await new HashBackfillStore(fixture.Paths).CountAsync());
        var rest = await new HashBackfillRunner(fixture.Paths).RunAsync();
        Assert.Equal(2, rest.Hashed);
        Assert.Equal((4, 4), await new HashBackfillStore(fixture.Paths).CountAsync());
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
    }

    [Fact]
    public async Task Time_budget_stops_the_pass_and_reports_more_work()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            Write(root, "a.jpg", SharedContent);
            Write(root, "b.jpg", SharedContent);
        });

        var result = await new HashBackfillRunner(fixture.Paths).RunAsync(TimeSpan.Zero);

        Assert.True(result.HasMore);
        Assert.Equal(0, result.Hashed);
        Assert.False((await new HashBackfillRunner(fixture.Paths).RunAsync()).HasMore);
    }

    [Fact]
    public async Task Migration_014_upgrades_an_older_catalog_after_a_backup_and_keeps_import_hashes()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var older = LibraryDatabaseService.CurrentMigrations.Where(migration => migration.Version < 14).ToList();
            await new LibraryDatabaseService(new SqliteConnectionFactory(), new DatabaseMigrationRunner(older)).InitializeAsync(paths);
            await ExecuteAsync(paths,
                """
                INSERT INTO assets (id, media_type, library_path, original_filename, library_filename, extension, file_size, imported_at_utc)
                VALUES ('asset-1', 'Photo', 'Originals/a.jpg', 'a.jpg', 'a.jpg', '.jpg', 1000, '2026-01-01T00:00:00.0000000Z');
                INSERT INTO asset_hashes (asset_id, hash_type, hash_value, created_at_utc) VALUES ('asset-1', 'SHA256', 'abc', '2026-01-01T00:00:00.0000000Z');
                """);

            await new LibraryDatabaseService().InitializeAsync(paths);

            Assert.Equal(LibraryDatabaseService.CurrentMigrations[^1].Version, await new LibraryDatabaseService().GetSchemaVersionAsync(paths));
            Assert.Single(Directory.EnumerateFiles(paths.DatabaseBackups, $"pre_migration_v13_to_v{LibraryDatabaseService.CurrentMigrations[^1].Version}*"));
            Assert.Equal(1, await ScalarAsync(paths, "SELECT COUNT(*) FROM asset_hashes WHERE asset_id = 'asset-1' AND hash_value = 'abc' AND source_size IS NULL AND source_mtime_ticks IS NULL;"));
            Assert.Equal(["asset-1"], await new AssetHashRepository(paths).FindAssetsByHashAsync("SHA256", "abc"));
            await AssertSchema14Async(paths);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Migration_014_is_part_of_a_new_catalog()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            Assert.Equal(LibraryDatabaseService.CurrentMigrations[^1].Version, await new LibraryDatabaseService().GetSchemaVersionAsync(paths));
            await AssertSchema14Async(paths);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Cli_hashes_candidates_and_reports_groups_with_relative_paths()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            Write(root, "Trip/a.jpg", SharedContent);
            Write(root, "Trip/Copies/a.jpg", SharedContent);
        });
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);

        var hash = await CaptureConsoleAsync(() => AppProgram.Main(["--hash-duplicates", fixture.Paths.Root]));
        var report = await CaptureConsoleAsync(() => AppProgram.Main(["--duplicates-report", fixture.Paths.Root]));

        Assert.Equal(0, hash.ExitCode);
        Assert.Contains("Hashed: 2", hash.Output, StringComparison.Ordinal);
        Assert.Equal(0, report.ExitCode);
        Assert.Contains("Exact duplicate groups: 1 (2 photos", report.Output, StringComparison.Ordinal);
        Assert.Contains("Folder 1: Trip/Copies/a.jpg", report.Output, StringComparison.Ordinal);
        Assert.Contains("[suggested to keep]", report.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.SourceRoot, report.Output, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
    }

    private static async Task AssertSchema14Async(LibraryPaths paths)
    {
        Assert.Equal(2, await ScalarAsync(paths, "SELECT COUNT(*) FROM pragma_table_info('asset_hashes') WHERE name IN ('source_size', 'source_mtime_ticks');"));
        Assert.Equal(1, await ScalarAsync(paths, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'idx_assets_file_size';"));
        Assert.Equal(1, await ScalarAsync(paths, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'idx_asset_hashes_type_value_asset';"));
        Assert.Equal(0, await ScalarAsync(paths, "SELECT COUNT(*) FROM duplicate_dismissals;"));
    }

    private static byte[] Content(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static void Write(string root, string relative, byte[] content)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    private static async Task<string[]> NamesAsync(IndexedRootFixture fixture, IEnumerable<HashCandidate> candidates)
    {
        var assets = new AssetRepository(fixture.Paths);
        var names = new List<string>();
        foreach (var candidate in candidates)
        {
            names.Add((await assets.GetByIdAsync(candidate.AssetId))!.OriginalFilename);
        }

        return names.Order(StringComparer.Ordinal).ToArray();
    }

    private static async Task<(string Hash, long? Size, long? Mtime)> HashRowAsync(LibraryPaths paths, string assetId)
        => await TryHashRowAsync(paths, assetId) ?? throw new Xunit.Sdk.XunitException($"No hash for {assetId}");

    private static async Task<(string Hash, long? Size, long? Mtime)?> TryHashRowAsync(LibraryPaths paths, string assetId)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT hash_value, source_size, source_mtime_ticks FROM asset_hashes WHERE asset_id = $id AND hash_type = 'SHA256';";
        command.Parameters.AddWithValue("$id", assetId);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetInt64(1), reader.IsDBNull(2) ? null : reader.GetInt64(2));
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

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "condition was not met in time");
            await Task.Delay(25);
        }
    }

    private static async Task<(int ExitCode, string Output)> CaptureConsoleAsync(Func<Task<int>> action)
    {
        var originalOut = Console.Out;
        using var output = new StringWriter();
        try
        {
            Console.SetOut(output);
            var exitCode = await action();
            return (exitCode, output.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }
}
