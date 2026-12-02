using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T159 (D48): Similar photos' "Put N in Pearl Trash". Many groups in one go; the removed shots go to Pearl Trash (a Live
/// Photo with its movie), the kept ones take over the albums and the favorite of the removed ones of their group; Ctrl+Z
/// takes back exactly that; a shot restored from Pearl Trash later has its albums and favorite; no file is touched.
/// </summary>
public sealed class KeepAndTrashT159Tests
{
    [Fact]
    public async Task Removed_shots_go_to_Pearl_Trash_and_the_kept_ones_take_over_their_albums_and_favorite()
    {
        await using var library = await Library.CreateAsync();
        var (k1, t1, t2, k2, k3, t3) = (library["k1"], library["t1"], library["t2"], library["k2"], library["k3"], library["t3"]);
        var albums = new AlbumRepository(library.Paths);
        var x = (await albums.CreateAsync("Дача")).AlbumId;
        var y = (await albums.CreateAsync("Лето")).AlbumId;
        await albums.AddAssetAsync(x, t1);
        await albums.AddAssetAsync(y, t2);
        await albums.AddAssetAsync(y, k1);
        await albums.AddAssetAsync(x, t3);
        await new AssetRepository(library.Paths).SetFavoriteAsync(t1, true);
        var files = LibraryRootIndexingTests.SnapshotFiles(library.Source);

        var action = await new DesktopLibraryCoordinator().KeepAndTrashAsync(library.Paths,
        [
            new KeepAndTrashGroup([k1], [t1, t2]),
            new KeepAndTrashGroup([k2, k3], [t3])
        ]);

        // In Pearl Trash, with Pearl Trash's own rows and reason; the files where they were.
        Assert.Equal([t1, t2, t3], action.TrashedTiles);
        foreach (var removed in new[] { t1, t2, t3 })
        {
            Assert.Equal(1L, await library.ScalarAsync($"SELECT is_deleted FROM assets WHERE id = '{removed}';"));
            Assert.Equal(KeepAndTrashService.TrashReason, await library.ScalarAsync($"SELECT reason FROM trash_items WHERE asset_id = '{removed}';"));
        }

        Assert.Equal(files, LibraryRootIndexingTests.SnapshotFiles(library.Source));

        // k1: the favorite and album X of its group (Y it had already); k2 and k3: album X of t3, no favorite (t3 was none).
        Assert.Equal([k1], action.FavoritesGiven);
        Assert.Equal(
            [new KeepAndTrashAlbumPlace(x, k1), new KeepAndTrashAlbumPlace(x, k2), new KeepAndTrashAlbumPlace(x, k3)],
            action.AlbumPlacesGiven.OrderBy(place => place.AssetId == k1 ? 0 : place.AssetId == k2 ? 1 : 2).ToList());
        Assert.Equal(1L, await library.ScalarAsync($"SELECT is_favorite FROM assets WHERE id = '{k1}';"));
        Assert.Equal(0L, await library.ScalarAsync($"SELECT is_favorite FROM assets WHERE id = '{k2}';"));
        Assert.Equal(2L, await library.ScalarAsync($"SELECT COUNT(*) FROM album_assets WHERE asset_id = '{k1}';"));
        Assert.Empty(action.SkippedGroups);
        Assert.Empty(action.AlreadyGone);

        // Restored from Pearl Trash later: its albums and favorite are still its own.
        await new TrashService().RestoreAsync(library.Paths, t1);
        Assert.Equal(1L, await library.ScalarAsync($"SELECT is_favorite FROM assets WHERE id = '{t1}';"));
        Assert.Equal(1L, await library.ScalarAsync($"SELECT COUNT(*) FROM album_assets WHERE asset_id = '{t1}' AND album_id = '{x}';"));
    }

    [Fact]
    public async Task Undo_takes_back_exactly_what_the_action_did_and_nothing_else()
    {
        await using var library = await Library.CreateAsync();
        var (k1, t1, t2, other) = (library["k1"], library["t1"], library["t2"], library["k2"]);
        var albums = new AlbumRepository(library.Paths);
        var x = (await albums.CreateAsync("Дача")).AlbumId;
        var y = (await albums.CreateAsync("Лето")).AlbumId;
        await albums.AddAssetAsync(x, t1);
        await albums.AddAssetAsync(y, t2);
        await albums.AddAssetAsync(y, k1);
        await new AssetRepository(library.Paths).SetFavoriteAsync(t2, true);
        var coordinator = new DesktopLibraryCoordinator();

        var action = await coordinator.KeepAndTrashAsync(library.Paths, [new KeepAndTrashGroup([k1], [t1, t2])]);
        // Meanwhile the person puts another photo in Pearl Trash themselves.
        await new TrashService().MoveToTrashAsync(library.Paths, other);

        var undo = await coordinator.UndoKeepAndTrashAsync(library.Paths, action);

        Assert.Equal((2, 1, 1), (undo.Restored, undo.FavoritesTakenBack, undo.AlbumPlacesTakenBack));
        Assert.Empty(undo.NotRestored);
        foreach (var back in new[] { t1, t2 })
        {
            Assert.Equal(0L, await library.ScalarAsync($"SELECT is_deleted FROM assets WHERE id = '{back}';"));
            Assert.Equal(0L, await library.ScalarAsync($"SELECT COUNT(*) FROM trash_items WHERE asset_id = '{back}';"));
        }

        // k1 as it was before: not a favorite, in album Y (its own), not in album X (given, taken back).
        Assert.Equal(0L, await library.ScalarAsync($"SELECT is_favorite FROM assets WHERE id = '{k1}';"));
        Assert.Equal(1L, await library.ScalarAsync($"SELECT COUNT(*) FROM album_assets WHERE asset_id = '{k1}' AND album_id = '{y}';"));
        Assert.Equal(0L, await library.ScalarAsync($"SELECT COUNT(*) FROM album_assets WHERE asset_id = '{k1}' AND album_id = '{x}';"));
        // The removed ones keep theirs; the other photo stays in Pearl Trash.
        Assert.Equal(1L, await library.ScalarAsync($"SELECT is_favorite FROM assets WHERE id = '{t2}';"));
        Assert.Equal(1L, await library.ScalarAsync($"SELECT COUNT(*) FROM album_assets WHERE asset_id = '{t1}' AND album_id = '{x}';"));
        Assert.Equal(1L, await library.ScalarAsync($"SELECT is_deleted FROM assets WHERE id = '{other}';"));

        // A second Ctrl+Z finds nothing more to do.
        var again = await coordinator.UndoKeepAndTrashAsync(library.Paths, action);
        Assert.Equal((0, 0, 0), (again.Restored, again.FavoritesTakenBack, again.AlbumPlacesTakenBack));
    }

    [Fact]
    public async Task A_Live_Photo_goes_with_its_movie_and_comes_back_with_it()
    {
        await using var library = await Library.CreateAsync();
        var (keep, still, movie) = (library["k1"], library["t1"], library["t3"]);
        await library.ExecuteAsync(
            $"""
            INSERT INTO live_photos (id, still_asset_id, motion_asset_id, pairing_method, pairing_confidence_score, status, created_at_utc, updated_at_utc)
            VALUES ('lp1', '{still}', '{movie}', 'ContentIdentifier', 100, 'Complete', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');
            """);

        var service = new KeepAndTrashService(library.Paths);
        var action = await service.ApplyAsync([new KeepAndTrashGroup([keep], [still])]);
        Assert.Equal([still], action.TrashedTiles);
        Assert.Equal([still, movie], action.TrashedAssets);
        Assert.Equal(1L, await library.ScalarAsync($"SELECT is_deleted FROM assets WHERE id = '{movie}';"));

        await service.UndoAsync(action);
        Assert.Equal(0L, await library.ScalarAsync($"SELECT COUNT(*) FROM assets WHERE id IN ('{still}', '{movie}') AND is_deleted = 1;"));
    }

    [Fact]
    public async Task A_group_whose_kept_shot_is_gone_is_left_as_it_was_and_a_shot_twice_is_refused()
    {
        await using var library = await Library.CreateAsync();
        var (k1, t1, k2, t2, t3) = (library["k1"], library["t1"], library["k2"], library["t2"], library["t3"]);
        var trash = new TrashService();
        await trash.MoveToTrashAsync(library.Paths, k1);
        await trash.MoveToTrashAsync(library.Paths, t3);
        var service = new KeepAndTrashService(library.Paths);

        var action = await service.ApplyAsync(
        [
            new KeepAndTrashGroup([k1], [t1]),
            new KeepAndTrashGroup([k2], [t2, t3])
        ]);

        // The first group: its kept shot is in Trash, so t1 stays. The second: t3 was there already.
        Assert.Equal(0L, await library.ScalarAsync($"SELECT is_deleted FROM assets WHERE id = '{t1}';"));
        Assert.Equal([k1], Assert.Single(action.SkippedGroups).Keep);
        Assert.Equal([t2], action.TrashedTiles);
        Assert.Equal([t3], action.AlreadyGone);

        await Assert.ThrowsAsync<ArgumentException>(() => service.ApplyAsync([new KeepAndTrashGroup([k2], [k2])]));
        await Assert.ThrowsAsync<ArgumentException>(() => service.ApplyAsync([new KeepAndTrashGroup([k2], [t1]), new KeepAndTrashGroup([t2], [t1])]));
    }

    /// <summary>A library of 6 photos: k1, k2, k3 (to keep), t1, t2, t3 (to remove), by file name.</summary>
    private sealed class Library : IAsyncDisposable
    {
        private readonly IndexedRootFixture fixture;
        private readonly Dictionary<string, string> ids;

        private Library(IndexedRootFixture fixture, Dictionary<string, string> ids)
            => (this.fixture, this.ids) = (fixture, ids);

        public LibraryPaths Paths => fixture.Paths;

        public string Source => fixture.SourceRoot;

        public string this[string name] => ids[name];

        public static async Task<Library> CreateAsync()
        {
            string[] names = ["k1", "k2", "k3", "t1", "t2", "t3"];
            var fixture = await IndexedRootFixture.CreateAsync(root =>
            {
                for (var index = 0; index < names.Length; index++)
                {
                    TestImageFactory.CreatePng(Path.Combine(root, names[index] + ".png"), 20 + index, 20);
                }
            });
            var ids = new Dictionary<string, string>();
            foreach (var name in names)
            {
                ids[name] = await fixture.AssetIdAsync(name + ".png");
            }

            return new Library(fixture, ids);
        }

        public async Task<object?> ScalarAsync(string sql)
        {
            await using var connection = new SqliteConnection($"Data Source={Paths.DatabaseFile};Pooling=False");
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            return await command.ExecuteScalarAsync();
        }

        public async Task ExecuteAsync(string sql)
        {
            await using var connection = new SqliteConnection($"Data Source={Paths.DatabaseFile};Pooling=False");
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }

        public ValueTask DisposeAsync() => fixture.DisposeAsync();
    }
}
