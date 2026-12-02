using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public sealed class ImportSessionRepository : SqliteRepositoryBase, IImportSessionRepository
{
    public ImportSessionRepository(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    public async Task AddAsync(ImportSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            INSERT INTO import_sessions (
                id,
                source_type,
                source_name,
                source_path,
                status,
                started_at_utc,
                finished_at_utc,
                total_found,
                imported_count,
                skipped_duplicates,
                error_count,
                scan_status,
                scan_termination_reason,
                scan_backend,
                is_actionable,
                partial_import_acknowledged,
                scan_provenance_json
            )
            VALUES (
                $id,
                $source_type,
                $source_name,
                $source_path,
                $status,
                $started_at_utc,
                $finished_at_utc,
                $total_found,
                $imported_count,
                $skipped_duplicates,
                $error_count,
                $scan_status,
                $scan_termination_reason,
                $scan_backend,
                $is_actionable,
                $partial_import_acknowledged,
                $scan_provenance_json
            );
            """);
        command.AddParameter("$id", session.Id);
        command.AddParameter("$source_type", session.SourceType);
        command.AddParameter("$source_name", session.SourceName);
        command.AddParameter("$source_path", session.SourcePath);
        command.AddParameter("$status", session.Status.ToString());
        command.AddParameter("$started_at_utc", SqliteValue.ToUtcString(session.StartedAtUtc));
        command.AddParameter("$finished_at_utc", SqliteValue.ToDbDate(session.FinishedAtUtc));
        command.AddParameter("$total_found", session.TotalFound);
        command.AddParameter("$imported_count", session.ImportedCount);
        command.AddParameter("$skipped_duplicates", session.SkippedDuplicates);
        command.AddParameter("$error_count", session.ErrorCount);
        AddScanParameters(command, session);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<ImportSession?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("SELECT * FROM import_sessions WHERE id = $id;");
        command.AddParameter("$id", id);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadImportSession(reader) : null;
    }

    public async Task UpdateAsync(ImportSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            UPDATE import_sessions
            SET
                source_type = $source_type,
                source_name = $source_name,
                source_path = $source_path,
                status = $status,
                started_at_utc = $started_at_utc,
                finished_at_utc = $finished_at_utc,
                total_found = $total_found,
                imported_count = $imported_count,
                skipped_duplicates = $skipped_duplicates,
                error_count = $error_count,
                scan_status = $scan_status,
                scan_termination_reason = $scan_termination_reason,
                scan_backend = $scan_backend,
                is_actionable = $is_actionable,
                partial_import_acknowledged = $partial_import_acknowledged,
                scan_provenance_json = $scan_provenance_json
            WHERE id = $id;
            """);
        command.AddParameter("$id", session.Id);
        command.AddParameter("$source_type", session.SourceType);
        command.AddParameter("$source_name", session.SourceName);
        command.AddParameter("$source_path", session.SourcePath);
        command.AddParameter("$status", session.Status.ToString());
        command.AddParameter("$started_at_utc", SqliteValue.ToUtcString(session.StartedAtUtc));
        command.AddParameter("$finished_at_utc", SqliteValue.ToDbDate(session.FinishedAtUtc));
        command.AddParameter("$total_found", session.TotalFound);
        command.AddParameter("$imported_count", session.ImportedCount);
        command.AddParameter("$skipped_duplicates", session.SkippedDuplicates);
        command.AddParameter("$error_count", session.ErrorCount);
        AddScanParameters(command, session);

        var changed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (changed == 0)
        {
            throw new InvalidOperationException($"Import session was not found: {session.Id}");
        }
    }

    public async Task InvalidateActionableIPhoneSessionsAsync(string? exceptSessionId = null, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            "UPDATE import_sessions SET is_actionable = 0 WHERE source_type = $source_type AND is_actionable = 1 AND id <> $except;");
        command.AddParameter("$source_type", "IPhone");
        command.AddParameter("$except", exceptSessionId ?? "");
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// iPhone lists nothing was ever imported from, except <paramref name="keepSessionId"/> (T73b): a scan that reads in
    /// steps makes one list a step. A list an import ran from (its status moved on from Pending) stays for history.
    /// </summary>
    public async Task DeleteUnusedIPhoneListsAsync(string keepSessionId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (var command = connection.CreateCommand(
            """
            CREATE TEMP TABLE IF NOT EXISTS unused_iphone_lists (id TEXT PRIMARY KEY);
            DELETE FROM unused_iphone_lists;
            INSERT INTO unused_iphone_lists (id)
            SELECT id FROM import_sessions
            WHERE source_type = $source_type AND status = $pending AND imported_count = 0 AND is_actionable = 0 AND id <> $keep
              AND NOT EXISTS (SELECT 1 FROM import_session_items i WHERE i.session_id = import_sessions.id AND i.asset_id IS NOT NULL);
            DELETE FROM import_session_items WHERE session_id IN (SELECT id FROM unused_iphone_lists);
            DELETE FROM import_sessions WHERE id IN (SELECT id FROM unused_iphone_lists);
            DELETE FROM unused_iphone_lists;
            """,
            transaction))
        {
            command.AddParameter("$source_type", "IPhone");
            command.AddParameter("$pending", nameof(ImportSessionStatus.Pending));
            command.AddParameter("$keep", keepSessionId ?? "");
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static ImportSession ReadImportSession(SqliteDataReader reader)
    {
        return new ImportSession(
            Id: reader.GetString(reader.GetOrdinal("id")),
            SourceType: reader.GetString(reader.GetOrdinal("source_type")),
            Status: Enum.Parse<ImportSessionStatus>(reader.GetString(reader.GetOrdinal("status"))),
            StartedAtUtc: SqliteValue.ParseDate(reader.GetString(reader.GetOrdinal("started_at_utc"))),
            SourceName: SqliteValue.GetNullableString(reader, "source_name"),
            SourcePath: SqliteValue.GetNullableString(reader, "source_path"),
            FinishedAtUtc: SqliteValue.GetNullableDate(reader, "finished_at_utc"),
            TotalFound: reader.GetInt32(reader.GetOrdinal("total_found")),
            ImportedCount: reader.GetInt32(reader.GetOrdinal("imported_count")),
            SkippedDuplicates: reader.GetInt32(reader.GetOrdinal("skipped_duplicates")),
            ErrorCount: reader.GetInt32(reader.GetOrdinal("error_count")),
            ScanStatus: SqliteValue.GetNullableString(reader, "scan_status"),
            ScanTerminationReason: SqliteValue.GetNullableString(reader, "scan_termination_reason"),
            ScanBackend: SqliteValue.GetNullableString(reader, "scan_backend"),
            IsActionable: reader.GetInt32(reader.GetOrdinal("is_actionable")) != 0,
            PartialImportAcknowledged: reader.GetInt32(reader.GetOrdinal("partial_import_acknowledged")) != 0,
            ScanProvenanceJson: SqliteValue.GetNullableString(reader, "scan_provenance_json"));
    }

    private static void AddScanParameters(SqliteCommand command, ImportSession session)
    {
        command.AddParameter("$scan_status", session.ScanStatus);
        command.AddParameter("$scan_termination_reason", session.ScanTerminationReason);
        command.AddParameter("$scan_backend", session.ScanBackend);
        command.AddParameter("$is_actionable", session.IsActionable ? 1 : 0);
        command.AddParameter("$partial_import_acknowledged", session.PartialImportAcknowledged ? 1 : 0);
        command.AddParameter("$scan_provenance_json", session.ScanProvenanceJson);
    }
}
