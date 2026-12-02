using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace PearlPhotos.Core;

public enum PearlLogLevel
{
    Info,
    Warning,
    Error,
    Feedback
}

/// <summary>
/// Pearl's work log (T110, D32): a text file a beta tester can send with a problem. One file a day,
/// <c>pearl-YYYY-MM-DD.log</c>, in the open library's Logs folder, or in <c>%LOCALAPPDATA%\PearlPhotos\Logs</c> while no
/// library is open. Kept 14 days and about 50 MB in all; Pearl deletes older files itself.
/// <para>
/// Lines go to a queue and are written in batches a quarter of a second later, off the caller's thread, so an import
/// that logs is not slowed by the disk. Writing never throws: a folder that cannot be written falls back to the one in
/// LOCALAPPDATA, and lines that cannot be written at all are dropped. File paths may be logged; file contents never.
/// </para>
/// </summary>
public static class PearlLog
{
    public const string FilePrefix = "pearl-";
    public const string FileExtension = ".log";
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(14);
    public const long MaxTotalBytes = 50L * 1024 * 1024;

    /// <summary>One day's file stops growing here, so a loop of errors cannot fill the 50 MB alone.</summary>
    public const long MaxDayBytes = 20L * 1024 * 1024;

    private static readonly TimeSpan BatchDelay = TimeSpan.FromMilliseconds(250);
    private static readonly ConcurrentQueue<(DateTimeOffset At, string Text)> Pending = new();
    private static readonly object WriteGate = new();
    private static readonly HashSet<string> PrunedToday = new(StringComparer.OrdinalIgnoreCase);
    private static string? libraryRoot;
    private static int flushScheduled;
    private static long dropped;

    /// <summary>Tests: where the log goes instead of the library or LOCALAPPDATA.</summary>
    public static string? FolderOverride { get; set; }

    /// <summary>Tests: the clock that dates lines and files.</summary>
    public static Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.Now;

    /// <summary>Lines that could not be written anywhere since the start.</summary>
    public static long Dropped => Interlocked.Read(ref dropped);

    /// <summary>Tests: the folder used instead of %LOCALAPPDATA%\PearlPhotos\Logs.</summary>
    public static string? ComputerFolderOverride { get; set; }

    /// <summary>
    /// The log folder used while no library is open. T132: a Pearl run with its own settings file
    /// (PEARL_PHOTOS_SETTINGS_PATH: tests, checks, a second copy) logs beside it, never into this computer's own log
    /// (lines of a developer's tests ended up in the owner's problem report).
    /// </summary>
    public static string ComputerFolder => ComputerFolderOverride
        ?? (Environment.GetEnvironmentVariable("PEARL_PHOTOS_SETTINGS_PATH") is { Length: > 0 } settings && Path.GetDirectoryName(Path.GetFullPath(settings)) is { Length: > 0 } settingsFolder
            ? Path.Combine(settingsFolder, "Logs")
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) is { Length: > 0 } local ? local : Path.GetTempPath(),
                "PearlPhotos",
                "Logs"));

    /// <summary>Where lines go now.</summary>
    public static string Folder => FolderOverride ?? (Volatile.Read(ref libraryRoot) is { } root ? Path.Combine(root, "Logs") : ComputerFolder);

    /// <summary>Today's file in <see cref="Folder"/>.</summary>
    public static string CurrentFile => Path.Combine(Folder, FileName(Clock()));

    public static string FileName(DateTimeOffset day) => FilePrefix + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + FileExtension;

    /// <summary>The open library (null when it closes): its Logs folder takes the lines from now on.</summary>
    public static void UseLibrary(string? root)
    {
        var full = string.IsNullOrWhiteSpace(root) ? null : Path.GetFullPath(root);
        if (string.Equals(Volatile.Read(ref libraryRoot), full, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // What was said before goes where it was said.
        Flush();
        Volatile.Write(ref libraryRoot, full);
    }

    public static void Info(string area, string message) => Write(PearlLogLevel.Info, area, message, null);

    public static void Warning(string area, string message, Exception? exception = null) => Write(PearlLogLevel.Warning, area, message, exception);

    public static void Error(string area, string message, Exception? exception = null) => Write(PearlLogLevel.Error, area, message, exception);

    /// <summary>What the person wrote (Report a problem), with the part of Pearl they were in and the version.</summary>
    public static void Feedback(string text, string section)
        => Write(PearlLogLevel.Feedback, "feedback", $"section={section}; version={PearlRelease.Version}{Environment.NewLine}{text}", null);

    public static void Write(PearlLogLevel level, string area, string message, Exception? exception)
    {
        var at = Clock();
        Pending.Enqueue((at, Format(at, level, area, message, exception)));
        if (Interlocked.Exchange(ref flushScheduled, 1) == 0)
        {
            _ = Task.Delay(BatchDelay).ContinueWith(_ =>
            {
                Volatile.Write(ref flushScheduled, 0);
                Flush();
            }, TaskScheduler.Default);
        }
    }

    /// <summary>Writes what waits now (before a crash dialog, at exit, before a report is gathered).</summary>
    public static void Flush()
    {
        lock (WriteGate)
        {
            if (Pending.IsEmpty)
            {
                return;
            }

            var batch = new List<(DateTimeOffset At, string Text)>();
            while (Pending.TryDequeue(out var line))
            {
                batch.Add(line);
            }

            foreach (var day in batch.GroupBy(line => line.At.Date))
            {
                var text = string.Concat(day.Select(line => line.Text));
                var at = day.First().At;
                var folder = Folder;
                var written = TryAppend(folder, at, text)
                              || (!string.Equals(folder, ComputerFolder, StringComparison.OrdinalIgnoreCase) && TryAppend(ComputerFolder, at, text));
                if (!written)
                {
                    Interlocked.Add(ref dropped, day.Count());
                }
            }
        }
    }

    /// <summary>The first line of a session: version, Windows, memory, processors.</summary>
    public static void Started(string program)
    {
        var memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        Info("start", string.Create(CultureInfo.InvariantCulture,
            $"{program} {PearlRelease.Version} ({PearlRelease.Channel}); {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}; " +
            $".NET {Environment.Version}; memory {memory / (1024 * 1024 * 1024.0):0.0} GB; {Environment.ProcessorCount} processors; " +
            $"language {CultureInfo.CurrentUICulture.Name}; process {Environment.ProcessId}"));
    }

    /// <summary>Deletes log files older than 14 days, then the oldest until all are under 50 MB (never today's).</summary>
    public static void Prune(string folder)
    {
        try
        {
            if (!Directory.Exists(folder))
            {
                return;
            }

            var today = Clock().Date;
            var logs = Directory.EnumerateFiles(folder, FilePrefix + "*" + FileExtension)
                .Select(path => new FileInfo(path))
                .Select(file => (File: file, Day: DayOf(file.Name)))
                .Where(item => item.Day is not null)
                .OrderBy(item => item.Day)
                .ToList();
            foreach (var old in logs.Where(item => today - item.Day!.Value > KeepFor).ToList())
            {
                TryDelete(old.File.FullName);
                logs.Remove(old);
            }

            // Gathered problem reports (Pearl-report-*.zip) go after 14 days too.
            foreach (var report in Directory.EnumerateFiles(folder, "Pearl-report-*.zip").Select(path => new FileInfo(path)))
            {
                if (Clock() - report.LastWriteTime > KeepFor)
                {
                    TryDelete(report.FullName);
                }
            }

            var total = logs.Sum(item => item.File.Length);
            foreach (var oldest in logs.Where(item => item.Day!.Value < today))
            {
                if (total <= MaxTotalBytes)
                {
                    break;
                }

                total -= oldest.File.Length;
                TryDelete(oldest.File.FullName);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Pruning is housekeeping: a folder that cannot be listed is left as it is.
        }
    }

    /// <summary>The day of a log file from its name, or null for another file.</summary>
    public static DateTime? DayOf(string fileName)
        => fileName.StartsWith(FilePrefix, StringComparison.OrdinalIgnoreCase)
           && fileName.EndsWith(FileExtension, StringComparison.OrdinalIgnoreCase)
           && DateTime.TryParseExact(fileName[FilePrefix.Length..^FileExtension.Length], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day
            : null;

    private static bool TryAppend(string folder, DateTimeOffset at, string text)
    {
        try
        {
            Directory.CreateDirectory(folder);
            if (PrunedToday.Add(folder + "|" + at.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)))
            {
                Prune(folder);
            }

            var path = Path.Combine(folder, FileName(at));
            var length = File.Exists(path) ? new FileInfo(path).Length : 0;
            if (length >= MaxDayBytes)
            {
                // Full for today: dropped, but counted.
                return false;
            }

            if (length + Encoding.UTF8.GetByteCount(text) > MaxDayBytes)
            {
                text = Format(at, PearlLogLevel.Warning, "log", "Today's log is full (20 MB); later lines today are not written.", null);
            }

            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.Write(text);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private static string Format(DateTimeOffset at, PearlLogLevel level, string area, string message, Exception? exception)
    {
        var builder = new StringBuilder()
            .Append(at.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture))
            .Append(' ')
            .Append(level switch
            {
                PearlLogLevel.Warning => "WARN ",
                PearlLogLevel.Error => "ERROR",
                PearlLogLevel.Feedback => "FEEDBACK",
                _ => "INFO "
            })
            .Append(' ')
            .Append(area)
            .Append(": ");
        AppendIndented(builder, message, firstLine: true);
        if (exception is not null)
        {
            AppendIndented(builder, exception.ToString(), firstLine: false);
        }

        return builder.ToString();
    }

    private static void AppendIndented(StringBuilder builder, string text, bool firstLine)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            if (!(firstLine && index == 0))
            {
                builder.Append("    ");
            }

            builder.Append(lines[index].TrimEnd()).AppendLine();
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
