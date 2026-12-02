using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T08: the search box in Russian. Before the search index, SQLite's NOCASE folded only A–Z, so "дача" did not find
/// "Дача", and % and _ in a search were LIKE wildcards.
/// </summary>
public sealed class CatalogSearchTests
{
    [Fact]
    public async Task Russian_search_ignores_letter_case()
    {
        await WithLibraryAsync(async paths =>
        {
            await AddAsync(paths, "Дача 2019.jpg");
            await AddAsync(paths, "ДАЧА_лето.jpg");
            await AddAsync(paths, "на даче.jpg");
            await AddAsync(paths, "Город.jpg");

            foreach (var search in new[] { "дача", "Дача", "ДАЧА", "дАчА" })
            {
                Assert.Equal(["Дача 2019.jpg", "ДАЧА_лето.jpg"], await SearchAsync(paths, search));
            }

            Assert.Equal(["Дача 2019.jpg", "ДАЧА_лето.jpg", "на даче.jpg"], await SearchAsync(paths, "ДАЧ"));
        });
    }

    [Fact]
    public async Task Yo_and_ye_are_one_letter()
    {
        await WithLibraryAsync(async paths =>
        {
            await AddAsync(paths, "Ёлка.jpg");
            await AddAsync(paths, "елка во дворе.jpg");
            await AddAsync(paths, "Ель.jpg");

            foreach (var search in new[] { "ёлка", "елка", "ЁЛКА", "Елка" })
            {
                Assert.Equal(["Ёлка.jpg", "елка во дворе.jpg"], await SearchAsync(paths, search));
            }

            Assert.Equal(["Ёлка.jpg", "елка во дворе.jpg", "Ель.jpg"], await SearchAsync(paths, "ё"));
        });
    }

    [Fact]
    public async Task Percent_underscore_and_quotes_are_ordinary_characters()
    {
        await WithLibraryAsync(async paths =>
        {
            await AddAsync(paths, "100%_готово.jpg");
            await AddAsync(paths, "100 готово.jpg");
            await AddAsync(paths, "IMG_0001.jpg");
            await AddAsync(paths, "IMGA0001.jpg");
            await AddAsync(paths, "мама \"на море\".jpg");

            Assert.Equal(["100%_готово.jpg"], await SearchAsync(paths, "100%"));
            Assert.Equal(["100%_готово.jpg"], await SearchAsync(paths, "%"));
            Assert.Equal(["100%_готово.jpg", "IMG_0001.jpg"], await SearchAsync(paths, "_"));
            Assert.Equal(["IMG_0001.jpg"], await SearchAsync(paths, "img_0"));
            Assert.Equal(["мама \"на море\".jpg"], await SearchAsync(paths, "\"на море\""));
            Assert.Equal(["мама \"на море\".jpg"], await SearchAsync(paths, "\""));
            // Words that mean something to FTS5 are just text.
            Assert.Empty(await SearchAsync(paths, "мама OR IMG"));
            Assert.Empty(await SearchAsync(paths, "IMG*"));
        });
    }

    [Fact]
    public async Task Empty_search_shows_everything()
    {
        await WithLibraryAsync(async paths =>
        {
            await AddAsync(paths, "Дача.jpg");
            await AddAsync(paths, "IMG_0001.jpg");

            Assert.Equal(2, (await SearchAsync(paths, null)).Count);
            Assert.Equal(2, (await SearchAsync(paths, "")).Count);
            Assert.Equal(2, (await SearchAsync(paths, "   ")).Count);
            Assert.Equal(["Дача.jpg"], await SearchAsync(paths, "  дача  "));
        });
    }

    [Fact]
    public async Task One_and_two_letter_searches_find_the_same_way()
    {
        await WithLibraryAsync(async paths =>
        {
            await AddAsync(paths, "Дача.jpg");
            await AddAsync(paths, "дом.jpg");
            await AddAsync(paths, "IMG_0001.jpg");

            Assert.False(CatalogSearch.UsesIndex("да"));
            Assert.Equal(["Дача.jpg"], await SearchAsync(paths, "ДА"));
            Assert.Equal(["Дача.jpg", "дом.jpg"], await SearchAsync(paths, "д"));
            Assert.Equal(["Дача.jpg", "дом.jpg"], await SearchAsync(paths, "Д"));
            Assert.Equal(["IMG_0001.jpg"], await SearchAsync(paths, "g_"));
            Assert.Equal(["IMG_0001.jpg"], await SearchAsync(paths, "i"));
            Assert.Empty(await SearchAsync(paths, "я"));
        });
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task Camera_lens_and_format_are_searched_and_the_index_follows_changes()
    {
        await WithLibraryAsync(async paths =>
        {
            var zenit = await AddAsync(paths, "кадр.jpg");
            var other = await AddAsync(paths, "дом.jpg");
            await MetadataAsync(paths, zenit, "Зенит", "Зенит-Е", "Гелиос-44");

            Assert.Equal(["кадр.jpg"], await SearchAsync(paths, "зенит"));
            Assert.Equal(["кадр.jpg"], await SearchAsync(paths, "ГЕЛИОС"));

            // The details are read again and say another camera.
            await MetadataAsync(paths, zenit, "Canon", "EOS 600D", null);
            Assert.Empty(await SearchAsync(paths, "зенит"));
            Assert.Equal(["кадр.jpg"], await SearchAsync(paths, "eos 6"));

            // The file was renamed in its folder.
            await ExecuteAsync(paths, "UPDATE assets SET original_filename = 'Дача.jpg', library_filename = 'Дача.jpg' WHERE id = $id;", zenit);
            Assert.Empty(await SearchAsync(paths, "кадр"));
            Assert.Equal(["Дача.jpg"], await SearchAsync(paths, "дача"));

            // Forgotten (MissingItemsService removes the metadata, then the asset).
            await ExecuteAsync(paths, "DELETE FROM asset_metadata WHERE asset_id = $id;", other);
            await ExecuteAsync(paths, "DELETE FROM assets WHERE id = $id;", other);
            Assert.Empty(await SearchAsync(paths, "дом"));
            Assert.Equal(1L, await ScalarAsync(paths, "SELECT COUNT(*) FROM asset_search;"));
            Assert.Equal("ok", await IntegrityAsync(paths));
        });
    }

    [Fact]
    public async Task Files_a_folder_walk_adds_are_indexed_at_its_end_and_new_assets_before_a_search()
    {
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            await WithLibraryAsync(async paths =>
            {
                TestImageFactory.CreatePng(Path.Combine(source, "Лето", "ДАЧА 1.png"), 32, 24);
                TestImageFactory.CreatePng(Path.Combine(source, "Лето", "море.png"), 33, 24);
                var folder = await new LibraryFolderService().AddOrReactivateAsync(paths, source);

                await new PearlPhotos.Import.LibraryRootReconciler().ReconcileAsync(paths, folder.Id);

                // In the index with no search run yet.
                Assert.Equal(2L, await ScalarAsync(paths, "SELECT COUNT(*) FROM asset_search;"));
                Assert.Equal(["ДАЧА 1.png"], await SearchAsync(paths, "дача"));

                // An asset written some other way (no trigger for new rows) is indexed before the search reads.
                await AddAsync(paths, "Дача 2.jpg");
                Assert.Equal(1L, await ScalarAsync(paths, "SELECT (SELECT COUNT(*) FROM assets) - (SELECT COUNT(*) FROM asset_search);"));
                Assert.Equal(["Дача 2.jpg", "ДАЧА 1.png"], await SearchAsync(paths, "дача")); // oldest import first
                Assert.Equal(0L, await ScalarAsync(paths, "SELECT (SELECT COUNT(*) FROM assets) - (SELECT COUNT(*) FROM asset_search);"));
            });
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task A_catalog_made_before_the_index_is_indexed_by_its_migration()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            await new LibraryManifestService().CreateManifestAsync(paths);
            var before = new DatabaseMigrationRunner(LibraryDatabaseService.CurrentMigrations.Where(migration => migration.Version < 19).ToList());
            await new LibraryDatabaseService(new SqliteConnectionFactory(), before).InitializeAsync(paths);
            var id = await AddAsync(paths, "ДАЧА лето.jpg");
            await MetadataAsync(paths, id, "Зенит", null, null);
            Assert.Equal(0L, await ScalarAsync(paths, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'asset_search';"));

            await new LibraryDatabaseService().InitializeAsync(paths);

            Assert.Equal((long)LibraryDatabaseService.CurrentMigrations.Max(migration => migration.Version), await ScalarAsync(paths, "SELECT MAX(version) FROM schema_migrations;"));
            Assert.Equal(["ДАЧА лето.jpg"], await SearchAsync(paths, "дача"));
            Assert.Equal(["ДАЧА лето.jpg"], await SearchAsync(paths, "зенит"));
            Assert.Contains(new CatalogBackupService().List(paths), file => file.Kind == CatalogBackupKind.PreMigration);
            Assert.True((await new LibraryDatabaseService().ValidateAsync(paths)).IsValid);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task The_date_timeline_counts_the_search_results()
    {
        await WithLibraryAsync(async paths =>
        {
            await AddAsync(paths, "Дача 1.jpg", "2024-05-10T10:00:00Z");
            await AddAsync(paths, "дача 2.jpg", "2024-05-11T10:00:00Z");
            await AddAsync(paths, "ДАЧА 3.jpg", "2023-07-01T10:00:00Z");
            await AddAsync(paths, "город.jpg", "2024-05-12T10:00:00Z");

            var timeline = await new LibraryCatalogService().GetDateTimelineAsync(paths, new LibraryCatalogQuery(SearchText: "дача", TimeZone: TimeZoneInfo.Utc));

            Assert.Equal(3, timeline.Sum(entry => entry.ItemCount));
            Assert.Equal([(2024, 5, 2L), (2023, 7, 1L)], timeline.Select(entry => (entry.Year, entry.Month, entry.ItemCount)).ToArray());
        });
    }

    [Theory]
    [InlineData("дача", "Дача 2019", true)]
    [InlineData("ДАЧА", "на даче", false)]
    [InlineData("ёлка", "ЕЛКА", true)]
    [InlineData("елка", "Ёлка", true)]
    [InlineData("%", "100%", true)]
    [InlineData("_", "IMG0001", false)]
    [InlineData("", "anything", true)]
    public void Contains_compares_like_the_index(string needle, string text, bool expected)
        => Assert.Equal(expected, CatalogSearch.Contains(text, needle));

    private static async Task WithLibraryAsync(Func<LibraryPaths, Task> test)
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await test(paths);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    private static async Task<List<string>> SearchAsync(LibraryPaths paths, string? search)
        => (await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(SearchText: search, SortMode: LibraryCatalogSortMode.ImportedOldestFirst)))
            .Select(asset => asset.OriginalFilename)
            .ToList();

    private static int added;

    private static async Task<string> AddAsync(LibraryPaths paths, string fileName, string? takenAtUtc = null)
    {
        var assetId = AssetId.New().Value;
        var relativePath = $"Originals/Unknown/{assetId}{Path.GetExtension(fileName)}";
        var absolutePath = Path.Combine(paths.Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(absolutePath)!);
        await File.WriteAllTextAsync(absolutePath, fileName);
        var order = Interlocked.Increment(ref added);
        await new AssetRepository(paths).AddAsync(new Asset(
            Id: assetId,
            MediaType: MediaType.Photo,
            LibraryPath: relativePath,
            OriginalFilename: fileName,
            LibraryFilename: fileName,
            Extension: Path.GetExtension(fileName),
            FileSize: new FileInfo(absolutePath).Length,
            ImportedAtUtc: DateTimeOffset.Parse("2026-01-01T00:00:00Z").AddMinutes(order),
            TakenAtUtc: takenAtUtc is null ? null : DateTimeOffset.Parse(takenAtUtc)));
        return assetId;
    }

    private static Task MetadataAsync(LibraryPaths paths, string assetId, string? make, string? model, string? lens)
        => new AssetMetadataRepository(paths).UpsertAsync(new ExtractedMetadata(
            AssetId: assetId,
            MetadataSource: "Test",
            MetadataConfidence: "High",
            CameraMake: make,
            CameraModel: model,
            LensModel: lens,
            Format: "JPEG"));

    private static async Task ExecuteAsync(LibraryPaths paths, string sql, string id)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = paths.DatabaseFile, Pooling = false }.ToString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> ScalarAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = paths.DatabaseFile, Pooling = false }.ToString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static async Task<string> IntegrityAsync(LibraryPaths paths)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = paths.DatabaseFile, Pooling = false }.ToString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO asset_search_fts (asset_search_fts, rank) VALUES ('integrity-check', 1); PRAGMA integrity_check;";
        return (string)(await command.ExecuteScalarAsync())!;
    }
}
