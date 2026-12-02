using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T08 at 100k: a search of 1 or 2 characters and the camera filter compare with SQLite's own LIKE when the text is ASCII
/// (no call into .NET for each row), and with Pearl's function otherwise. Both give the same answer: no regard to case,
/// and <c>%</c>, <c>_</c> and <c>\</c> are ordinary characters.
/// </summary>
public sealed class SearchLikeT08Tests
{
    [Fact]
    public async Task Percent_underscore_and_backslash_are_ordinary_characters_and_case_does_not_count()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreatePng(Path.Combine(root, "50% off.png"), 20, 20);
            TestImageFactory.CreatePng(Path.Combine(root, "a_b.png"), 21, 20);
            TestImageFactory.CreatePng(Path.Combine(root, "axb.png"), 22, 20);
            TestImageFactory.CreatePng(Path.Combine(root, "Дача.png"), 23, 20);
        });
        var ids = (await fixture.ListCatalogAsync()).ToDictionary(asset => asset.OriginalFilename, asset => asset.AssetId);
        await using (var connection = new SqliteConnection($"Data Source={fixture.Paths.DatabaseFile};Pooling=False"))
        {
            await connection.OpenAsync();
            foreach (var (name, make, model) in new[] { ("50% off.png", "ACME\\X", "Model_1"), ("a_b.png", "Canon", "EOS"), ("axb.png", "canon", "EOSx1"), ("Дача.png", "ЗЕНИТ", "ЕТ") })
            {
                await using var command = connection.CreateCommand();
                command.CommandText = "INSERT OR REPLACE INTO asset_metadata (asset_id, camera_make, camera_model) VALUES ($id, $make, $model);";
                command.Parameters.AddWithValue("$id", ids[name]);
                command.Parameters.AddWithValue("$make", make);
                command.Parameters.AddWithValue("$model", model);
                await command.ExecuteNonQueryAsync();
            }
        }

        CameraSpellings.Forget();
        var catalog = new LibraryCatalogService();
        async Task<string[]> FoundAsync(LibraryCatalogQuery query)
            => (await catalog.ListAssetsAsync(fixture.Paths, query with { Limit = 50 })).Select(asset => asset.OriginalFilename).Order(StringComparer.Ordinal).ToArray();

        // Short searches (1 or 2 characters): "%" and "_" are themselves, not "anything".
        Assert.Equal(["50% off.png"], await FoundAsync(new LibraryCatalogQuery(SearchText: "%")));
        Assert.Equal(["a_b.png"], await FoundAsync(new LibraryCatalogQuery(SearchText: "_b")));
        Assert.Equal(["a_b.png", "axb.png"], await FoundAsync(new LibraryCatalogQuery(SearchText: "B")));
        Assert.Equal(["Дача.png"], await FoundAsync(new LibraryCatalogQuery(SearchText: "дА")));

        // The camera filter: ASCII by LIKE, any case; "\" and "_" as themselves; Cyrillic by Pearl's function.
        Assert.Equal(["a_b.png", "axb.png"], await FoundAsync(new LibraryCatalogQuery(CameraMake: "CANON")));
        Assert.Equal(["50% off.png"], await FoundAsync(new LibraryCatalogQuery(CameraMake: "me\\x")));
        Assert.Equal(["50% off.png"], await FoundAsync(new LibraryCatalogQuery(CameraMake: "l_1")));
        Assert.Equal(["Дача.png"], await FoundAsync(new LibraryCatalogQuery(CameraMake: "зенит")));
        Assert.Equal(["axb.png"], await FoundAsync(new LibraryCatalogQuery(CameraModel: "x1")));
    }

    [Fact]
    public async Task A_search_that_finds_most_of_the_library_finds_exactly_what_the_usual_one_finds()
    {
        // T159: a search finding more than half of the library is written as "not what it does not find" (faster on 100k);
        // the answer must be the same, also right after photos came in without a search row yet.
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            for (var index = 0; index < 8; index++)
            {
                TestImageFactory.CreatePng(Path.Combine(root, $"IMG_{index:0000}.png"), 20 + index, 20);
            }

            TestImageFactory.CreatePng(Path.Combine(root, "Дача 1.png"), 40, 20);
            TestImageFactory.CreatePng(Path.Combine(root, "Дача 2.png"), 41, 20);
        });
        var catalog = new LibraryCatalogService();
        async Task<string[]> FoundAsync(string search)
            => (await catalog.ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery(SearchText: search, Limit: 50))).Select(asset => asset.OriginalFilename).Order(StringComparer.Ordinal).ToArray();
        var images = Enumerable.Range(0, 8).Select(index => $"IMG_{index:0000}.png").ToArray();

        Assert.Equal(images, await FoundAsync("IMG_"));            // 8 of 10: the inverted condition
        Assert.Equal(images, await FoundAsync("i"));               // 1 letter, 8 of 10 ("IMG", any case)
        Assert.Equal(["Дача 1.png", "Дача 2.png"], await FoundAsync("дача"));
        Assert.Equal(["IMG_0003.png"], await FoundAsync("0003"));

        // A new photo without its search row yet: the search writes it first (catch-up), and the answer stays right.
        TestImageFactory.CreatePng(Path.Combine(fixture.SourceRoot, "Дача 3.png"), 42, 20);
        await fixture.ReconcileAsync();
        Assert.Equal(images, await FoundAsync("IMG_"));
        Assert.Equal(3, (await FoundAsync("дача")).Length);
    }

    [Theory]
    [InlineData("abc", "%abc%")]
    [InlineData("50%", "%50\\%%")]
    [InlineData("a_b", "%a\\_b%")]
    [InlineData("a\\b", "%a\\\\b%")]
    public void An_ascii_text_is_a_LIKE_pattern_that_matches_only_itself(string text, string pattern)
    {
        using var command = new SqliteCommand();
        var condition = CatalogSearch.ContainsCondition("s.body", "$p", text, command);
        Assert.Equal("s.body LIKE $p ESCAPE '\\'", condition);
        Assert.Equal(pattern, command.Parameters["$p"].Value);

        using var cyrillic = new SqliteCommand();
        Assert.Equal("pearl_contains(s.body, $p)", CatalogSearch.ContainsCondition("s.body", "$p", "дача", cyrillic));
    }
}
