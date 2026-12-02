using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>What a managed-import item will become, recorded before the verified file is moved to its destination.</summary>
public sealed record ImportFinalizationPlan(
    string ItemId,
    string SessionId,
    string SourceName,
    string? SourcePath,
    string PlannedAssetId,
    string PlannedLibraryPath,
    string? PlannedStorageFolderId,
    string? PlannedRelativePath,
    string PlannedLibraryFilename,
    string StagedSha256,
    long StagedSize,
    DateTimeOffset PlannedAtUtc);

/// <summary>
/// Catalog side of managed-import finalization. The plan is stored first; the catalog records of the item (asset, hash,
/// pending thumbnail state, metadata job, item status) are then committed in ONE transaction. Committing an item whose
/// asset already exists is a no-op apart from marking the item imported, so finalization can safely run again after a
/// crash without creating a second asset.
/// </summary>
public sealed class ImportFinalizationStore : SqliteRepositoryBase
{
    public ImportFinalizationStore(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    public async Task RecordPlanAsync(ImportFinalizationPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            UPDATE import_session_items
            SET planned_asset_id = $asset_id,
                planned_library_path = $library_path,
                planned_storage_folder_id = $folder_id,
                planned_relative_path = $relative_path,
                planned_library_filename = $library_filename,
                staged_sha256 = $sha256,
                staged_size = $size,
                planned_at_utc = $planned_at
            WHERE id = $id;
            """);
        command.AddParameter("$id", plan.ItemId);
        command.AddParameter("$asset_id", plan.PlannedAssetId);
        command.AddParameter("$library_path", plan.PlannedLibraryPath);
        command.AddParameter("$folder_id", plan.PlannedStorageFolderId);
        command.AddParameter("$relative_path", plan.PlannedRelativePath);
        command.AddParameter("$library_filename", plan.PlannedLibraryFilename);
        command.AddParameter("$sha256", plan.StagedSha256);
        command.AddParameter("$size", plan.StagedSize);
        command.AddParameter("$planned_at", SqliteValue.ToUtcString(plan.PlannedAtUtc));
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0)
        {
            throw new InvalidOperationException($"Import session item was not found: {plan.ItemId}");
        }
    }

    /// <summary>
    /// Commits the item as imported. Returns false when the asset already existed (the commit happened before), true
    /// when this call created it.
    /// </summary>
    public async Task<bool> CommitAsync(Asset asset, string sha256, string itemId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asset);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var now = SqliteValue.ToUtcString(DateTimeOffset.UtcNow);

        bool exists;
        await using (var probe = connection.CreateCommand("SELECT COUNT(*) FROM assets WHERE id = $id;", transaction))
        {
            probe.AddParameter("$id", asset.Id);
            exists = Convert.ToInt32(await probe.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) > 0;
        }

        if (!exists)
        {
            await using (var insert = connection.CreateCommand(AssetRepository.InsertSql, transaction))
            {
                AssetRepository.AddAssetParameters(insert, asset);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var hash = connection.CreateCommand(
                             "INSERT OR IGNORE INTO asset_hashes (asset_id, hash_type, hash_value, created_at_utc) VALUES ($id, 'SHA256', $hash, $now);",
                             transaction))
            {
                hash.AddParameter("$id", asset.Id);
                hash.AddParameter("$hash", sha256);
                hash.AddParameter("$now", now);
                await hash.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var thumbnail = connection.CreateCommand(
                             """
                             INSERT INTO thumbnail_status (asset_id, small_status, medium_status, large_status, updated_at_utc)
                             VALUES ($id, 'Pending', 'Pending', 'Pending', $now)
                             ON CONFLICT(asset_id) DO NOTHING;
                             """,
                             transaction))
            {
                thumbnail.AddParameter("$id", asset.Id);
                thumbnail.AddParameter("$now", now);
                await thumbnail.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var job = connection.CreateCommand(
                             """
                             INSERT INTO jobs (id, job_type, asset_id, status, priority, attempt_count, last_error, created_at_utc, updated_at_utc)
                             SELECT $job_id, $type, $id, 'Pending', 20, 0, NULL, $now, $now
                             WHERE NOT EXISTS (
                                 SELECT 1 FROM jobs WHERE asset_id = $id AND job_type = $type AND status IN ('Pending', 'Running', 'Retrying'));
                             """,
                             transaction))
            {
                job.AddParameter("$job_id", AssetId.New().Value);
                job.AddParameter("$type", JobTypes.ExtractMetadata);
                job.AddParameter("$id", asset.Id);
                job.AddParameter("$now", now);
                await job.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        await using (var item = connection.CreateCommand(
                         """
                         UPDATE import_session_items
                         SET status = 'Imported', asset_id = $asset_id, error_code = NULL, error_message = NULL
                         WHERE id = $id;
                         """,
                         transaction))
        {
            item.AddParameter("$id", itemId);
            item.AddParameter("$asset_id", asset.Id);
            await item.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return !exists;
    }

    /// <summary>Items of sessions that were running when the app stopped, with or without a recorded plan.</summary>
    public async Task<IReadOnlyList<InterruptedImportItem>> ListInterruptedItemsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT i.id, i.session_id, i.source_name, i.source_path, i.planned_asset_id, i.planned_library_path,
                   i.planned_storage_folder_id, i.planned_relative_path, i.planned_library_filename, i.staged_sha256,
                   i.staged_size, i.planned_at_utc
            FROM import_session_items i
            JOIN import_sessions s ON s.id = i.session_id
            WHERE i.status = 'Pending'
              AND (i.planned_asset_id IS NOT NULL
                   -- Items of a running import; for an iPhone scan only the ones the user chose to import.
                   OR (s.status = 'Running' AND (s.source_type <> 'IPhone' OR i.is_selected = 1)))
            ORDER BY i.session_id, i.id;
            """);
        var items = new List<InterruptedImportItem>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string? Text(int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
            var plan = reader.IsDBNull(4)
                ? null
                : new ImportFinalizationPlan(
                    ItemId: reader.GetString(0),
                    SessionId: reader.GetString(1),
                    SourceName: reader.GetString(2),
                    SourcePath: Text(3),
                    PlannedAssetId: reader.GetString(4),
                    PlannedLibraryPath: reader.GetString(5),
                    PlannedStorageFolderId: Text(6),
                    PlannedRelativePath: Text(7),
                    PlannedLibraryFilename: Text(8) ?? Path.GetFileName(reader.GetString(5)),
                    StagedSha256: Text(9) ?? "",
                    StagedSize: reader.IsDBNull(10) ? -1 : reader.GetInt64(10),
                    PlannedAtUtc: Text(11) is { } planned ? SqliteValue.ParseDate(planned) : DateTimeOffset.UtcNow);
            items.Add(new InterruptedImportItem(reader.GetString(0), reader.GetString(1), reader.GetString(2), Text(3), plan));
        }

        return items;
    }

    public async Task MarkItemFailedAsync(string itemId, string errorCode, string message, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            "UPDATE import_session_items SET status = 'Failed', error_code = $code, error_message = $message WHERE id = $id AND status = 'Pending';");
        command.AddParameter("$id", itemId);
        command.AddParameter("$code", errorCode);
        command.AddParameter("$message", message);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Closes sessions left Running by a dead process and recounts them from their items.</summary>
    public async Task<int> CloseInterruptedSessionsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            UPDATE import_sessions
            SET status = 'Interrupted',
                finished_at_utc = COALESCE(finished_at_utc, $now),
                imported_count = (SELECT COUNT(*) FROM import_session_items i WHERE i.session_id = import_sessions.id AND i.status = 'Imported'),
                skipped_duplicates = (SELECT COUNT(*) FROM import_session_items i WHERE i.session_id = import_sessions.id AND i.status = 'SkippedDuplicate'),
                error_count = (SELECT COUNT(*) FROM import_session_items i WHERE i.session_id = import_sessions.id AND i.status = 'Failed')
            WHERE status = 'Running';
            """);
        command.AddParameter("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> AssetExistsAsync(string assetId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("SELECT COUNT(*) FROM assets WHERE id = $id;");
        command.AddParameter("$id", assetId);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    /// <summary>Import sessions and items known to the catalog, for classifying staging entries.</summary>
    public async Task<IReadOnlyDictionary<string, (string SessionStatus, IReadOnlyDictionary<string, string> Items)>> ListSessionsForStagingAsync(
        IReadOnlyCollection<string> sessionIds,
        CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<string, (string, IReadOnlyDictionary<string, string>)>(StringComparer.Ordinal);
        if (sessionIds.Count == 0)
        {
            return result;
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        foreach (var sessionId in sessionIds)
        {
            await using var session = connection.CreateCommand("SELECT status FROM import_sessions WHERE id = $id;");
            session.AddParameter("$id", sessionId);
            if (await session.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not string status)
            {
                continue;
            }

            var items = new Dictionary<string, string>(StringComparer.Ordinal);
            await using var itemsCommand = connection.CreateCommand("SELECT id, status FROM import_session_items WHERE session_id = $id;");
            itemsCommand.AddParameter("$id", sessionId);
            await using var reader = await itemsCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                items[reader.GetString(0)] = reader.GetString(1);
            }

            result[sessionId] = (status, items);
        }

        return result;
    }
}

public sealed record InterruptedImportItem(string ItemId, string SessionId, string SourceName, string? SourcePath, ImportFinalizationPlan? Plan);
