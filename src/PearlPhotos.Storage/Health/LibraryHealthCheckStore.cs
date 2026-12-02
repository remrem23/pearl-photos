using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>A stored Library Health result: the report itself is JSON written by the health service.</summary>
public sealed record StoredHealthCheck(string Depth, DateTimeOffset CheckedAtUtc, string Overall, long ElapsedMs, string ReportJson);

/// <summary>The latest Library Health result of each depth (table <c>health_checks</c>, schema v15).</summary>
public sealed class LibraryHealthCheckStore : SqliteRepositoryBase
{
    public LibraryHealthCheckStore(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    /// <summary>Replaces the stored result of the same depth.</summary>
    public async Task SaveAsync(StoredHealthCheck check, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(check);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            INSERT INTO health_checks (depth, checked_at_utc, overall, elapsed_ms, report_json)
            VALUES ($depth, $checked_at, $overall, $elapsed_ms, $report_json)
            ON CONFLICT(depth) DO UPDATE SET
                checked_at_utc = excluded.checked_at_utc,
                overall = excluded.overall,
                elapsed_ms = excluded.elapsed_ms,
                report_json = excluded.report_json;
            """);
        command.AddParameter("$depth", check.Depth);
        command.AddParameter("$checked_at", SqliteValue.ToUtcString(check.CheckedAtUtc));
        command.AddParameter("$overall", check.Overall);
        command.AddParameter("$elapsed_ms", check.ElapsedMs);
        command.AddParameter("$report_json", check.ReportJson);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The most recent stored result of any depth, or null when the library was never checked.</summary>
    public async Task<StoredHealthCheck?> GetLatestAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT depth, checked_at_utc, overall, elapsed_ms, report_json
            FROM health_checks
            ORDER BY checked_at_utc DESC
            LIMIT 1;
            """);
        try
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
                ? new StoredHealthCheck(
                    reader.GetString(0),
                    SqliteValue.ParseDate(reader.GetString(1)),
                    reader.GetString(2),
                    reader.GetInt64(3),
                    reader.GetString(4))
                : null;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 1 && ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase))
        {
            // A catalog that has not been migrated yet (read-only open): nothing is stored.
            return null;
        }
    }
}
