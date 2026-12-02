using System.Text;
using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

/// <summary>
/// The search box (T08). A search finds the text anywhere in an asset's file names, camera, lens or format, with no
/// regard to letter case in any alphabet ("дача" finds "Дача" and "ДАЧА"), with ё and е as one letter, and with
/// <c>%</c>, <c>_</c> and quotes as ordinary characters.
/// <para>
/// 3 or more letters read the trigram index <c>asset_search_fts</c> (<see cref="Migration019SearchIndex"/>). 1 or 2
/// letters are too short for a trigram, so they read the narrow <c>asset_search</c> table with
/// <see cref="ContainsFunction"/>, which compares the same way.
/// </para>
/// </summary>
public static class CatalogSearch
{
    /// <summary>The SQL function for short searches: <c>pearl_contains(text, needle)</c>.</summary>
    public const string ContainsFunction = "pearl_contains";

    /// <summary>The fewest letters the trigram index can look up.</summary>
    public const int IndexedLength = 3;

    /// <summary>The searched text as the index stores it: trimmed, ё as е; null for an empty search.</summary>
    public static string? Normalize(string? searchText)
    {
        if (string.IsNullOrWhiteSpace(searchText))
        {
            return null;
        }

        return FoldYo(searchText.Trim());
    }

    /// <summary>True when the trigram index can answer this (normalized) search.</summary>
    public static bool UsesIndex(string needle)
    {
        var letters = 0;
        foreach (var _ in needle.EnumerateRunes())
        {
            if (++letters >= IndexedLength)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The FTS5 query for the exact text: one quoted phrase, so no character is an operator.</summary>
    public static string ToMatchPhrase(string needle) => "\"" + needle.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    /// <summary>
    /// Adds the search condition on <c>a.id</c> (nothing for an empty search). Binds <c>$search_match</c> or
    /// <c>$search_text</c>.
    /// </summary>
    public static void AppendFilter(StringBuilder sql, SqliteCommand command, string? searchText)
    {
        var needle = Normalize(searchText);
        if (needle is null)
        {
            return;
        }

        if (UsesIndex(needle))
        {
            var match = ToMatchPhrase(needle);
            command.AddParameter("$search_match", match);
            sql.AppendLine(FindsMostOf(command.Connection, "SELECT COUNT(*) FROM asset_search_fts WHERE asset_search_fts MATCH $m", "$m", match)
                ? "AND a.id NOT IN (SELECT s.asset_id FROM asset_search s WHERE s.row_id NOT IN (SELECT rowid FROM asset_search_fts WHERE asset_search_fts MATCH $search_match))"
                : "AND a.id IN (SELECT s.asset_id FROM asset_search_fts f JOIN asset_search s ON s.row_id = f.rowid WHERE asset_search_fts MATCH $search_match)");
        }
        else
        {
            var condition = ContainsCondition("s.body", "$search_text", needle, command);
            // Counted only for an ASCII needle (SQLite's LIKE): Pearl's own function on every row costs too much to ask.
            var broad = needle.All(char.IsAscii)
                && FindsMostOf(command.Connection, @"SELECT COUNT(*) FROM asset_search WHERE body LIKE $m ESCAPE '\'", "$m", command.Parameters["$search_text"].Value!);
            sql.AppendLine(broad
                ? $"AND a.id NOT IN (SELECT s.asset_id FROM asset_search s WHERE NOT ({condition}))"
                : $"AND a.id IN (SELECT s.asset_id FROM asset_search s WHERE {condition})");
        }
    }

    /// <summary>
    /// T08 at 100k: true when the search finds more than half of the library and every asset has its search row. Then the
    /// condition names what it does NOT find, a few thousand ids instead of ~100,000 (the date timeline of "IMG_" on 100k:
    /// ~300 → ~160 ms, All photos ~115 ms). The search table holds one row per asset (triggers keep it so, and its asset id
    /// is unique), so equal counts mean none is missing; an asset not indexed yet would otherwise count as found.
    /// </summary>
    private static bool FindsMostOf(SqliteConnection? connection, string countSql, string parameter, object value)
    {
        if (connection is not { State: System.Data.ConnectionState.Open })
        {
            return false;
        }

        try
        {
            // Every asset indexed: asked each time (it decides whether the condition is right).
            using (var covered = connection.CreateCommand())
            {
                covered.CommandText = "SELECT (SELECT COUNT(*) FROM assets) = (SELECT COUNT(*) FROM asset_search);";
                if (Convert.ToInt64(covered.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) != 1)
                {
                    return false;
                }
            }

            // "More than half": only which condition is faster, so one answer serves a search's page, timeline and the
            // filter chips' counts for a few seconds.
            var key = (connection.DataSource, countSql, Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "");
            var now = Environment.TickCount64;
            if (MostCache.TryGetValue(key, out var cached) && now - cached.At < MostCacheMilliseconds)
            {
                return cached.Most;
            }

            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT ({countSql}) * 2 > (SELECT COUNT(*) FROM asset_search);";
            command.Parameters.AddWithValue(parameter, value);
            var most = Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) == 1;
            if (MostCache.Count > 64)
            {
                MostCache.Clear();
            }

            MostCache[key] = (most, now);
            return most;
        }
        catch (SqliteException)
        {
            // Busy or an older catalog: the usual condition, always right.
            return false;
        }
    }

    private const long MostCacheMilliseconds = 10_000;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Database, string Sql, string Value), (bool Most, long At)> MostCache = new();

    /// <summary>
    /// T08 at 100k: "<paramref name="column"/> contains <paramref name="needle"/>", with no regard to case. A needle of
    /// ASCII characters only is SQLite's own LIKE (case-insensitive for A–Z, with <c>%</c>, <c>_</c> and <c>\</c> escaped
    /// so they stay ordinary characters): the same answer as <see cref="ContainsFunction"/>, without a call into .NET for
    /// each row (100k rows: about 5 times faster). Any other letter (Cyrillic, ё) needs the function's folding. Binds
    /// <paramref name="parameter"/>.
    /// </summary>
    public static string ContainsCondition(string column, string parameter, string needle, SqliteCommand command)
        => ContainsCondition([column], parameter, needle, command);

    /// <summary>Any of <paramref name="columns"/> contains <paramref name="needle"/> (one parameter for all).</summary>
    public static string ContainsCondition(IReadOnlyList<string> columns, string parameter, string needle, SqliteCommand command)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(command);
        var ascii = needle.All(char.IsAscii);
        command.AddParameter(parameter, ascii ? "%" + EscapeLike(needle) + "%" : needle);
        var conditions = columns.Select(column => ascii
            ? $@"{column} LIKE {parameter} ESCAPE '\'"
            : $"{ContainsFunction}({column}, {parameter})");
        return columns.Count == 1 ? conditions.Single() : "(" + string.Join(" OR ", conditions) + ")";
    }

    /// <summary>The text as a LIKE pattern that matches only itself (escape character <c>\</c>).</summary>
    public static string EscapeLike(string text)
        => text.Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("%", @"\%", StringComparison.Ordinal)
            .Replace("_", @"\_", StringComparison.Ordinal);

    /// <summary>New assets are indexed this many at a time, one short write each.</summary>
    public const int CatchUpBatch = 5_000;

    /// <summary>
    /// Writes the search text of assets that have none yet (new assets: no trigger writes them, see
    /// <see cref="Migration019SearchIndex"/>), in short batches, each inside <paramref name="writeGate"/>. Measured on
    /// 106k new assets: ~6 s, against ~24 s more for the walk with a trigger per row. Returns how many were written.
    /// </summary>
    public static async Task<int> CatchUpAsync(
        PearlPhotos.Core.LibraryPaths paths,
        Func<Func<Task>, CancellationToken, Task>? writeGate = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await CatchUpAsync(connection, writeGate, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc cref="CatchUpAsync(PearlPhotos.Core.LibraryPaths, Func{Func{Task}, CancellationToken, Task}?, CancellationToken)"/>
    public static async Task<int> CatchUpAsync(
        SqliteConnection connection,
        Func<Func<Task>, CancellationToken, Task>? writeGate = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (await CountMissingAsync(connection, cancellationToken).ConfigureAwait(false) <= 0)
        {
            return 0;
        }

        writeGate ??= (write, _) => write();
        var written = 0;
        long after = 0;
        while (true)
        {
            // The next batch of assets by rowid (a range, so each batch reads only its own rows).
            long? upTo;
            await using (var range = connection.CreateCommand("SELECT rowid FROM assets WHERE rowid > $after ORDER BY rowid LIMIT 1 OFFSET $last;"))
            {
                range.AddParameter("$after", after);
                range.AddParameter("$last", CatchUpBatch - 1);
                upTo = await range.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is long value ? value : null;
            }

            var batchAfter = after;
            await writeGate(async () =>
            {
                await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                await using var insert = connection.CreateCommand(
                    $"""
                    INSERT INTO asset_search (asset_id, body)
                    SELECT a.id, {Migration019SearchIndex.BodySql}
                    FROM assets a
                    LEFT JOIN asset_metadata am ON am.asset_id = a.id
                    WHERE a.rowid > $after {(upTo is null ? "" : "AND a.rowid <= $up_to")}
                      AND NOT EXISTS (SELECT 1 FROM asset_search s WHERE s.asset_id = a.id);
                    """,
                    transaction);
                insert.AddParameter("$after", batchAfter);
                if (upTo is not null)
                {
                    insert.AddParameter("$up_to", upTo.Value);
                }

                written += await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);

            if (upTo is null)
            {
                return written;
            }

            after = upTo.Value;
        }
    }

    /// <summary>
    /// Assets without search text. Removed assets leave the index by trigger, so the two counts differ only by the new
    /// ones (a few ms on 100k, against ~30 ms for looking each one up).
    /// </summary>
    public static async Task<long> CountMissingAsync(SqliteConnection connection, CancellationToken cancellationToken = default)
    {
        await using var count = connection.CreateCommand(
            "SELECT (SELECT COUNT(*) FROM assets) - (SELECT COUNT(*) FROM asset_search);");
        return Convert.ToInt64(await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Adds <see cref="ContainsFunction"/> to an open connection.</summary>
    public static void Register(SqliteConnection connection)
        => connection.CreateFunction<string?, string?, bool>(ContainsFunction, Contains, isDeterministic: true);

    /// <summary>
    /// Case-insensitive "contains" for every alphabet (simple Unicode case folding, as the FTS5 trigram index folds),
    /// ё as е.
    /// </summary>
    public static bool Contains(string? text, string? needle)
    {
        if (string.IsNullOrEmpty(needle))
        {
            return true;
        }

        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        return FoldYo(text).AsSpan().Contains(FoldYo(needle), StringComparison.OrdinalIgnoreCase);
    }

    private static string FoldYo(string text)
        => text.AsSpan().IndexOfAny('ё', 'Ё') < 0 ? text : text.Replace('ё', 'е').Replace('Ё', 'Е');
}
