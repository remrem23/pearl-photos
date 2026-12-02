using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Storage;

/// <summary>What happens to one duplicate copy (its Live Photo movie always follows it).</summary>
public enum DuplicateRemovalMode
{
    /// <summary>Into Pearl Trash: the file stays where it is and can be restored from Pearl Trash.</summary>
    PearlTrashOnly,

    /// <summary>The file was moved into the Windows Recycle Bin (library-folder copies only).</summary>
    WindowsRecycleBin
}

/// <summary>
/// A copy to remove, as the action service verified it on disk. For the Windows Recycle Bin, <see cref="MotionRecycled"/>
/// says whether the movie left its folder too (the photo always did when the removal is written).
/// </summary>
public sealed record DuplicateRemoval(string AssetId, string? MotionAssetId, DuplicateRemovalMode Mode, bool MotionRecycled = false);

/// <summary>A verified plan: the group's SHA-256, the copy that stays and the copies to remove.</summary>
public sealed record DuplicateActionPlan(
    string Sha256,
    string KeeperAssetId,
    string? KeeperMotionAssetId,
    IReadOnlyList<DuplicateRemoval> Removals,
    bool TransferMemberships);

/// <param name="MovedToPearlTrash">Assets (photos and movies) this action put into Pearl Trash.</param>
public sealed record DuplicateCatalogChange(int FavoritesTransferred, int AlbumMembershipsTransferred, IReadOnlyList<string> MovedToPearlTrash);

/// <summary>The catalog no longer matches what was checked (another change came first); nothing was written.</summary>
public sealed class DuplicateCatalogChangedException(string message) : InvalidOperationException(message);

/// <summary>
/// Writes a duplicate action to the catalog in one transaction: the copy to keep and every copy to remove are checked
/// again (still in the catalog, present, not in Trash, same current SHA-256), favorites and album memberships are copied
/// to the kept copy when asked, copies go to Pearl Trash with the same rows Pearl Trash writes, and copies moved to the
/// Windows Recycle Bin become Missing (their file is gone; if it comes back the reconciler shows it again) and removed by
/// the person (T198: never offered as "missing"). Never touches files.
/// </summary>
public sealed class DuplicateActionStore : SqliteRepositoryBase
{
    public const string RemovedReason = "Duplicate: another copy was kept";
    public const string MotionReason = "Live Photo motion follows its photo";

    public DuplicateActionStore(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    public async Task<DuplicateCatalogChange> ApplyAsync(DuplicateActionPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Removals.Count == 0)
        {
            throw new ArgumentException("A duplicate action removes at least one copy.", nameof(plan));
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;
            await EnsureStillCopyAsync(connection, transaction, plan.KeeperAssetId, plan.Sha256, cancellationToken).ConfigureAwait(false);
            foreach (var removal in plan.Removals)
            {
                await EnsureStillCopyAsync(connection, transaction, removal.AssetId, plan.Sha256, cancellationToken).ConfigureAwait(false);
            }

            var (favorites, memberships) = plan.TransferMemberships
                ? await TransferMembershipsAsync(connection, transaction, plan, now, cancellationToken).ConfigureAwait(false)
                : (0, 0);
            var trashed = new List<string>();

            foreach (var removal in plan.Removals)
            {
                if (removal.Mode == DuplicateRemovalMode.PearlTrashOnly)
                {
                    if (await MoveToPearlTrashAsync(connection, transaction, removal.AssetId, RemovedReason, now, cancellationToken).ConfigureAwait(false))
                    {
                        trashed.Add(removal.AssetId);
                    }

                    if (removal.MotionAssetId is { } motion
                        && await MoveToPearlTrashAsync(connection, transaction, motion, MotionReason, now, cancellationToken).ConfigureAwait(false))
                    {
                        trashed.Add(motion);
                    }

                    // T100 stage C: a DVD movie's other VOBs go to Pearl Trash with its tile.
                    foreach (var part in await DvdPartsAsync(connection, transaction, removal.AssetId, cancellationToken).ConfigureAwait(false))
                    {
                        if (await MoveToPearlTrashAsync(connection, transaction, part, "DVD part follows its movie", now, cancellationToken).ConfigureAwait(false))
                        {
                            trashed.Add(part);
                        }
                    }
                }
                else
                {
                    await MarkMissingAsync(connection, transaction, removal.AssetId, now, cancellationToken).ConfigureAwait(false);
                    if (removal.MotionAssetId is { } motion && removal.MotionRecycled)
                    {
                        await MarkMissingAsync(connection, transaction, motion, now, cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new DuplicateCatalogChange(favorites, memberships, trashed);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Checks (read only) that the kept copy and every copy to remove are still what was checked; throws
    /// <see cref="DuplicateCatalogChangedException"/> otherwise. Called under the write lock before any file is moved.
    /// </summary>
    public async Task VerifyAsync(DuplicateActionPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await EnsureStillCopyAsync(connection, transaction, plan.KeeperAssetId, plan.Sha256, cancellationToken).ConfigureAwait(false);
        foreach (var removal in plan.Removals)
        {
            await EnsureStillCopyAsync(connection, transaction, removal.AssetId, plan.Sha256, cancellationToken).ConfigureAwait(false);
        }

        await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Files that already left their folder for the Windows Recycle Bin become Missing and removed by the person, with no
    /// other check: the fallback when the full transaction could not be written (and a late answer of the Recycle Bin), so
    /// the catalog never keeps showing a file that is gone, nor calls it missing.
    /// </summary>
    public async Task MarkMissingAsync(IReadOnlyCollection<string> assetIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assetIds);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        foreach (var id in assetIds)
        {
            await MarkMissingAsync(connection, transaction, id, now, cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>"Keep all": the group stays hidden until it gains a copy (more than <paramref name="memberCount"/>).</summary>
    public async Task DismissAsync(string sha256, int memberCount, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sha256);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            INSERT INTO duplicate_dismissals (hash_value, member_count, dismissed_at_utc)
            VALUES ($hash, $count, $now)
            ON CONFLICT(hash_value) DO UPDATE SET member_count = excluded.member_count, dismissed_at_utc = excluded.dismissed_at_utc;
            """);
        command.AddParameter("$hash", sha256);
        command.AddParameter("$count", memberCount);
        command.AddParameter("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task EnsureStillCopyAsync(SqliteConnection connection, SqliteTransaction transaction, string assetId, string sha256, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand(
            $"""
            SELECT COUNT(*)
            FROM assets a
            JOIN asset_hashes h ON h.asset_id = a.id
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            WHERE a.id = $id AND h.hash_value = $hash
              AND {DuplicateHashSql.IsCurrent("h", "a")} AND {DuplicateHashSql.IsGroupMember("a", "lf")};
            """,
            transaction);
        command.AddParameter("$id", assetId);
        command.AddParameter("$hash", sha256);
        if (Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) != 1)
        {
            throw new DuplicateCatalogChangedException(Strings.DuplicateRemoval_CatalogChanged);
        }
    }

    private static async Task<(int Favorites, int Memberships)> TransferMembershipsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        DuplicateActionPlan plan,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var names = plan.Removals.Select((_, index) => $"$r{index}").ToList();
        var inList = string.Join(", ", names);
        var stamp = SqliteValue.ToUtcString(now);

        int favorites;
        await using (var favorite = connection.CreateCommand(
                         $"""
                         UPDATE assets SET is_favorite = 1
                         WHERE id = $keeper AND is_favorite = 0
                           AND EXISTS (SELECT 1 FROM assets r WHERE r.id IN ({inList}) AND r.is_favorite = 1);
                         """,
                         transaction))
        {
            favorite.AddParameter("$keeper", plan.KeeperAssetId);
            AddRemovals(favorite, plan, names);
            favorites = await favorite.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        int memberships;
        await using (var albums = connection.CreateCommand(
                         $"""
                         INSERT OR IGNORE INTO album_assets (album_id, asset_id, added_at_utc)
                         SELECT DISTINCT album_id, $keeper, $now FROM album_assets WHERE asset_id IN ({inList});
                         """,
                         transaction))
        {
            albums.AddParameter("$keeper", plan.KeeperAssetId);
            albums.AddParameter("$now", stamp);
            AddRemovals(albums, plan, names);
            memberships = await albums.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (memberships > 0)
        {
            await using var touch = connection.CreateCommand(
                $"UPDATE albums SET updated_at_utc = $now WHERE id IN (SELECT album_id FROM album_assets WHERE asset_id IN ({inList}));",
                transaction);
            touch.AddParameter("$now", stamp);
            AddRemovals(touch, plan, names);
            await touch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return (favorites, memberships);
    }

    private static void AddRemovals(SqliteCommand command, DuplicateActionPlan plan, IReadOnlyList<string> names)
    {
        for (var index = 0; index < names.Count; index++)
        {
            command.AddParameter(names[index], plan.Removals[index].AssetId);
        }
    }

    /// <summary>
    /// T100 stage C: the other VOBs of the DVD movie whose tile is <paramref name="assetId"/>.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> DvdPartsAsync(SqliteConnection connection, SqliteTransaction transaction, string assetId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand("SELECT part_asset_id FROM dvd_movie_parts WHERE movie_asset_id = $id ORDER BY sort_order;", transaction);
        command.AddParameter("$id", assetId);
        var parts = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            parts.Add(reader.GetString(0));
        }

        return parts;
    }

    /// <summary>
    /// The same rows <see cref="TrashService"/> writes: the asset marked deleted and a Trash item, which is not added again
    /// when one exists. False when the asset was already in Pearl Trash.
    /// </summary>
    internal static async Task<bool> MoveToPearlTrashAsync(SqliteConnection connection, SqliteTransaction transaction, string assetId, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        string libraryPath;
        await using (var select = connection.CreateCommand("SELECT library_path, is_deleted FROM assets WHERE id = $id AND deleted_permanently_at_utc IS NULL;", transaction))
        {
            select.AddParameter("$id", assetId);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new DuplicateCatalogChangedException(Strings.DuplicateRemoval_MovieGone);
            }

            libraryPath = reader.GetString(0);
            if (reader.GetInt32(1) != 0)
            {
                return false;
            }
        }

        await using (var mark = connection.CreateCommand(AssetRepository.MarkDeletedSql, transaction))
        {
            mark.AddParameter("$id", assetId);
            await mark.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var existing = connection.CreateCommand("SELECT COUNT(*) FROM trash_items WHERE asset_id = $id;", transaction))
        {
            existing.AddParameter("$id", assetId);
            if (Convert.ToInt32(await existing.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) > 0)
            {
                return true;
            }
        }

        await using var insert = connection.CreateCommand(TrashRepository.InsertSql, transaction);
        TrashRepository.AddTrashParameters(insert, new TrashItem(AssetId.New().Value, assetId, now, libraryPath, reason));
        await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// The file went to the Windows Recycle Bin: the asset is Missing (hidden; shown again if the file is put back) and, T198,
    /// removed by the person, so it is not one of the "missing items" a file deleted in Explorer is.
    /// </summary>
    private static async Task MarkMissingAsync(SqliteConnection connection, SqliteTransaction transaction, string assetId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand(
            "UPDATE assets SET source_state = 'Missing', missing_since_utc = COALESCE(missing_since_utc, $now), removed_by_person = $how WHERE id = $id;",
            transaction);
        command.AddParameter("$id", assetId);
        command.AddParameter("$now", SqliteValue.ToUtcString(now));
        command.AddParameter("$how", PersonRemoval.DuplicateRecycleBin);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
