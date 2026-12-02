using System.Diagnostics;
using System.Text;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Storage;

public enum DatabaseHealthStatus
{
    Healthy,
    Missing,
    Empty,
    NotADatabase,
    Truncated,
    Corrupt,
    Locked,
    ReadOnly,
    Unreadable,
    IncompleteSchema
}

public sealed record DatabaseHealthResult(
    DatabaseHealthStatus Status,
    string Summary,
    IReadOnlyList<string> Details,
    int? SchemaVersion,
    int? ForeignKeyViolations,
    bool IntegrityChecked,
    TimeSpan Elapsed)
{
    public bool IsHealthy => Status == DatabaseHealthStatus.Healthy;

    /// <summary>The file itself is damaged (as opposed to missing, busy or read-only).</summary>
    public bool IsDamaged => Status is DatabaseHealthStatus.Empty or DatabaseHealthStatus.NotADatabase
        or DatabaseHealthStatus.Truncated or DatabaseHealthStatus.Corrupt or DatabaseHealthStatus.IncompleteSchema;
}

/// <summary>
/// Checks the catalog database without changing it. <see cref="QuickCheckAsync"/> is cheap enough for every start
/// (header, page count, schema readable); pass <c>runQuickCheck</c> after an abnormal shutdown to add SQLite's
/// <c>PRAGMA quick_check</c>. <see cref="FullCheckAsync"/> runs <c>integrity_check</c> and <c>foreign_key_check</c>
/// and is meant for an explicit health check.
/// </summary>
public sealed class DatabaseHealthChecker
{
    private static readonly byte[] SqliteHeader = Encoding.ASCII.GetBytes("SQLite format 3\0");

    public Task<DatabaseHealthResult> QuickCheckAsync(string databaseFile, bool runQuickCheck = false, CancellationToken cancellationToken = default)
        => CheckAsync(databaseFile, runQuickCheck ? CheckDepth.QuickCheck : CheckDepth.Header, cancellationToken);

    public Task<DatabaseHealthResult> FullCheckAsync(string databaseFile, CancellationToken cancellationToken = default)
        => CheckAsync(databaseFile, CheckDepth.Full, cancellationToken);

    private enum CheckDepth
    {
        Header,
        QuickCheck,
        Full
    }

    private static async Task<DatabaseHealthResult> CheckAsync(string databaseFile, CheckDepth depth, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        DatabaseHealthResult Result(DatabaseHealthStatus status, string summary, IReadOnlyList<string>? details = null, int? version = null, int? fk = null)
            => new(status, summary, details ?? [], version, fk, depth != CheckDepth.Header, stopwatch.Elapsed);

        if (!File.Exists(databaseFile))
        {
            return Result(DatabaseHealthStatus.Missing, Strings.Health_DbFileMissing);
        }

        var header = ReadHeader(databaseFile, out var length, out var readError);
        if (readError is not null)
        {
            return Result(readError is UnauthorizedAccessException ? DatabaseHealthStatus.ReadOnly : DatabaseHealthStatus.Unreadable,
                Strings.Health_DbFileUnreadable, [readError.GetType().Name]);
        }

        if (length == 0)
        {
            return Result(DatabaseHealthStatus.Empty, Strings.Health_DbFileEmpty);
        }

        if (header.Length < 100 || !header.AsSpan(0, 16).SequenceEqual(SqliteHeader))
        {
            return Result(DatabaseHealthStatus.NotADatabase, Strings.Health_DbNotADatabase);
        }

        var pageSize = (header[16] << 8) | header[17];
        pageSize = pageSize == 1 ? 65536 : pageSize;
        if (pageSize < 512 || pageSize > 65536 || (pageSize & (pageSize - 1)) != 0)
        {
            return Result(DatabaseHealthStatus.NotADatabase, Strings.Health_DbHeaderDamaged, [$"page size {pageSize}"]);
        }

        // The in-header page count is valid when the "version-valid-for" number matches the change counter.
        var pageCount = ReadUInt32(header, 28);
        if (pageCount > 0 && ReadUInt32(header, 92) == ReadUInt32(header, 24) && length < (long)pageCount * pageSize)
        {
            return Result(DatabaseHealthStatus.Truncated, Strings.Health_DbTruncated,
                [$"expected {(long)pageCount * pageSize} bytes, found {length}"]);
        }

        try
        {
            await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = databaseFile,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false,
                DefaultTimeout = 5
            }.ToString());
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var command = connection.CreateCommand("SELECT name FROM sqlite_master WHERE type = 'table';"))
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    tables.Add(reader.GetString(0));
                }
            }

            int? version = null;
            if (tables.Contains("schema_migrations"))
            {
                await using var command = connection.CreateCommand("SELECT COALESCE(MAX(version), 0) FROM schema_migrations;");
                version = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
            }

            // T90: only the tables the catalog's own schema version must have. A catalog of an earlier version lacks the
            // tables of later migrations until it is opened and migrated; that is not damage.
            var missing = LibraryDatabaseService.RequiredTablesAt(version ?? int.MaxValue).Where(table => !tables.Contains(table)).ToList();
            if (missing.Count > 0)
            {
                return Result(DatabaseHealthStatus.IncompleteSchema, Strings.Health_DbTablesMissing,
                    missing.Select(table => $"missing table {table}").ToList());
            }

            if (depth == CheckDepth.Header)
            {
                return Result(DatabaseHealthStatus.Healthy, Strings.Health_DbOpened, version: version);
            }

            var problems = await ReadCheckAsync(connection, depth == CheckDepth.Full ? "PRAGMA integrity_check(50);" : "PRAGMA quick_check(50);", cancellationToken)
                .ConfigureAwait(false);
            if (problems.Count > 0)
            {
                return Result(DatabaseHealthStatus.Corrupt, Strings.Health_DbDamageFound, problems, version);
            }

            if (depth != CheckDepth.Full)
            {
                return Result(DatabaseHealthStatus.Healthy, Strings.Health_DbQuickCheckPassed, version: version);
            }

            var violations = new List<string>();
            await using (var command = connection.CreateCommand("PRAGMA foreign_key_check;"))
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    violations.Add($"{reader.GetString(0)} row {reader.GetValue(1)} -> {reader.GetString(2)}");
                }
            }

            return violations.Count == 0
                ? Result(DatabaseHealthStatus.Healthy, Strings.Health_DbFullCheckPassed, version: version, fk: 0)
                : Result(DatabaseHealthStatus.Healthy, PearlText.Plural(Strings.Health_DbBrokenReferences, violations.Count),
                    violations.Take(20).ToList(), version, violations.Count);
        }
        catch (SqliteException ex)
        {
            return ex.SqliteErrorCode switch
            {
                26 => Result(DatabaseHealthStatus.NotADatabase, Strings.Health_DbNotADatabase, [$"SQLite {ex.SqliteErrorCode}"]),
                11 => Result(DatabaseHealthStatus.Corrupt, Strings.Health_DbReportedDamaged, [$"SQLite {ex.SqliteErrorCode}"]),
                5 or 6 => Result(DatabaseHealthStatus.Locked, Strings.Health_DbInUse, [$"SQLite {ex.SqliteErrorCode}"]),
                8 or 14 => Result(DatabaseHealthStatus.ReadOnly, Strings.Health_DbReadOnly, [$"SQLite {ex.SqliteErrorCode}"]),
                _ => Result(DatabaseHealthStatus.Unreadable, Strings.Health_DbUnreadable, [$"SQLite {ex.SqliteErrorCode}"])
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result(ex is UnauthorizedAccessException ? DatabaseHealthStatus.ReadOnly : DatabaseHealthStatus.Unreadable,
                Strings.Health_DbUnreadable, [ex.GetType().Name]);
        }
    }

    private static async Task<List<string>> ReadCheckAsync(SqliteConnection connection, string pragma, CancellationToken cancellationToken)
    {
        var rows = new List<string>();
        await using var command = connection.CreateCommand(pragma);
        command.CommandTimeout = 0;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var row = reader.GetString(0);
            if (!string.Equals(row, "ok", StringComparison.OrdinalIgnoreCase))
            {
                rows.Add(row);
            }
        }

        return rows;
    }

    private static byte[] ReadHeader(string path, out long length, out Exception? error)
    {
        length = 0;
        error = null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            length = stream.Length;
            var buffer = new byte[Math.Min(100, length)];
            var read = 0;
            while (read < buffer.Length)
            {
                var chunk = stream.Read(buffer, read, buffer.Length - read);
                if (chunk == 0)
                {
                    break;
                }

                read += chunk;
            }

            return buffer[..read];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex;
            return [];
        }
    }

    private static uint ReadUInt32(byte[] header, int offset)
        => (uint)((header[offset] << 24) | (header[offset + 1] << 16) | (header[offset + 2] << 8) | header[offset + 3]);
}
