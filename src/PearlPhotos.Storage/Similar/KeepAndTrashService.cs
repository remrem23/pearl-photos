using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Diagnostics;

namespace PearlPhotos.Storage;

/// <summary>
/// One group of similar photos as the person decided it (T159, D48): the shots to keep and the shots to put in Pearl
/// Trash. Pass every file of a снимок: both files of a RAW+JPEG pair; a Live Photo's movie and a DVD's other parts follow
/// their tile by themselves. An asset is in one list of one group only.
/// </summary>
public sealed record KeepAndTrashGroup(IReadOnlyList<string> Keep, IReadOnlyList<string> Trash);

/// <summary>An album place a kept shot was given (inherited from a shot that went to Trash).</summary>
public sealed record KeepAndTrashAlbumPlace(string AlbumId, string AssetId);

/// <summary>
/// What one "Put N in Pearl Trash" did, all of it, so that Undo takes back exactly this and nothing else. Keep it for
/// Ctrl+Z (in memory: an action of an earlier session is undone from Pearl Trash itself).
/// </summary>
/// <param name="TrashedTiles">The shots asked for that went to Pearl Trash (what the screen counts).</param>
/// <param name="TrashedAssets">Every record that went to Pearl Trash: those shots, their Live Photo movies, DVD parts.</param>
/// <param name="FavoritesGiven">Kept shots that became favorites because a shot of their group was one.</param>
/// <param name="AlbumPlacesGiven">Album places kept shots were given from shots of their group.</param>
/// <param name="SkippedGroups">Groups left as they were: a shot to keep is no longer in the library (deleted, in Trash).</param>
/// <param name="AlreadyGone">Shots to put in Trash that were already there or gone: nothing to do for them.</param>
public sealed record KeepAndTrashAction(
    string Id,
    DateTimeOffset AppliedAtUtc,
    IReadOnlyList<string> TrashedTiles,
    IReadOnlyList<string> TrashedAssets,
    IReadOnlyList<string> FavoritesGiven,
    IReadOnlyList<KeepAndTrashAlbumPlace> AlbumPlacesGiven,
    IReadOnlyList<KeepAndTrashGroup> SkippedGroups,
    IReadOnlyList<string> AlreadyGone);

/// <param name="Restored">Records brought back from Pearl Trash.</param>
/// <param name="NotRestored">Records that were not in Pearl Trash any more (restored by hand, deleted for good).</param>
public sealed record KeepAndTrashUndoResult(int Restored, int FavoritesTakenBack, int AlbumPlacesTakenBack, IReadOnlyList<string> NotRestored);

/// <summary>
/// T159 (D48): "Put N in Pearl Trash" of Similar photos, for many groups at once (a month's portion), in one transaction:
/// <list type="bullet">
/// <item>the shots to remove go to Pearl Trash with the rows Pearl Trash itself writes (a Live Photo with its movie, a
/// DVD with its parts); their files stay where they are, nothing is ever deleted for good;</item>
/// <item>the kept shots of each group take over the albums and the favorite of the removed ones of that group (a kept
/// shot that already has them keeps them as they are);</item>
/// <item><see cref="UndoAsync"/> brings those shots back from Pearl Trash and takes back what was given, exactly that;</item>
/// <item>a shot restored from Pearl Trash later has its albums and favorite: Trash never takes them away.</item>
/// </list>
/// </summary>
public sealed class KeepAndTrashService : SqliteRepositoryBase
{
    public const string TrashReason = "Similar photos: another shot was kept";

    private readonly Func<Func<Task>, CancellationToken, Task> writeGate;

    /// <param name="writeGate">Wraps each catalog write (the library write lock). Null runs it directly.</param>
    public KeepAndTrashService(LibraryPaths paths, Func<Func<Task>, CancellationToken, Task>? writeGate = null, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
        this.writeGate = writeGate ?? ((write, _) => write());
    }

    public async Task<KeepAndTrashAction> ApplyAsync(IReadOnlyList<KeepAndTrashGroup> groups, CancellationToken cancellationToken = default)
    {
        Validate(groups);
        var now = DateTimeOffset.UtcNow;
        var stamp = SqliteValue.ToUtcString(now);
        var trashedTiles = new List<string>();
        var trashedAssets = new List<string>();
        var favoritesGiven = new List<string>();
        var placesGiven = new List<KeepAndTrashAlbumPlace>();
        var skipped = new List<KeepAndTrashGroup>();
        var alreadyGone = new List<string>();

        await writeGate(async () =>
        {
            // Made again from the start if the gate tries the write a second time (nothing of a rolled-back try stays).
            foreach (var list in new System.Collections.IList[] { trashedTiles, trashedAssets, favoritesGiven, placesGiven, skipped, alreadyGone })
            {
                list.Clear();
            }

            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                foreach (var group in groups)
                {
                    if (!await AllInLibraryAsync(connection, transaction, group.Keep, cancellationToken).ConfigureAwait(false))
                    {
                        // A shot to keep is gone: removing the others could leave nothing of that moment. Left as it was.
                        skipped.Add(group);
                        continue;
                    }

                    var removing = new List<string>();
                    foreach (var assetId in group.Trash)
                    {
                        if (await IsInLibraryAsync(connection, transaction, assetId, cancellationToken).ConfigureAwait(false))
                        {
                            removing.Add(assetId);
                        }
                        else
                        {
                            alreadyGone.Add(assetId);
                        }
                    }

                    if (removing.Count == 0)
                    {
                        continue;
                    }

                    await GiveFavoriteAsync(connection, transaction, group.Keep, removing, favoritesGiven, cancellationToken).ConfigureAwait(false);
                    await GiveAlbumPlacesAsync(connection, transaction, group.Keep, removing, stamp, placesGiven, cancellationToken).ConfigureAwait(false);
                    foreach (var tile in removing)
                    {
                        if (await DuplicateActionStore.MoveToPearlTrashAsync(connection, transaction, tile, TrashReason, now, cancellationToken).ConfigureAwait(false))
                        {
                            trashedTiles.Add(tile);
                            trashedAssets.Add(tile);
                        }

                        if (await CompleteMotionAsync(connection, transaction, tile, cancellationToken).ConfigureAwait(false) is { } motion
                            && await DuplicateActionStore.MoveToPearlTrashAsync(connection, transaction, motion, DuplicateActionStore.MotionReason, now, cancellationToken).ConfigureAwait(false))
                        {
                            trashedAssets.Add(motion);
                        }

                        foreach (var part in await DuplicateActionStore.DvdPartsAsync(connection, transaction, tile, cancellationToken).ConfigureAwait(false))
                        {
                            if (await DuplicateActionStore.MoveToPearlTrashAsync(connection, transaction, part, "DVD part follows its movie", now, cancellationToken).ConfigureAwait(false))
                            {
                                trashedAssets.Add(part);
                            }
                        }
                    }
                }

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }, cancellationToken).ConfigureAwait(false);

        var action = new KeepAndTrashAction(AssetId.New().Value, now, trashedTiles, trashedAssets, favoritesGiven, placesGiven, skipped, alreadyGone);
        PearlLog.Info("similar", FormattableString.Invariant(
            $"Similar photos: {trashedTiles.Count} shot(s) put in Pearl Trash ({trashedAssets.Count} record(s)); kept shots were given {favoritesGiven.Count} favorite(s) and {placesGiven.Count} album place(s); {skipped.Count} group(s) left as they were, {alreadyGone.Count} shot(s) already gone. Action {action.Id}."));
        await RecordAsync(DiagnosticEventCodes.AssetMovedToTrash, "Asset moved to Pearl Photos Trash (Similar photos).", trashedAssets, cancellationToken).ConfigureAwait(false);
        return action;
    }

    /// <summary>
    /// Ctrl+Z: the shots of <paramref name="action"/> come back from Pearl Trash (those still there), and the favorites and
    /// album places it gave are taken back. Nothing else changes.
    /// </summary>
    public async Task<KeepAndTrashUndoResult> UndoAsync(KeepAndTrashAction action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        var restored = new List<string>();
        var notRestored = new List<string>();
        int favorites = 0, places = 0;
        await writeGate(async () =>
        {
            restored.Clear();
            notRestored.Clear();
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                foreach (var assetId in action.TrashedAssets)
                {
                    await using var restore = connection.CreateCommand(
                        """
                        UPDATE assets SET is_deleted = 0
                        WHERE id = $id AND is_deleted = 1 AND deleted_permanently_at_utc IS NULL
                          AND EXISTS (SELECT 1 FROM trash_items t WHERE t.asset_id = $id);
                        """,
                        transaction);
                    restore.AddParameter("$id", assetId);
                    if (await restore.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1)
                    {
                        await using var row = connection.CreateCommand("DELETE FROM trash_items WHERE asset_id = $id;", transaction);
                        row.AddParameter("$id", assetId);
                        await row.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                        restored.Add(assetId);
                    }
                    else
                    {
                        notRestored.Add(assetId);
                    }
                }

                favorites = 0;
                foreach (var assetId in action.FavoritesGiven)
                {
                    await using var favorite = connection.CreateCommand("UPDATE assets SET is_favorite = 0 WHERE id = $id AND is_favorite = 1;", transaction);
                    favorite.AddParameter("$id", assetId);
                    favorites += await favorite.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                places = 0;
                foreach (var place in action.AlbumPlacesGiven)
                {
                    await using var remove = connection.CreateCommand("DELETE FROM album_assets WHERE album_id = $album AND asset_id = $asset;", transaction);
                    remove.AddParameter("$album", place.AlbumId);
                    remove.AddParameter("$asset", place.AssetId);
                    places += await remove.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }, cancellationToken).ConfigureAwait(false);

        PearlLog.Info("similar", FormattableString.Invariant(
            $"Similar photos: action {action.Id} undone: {restored.Count} record(s) back from Pearl Trash ({notRestored.Count} no longer there), {favorites} favorite(s) and {places} album place(s) taken back."));
        await RecordAsync(DiagnosticEventCodes.AssetRestoredFromTrash, "Asset restored from Pearl Photos Trash (Similar photos, undo).", restored, cancellationToken).ConfigureAwait(false);
        return new KeepAndTrashUndoResult(restored.Count, favorites, places, notRestored);
    }

    private static void Validate(IReadOnlyList<KeepAndTrashGroup> groups)
    {
        ArgumentNullException.ThrowIfNull(groups);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in groups)
        {
            ArgumentNullException.ThrowIfNull(group);
            ArgumentNullException.ThrowIfNull(group.Keep);
            ArgumentNullException.ThrowIfNull(group.Trash);
            foreach (var assetId in group.Keep.Concat(group.Trash))
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(assetId);
                if (!seen.Add(assetId))
                {
                    throw new ArgumentException($"A shot is in one list of one group only: {assetId}", nameof(groups));
                }
            }
        }
    }

    /// <summary>In the library: its record exists, is not in Trash and was not deleted for good.</summary>
    private static async Task<bool> IsInLibraryAsync(SqliteConnection connection, SqliteTransaction transaction, string assetId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand(
            "SELECT COUNT(*) FROM assets WHERE id = $id AND is_deleted = 0 AND deleted_permanently_at_utc IS NULL;",
            transaction);
        command.AddParameter("$id", assetId);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) == 1;
    }

    private static async Task<bool> AllInLibraryAsync(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<string> assetIds, CancellationToken cancellationToken)
    {
        foreach (var assetId in assetIds)
        {
            if (!await IsInLibraryAsync(connection, transaction, assetId, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A removed shot was a favorite: every kept shot of the group that was not becomes one.</summary>
    private static async Task GiveFavoriteAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyList<string> keep,
        IReadOnlyList<string> removing,
        List<string> given,
        CancellationToken cancellationToken)
    {
        var anyFavorite = false;
        foreach (var assetId in removing)
        {
            await using var check = connection.CreateCommand("SELECT is_favorite FROM assets WHERE id = $id;", transaction);
            check.AddParameter("$id", assetId);
            anyFavorite |= Convert.ToInt32(await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) == 1;
        }

        if (!anyFavorite)
        {
            return;
        }

        foreach (var assetId in keep)
        {
            await using var favorite = connection.CreateCommand("UPDATE assets SET is_favorite = 1 WHERE id = $id AND is_favorite = 0;", transaction);
            favorite.AddParameter("$id", assetId);
            if (await favorite.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1)
            {
                given.Add(assetId);
            }
        }
    }

    /// <summary>Every album of a removed shot gets each kept shot of the group that is not in it yet.</summary>
    private static async Task GiveAlbumPlacesAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyList<string> keep,
        IReadOnlyList<string> removing,
        string stamp,
        List<KeepAndTrashAlbumPlace> given,
        CancellationToken cancellationToken)
    {
        var albums = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var assetId in removing)
        {
            await using var select = connection.CreateCommand("SELECT album_id FROM album_assets WHERE asset_id = $id;", transaction);
            select.AddParameter("$id", assetId);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                albums.Add(reader.GetString(0));
            }
        }

        foreach (var album in albums)
        {
            var added = false;
            foreach (var assetId in keep)
            {
                await using var insert = connection.CreateCommand(
                    "INSERT OR IGNORE INTO album_assets (album_id, asset_id, added_at_utc) VALUES ($album, $asset, $now);",
                    transaction);
                insert.AddParameter("$album", album);
                insert.AddParameter("$asset", assetId);
                insert.AddParameter("$now", stamp);
                if (await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1)
                {
                    given.Add(new KeepAndTrashAlbumPlace(album, assetId));
                    added = true;
                }
            }

            if (added)
            {
                await using var touch = connection.CreateCommand("UPDATE albums SET updated_at_utc = $now WHERE id = $album;", transaction);
                touch.AddParameter("$album", album);
                touch.AddParameter("$now", stamp);
                await touch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>The movie of a complete Live Photo whose still is <paramref name="assetId"/> (none otherwise).</summary>
    private static async Task<string?> CompleteMotionAsync(SqliteConnection connection, SqliteTransaction transaction, string assetId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand(
            "SELECT motion_asset_id FROM live_photos WHERE still_asset_id = $id AND status = 'Complete' AND motion_asset_id IS NOT NULL LIMIT 1;",
            transaction);
        command.AddParameter("$id", assetId);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
    }

    /// <summary>The same events Pearl Trash writes, for the history (best effort: the action itself is done).</summary>
    private async Task RecordAsync(string code, string message, IReadOnlyList<string> assetIds, CancellationToken cancellationToken)
    {
        try
        {
            var writer = new DiagnosticEventWriter(new DiagnosticEventRepository(Paths).AddAsync);
            foreach (var assetId in assetIds)
            {
                await writer.InfoAsync(DiagnosticModules.Trash, code, message, assetId: assetId, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is SqliteException or IOException or InvalidOperationException)
        {
            PearlLog.Warning("similar", "The Trash history of a Similar photos action was not written.", ex);
        }
    }
}
