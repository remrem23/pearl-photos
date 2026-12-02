using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

internal static class SqliteCommandExtensions
{
    /// <summary>T137: a write waits for another one as long as <see cref="SqliteConnectionFactory.BusyWait"/>.</summary>
    public static readonly string BusyTimeoutPragma = FormattableString.Invariant($"PRAGMA busy_timeout = {(int)SqliteConnectionFactory.BusyWait.TotalMilliseconds};");

    public static SqliteCommand CreateCommand(this SqliteConnection connection, string commandText, SqliteTransaction? transaction = null)
    {
        var command = connection.CreateCommand();
        command.CommandText = commandText;
        command.Transaction = transaction;
        return command;
    }

    public static SqliteParameter AddParameter(this SqliteCommand command, string name, object? value)
    {
        // T125: SQLite refuses NaN ("Cannot store 'NaN' values") and the whole write fails with it; a number that is no
        // number is stored as empty, wherever it comes from.
        if (value is double number && !double.IsFinite(number) || value is float single && !float.IsFinite(single))
        {
            value = null;
        }

        return command.Parameters.AddWithValue(name, SqliteValue.DbNullIfNull(value));
    }

    /// <summary>
    /// T154: opening and migrating the catalog wait this long for another program holding it, then say it is busy. A
    /// catalog held by Pearl's own writes is waited for with <see cref="SqliteConnectionFactory.BusyWait"/> (T137); one held
    /// by another program at opening was waited for a minute per statement, five in all before "busy".
    /// </summary>
    public static readonly TimeSpan OpeningBusyWait = TimeSpan.FromSeconds(10);

    /// <param name="busyWait">How long each statement waits for another holder (default <see cref="SqliteConnectionFactory.BusyWait"/>).</param>
    public static async Task EnableForeignKeysAsync(this SqliteConnection connection, CancellationToken cancellationToken, TimeSpan? busyWait = null)
    {
        if (busyWait is { } wait)
        {
            connection.DefaultTimeout = Math.Max(1, (int)wait.TotalSeconds);
        }

        foreach (var statement in new[]
                 {
                     "PRAGMA foreign_keys = ON;",
                     busyWait is { } shorter ? FormattableString.Invariant($"PRAGMA busy_timeout = {(int)shorter.TotalMilliseconds};") : BusyTimeoutPragma,
                     "PRAGMA journal_mode = WAL;",
                     // T87: in WAL mode a commit no longer waits for the disk to confirm the write; the log is synced at
                     // each checkpoint. The catalog can never be corrupted this way and a crash of Pearl loses nothing; a
                     // power cut may undo the last moments of writes. With FULL, each commit waited for a hard disk busy
                     // reading photos, writers queued behind each other past the 5 s they wait, and Add folder failed.
                     "PRAGMA synchronous = NORMAL;"
                 })
        {
            await using var command = connection.CreateCommand(statement);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
