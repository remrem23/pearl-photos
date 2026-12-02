using System.Globalization;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>
/// Schema v24 (T198): a file the person removed through Pearl is not "missing". A copy that "Duplicates" moved to the
/// Windows Recycle Bin stays <c>source_state = 'Missing'</c> (its file is gone, so it is hidden everywhere, and if the file
/// is put back Pearl shows it again with its favorites and albums) but is marked <c>assets.removed_by_person</c>, so
/// "Missing items", the folder counts of Library health and its reports leave it out. Before Beta 12 it was not marked and
/// showed as missing (the owner's report in Beta 11).
/// <para>
/// The one-time repair marks only what Pearl itself can prove it removed: a record still Missing whose copy the duplicate
/// action logged as moved to the Windows Recycle Bin (<see cref="DiagnosticEventCodes.DuplicateCopyMovedToWindowsRecycleBin"/>,
/// written for each copy right after the catalog marked it), and whose missing date is that action's (from
/// <see cref="EventBefore"/> before the log entry to <see cref="EventAfter"/> after it); a Live Photo's movie that was
/// marked Missing in the same write as its marked photo (the same missing date) goes with it. A copy put back and lost
/// again later has a later missing date: it stays missing. Nothing is guessed: without that log entry a record stays as
/// it is. A backup of the catalog is made before, as for every migration.
/// </para>
/// </summary>
public sealed class Migration024RemovedByPerson : IDatabaseMigration
{
    /// <summary>How far before its log entry a removed copy's missing date can be (the whole action, many copies).</summary>
    public static readonly TimeSpan EventBefore = TimeSpan.FromMinutes(10);

    /// <summary>How far after its log entry (clock steps; the catalog is written first).</summary>
    public static readonly TimeSpan EventAfter = TimeSpan.FromMinutes(1);

    public int Version => 24;

    public string Name => "Removed by the person";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
    {
        await using (var add = connection.CreateCommand())
        {
            add.Transaction = transaction;
            add.CommandText = "ALTER TABLE assets ADD COLUMN removed_by_person TEXT NULL;";
            await add.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        var repaired = await RepairAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
        if (repaired > 0)
        {
            await using var log = connection.CreateCommand();
            log.Transaction = transaction;
            log.CommandText =
                """
                INSERT INTO diagnostic_events (id, severity, module, operation_id, asset_id, event_code, message, created_at_utc)
                VALUES ($id, 'Info', $module, NULL, NULL, $code, $message, $now);
                """;
            log.Parameters.AddWithValue("$id", AssetId.New().Value);
            log.Parameters.AddWithValue("$module", DiagnosticModules.Library);
            log.Parameters.AddWithValue("$code", DiagnosticEventCodes.RemovedCopiesNotMissing);
            log.Parameters.AddWithValue("$message", string.Create(CultureInfo.InvariantCulture,
                $"{repaired} record(s) of copies Duplicates moved to the Windows Recycle Bin were shown as missing; they are now marked as removed by the person (T198). No file was touched."));
            log.Parameters.AddWithValue("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));
            await log.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Marks the records Pearl can prove it removed (see the class); returns how many.</summary>
    internal static async Task<int> RepairAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        var candidates = new List<(string Id, string MissingSince, string Logged)>();
        await using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText =
                """
                SELECT a.id, a.missing_since_utc, e.created_at_utc
                FROM assets a
                JOIN diagnostic_events e ON e.asset_id = a.id AND e.event_code = $code
                WHERE a.source_state = 'Missing' AND a.removed_by_person IS NULL AND a.missing_since_utc IS NOT NULL
                  AND a.is_deleted = 0 AND a.deleted_permanently_at_utc IS NULL;
                """;
            select.Parameters.AddWithValue("$code", DiagnosticEventCodes.DuplicateCopyMovedToWindowsRecycleBin);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                candidates.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
            }
        }

        var removed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, missingSince, logged) in candidates)
        {
            if (TryParse(missingSince) is { } since && TryParse(logged) is { } at && since >= at - EventBefore && since <= at + EventAfter)
            {
                removed.Add(id);
            }
        }

        if (removed.Count == 0)
        {
            return 0;
        }

        await using (var mark = connection.CreateCommand())
        {
            mark.Transaction = transaction;
            mark.CommandText = "UPDATE assets SET removed_by_person = $how WHERE id = $id AND removed_by_person IS NULL;";
            var how = mark.Parameters.Add("$how", SqliteType.Text);
            var idParameter = mark.Parameters.Add("$id", SqliteType.Text);
            how.Value = PersonRemoval.DuplicateRecycleBin;
            foreach (var id in removed)
            {
                idParameter.Value = id;
                await mark.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        // A Live Photo's movie recycled with its photo: marked Missing in the same write, so the same missing date.
        await using var movies = connection.CreateCommand();
        movies.Transaction = transaction;
        movies.CommandText =
            """
            UPDATE assets SET removed_by_person = $how
            WHERE removed_by_person IS NULL AND source_state = 'Missing' AND is_deleted = 0 AND deleted_permanently_at_utc IS NULL
              AND id IN (
                SELECT m.id FROM live_photos lp
                JOIN assets s ON s.id = lp.still_asset_id
                JOIN assets m ON m.id = lp.motion_asset_id
                WHERE lp.status = 'Complete' AND s.removed_by_person = $how AND m.missing_since_utc = s.missing_since_utc);
            """;
        movies.Parameters.AddWithValue("$how", PersonRemoval.DuplicateRecycleBin);
        return removed.Count + await movies.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static DateTimeOffset? TryParse(string value)
        => DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed) ? parsed : null;
}
