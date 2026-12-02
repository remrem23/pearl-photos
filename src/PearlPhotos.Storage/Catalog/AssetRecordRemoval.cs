using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

/// <summary>
/// T168: the one list of what refers to an asset record, in an order the foreign keys accept, used by every path that
/// deletes asset records (a folder leaving the library, records of missing files). Before it, each path kept its own list;
/// tables added later (DVD movies, Beta 5) were forgotten and "Remove folder" failed with "FOREIGN KEY constraint failed".
/// <para>
/// The records to delete are in the temporary table <c>removing_assets</c> (<see cref="PrepareAsync"/>, then the caller
/// adds ids). <see cref="DeleteAsync"/> takes a DVD whole (its movie and every part, whichever was asked for), keeps the
/// other half of a Live Photo (as a photo or a video), unlinks history (imports, diagnostics, the iPhone's list), forgets
/// Similar photos' fingerprints and decisions about them, and deletes the records last. All inside the caller's
/// transaction: when anything fails, nothing changes. Never touches a file.
/// </para>
/// <para>
/// <c>AssetReferencesT168Tests</c> reads every table's foreign keys and asset columns from a new catalog and fails when one
/// is not in <see cref="Statements"/>: a new table that refers to assets has to be added here.
/// </para>
/// </summary>
public static class AssetRecordRemoval
{
    private const string Removing = "(SELECT id FROM removing_assets)";

    /// <summary>A DVD is one item: its movie and all its parts go together, whichever of them was asked for.</summary>
    public static readonly string[] DvdWhole =
    [
        $"INSERT OR IGNORE INTO removing_assets (id) SELECT movie_asset_id FROM dvd_movie_parts WHERE part_asset_id IN {Removing};",
        $"INSERT OR IGNORE INTO removing_assets (id) SELECT part_asset_id FROM dvd_movie_parts WHERE movie_asset_id IN {Removing};"
    ];

    /// <summary>T205: a photo's faces, the answers about them, whether it was looked at, the questions about its faces.</summary>
    public static readonly string[] FaceStatements =
    [
        $"DELETE FROM people_questions WHERE face_id IN (SELECT id FROM faces WHERE asset_id IN {Removing});",
        $"UPDATE people SET cover_face_id = NULL WHERE cover_face_id IN (SELECT id FROM faces WHERE asset_id IN {Removing});",
        $"DELETE FROM face_answers WHERE asset_id IN {Removing};",
        $"DELETE FROM faces WHERE asset_id IN {Removing};",
        $"DELETE FROM face_scans WHERE asset_id IN {Removing};"
    ];

    /// <summary>What refers to the records, in an order the foreign keys accept; the records go last.</summary>
    public static readonly string[] Statements =
    [
        // A Live Photo whose two halves both go loses its pair record; one whose other half stays keeps that half.
        $"""
        DELETE FROM live_photos
        WHERE (still_asset_id IS NULL OR still_asset_id IN {Removing})
          AND (motion_asset_id IS NULL OR motion_asset_id IN {Removing});
        """,
        $"UPDATE live_photos SET still_asset_id = NULL, status = 'IncompleteMotionOnly', updated_at_utc = $now WHERE still_asset_id IN {Removing};",
        $"UPDATE live_photos SET motion_asset_id = NULL, status = 'IncompleteStillOnly', updated_at_utc = $now WHERE motion_asset_id IN {Removing};",
        $"DELETE FROM dvd_movie_parts WHERE part_asset_id IN {Removing} OR movie_asset_id IN {Removing};",
        $"DELETE FROM dvd_movies WHERE asset_id IN {Removing};",
        $"DELETE FROM album_assets WHERE asset_id IN {Removing};",
        $"DELETE FROM asset_metadata WHERE asset_id IN {Removing};",
        $"DELETE FROM asset_hashes WHERE asset_id IN {Removing};",
        $"DELETE FROM live_photo_evidence WHERE asset_id IN {Removing};",
        $"DELETE FROM thumbnail_status WHERE asset_id IN {Removing};",
        $"DELETE FROM trash_items WHERE asset_id IN {Removing};",
        $"DELETE FROM jobs WHERE asset_id IN {Removing};",
        // History keeps its rows without the record.
        $"UPDATE import_session_items SET asset_id = NULL WHERE asset_id IN {Removing};",
        $"UPDATE diagnostic_events SET asset_id = NULL WHERE asset_id IN {Removing};",
        $"UPDATE iphone_files SET asset_id = NULL WHERE asset_id IN {Removing};",
        // Similar photos (no foreign keys, so nothing failed, but rows about records that no longer exist stayed).
        $"DELETE FROM similar_fingerprints WHERE asset_id IN {Removing};",
        $"DELETE FROM similar_kept_apart WHERE asset_a IN {Removing} OR asset_b IN {Removing};",
        // A decision with no pair left keeps nothing apart any more (the asset_ids of the others are tidied by code).
        $"""
        DELETE FROM similar_dismissals
        WHERE NOT EXISTS (SELECT 1 FROM similar_kept_apart k WHERE k.dismissal_id = similar_dismissals.id)
          AND (removed_asset_id IN {Removing}
               OR EXISTS (SELECT 1 FROM removing_assets r WHERE ',' || similar_dismissals.asset_ids || ',' LIKE '%,' || r.id || ',%'));
        """,
        $"UPDATE similar_dismissals SET removed_asset_id = NULL WHERE removed_asset_id IN {Removing};",
        // T205: People: a photo gone for good takes its faces and the answers about them (never a person or a name).
        .. FaceStatements,
        $"DELETE FROM assets WHERE id IN {Removing};"
    ];

    /// <summary>Columns that refer to assets but need no statement here, with why (the guard test reads this).</summary>
    public static readonly IReadOnlyDictionary<string, string> Exempt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["asset_search.asset_id"] = "a trigger on assets deletes the search row with its record (Migration019)",
        ["similar_dismissals.asset_ids"] = "tidied by DeleteAsync's code: the removed ids leave the list",
        ["import_session_items.planned_asset_id"] = "an interrupted import's plan: the id of a record it has not written yet (no foreign key); recovery after a crash looks whether that record exists, so the plan must keep it"
    };

    /// <summary>An empty <c>removing_assets</c> for this connection.</summary>
    public static async Task PrepareAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        foreach (var sql in new[] { "CREATE TEMP TABLE IF NOT EXISTS removing_assets (id TEXT PRIMARY KEY);", "DELETE FROM removing_assets;" })
        {
            await using var command = connection.CreateCommand(sql, transaction);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Adds records by id.</summary>
    public static async Task AddAsync(SqliteConnection connection, SqliteTransaction transaction, IEnumerable<string> assetIds, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand("INSERT OR IGNORE INTO removing_assets (id) VALUES ($id);", transaction);
        var parameter = command.AddParameter("$id", "");
        foreach (var assetId in assetIds)
        {
            parameter.Value = assetId;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The records now in <c>removing_assets</c>, a whole DVD included (call after <see cref="WholeDvdsAsync"/>).</summary>
    public static async Task<IReadOnlyList<string>> ListAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand("SELECT id FROM removing_assets ORDER BY id;", transaction);
        var ids = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    /// <summary>A DVD asked for in part is taken whole (its movie and its parts).</summary>
    public static async Task WholeDvdsAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        foreach (var sql in DvdWhole)
        {
            await using var command = connection.CreateCommand(sql, transaction);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The preview files of the records (deleted by the caller after the transaction commits).</summary>
    public static async Task<IReadOnlyList<string>> ThumbnailPathsAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand(
            $"SELECT small_path, medium_path, large_path FROM thumbnail_status WHERE asset_id IN {Removing};",
            transaction);
        var found = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            for (var index = 0; index < 3; index++)
            {
                if (!reader.IsDBNull(index))
                {
                    found.Add(reader.GetString(index));
                }
            }
        }

        return found;
    }

    /// <summary>
    /// Deletes everything of the records in <c>removing_assets</c> (see the class), the records last. Returns how many
    /// records and background jobs went.
    /// </summary>
    /// <param name="statementDone">T172: told after each statement (how many of how many), for a removal's progress.</param>
    public static async Task<(int Records, int Jobs)> DeleteAsync(SqliteConnection connection, SqliteTransaction transaction, DateTimeOffset now, CancellationToken cancellationToken, Action<int, int>? statementDone = null)
    {
        int records = 0, jobs = 0, done = 0;
        foreach (var sql in Statements)
        {
            await using var command = connection.CreateCommand(sql, transaction);
            if (sql.Contains("$now", StringComparison.Ordinal))
            {
                command.AddParameter("$now", SqliteValue.ToUtcString(now));
            }

            var changed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (sql.StartsWith("DELETE FROM jobs", StringComparison.Ordinal))
            {
                jobs = changed;
            }
            else if (sql.StartsWith("DELETE FROM assets", StringComparison.Ordinal))
            {
                records = changed;
            }

            statementDone?.Invoke(++done, Statements.Length);
        }

        // After the statements: the delete of decisions with no pair left still found them by their full asset lists.
        await TidyDismissalIdsAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
        return (records, jobs);
    }

    /// <summary>
    /// T168: a record deleted for good from Pearl Trash keeps its row (a tombstone), so nothing refers to a missing record;
    /// Similar photos' fingerprint and decisions about it are forgotten (they compared a photo that is gone), and (T205) its
    /// faces and the answers about them go.
    /// </summary>
    public static async Task ForgetSimilarAsync(PearlPhotos.Core.LibraryPaths paths, string assetId, CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await connection.EnableForeignKeysAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await PrepareAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
        await AddAsync(connection, transaction, [assetId], cancellationToken).ConfigureAwait(false);
        foreach (var sql in Statements.Where(sql => sql.Contains("similar_", StringComparison.Ordinal) || FaceStatements.Contains(sql)))
        {
            await using var command = connection.CreateCommand(sql, transaction);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await TidyDismissalIdsAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The removed records leave the asset lists of Similar photos' decisions that keep others apart (a decision with no
    /// pair left goes with the statements).
    /// </summary>
    private static async Task TidyDismissalIdsAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        var removing = (await ListAsync(connection, transaction, cancellationToken).ConfigureAwait(false)).ToHashSet(StringComparer.Ordinal);
        var changed = new List<(string Id, string Ids)>();
        await using (var select = connection.CreateCommand("SELECT id, asset_ids FROM similar_dismissals;", transaction))
        await using (var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var ids = reader.GetString(1).Split(',', StringSplitOptions.RemoveEmptyEntries);
                if (ids.Any(removing.Contains))
                {
                    changed.Add((reader.GetString(0), string.Join(',', ids.Where(id => !removing.Contains(id)))));
                }
            }
        }

        foreach (var (id, ids) in changed)
        {
            await using var update = connection.CreateCommand("UPDATE similar_dismissals SET asset_ids = $ids WHERE id = $id;", transaction);
            update.AddParameter("$ids", ids);
            update.AddParameter("$id", id);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
