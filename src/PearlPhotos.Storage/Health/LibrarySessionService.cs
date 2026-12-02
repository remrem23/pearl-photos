using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Storage;

public enum PreviousShutdown
{
    /// <summary>No earlier session was recorded (new library, or a build before session markers).</summary>
    Unknown,
    Clean,
    /// <summary>The previous session never recorded a normal close: crash, killed process, power loss.</summary>
    Abnormal
}

/// <param name="ClosingAtUtc">T137 (a tester's two "Abnormal" in a row): when the session began to close, if it did.</param>
/// <param name="CloseReason">What closed it: the window, Exit in the tray, Windows ending the session, an installer.</param>
public sealed record LibrarySessionMarker(
    string SessionId,
    int ProcessId,
    DateTimeOffset StartedAtUtc,
    string State,
    string? AppVersion,
    DateTimeOffset? ClosedAtUtc,
    DateTimeOffset? ClosingAtUtc = null,
    string? CloseReason = null);

/// <summary>The library is already open in another Pearl Photos window (another process).</summary>
public sealed class LibraryInUseException : InvalidOperationException
{
    public LibraryInUseException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>
/// One interactive session of a library. It holds <c>Database/session.lock</c> exclusively for its whole lifetime, so a
/// second Pearl Photos window cannot open the same library as an independent writer, and it keeps
/// <c>Database/session.json</c> saying whether the session is open. A marker still saying "Open" when the next session
/// starts means the previous one ended abnormally. The per-operation write lock (<see cref="LibraryLockService"/>) is
/// separate, so the CLI helper the desktop starts for iPhone work can still write in turn.
/// </summary>
public sealed class LibrarySession : IDisposable
{
    private readonly FileStream lockStream;
    private readonly string markerPath;
    private readonly object catalogGate = new();
    private LibrarySessionMarker marker;
    private SqliteConnection? catalogHold;
    private bool closed;

    internal LibrarySession(FileStream lockStream, string markerPath, LibrarySessionMarker marker, PreviousShutdown previous, LibrarySessionMarker? previousMarker)
    {
        this.lockStream = lockStream;
        this.markerPath = markerPath;
        this.marker = marker;
        PreviousShutdown = previous;
        PreviousMarker = previousMarker;
    }

    public string SessionId => marker.SessionId;

    public PreviousShutdown PreviousShutdown { get; }

    public LibrarySessionMarker? PreviousMarker { get; }

    /// <summary>
    /// Keeps one idle connection to the catalog open while the library is open (T87). Every other connection is opened
    /// and closed per operation, and when the last one closed SQLite copied its whole write-ahead log into the catalog
    /// and deleted it, holding the catalog to itself meanwhile. With the catalog on a hard disk that took longer than
    /// the 5 s other writers wait: Add folder failed with "database is locked" and thumbnails were marked damaged. With
    /// this connection open the log is copied in the background as it grows and folded in once, when the library closes.
    /// It holds no transaction, so it never keeps other connections from reading, writing or checkpointing.
    /// </summary>
    public void KeepCatalogOpen(LibraryPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        lock (catalogGate)
        {
            if (closed || catalogHold is not null)
            {
                return;
            }

            var connection = new SqliteConnectionFactory().CreateConnection(paths);
            try
            {
                connection.Open();
                // SQLite attaches a connection to the log only on its first statement; reading the schema does that
                // and leaves no transaction open.
                using (var touch = connection.CreateCommand())
                {
                    touch.CommandText = "SELECT COUNT(*) FROM sqlite_master;";
                    touch.ExecuteScalar();
                }

                catalogHold = connection;
            }
            catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // Best effort: without it the library works as before, only slower on a hard disk.
                connection.Dispose();
            }
        }
    }

    /// <summary>
    /// Closes the connection kept by <see cref="KeepCatalogOpen"/>. While it is open, another connection taking the
    /// catalog in exclusive locking mode no longer keeps readers out, so tests of a catalog that cannot be read call this.
    /// </summary>
    public void ReleaseCatalog()
    {
        lock (catalogGate)
        {
            catalogHold?.Dispose();
            catalogHold = null;
        }
    }

    /// <summary>
    /// T137: how the previous session ended, for the work log: "Clean", or "Abnormal" with what its marker knows: the
    /// Pearl it was, since when it ran, and whether it had begun to close (why, and when) or was still running.
    /// </summary>
    public string DescribePreviousShutdown()
    {
        if (PreviousShutdown != PreviousShutdown.Abnormal)
        {
            return PreviousShutdown.ToString();
        }

        if (PreviousMarker is not { } previous)
        {
            return "Abnormal: its session marker could not be read";
        }

        static string Local(DateTimeOffset at) => at.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        var who = $"Pearl {previous.AppVersion ?? "?"} (process {previous.ProcessId}, started {Local(previous.StartedAtUtc)})";
        return previous.ClosingAtUtc is { } closingAt
            ? $"Abnormal: {who} began to close at {Local(closingAt)} ({previous.CloseReason ?? "reason not known"}) and was ended before its close was recorded"
            : $"Abnormal: {who} was running and no start of a close was recorded (Task Manager, \"not responding\", a crash or a power cut end Pearl this way; Pearl before 0.9.0 Beta 5 did not record it)";
    }

    /// <summary>The previous session's end was written to the work log (once per session, not at each reopening).</summary>
    public bool PreviousShutdownReported { get; set; }

    /// <summary>
    /// T137: Pearl begins to close (<paramref name="reason"/>: the window, Exit, Windows, an installer). Written at once:
    /// if the process is ended before its close is recorded, the next start says it was closing, since when, and why.
    /// </summary>
    public void NoteClosing(string reason)
    {
        if (closed)
        {
            return;
        }

        marker = marker with { State = LibrarySessionService.ClosingState, ClosingAtUtc = DateTimeOffset.UtcNow, CloseReason = reason };
        TryWriteMarker();
    }

    /// <summary>
    /// T137: the library's work has stopped (nothing writes the catalog any more): the close is recorded now, before what
    /// is left of the exit (the weekly catalog copy, the helpers). Before, it was recorded at the very end, up to two
    /// minutes later, and a Pearl ended meanwhile (no window, no tray icon by then) left "Abnormal" for the next start.
    /// The library stays held until <see cref="CloseCleanly"/>.
    /// </summary>
    public void NoteWorkStopped()
    {
        if (closed)
        {
            return;
        }

        marker = marker with { State = LibrarySessionService.ClosedState, ClosedAtUtc = DateTimeOffset.UtcNow };
        TryWriteMarker();
    }

    /// <summary>Records a normal close and releases the library. Safe to call more than once.</summary>
    public void CloseCleanly()
    {
        if (closed)
        {
            return;
        }

        ReleaseCatalog();
        closed = true;
        marker = marker with { State = LibrarySessionService.ClosedState, ClosedAtUtc = DateTimeOffset.UtcNow };
        TryWriteMarker();
        lockStream.Dispose();
    }

    /// <summary>
    /// The marker, tried a few times (an antivirus reading the file a moment keeps it from being replaced). If it still
    /// cannot be written, the next start treats this session as abnormal and runs its checks: safe, only slower; T137:
    /// the work log says so, where before it said nothing.
    /// </summary>
    private void TryWriteMarker()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                LibrarySessionService.WriteMarker(markerPath, marker);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= 5)
                {
                    PearlLog.Warning("library", $"The session's state ({marker.State}) could not be written to {markerPath}.", ex);
                    return;
                }

                Thread.Sleep(100 * attempt);
            }
        }
    }

    /// <summary>Releases the lock without recording a normal close (used for tests that simulate a crash).</summary>
    public void Abandon()
    {
        ReleaseCatalog();
        closed = true;
        lockStream.Dispose();
    }

    public void Dispose() => CloseCleanly();
}

public sealed class LibrarySessionService
{
    public const string LockFileName = "session.lock";
    public const string MarkerFileName = "session.json";
    public const string OpenState = "Open";
    public const string ClosedState = "Closed";

    /// <summary>T137: closing began and its end was not recorded yet (a start finding it reads it as abnormal).</summary>
    public const string ClosingState = "Closing";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public LibrarySession Begin(LibraryPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        Directory.CreateDirectory(paths.Database);
        var lockPath = Path.Combine(paths.Database, LockFileName);
        var markerPath = Path.Combine(paths.Database, MarkerFileName);

        FileStream stream;
        try
        {
            stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.WriteThrough);
        }
        catch (IOException ex)
        {
            throw new LibraryInUseException(
                Strings.Storage_LibraryOpenElsewhere,
                ex);
        }

        try
        {
            var previousMarker = ReadMarker(markerPath, out var unreadable);
            var previous = previousMarker is null
                ? unreadable ? PreviousShutdown.Abnormal : PreviousShutdown.Unknown
                : string.Equals(previousMarker.State, ClosedState, StringComparison.Ordinal) ? PreviousShutdown.Clean : PreviousShutdown.Abnormal;
            var marker = new LibrarySessionMarker(
                SessionId: Guid.NewGuid().ToString("N"),
                ProcessId: Environment.ProcessId,
                StartedAtUtc: DateTimeOffset.UtcNow,
                State: OpenState,
                AppVersion: Assembly.GetEntryAssembly()?.GetName().Version?.ToString(),
                ClosedAtUtc: null);
            WriteMarker(markerPath, marker);
            return new LibrarySession(stream, markerPath, marker, previous, previousMarker);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>True when another process holds the session lock of this library.</summary>
    public static bool IsOpenElsewhere(LibraryPaths paths)
    {
        var lockPath = Path.Combine(paths.Database, LockFileName);
        if (!File.Exists(lockPath))
        {
            return false;
        }

        try
        {
            using var probe = new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static void WriteMarker(string markerPath, LibrarySessionMarker marker)
    {
        // Written beside the target and renamed over it, so a crash never leaves half a marker.
        var temp = markerPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(marker, JsonOptions));
        File.Move(temp, markerPath, overwrite: true);
    }

    private static LibrarySessionMarker? ReadMarker(string markerPath, out bool unreadable)
    {
        unreadable = false;
        if (!File.Exists(markerPath))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<LibrarySessionMarker>(File.ReadAllText(markerPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            unreadable = true;
            return null;
        }
    }
}
