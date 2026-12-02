using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public sealed class ImportSessionItemRepository : SqliteRepositoryBase, IImportSessionItemRepository
{
    public ImportSessionItemRepository(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    public async Task AddAsync(ImportSessionItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            INSERT INTO import_session_items (
                id,
                session_id,
                asset_id,
                source_name,
                source_path,
                status,
                error_code,
                error_message,
                is_selected,
                selected_at_utc,
                planning_status,
                media_type,
                file_size,
                captured_at_utc,
                modified_at_utc,
                access_status,
                source_folder
            )
            VALUES (
                $id,
                $session_id,
                $asset_id,
                $source_name,
                $source_path,
                $status,
                $error_code,
                $error_message,
                $is_selected,
                $selected_at_utc,
                $planning_status,
                $media_type,
                $file_size,
                $captured_at_utc,
                $modified_at_utc,
                $access_status,
                $source_folder
            );
            """);
        command.AddParameter("$id", item.Id);
        command.AddParameter("$session_id", item.SessionId);
        command.AddParameter("$asset_id", item.AssetId);
        command.AddParameter("$source_name", item.SourceName);
        command.AddParameter("$source_path", item.SourcePath);
        command.AddParameter("$status", item.Status.ToString());
        command.AddParameter("$error_code", item.ErrorCode);
        command.AddParameter("$error_message", item.ErrorMessage);
        AddSelectionParameters(command, item);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task AddRangeAsync(
        IReadOnlyCollection<ImportSessionItem> items,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            return;
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var command = connection.CreateCommand(
                """
                INSERT INTO import_session_items (
                    id, session_id, asset_id, source_name, source_path, status,
                    error_code, error_message, is_selected, selected_at_utc,
                    planning_status, media_type, file_size, captured_at_utc,
                    modified_at_utc, access_status, source_folder
                )
                VALUES (
                    $id, $session_id, $asset_id, $source_name, $source_path, $status,
                    $error_code, $error_message, $is_selected, $selected_at_utc,
                    $planning_status, $media_type, $file_size, $captured_at_utc,
                    $modified_at_utc, $access_status, $source_folder
                );
                """,
                (SqliteTransaction)transaction);
            command.AddParameter("$id", item.Id);
            command.AddParameter("$session_id", item.SessionId);
            command.AddParameter("$asset_id", item.AssetId);
            command.AddParameter("$source_name", item.SourceName);
            command.AddParameter("$source_path", item.SourcePath);
            command.AddParameter("$status", item.Status.ToString());
            command.AddParameter("$error_code", item.ErrorCode);
            command.AddParameter("$error_message", item.ErrorMessage);
            AddSelectionParameters(command, item);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<ImportSessionItem?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("Import session item id cannot be empty.", nameof(id));
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("SELECT * FROM import_session_items WHERE id = $id;");
        command.AddParameter("$id", id);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadImportSessionItem(reader) : null;
    }

    public async Task<IReadOnlyList<ImportSessionItem>> ListBySessionIdAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            throw new ArgumentException("Import session id cannot be empty.", nameof(sessionId));
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT *
            FROM import_session_items
            WHERE session_id = $session_id
            ORDER BY source_name, id;
            """);
        command.AddParameter("$session_id", sessionId);

        var items = new List<ImportSessionItem>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            items.Add(ReadImportSessionItem(reader));
        }

        return items;
    }

    public async Task<int> CountBySessionIdAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            "SELECT COUNT(*) FROM import_session_items WHERE session_id = $session_id;");
        command.AddParameter("$session_id", sessionId);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }

    public async Task<IReadOnlyList<ImportSessionItem>> ListPendingBySessionIdAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            throw new ArgumentException("Import session id cannot be empty.", nameof(sessionId));
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT *
            FROM import_session_items
            WHERE session_id = $session_id AND status = $status
            ORDER BY source_name, id;
            """);
        command.AddParameter("$session_id", sessionId);
        command.AddParameter("$status", ImportItemStatus.Pending.ToString());

        var items = new List<ImportSessionItem>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            items.Add(ReadImportSessionItem(reader));
        }

        return items;
    }

    public async Task<IReadOnlyList<ImportSessionItem>> ListSelectedEligibleBySessionIdAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        var items = await ListBySessionIdAsync(sessionId, cancellationToken).ConfigureAwait(false);
        return items.Where(item => item.IsSelected
            && item.Status == ImportItemStatus.Pending
            && IPhoneImportSelectionPolicy.IsEligible(item.PlanningStatus, item.AccessStatus)).ToArray();
    }

    public async Task<int> CountSelectedEligibleAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT COUNT(*)
            FROM import_session_items
            WHERE session_id = $session_id
              AND is_selected = 1
              AND status = $pending
              AND planning_status IN ($new, $unknown, $likely_existing)
              AND access_status IN ($readable, $access_unknown);
            """);
        command.AddParameter("$session_id", sessionId);
        command.AddParameter("$pending", ImportItemStatus.Pending.ToString());
        command.AddParameter("$new", IPhoneMediaPlanningStatus.New.ToString());
        command.AddParameter("$unknown", IPhoneMediaPlanningStatus.Unknown.ToString());
        command.AddParameter("$likely_existing", IPhoneMediaPlanningStatus.LikelyExisting.ToString());
        command.AddParameter("$readable", IPhoneMediaAccessStatus.Readable.ToString());
        command.AddParameter("$access_unknown", IPhoneMediaAccessStatus.Unknown.ToString());
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }

    public async Task SetSelectionAsync(
        string sessionId,
        string itemId,
        bool selected,
        CancellationToken cancellationToken = default)
    {
        var item = await GetByIdAsync(itemId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Import session item was not found: {itemId}");
        if (!string.Equals(item.SessionId, sessionId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The selected item does not belong to the requested scan session.");
        }

        if (selected && !IPhoneImportSelectionPolicy.IsEligible(item.PlanningStatus, item.AccessStatus))
        {
            throw new InvalidOperationException($"The item is not eligible for iPhone import: {item.PlanningStatus ?? item.Status.ToString()}");
        }

        await UpdateAsync(item with
        {
            IsSelected = selected,
            SelectedAtUtc = selected ? DateTimeOffset.UtcNow : null
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task SetSelectionAsync(
        string sessionId,
        IReadOnlyCollection<string> itemIds,
        bool selected,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        if (itemIds.Count == 0)
        {
            return;
        }

        // T69: the ids are checked and written by the catalog itself. Before, the whole scan session was read to check
        // them: "Select all" on 30,000 photos read every row of the session for each save.
        var requested = itemIds.Distinct(StringComparer.Ordinal).ToArray();
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        async Task<long> ScalarAsync(string sql)
        {
            await using var command = connection.CreateCommand(sql, transaction);
            command.AddParameter("$session_id", sessionId);
            return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        }

        await using (var create = connection.CreateCommand("CREATE TEMP TABLE IF NOT EXISTS selection_ids (id TEXT PRIMARY KEY); DELETE FROM temp.selection_ids;", transaction))
        {
            await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            foreach (var chunk in requested.Chunk(500))
            {
                var parameterNames = chunk.Select((_, index) => $"$id{index}").ToArray();
                await using var insert = connection.CreateCommand(
                    $"INSERT OR IGNORE INTO temp.selection_ids (id) VALUES ({string.Join("), (", parameterNames)});",
                    transaction);
                for (var index = 0; index < chunk.Length; index++)
                {
                    insert.AddParameter(parameterNames[index], chunk[index]);
                }

                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            if (await ScalarAsync("SELECT COUNT(*) FROM temp.selection_ids s JOIN import_session_items i ON i.id = s.id AND i.session_id = $session_id;") != requested.Length)
            {
                throw new InvalidOperationException("One or more selected item ids are unknown or belong to another scan session.");
            }

            // The same rule as IPhoneImportSelectionPolicy.IsEligible.
            if (selected && await ScalarAsync(
                    $"""
                    SELECT COUNT(*) FROM temp.selection_ids s JOIN import_session_items i ON i.id = s.id
                    WHERE i.planning_status IS NULL OR i.planning_status NOT IN ({EligiblePlanning})
                       OR i.access_status IN ({IneligibleAccess});
                    """) > 0)
            {
                throw new InvalidOperationException("One or more selected items are not eligible for iPhone import.");
            }

            await using var update = connection.CreateCommand(
                "UPDATE import_session_items SET is_selected = $selected, selected_at_utc = $selected_at WHERE session_id = $session_id AND id IN (SELECT id FROM temp.selection_ids);",
                transaction);
            update.AddParameter("$selected", selected ? 1 : 0);
            update.AddParameter("$selected_at", selected ? SqliteValue.ToUtcString(DateTimeOffset.UtcNow) : null);
            update.AddParameter("$session_id", sessionId);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await using (var clear = connection.CreateCommand("DELETE FROM temp.selection_ids;", transaction))
            {
                await clear.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private static readonly string EligiblePlanning = string.Join(", ", new[]
    {
        IPhoneMediaPlanningStatus.New, IPhoneMediaPlanningStatus.Unknown, IPhoneMediaPlanningStatus.LikelyExisting
    }.Select(status => $"'{status}'"));

    // An access status Pearl does not know counts as importable, as in IsEligible: only the known blocking ones are out.
    private static readonly string IneligibleAccess = string.Join(", ", Enum.GetValues<IPhoneMediaAccessStatus>()
        .Where(access => access is not (IPhoneMediaAccessStatus.Readable or IPhoneMediaAccessStatus.Unknown))
        .Select(access => $"'{access}'"));

    public async Task<int> SelectEligibleAsync(
        string sessionId,
        IReadOnlyCollection<IPhoneMediaPlanningStatus> statuses,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(statuses);
        var statusNames = statuses
            .Where(status => status is IPhoneMediaPlanningStatus.New
                or IPhoneMediaPlanningStatus.Unknown
                or IPhoneMediaPlanningStatus.LikelyExisting)
            .Select(status => status.ToString())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (statusNames.Length == 0)
        {
            return 0;
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var parameterNames = statusNames.Select((_, index) => $"$planning{index}").ToArray();
        await using var command = connection.CreateCommand(
            $"""
            UPDATE import_session_items
            SET is_selected = 1, selected_at_utc = $selected_at
            WHERE session_id = $session_id
              AND status = $pending
              AND planning_status IN ({string.Join(", ", parameterNames)})
              AND access_status IN ($readable, $access_unknown);
            """);
        command.AddParameter("$session_id", sessionId);
        command.AddParameter("$pending", ImportItemStatus.Pending.ToString());
        command.AddParameter("$selected_at", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));
        command.AddParameter("$readable", IPhoneMediaAccessStatus.Readable.ToString());
        command.AddParameter("$access_unknown", IPhoneMediaAccessStatus.Unknown.ToString());
        for (var index = 0; index < statusNames.Length; index++)
        {
            command.AddParameter(parameterNames[index], statusNames[index]);
        }

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task ClearSelectionAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            "UPDATE import_session_items SET is_selected = 0, selected_at_utc = NULL WHERE session_id = $session_id;");
        command.AddParameter("$session_id", sessionId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateAsync(ImportSessionItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            UPDATE import_session_items
            SET
                session_id = $session_id,
                asset_id = $asset_id,
                source_name = $source_name,
                source_path = $source_path,
                status = $status,
                error_code = $error_code,
                error_message = $error_message,
                is_selected = $is_selected,
                selected_at_utc = $selected_at_utc,
                planning_status = $planning_status,
                media_type = $media_type,
                file_size = $file_size,
                captured_at_utc = $captured_at_utc,
                modified_at_utc = $modified_at_utc,
                access_status = $access_status,
                source_folder = $source_folder
            WHERE id = $id;
            """);
        command.AddParameter("$id", item.Id);
        command.AddParameter("$session_id", item.SessionId);
        command.AddParameter("$asset_id", item.AssetId);
        command.AddParameter("$source_name", item.SourceName);
        command.AddParameter("$source_path", item.SourcePath);
        command.AddParameter("$status", item.Status.ToString());
        command.AddParameter("$error_code", item.ErrorCode);
        command.AddParameter("$error_message", item.ErrorMessage);
        AddSelectionParameters(command, item);

        var changed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (changed == 0)
        {
            throw new InvalidOperationException($"Import session item was not found: {item.Id}");
        }
    }

    private static ImportSessionItem ReadImportSessionItem(SqliteDataReader reader)
    {
        return new ImportSessionItem(
            Id: reader.GetString(reader.GetOrdinal("id")),
            SessionId: reader.GetString(reader.GetOrdinal("session_id")),
            SourceName: reader.GetString(reader.GetOrdinal("source_name")),
            Status: Enum.Parse<ImportItemStatus>(reader.GetString(reader.GetOrdinal("status"))),
            AssetId: SqliteValue.GetNullableString(reader, "asset_id"),
            SourcePath: SqliteValue.GetNullableString(reader, "source_path"),
            ErrorCode: SqliteValue.GetNullableString(reader, "error_code"),
            ErrorMessage: SqliteValue.GetNullableString(reader, "error_message"),
            IsSelected: reader.GetInt32(reader.GetOrdinal("is_selected")) != 0,
            SelectedAtUtc: SqliteValue.GetNullableDate(reader, "selected_at_utc"),
            PlanningStatus: SqliteValue.GetNullableString(reader, "planning_status"),
            MediaType: SqliteValue.GetNullableString(reader, "media_type"),
            FileSize: SqliteValue.GetNullableInt64(reader, "file_size"),
            CapturedAtUtc: SqliteValue.GetNullableDate(reader, "captured_at_utc"),
            ModifiedAtUtc: SqliteValue.GetNullableDate(reader, "modified_at_utc"),
            AccessStatus: SqliteValue.GetNullableString(reader, "access_status"),
            SourceFolder: SqliteValue.GetNullableString(reader, "source_folder"));
    }

    private static void AddSelectionParameters(SqliteCommand command, ImportSessionItem item)
    {
        command.AddParameter("$is_selected", item.IsSelected ? 1 : 0);
        command.AddParameter("$selected_at_utc", SqliteValue.ToDbDate(item.SelectedAtUtc));
        command.AddParameter("$planning_status", item.PlanningStatus);
        command.AddParameter("$media_type", item.MediaType);
        command.AddParameter("$file_size", item.FileSize);
        command.AddParameter("$captured_at_utc", SqliteValue.ToDbDate(item.CapturedAtUtc));
        command.AddParameter("$modified_at_utc", SqliteValue.ToDbDate(item.ModifiedAtUtc));
        command.AddParameter("$access_status", item.AccessStatus);
        command.AddParameter("$source_folder", item.SourceFolder);
    }
}
