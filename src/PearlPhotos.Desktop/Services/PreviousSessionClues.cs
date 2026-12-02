using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Text;
using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

/// <summary>
/// T137: a tester's log said "previous session ended Abnormal" twice in a row and nothing else. When the previous session
/// did not record its close, the work log now gets what is known of how it ended: its last line in this library's work
/// log, and what Windows itself recorded about Pearl since that session started (a crash: "Application Error"; a window
/// that stopped responding and was closed: "Application Hang"). Nothing found there means Pearl was ended from outside
/// without a crash (Task Manager, a power cut). Read in the background; nothing of it is shown on screen.
/// </summary>
internal static class PreviousSessionClues
{
    private const string ProcessName = "PearlPhotos.Desktop";

    /// <summary>The last line of the newest work log in <paramref name="logsFolder"/> (null when there is none).</summary>
    public static string? LastLogLine(string logsFolder)
    {
        try
        {
            var newest = new DirectoryInfo(logsFolder).EnumerateFiles("pearl-*.log")
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .FirstOrDefault();
            if (newest is null)
            {
                return null;
            }

            using var stream = new FileStream(newest.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = Math.Min(stream.Length, 16 * 1024);
            stream.Seek(-length, SeekOrigin.End);
            var buffer = new byte[length];
            stream.ReadExactly(buffer);
            // The last line written by Pearl itself (a stack trace's lines start with spaces).
            return Encoding.UTF8.GetString(buffer)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.TrimEnd('\r'))
                .LastOrDefault(line => line.Length > 0 && char.IsDigit(line[0]));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>Writes the clues to the work log: the last line now, Windows' records in the background.</summary>
    public static void Log(LibrarySessionMarker? previous, string? lastLine)
    {
        PearlLog.Info("library", lastLine is null
            ? "The previous session left no line in this library's work log."
            : $"The previous session's last line in the work log: {lastLine}");
        if (previous is null)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            var records = WindowsRecords(previous.StartedAtUtc - TimeSpan.FromMinutes(1));
            if (records is null)
            {
                return;
            }

            PearlLog.Info("library", records.Count == 0
                ? $"Windows recorded no crash or hang of Pearl since {previous.StartedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}: it was ended without one (Task Manager, sign-out or shutdown that did not wait, a power cut)."
                : "Windows recorded about Pearl since the previous session started: " + string.Join(" | ", records));
        });
    }

    /// <summary>
    /// "Application Error" (a crash), "Application Hang" (not responding, then closed) and Windows Error Reporting entries
    /// of Pearl's process in the Application event log since <paramref name="since"/>; null when the log cannot be read.
    /// </summary>
    internal static IReadOnlyList<string>? WindowsRecords(DateTimeOffset since, int limit = 4)
    {
        try
        {
            var query = new EventLogQuery(
                "Application",
                PathType.LogName,
                "*[System[Provider[@Name='Application Error' or @Name='Application Hang' or @Name='Windows Error Reporting' or @Name='.NET Runtime']"
                + $" and TimeCreated[@SystemTime>='{since.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)}']]]")
            {
                ReverseDirection = false
            };
            var found = new List<string>();
            using var reader = new EventLogReader(query);
            for (var record = reader.ReadEvent(); record is not null && found.Count < limit; record = reader.ReadEvent())
            {
                using (record)
                {
                    var data = string.Join(" ", ((EventLogRecord)record).Properties.Select(property => Convert.ToString(property.Value, CultureInfo.InvariantCulture)));
                    if (!data.Contains(ProcessName, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    found.Add(Describe(record, data));
                }
            }

            return found;
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or InvalidOperationException or PlatformNotSupportedException)
        {
            PearlLog.Info("library", $"Windows' records of Pearl could not be read: {ex.GetType().Name}.");
            return null;
        }
    }

    private static string Describe(EventRecord record, string data)
    {
        string text;
        try
        {
            text = record.FormatDescription() ?? data;
        }
        catch (EventLogException)
        {
            text = data;
        }

        text = string.Join(" ", text.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Select(part => part.Trim()));
        if (text.Length > 400)
        {
            text = text[..400] + "…";
        }

        var at = record.TimeCreated is { } time ? time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "?";
        return $"{at} {record.ProviderName} {record.Id}: {text}";
    }
}
