using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public sealed class DiagnosticEventRepository : SqliteRepositoryBase, IDiagnosticEventRepository
{
    public DiagnosticEventRepository(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    /// <param name="busyWait">T154: how long an event waits for a catalog another holder keeps (opening: a short wait).</param>
    public DiagnosticEventRepository(LibraryPaths paths, TimeSpan busyWait, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
        BusyWait = busyWait;
    }

    /// <summary>Written to the work log by the window with its exception (LibraryShellViewModel.ShowError).</summary>
    public const string WorkLogSkipsEventCode = "ActionFailed";

    public Task AddAsync(DiagnosticEvent diagnosticEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(diagnosticEvent);
        return AddRangeAsync([diagnosticEvent], cancellationToken);
    }

    /// <summary>Several events in one transaction (T71: an import's notes about each file, one write instead of one each).</summary>
    public async Task AddRangeAsync(IReadOnlyList<DiagnosticEvent> diagnosticEvents, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(diagnosticEvents);
        if (diagnosticEvents.Count == 0)
        {
            return;
        }

        // T110: every warning and error also goes to the work log, first, so it is there even if the catalog cannot
        // take it. ActionFailed is logged by the window itself, with the exception and its stack.
        foreach (var warning in diagnosticEvents.Where(item => item.Severity != DiagnosticSeverity.Info && item.EventCode != WorkLogSkipsEventCode))
        {
            PearlLog.Write(
                warning.Severity == DiagnosticSeverity.Error ? PearlLogLevel.Error : PearlLogLevel.Warning,
                warning.Module,
                $"{warning.EventCode}: {warning.Message}{(warning.AssetId is null ? "" : $" (asset {warning.AssetId})")}",
                null);
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            INSERT INTO diagnostic_events (
                id,
                severity,
                module,
                operation_id,
                asset_id,
                event_code,
                message,
                created_at_utc
            )
            VALUES (
                $id,
                $severity,
                $module,
                $operation_id,
                $asset_id,
                $event_code,
                $message,
                $created_at_utc
            );
            """);
        command.Transaction = transaction;
        var id = command.AddParameter("$id", null);
        var severity = command.AddParameter("$severity", null);
        var module = command.AddParameter("$module", null);
        var operationId = command.AddParameter("$operation_id", null);
        var assetId = command.AddParameter("$asset_id", null);
        var eventCode = command.AddParameter("$event_code", null);
        var message = command.AddParameter("$message", null);
        var createdAt = command.AddParameter("$created_at_utc", null);
        foreach (var diagnosticEvent in diagnosticEvents)
        {
            id.Value = diagnosticEvent.Id;
            severity.Value = diagnosticEvent.Severity.ToString();
            module.Value = diagnosticEvent.Module;
            operationId.Value = SqliteValue.DbNullIfNull(diagnosticEvent.OperationId);
            assetId.Value = SqliteValue.DbNullIfNull(diagnosticEvent.AssetId);
            eventCode.Value = diagnosticEvent.EventCode;
            message.Value = diagnosticEvent.Message;
            createdAt.Value = SqliteValue.ToUtcString(diagnosticEvent.CreatedAtUtc);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DiagnosticEvent>> ListRecentAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        ValidateLimit(limit);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT *
            FROM diagnostic_events
            ORDER BY created_at_utc DESC, id
            LIMIT $limit;
            """);
        command.AddParameter("$limit", limit);

        var events = new List<DiagnosticEvent>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            events.Add(ReadDiagnosticEvent(reader));
        }

        return events;
    }

    public async Task<IReadOnlyList<DiagnosticEvent>> ListBySeverityAsync(
        DiagnosticSeverity severity,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        ValidateLimit(limit);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT *
            FROM diagnostic_events
            WHERE severity = $severity
            ORDER BY created_at_utc DESC, id
            LIMIT $limit;
            """);
        command.AddParameter("$severity", severity.ToString());
        command.AddParameter("$limit", limit);

        return await ReadEventsAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DiagnosticEvent>> ListByAssetIdAsync(
        string assetId,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(assetId))
        {
            throw new ArgumentException("Asset id cannot be empty.", nameof(assetId));
        }

        ValidateLimit(limit);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT *
            FROM diagnostic_events
            WHERE asset_id = $asset_id
            ORDER BY created_at_utc DESC, id
            LIMIT $limit;
            """);
        command.AddParameter("$asset_id", assetId);
        command.AddParameter("$limit", limit);

        return await ReadEventsAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> CountBySeverityAsync(DiagnosticSeverity severity, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("SELECT COUNT(*) FROM diagnostic_events WHERE severity = $severity;");
        command.AddParameter("$severity", severity.ToString());
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(value);
    }

    private static async Task<IReadOnlyList<DiagnosticEvent>> ReadEventsAsync(
        SqliteCommand command,
        CancellationToken cancellationToken)
    {
        var events = new List<DiagnosticEvent>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            events.Add(ReadDiagnosticEvent(reader));
        }

        return events;
    }

    private static DiagnosticEvent ReadDiagnosticEvent(SqliteDataReader reader)
    {
        return new DiagnosticEvent(
            Id: reader.GetString(reader.GetOrdinal("id")),
            Severity: Enum.Parse<DiagnosticSeverity>(reader.GetString(reader.GetOrdinal("severity"))),
            Module: reader.GetString(reader.GetOrdinal("module")),
            EventCode: reader.GetString(reader.GetOrdinal("event_code")),
            Message: reader.GetString(reader.GetOrdinal("message")),
            CreatedAtUtc: SqliteValue.ParseDate(reader.GetString(reader.GetOrdinal("created_at_utc"))),
            OperationId: SqliteValue.GetNullableString(reader, "operation_id"),
            AssetId: SqliteValue.GetNullableString(reader, "asset_id"));
    }

    private static void ValidateLimit(int limit)
    {
        if (limit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Limit must be greater than zero.");
        }
    }
}
