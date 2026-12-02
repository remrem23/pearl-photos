using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T168 (the owner, Beta 7): "Remove folder" failed with "SQLite Error 19: FOREIGN KEY constraint failed": the folder held
/// a DVD, and the list of what refers to a record did not know the DVD tables (added in Beta 5). Records of missing files
/// had the same gap. Now both use one list (AssetRecordRemoval); a guard reads the catalog's own schema so a new table
/// cannot be forgotten again.
/// </summary>
public sealed class AssetReferencesT168Tests
{
    [Fact]
    public async Task Every_table_that_refers_to_assets_is_cleaned_by_the_one_list()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
            await connection.OpenAsync();
            var references = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var table in await ListAsync(connection, "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND name NOT LIKE 'asset_search_fts%' AND name <> 'assets';"))
            {
                // Foreign keys to assets, and any column that holds an asset id without one (Similar photos, the iPhone's list).
                foreach (var column in await ListAsync(connection, $"SELECT \"from\" FROM pragma_foreign_key_list('{table}') WHERE \"table\" = 'assets';"))
                {
                    references.Add($"{table}.{column}");
                }

                foreach (var column in await ListAsync(connection, $"SELECT name FROM pragma_table_info('{table}');"))
                {
                    if (Regex.IsMatch(column, @"(^|_)asset(_id|_ids|_a|_b)?$|_asset_id$", RegexOptions.IgnoreCase))
                    {
                        references.Add($"{table}.{column}");
                    }
                }
            }

            Assert.Contains("dvd_movies.asset_id", references);
            Assert.Contains("dvd_movie_parts.movie_asset_id", references);
            Assert.Contains("similar_kept_apart.asset_b", references);
            var missing = references
                .Where(reference => !AssetRecordRemoval.Exempt.ContainsKey(reference))
                .Where(reference =>
                {
                    var (table, column) = (reference.Split('.')[0], reference.Split('.')[1]);
                    return !AssetRecordRemoval.Statements.Any(sql =>
                        Regex.IsMatch(sql, $@"\b(FROM|UPDATE)\s+{table}\b", RegexOptions.IgnoreCase)
                        && Regex.IsMatch(sql, $@"\b{column}\b", RegexOptions.IgnoreCase));
                })
                .ToList();
            Assert.True(missing.Count == 0, "Not cleaned when asset records are deleted (add them to AssetRecordRemoval.Statements): " + string.Join(", ", missing));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task A_folder_with_a_DVD_a_Live_Photo_and_Similar_photos_leaves_the_library_completely()
    {
        await using var library = await Library.CreateAsync();
        await library.DressAsync();

        await new DesktopLibraryCoordinator().RemoveLibraryFolderAsync(library.Paths, library.Folder.Id);

        // Nothing of the folder anywhere; the other folder's photo and what concerns it only are still there.
        Assert.Equal(0L, await library.ScalarAsync($"SELECT COUNT(*) FROM assets WHERE storage_folder_id = '{library.Folder.Id}';"));
        foreach (var table in new[] { "dvd_movies", "dvd_movie_parts", "live_photos", "similar_fingerprints", "album_assets" })
        {
            Assert.Equal(0L, await library.ScalarAsync($"SELECT COUNT(*) FROM {table};"));
        }

        await library.AssertDecisionsAsync();
        Assert.Equal(1L, await library.ScalarAsync($"SELECT COUNT(*) FROM assets WHERE id = '{library.Other}';"));
        Assert.Equal(LibraryRootIndexingTests.SnapshotFiles(library.Source), library.Files);
    }

    [Fact]
    public async Task Records_of_missing_files_go_with_their_whole_DVD_and_a_Live_Photo_keeps_its_other_half()
    {
        await using var library = await Library.CreateAsync();
        await library.DressAsync();
        // A part of the DVD and the photo of the Live Photo are gone from the disk; the movie of the Live Photo is not.
        File.Delete(Path.Combine(library.Source, "part.png"));
        File.Delete(Path.Combine(library.Source, "still.png"));
        File.Delete(Path.Combine(library.Source, "a.png"));
        await library.ReconcileAsync();

        var service = new MissingItemsService(library.Paths);
        var missing = (await service.FindAsync()).Select(item => item.AssetId).ToList();
        Assert.Equal(3, missing.Count);
        await service.RemoveAsync(missing);

        // The DVD went whole (its movie record too, though its file is there: a DVD without its parts is no DVD).
        Assert.Equal(0L, await library.ScalarAsync("SELECT COUNT(*) FROM dvd_movies;"));
        Assert.Equal(0L, await library.ScalarAsync("SELECT COUNT(*) FROM dvd_movie_parts;"));
        Assert.Equal(0L, await library.ScalarAsync($"SELECT COUNT(*) FROM assets WHERE id IN ('{library["movie"]}', '{library["part"]}');"));
        // The Live Photo's movie stays, as a video.
        Assert.Equal("IncompleteMotionOnly", await library.ScalarAsync("SELECT status FROM live_photos;"));
        Assert.Equal(library["motion"], await library.ScalarAsync("SELECT motion_asset_id FROM live_photos;"));
        // Similar photos forget the removed photo "a".
        Assert.Equal(0L, await library.ScalarAsync($"SELECT COUNT(*) FROM similar_fingerprints WHERE asset_id = '{library["a"]}';"));
        await library.AssertDecisionsAsync();
    }

    [Fact]
    public async Task When_a_step_fails_nothing_changes()
    {
        await using var library = await Library.CreateAsync();
        await library.DressAsync();
        var before = await library.CountsAsync();
        await library.ExecuteAsync("CREATE TRIGGER t168_fail BEFORE DELETE ON assets BEGIN SELECT RAISE(ABORT, 'test failure'); END;");

        await Assert.ThrowsAnyAsync<Exception>(() => new LibraryFolderRemovalService(library.Paths).RemoveFolderAsync(library.Folder.Id));

        Assert.Equal(before, await library.CountsAsync());
        Assert.Equal(1L, await library.ScalarAsync($"SELECT is_active FROM library_folders WHERE id = '{library.Folder.Id}';"));
    }

    [Fact]
    public async Task A_photo_deleted_for_good_is_forgotten_by_Similar_photos()
    {
        await using var library = await Library.CreateAsync();
        await library.DressAsync();
        var trash = new TrashService();
        await trash.MoveToTrashAsync(library.Paths, library["a"]);

        await trash.PermanentlyDeleteAsync(library.Paths, library["a"], confirmPermanentDelete: true);

        Assert.Equal(0L, await library.ScalarAsync($"SELECT COUNT(*) FROM similar_fingerprints WHERE asset_id = '{library["a"]}';"));
        await library.AssertDecisionsAsync();
    }

    private static async Task<List<string>> ListAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var list = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            list.Add(reader.GetString(0));
        }

        return list;
    }

    /// <summary>
    /// A folder with: a DVD (movie + part), a Live Photo (still + motion), photos a, b, c of Similar photos; another folder
    /// with one photo d. Decisions: "a and b are different" (goes with a), "a, c and d are different" (keeps c|d).
    /// </summary>
    private sealed class Library : IAsyncDisposable
    {
        private readonly IndexedRootFixture fixture;
        private readonly Dictionary<string, string> ids = new();
        private readonly string otherRoot = TestLibraryFactory.CreateTempLibraryPath();

        private Library(IndexedRootFixture fixture) => this.fixture = fixture;

        public LibraryPaths Paths => fixture.Paths;

        public LibraryFolder Folder => fixture.Folder;

        public string Source => fixture.SourceRoot;

        public SortedDictionary<string, string> Files { get; private set; } = new();

        public string Other => ids["d"];

        public string this[string name] => ids[name];

        public Task ReconcileAsync() => fixture.ReconcileAsync();

        public static async Task<Library> CreateAsync()
        {
            string[] names = ["movie", "part", "still", "motion", "a", "b", "c"];
            var fixture = await IndexedRootFixture.CreateAsync(root =>
            {
                for (var index = 0; index < names.Length; index++)
                {
                    TestImageFactory.CreatePng(Path.Combine(root, names[index] + ".png"), 20 + index, 20);
                }
            });
            var library = new Library(fixture);
            foreach (var name in names)
            {
                library.ids[name] = await fixture.AssetIdAsync(name + ".png");
            }

            TestImageFactory.CreatePng(Path.Combine(library.otherRoot, "d.png"), 40, 20);
            var other = await new LibraryFolderService().AddOrReactivateAsync(fixture.Paths, library.otherRoot);
            await new LibraryRootReconciler().ReconcileAsync(fixture.Paths, other.Id);
            library.ids["d"] = await fixture.AssetIdAsync("d.png");
            library.Files = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);
            return library;
        }

        public async Task DressAsync()
        {
            var now = "2026-11-12T00:00:00Z";
            await ExecuteAsync(
                $"""
                INSERT INTO dvd_movies (asset_id, folder_path, title_set, source, updated_at_utc) VALUES ('{ids["movie"]}', 'VIDEO_TS', 1, 'test', '{now}');
                INSERT INTO dvd_movie_parts (part_asset_id, movie_asset_id, sort_order) VALUES ('{ids["part"]}', '{ids["movie"]}', 2);
                INSERT INTO live_photos (id, still_asset_id, motion_asset_id, pairing_method, pairing_confidence_score, status, created_at_utc, updated_at_utc)
                VALUES ('lp', '{ids["still"]}', '{ids["motion"]}', 'ContentIdentifier', 100, 'Complete', '{now}', '{now}');
                INSERT INTO similar_fingerprints (asset_id, algorithm, dhash, computed_at_utc) VALUES ('{ids["a"]}', 'test', 1, '{now}'), ('{ids["b"]}', 'test', 2, '{now}');
                """);
            var album = await new AlbumRepository(Paths).CreateAsync("Дача");
            await new AlbumRepository(Paths).AddAssetAsync(album.AlbumId, ids["movie"]);
            var store = new SimilarPhotoStore(Paths);
            await store.AddDismissalAsync(SimilarDismissalKind.Different, [ids["a"], ids["b"]], null);
            await store.AddDismissalAsync(SimilarDismissalKind.Different, [ids["a"], ids["c"], ids["d"]], null);
        }

        /// <summary>After "a" went: "a and b" is gone; "a, c and d" keeps c and d apart, and lists only them.</summary>
        public async Task AssertDecisionsAsync()
        {
            List<string> lists;
            await using (var connection = await OpenAsync())
            {
                lists = await ListAsync(connection, "SELECT asset_ids FROM similar_dismissals;");
            }

            var removedA = await ScalarAsync($"SELECT COUNT(*) FROM assets WHERE id = '{ids["a"]}' AND deleted_permanently_at_utc IS NULL;") is 0L;
            Assert.True(removedA);
            var remaining = lists.Select(list => list.Split(',').Order(StringComparer.Ordinal)).ToList();
            var c = ids["c"];
            var d = ids["d"];
            if (await ScalarAsync($"SELECT COUNT(*) FROM assets WHERE id = '{c}';") is 0L)
            {
                // The folder went: c went too, so nothing is kept apart any more.
                Assert.Empty(lists);
                Assert.Equal(0L, await ScalarAsync("SELECT COUNT(*) FROM similar_kept_apart;"));
                return;
            }

            Assert.Equal([new[] { c, d }.Order(StringComparer.Ordinal).ToArray()], remaining.Select(list => list.ToArray()).ToList());
            Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM similar_kept_apart;"));
        }

        public async Task<string> CountsAsync()
        {
            var parts = new List<string>();
            foreach (var table in new[] { "assets", "dvd_movies", "dvd_movie_parts", "live_photos", "similar_fingerprints", "similar_kept_apart", "similar_dismissals", "album_assets" })
            {
                parts.Add($"{table}={await ScalarAsync($"SELECT COUNT(*) FROM {table};")}");
            }

            return string.Join(", ", parts);
        }

        public async Task<object?> ScalarAsync(string sql)
        {
            await using var connection = await OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            return await command.ExecuteScalarAsync();
        }

        public async Task ExecuteAsync(string sql)
        {
            await using var connection = await OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }

        private async Task<SqliteConnection> OpenAsync()
        {
            var connection = new SqliteConnection($"Data Source={Paths.DatabaseFile};Pooling=False");
            await connection.OpenAsync();
            return connection;
        }

        public async ValueTask DisposeAsync()
        {
            await fixture.DisposeAsync();
            TestLibraryFactory.DeleteTempLibrary(otherRoot);
        }
    }
}
