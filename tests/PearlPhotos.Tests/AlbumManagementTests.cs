using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// Album management in the catalog: rename, delete and remove items. An album is only a catalog list; none of these
/// touch a photo, its file on disk, or Trash.
/// </summary>
public sealed class AlbumManagementTests
{
    private readonly LibraryCatalogService catalog = new();

    [Fact]
    public async Task Rename_changes_the_name_and_keeps_the_items()
    {
        await using var fixture = await CreatePhotosAsync("A.JPG");
        var albums = new AlbumRepository(fixture.Paths);
        var album = await albums.CreateAsync("Summer");
        await albums.AddAssetAsync(album.AlbumId, await fixture.AssetIdAsync("A.JPG"));

        var renamed = await albums.RenameAsync(album.AlbumId, "  Summer 2020  ");

        Assert.Equal("Summer 2020", renamed.Name);
        Assert.Equal(1, renamed.AssetCount);
        Assert.True(renamed.UpdatedAtUtc >= album.UpdatedAtUtc);
        Assert.Equal("Summer 2020", Assert.Single(await albums.ListAsync()).Name);
    }

    [Fact]
    public async Task Rename_to_an_empty_name_is_refused_and_keeps_the_old_name()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var albums = new AlbumRepository(paths);
            var album = await albums.CreateAsync("Summer");

            await Assert.ThrowsAsync<ArgumentException>(() => albums.RenameAsync(album.AlbumId, "   "));

            Assert.Equal("Summer", Assert.Single(await albums.ListAsync()).Name);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Rename_to_another_albums_name_in_different_case_is_refused()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var albums = new AlbumRepository(paths);
            await albums.CreateAsync("Summer");
            var trip = await albums.CreateAsync("Trip");

            await albums.CreateAsync("Лето");

            var error = await Assert.ThrowsAsync<AlbumNameTakenException>(() => albums.RenameAsync(trip.AlbumId, "sUMMER"));
            Assert.Contains("already exists", error.Message);
            // Not only ASCII: Cyrillic names differing in case are the same name too.
            await Assert.ThrowsAsync<AlbumNameTakenException>(() => albums.RenameAsync(trip.AlbumId, "лЕТО"));

            Assert.Equal(["Summer", "Trip", "Лето"], (await albums.ListAsync()).Select(album => album.Name));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Rename_may_change_only_the_case_of_the_albums_own_name()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var albums = new AlbumRepository(paths);
            var album = await albums.CreateAsync("summer");

            Assert.Equal("Summer", (await albums.RenameAsync(album.AlbumId, "Summer")).Name);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Delete_removes_the_album_and_memberships_but_not_the_photos_or_files()
    {
        await using var fixture = await CreatePhotosAsync("A.JPG", "B.JPG");
        var albums = new AlbumRepository(fixture.Paths);
        var album = await albums.CreateAsync("Summer");
        var other = await albums.CreateAsync("Trip");
        var a = await fixture.AssetIdAsync("A.JPG");
        var b = await fixture.AssetIdAsync("B.JPG");
        await albums.AddAssetAsync(album.AlbumId, a);
        await albums.AddAssetAsync(album.AlbumId, b);
        await albums.AddAssetAsync(other.AlbumId, a);

        Assert.True(await albums.DeleteAsync(album.AlbumId));

        Assert.Equal("Trip", Assert.Single(await albums.ListAsync()).Name);
        Assert.Equal(0, await CountMembershipsAsync(fixture.Paths, album.AlbumId));
        Assert.Equal(1, await CountMembershipsAsync(fixture.Paths, other.AlbumId));
        Assert.Equal(2, (await fixture.ListCatalogAsync()).Count);
        Assert.Equal(0, (await new TrashRepository(fixture.Paths).CountAsync()));
        Assert.True(File.Exists(Path.Combine(fixture.SourceRoot, "A.JPG")));
        Assert.True(File.Exists(Path.Combine(fixture.SourceRoot, "B.JPG")));
        Assert.False(await albums.DeleteAsync(album.AlbumId));
    }

    [Fact]
    public async Task Remove_assets_takes_a_batch_out_of_the_album_and_updates_its_date()
    {
        await using var fixture = await CreatePhotosAsync("A.JPG", "B.JPG", "C.JPG");
        var albums = new AlbumRepository(fixture.Paths);
        var album = await albums.CreateAsync("Summer");
        var ids = new List<string>();
        foreach (var name in new[] { "A.JPG", "B.JPG", "C.JPG" })
        {
            ids.Add(await fixture.AssetIdAsync(name));
            await albums.AddAssetAsync(album.AlbumId, ids[^1]);
        }

        var before = Assert.Single(await albums.ListAsync()).UpdatedAtUtc;
        await Task.Delay(20);

        var removed = await albums.RemoveAssetsAsync(album.AlbumId, [ids[0], ids[1], ids[1], "not-in-album"]);

        Assert.Equal(2, removed);
        var after = Assert.Single(await albums.ListAsync());
        Assert.Equal(1, after.AssetCount);
        Assert.True(after.UpdatedAtUtc > before);
        Assert.Equal(ids[2], Assert.Single(await catalog.ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery(AlbumId: album.AlbumId))).AssetId);
        // The items are still in the library, on disk, and not in Trash.
        Assert.Equal(3, (await fixture.ListCatalogAsync()).Count);
        Assert.Equal(0, (await new TrashRepository(fixture.Paths).CountAsync()));
        Assert.All(new[] { "A.JPG", "B.JPG", "C.JPG" }, name => Assert.True(File.Exists(Path.Combine(fixture.SourceRoot, name))));
    }

    [Fact]
    public async Task Remove_assets_that_are_not_in_the_album_changes_nothing()
    {
        await using var fixture = await CreatePhotosAsync("A.JPG");
        var albums = new AlbumRepository(fixture.Paths);
        var album = await albums.CreateAsync("Summer");
        var before = Assert.Single(await albums.ListAsync()).UpdatedAtUtc;

        Assert.Equal(0, await albums.RemoveAssetsAsync(album.AlbumId, [await fixture.AssetIdAsync("A.JPG")]));
        Assert.Equal(0, await albums.RemoveAssetsAsync(album.AlbumId, []));

        Assert.Equal(before, Assert.Single(await albums.ListAsync()).UpdatedAtUtc);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Remove_takes_the_whole_Live_Photo_out_whether_the_photo_or_the_movie_is_named(bool nameTheMovie)
    {
        var identifier = LivePhotoFixtures.NewIdentifier();
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_2807.JPG"), identifier);
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_2808.MOV"), identifier);
        });
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        var pair = Assert.Single(await new LivePhotoRepository(fixture.Paths).ListAsync());
        var albums = new AlbumRepository(fixture.Paths);
        var album = await albums.CreateAsync("Summer");
        await albums.AddAssetAsync(album.AlbumId, pair.StillAssetId!);
        // A membership left on the movie from before the pair was linked.
        await InsertRawMembershipAsync(fixture.Paths, album.AlbumId, pair.MotionAssetId!);

        var removed = await albums.RemoveAssetsAsync(album.AlbumId, [nameTheMovie ? pair.MotionAssetId! : pair.StillAssetId!]);

        Assert.Equal(1, removed);
        Assert.Equal(0, Assert.Single(await albums.ListAsync()).AssetCount);
        Assert.Equal(0, await CountMembershipsAsync(fixture.Paths, album.AlbumId));
        Assert.Single(await fixture.ListCatalogAsync());
        Assert.True(File.Exists(Path.Combine(fixture.SourceRoot, "IMG_2807.JPG")));
        Assert.True(File.Exists(Path.Combine(fixture.SourceRoot, "IMG_2808.MOV")));
    }

    [Fact]
    public async Task Add_assets_puts_a_batch_back_once_with_Live_Photos_as_their_photo()
    {
        var identifier = LivePhotoFixtures.NewIdentifier();
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_2807.JPG"), identifier);
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_2808.MOV"), identifier);
            LivePhotoFixtures.CreateStill(Path.Combine(root, "A.JPG"), LivePhotoFixtures.NewIdentifier());
        });
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        var pair = Assert.Single(await new LivePhotoRepository(fixture.Paths).ListAsync());
        var albums = new AlbumRepository(fixture.Paths);
        var album = await albums.CreateAsync("Summer");
        var photo = await fixture.AssetIdAsync("A.JPG");

        var added = await albums.AddAssetsAsync(album.AlbumId, [pair.MotionAssetId!, photo, photo]);
        var again = await albums.AddAssetsAsync(album.AlbumId, [pair.StillAssetId!, photo]);

        Assert.Equal(2, added);
        Assert.Equal(0, again);
        Assert.Equal(2, Assert.Single(await albums.ListAsync()).AssetCount);
        Assert.Equal(2, await CountMembershipsAsync(fixture.Paths, album.AlbumId));
    }

    private static Task<IndexedRootFixture> CreatePhotosAsync(params string[] names)
        => IndexedRootFixture.CreateAsync(root =>
        {
            foreach (var name in names)
            {
                LivePhotoFixtures.CreateStill(Path.Combine(root, name), LivePhotoFixtures.NewIdentifier());
            }
        });

    private static async Task<int> CountMembershipsAsync(LibraryPaths paths, string albumId)
    {
        await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM album_assets WHERE album_id = $album_id;";
        command.Parameters.AddWithValue("$album_id", albumId);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private static async Task InsertRawMembershipAsync(LibraryPaths paths, string albumId, string assetId)
    {
        await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO album_assets (album_id, asset_id, added_at_utc) VALUES ($album_id, $asset_id, $added);";
        command.Parameters.AddWithValue("$album_id", albumId);
        command.Parameters.AddWithValue("$asset_id", assetId);
        command.Parameters.AddWithValue("$added", DateTimeOffset.UtcNow.ToString("O"));
        await command.ExecuteNonQueryAsync();
    }
}
