using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T145: "Canon" and "CANON", "NIKON CORPORATION" and "Nikon Corporation" (and "ЗЕНИТ" and "Зенит": SQLite's NOCASE
/// folds only A–Z) are one camera: the camera filter and the search find them all, and Pearl shows each camera the way
/// most of the library's files write it. Nothing in the catalog changes (no migration).
/// </summary>
public sealed class CameraCaseT145Tests
{
    [Fact]
    public async Task One_camera_whatever_its_case_in_the_filter_the_search_and_on_screen()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            for (var index = 0; index < 9; index++)
            {
                TestImageFactory.CreateJpeg(Path.Combine(root, $"photo-{index}.jpg"));
            }
        });
        var ids = (await fixture.ListCatalogAsync()).Select(asset => asset.AssetId).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(9, ids.Count);
        (string Make, string Model)[] written =
        [
            ("Canon", "Canon EOS 5D"), ("Canon", "Canon EOS 5D"), ("Canon", "Canon EOS 5D"), ("CANON", "CANON EOS 5D"),
            ("NIKON CORPORATION", "NIKON D750"), ("Nikon Corporation", "Nikon D750"),
            ("ЗЕНИТ", "ЗЕНИТ-ЕТ"), ("Зенит", "Зенит-ЕТ"), ("Зенит", "Зенит-ЕТ")
        ];
        await using (var connection = new SqliteConnection($"Data Source={fixture.Paths.DatabaseFile};Pooling=False"))
        {
            await connection.OpenAsync();
            for (var index = 0; index < ids.Count; index++)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = "INSERT OR REPLACE INTO asset_metadata (asset_id, camera_make, camera_model) VALUES ($id, $make, $model);";
                command.Parameters.AddWithValue("$id", ids[index]);
                command.Parameters.AddWithValue("$make", written[index].Make);
                command.Parameters.AddWithValue("$model", written[index].Model);
                await command.ExecuteNonQueryAsync();
            }
        }

        CameraSpellings.Forget();
        var catalog = new LibraryCatalogService();
        async Task<int> CountAsync(LibraryCatalogQuery query) => (await catalog.ListAssetsAsync(fixture.Paths, query with { Limit = 100 })).Count;

        // The camera filter, in any case.
        Assert.Equal(4, await CountAsync(new LibraryCatalogQuery(CameraMake: "canon")));
        Assert.Equal(4, await CountAsync(new LibraryCatalogQuery(CameraMake: "CANON")));
        Assert.Equal(2, await CountAsync(new LibraryCatalogQuery(CameraMake: "nikon corporation")));
        Assert.Equal(2, await CountAsync(new LibraryCatalogQuery(CameraMake: "Nikon")));
        Assert.Equal(3, await CountAsync(new LibraryCatalogQuery(CameraMake: "зенит")));
        Assert.Equal(3, await CountAsync(new LibraryCatalogQuery(CameraMake: "ЗЕНИТ-ет")));

        // The search box.
        Assert.Equal(3, await CountAsync(new LibraryCatalogQuery(SearchText: "зенит")));
        Assert.Equal(4, await CountAsync(new LibraryCatalogQuery(SearchText: "CANON EOS")));

        // On screen: the spelling most files use; a tie goes to the one with small letters.
        var shown = (await catalog.ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery(Limit: 100)))
            .ToDictionary(asset => asset.AssetId, asset => (asset.CameraMake, asset.CameraModel));
        Assert.Equal(("Canon", "Canon EOS 5D"), shown[ids[3]]);
        Assert.Equal(("Nikon Corporation", "Nikon D750"), shown[ids[4]]);
        Assert.Equal(("Зенит", "Зенит-ЕТ"), shown[ids[6]]);
        Assert.Single(shown.Values.Select(camera => CameraName.Format(camera.CameraMake, camera.CameraModel)).Where(name => name!.Contains("5D", StringComparison.Ordinal)).Distinct());
        var details = await catalog.GetAssetDetailsAsync(fixture.Paths, ids[3]);
        Assert.Equal(("Canon", "Canon EOS 5D"), (details!.CameraMake, details.CameraModel));

        // The catalog keeps what each file says.
        await using var check = new SqliteConnection($"Data Source={fixture.Paths.DatabaseFile};Pooling=False");
        await check.OpenAsync();
        await using var read = check.CreateCommand();
        read.CommandText = "SELECT camera_make FROM asset_metadata WHERE asset_id = $id;";
        read.Parameters.AddWithValue("$id", ids[3]);
        Assert.Equal("CANON", await read.ExecuteScalarAsync());
    }
}
