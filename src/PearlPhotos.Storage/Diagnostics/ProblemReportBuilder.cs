using System.Globalization;
using System.IO.Compression;
using System.Text;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>
/// "Report a problem" (T110, D33): one zip, <c>Pearl-report-YYYY-MM-DD-HHMM.zip</c>, in the library's Logs folder (or
/// <c>%LOCALAPPDATA%\PearlPhotos\Logs</c> without a library), with what a developer needs:
/// <list type="bullet">
/// <item><c>logs\</c>: Pearl's work logs of the last 14 days (the library's and this computer's);</item>
/// <item><c>feedback.txt</c>: every note the person wrote, from those logs;</item>
/// <item><c>crashes\</c>: crash logs of the last 14 days;</item>
/// <item>the diagnostic report the person saw and agreed to (Export diagnostic report), when there is one;</item>
/// <item><c>README.txt</c>: the version, when, and what is inside.</item>
/// </list>
/// Logs are read while Pearl may still be writing them (shared read). Nothing is sent anywhere.
/// </summary>
public static class ProblemReportBuilder
{
    public const string FilePrefix = "Pearl-report-";

    public static async Task<string> CreateAsync(LibraryPaths? paths, string? diagnosticReportPath = null, CancellationToken cancellationToken = default)
    {
        PearlLog.Flush();
        var now = PearlLog.Clock();
        var folder = paths?.Logs ?? PearlLog.ComputerFolder;
        Directory.CreateDirectory(folder);
        var zipPath = UniquePath(folder, FilePrefix + now.ToString("yyyy-MM-dd-HHmm", CultureInfo.InvariantCulture), ".zip");
        var since = now.Date - PearlLog.KeepFor;

        var logFolders = new List<(string Name, string Folder)>();
        if (paths is not null)
        {
            logFolders.Add(("library", paths.Logs));
        }

        logFolders.Add(("computer", PearlLog.ComputerFolder));
        var crashFolders = logFolders.Select(item => (item.Name, Folder: Path.Combine(item.Folder, "DesktopCrashes"))).ToList();

        var feedback = new StringBuilder();
        var included = new List<string>();
        var temp = zipPath + ".part";
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                foreach (var (name, logFolder) in logFolders.DistinctBy(item => Path.GetFullPath(item.Folder), StringComparer.OrdinalIgnoreCase))
                {
                    foreach (var log in Files(logFolder, PearlLog.FilePrefix + "*" + PearlLog.FileExtension)
                                 .Where(file => PearlLog.DayOf(file.Name) is { } day && day >= since)
                                 .OrderBy(file => file.Name, StringComparer.Ordinal))
                    {
                        var text = await ReadSharedAsync(log.FullName, cancellationToken).ConfigureAwait(false);
                        await AddTextAsync(zip, $"logs/{name}/{log.Name}", text, cancellationToken).ConfigureAwait(false);
                        included.Add($"logs/{name}/{log.Name}");
                        AppendFeedback(feedback, text);
                    }
                }

                foreach (var (name, crashFolder) in crashFolders.DistinctBy(item => Path.GetFullPath(item.Folder), StringComparer.OrdinalIgnoreCase))
                {
                    foreach (var crash in Files(crashFolder, "*.log").Where(file => file.LastWriteTime >= since))
                    {
                        var text = await ReadSharedAsync(crash.FullName, cancellationToken).ConfigureAwait(false);
                        await AddTextAsync(zip, $"crashes/{name}/{crash.Name}", text, cancellationToken).ConfigureAwait(false);
                        included.Add($"crashes/{name}/{crash.Name}");
                    }
                }

                if (!string.IsNullOrWhiteSpace(diagnosticReportPath) && File.Exists(diagnosticReportPath))
                {
                    var name = "diagnostic-report/" + Path.GetFileName(diagnosticReportPath);
                    await AddTextAsync(zip, name, await ReadSharedAsync(diagnosticReportPath, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
                    included.Add(name);
                }

                await AddTextAsync(zip, "feedback.txt", feedback.Length > 0 ? feedback.ToString() : "No notes were written." + Environment.NewLine, cancellationToken).ConfigureAwait(false);
                await AddTextAsync(zip, "README.txt", Readme(now, paths, included), cancellationToken).ConfigureAwait(false);
            }

            File.Move(temp, zipPath);
        }
        catch
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            throw;
        }

        PearlLog.Info("report", $"Problem report gathered: {zipPath} ({included.Count} files)");
        return zipPath;
    }

    /// <summary>The notes from a log: each FEEDBACK line and its indented text.</summary>
    internal static void AppendFeedback(StringBuilder feedback, string log)
    {
        var inNote = false;
        foreach (var line in log.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (line.Contains(" FEEDBACK feedback: ", StringComparison.Ordinal))
            {
                inNote = true;
                feedback.AppendLine().AppendLine(line);
            }
            else if (inNote && line.StartsWith("    ", StringComparison.Ordinal))
            {
                feedback.AppendLine(line);
            }
            else
            {
                inNote = false;
            }
        }
    }

    private static string Readme(DateTimeOffset now, LibraryPaths? paths, IReadOnlyList<string> included)
        => new StringBuilder()
            .AppendLine("Pearl Photos problem report")
            .AppendLine(CultureInfo.InvariantCulture, $"Version: {PearlRelease.Version} ({PearlRelease.Channel})")
            .AppendLine(CultureInfo.InvariantCulture, $"Gathered: {now:yyyy-MM-dd HH:mm zzz}")
            .AppendLine(CultureInfo.InvariantCulture, $"Library: {(paths is null ? "none open" : paths.Root)}")
            .AppendLine("Pearl's logs, the notes written in Pearl, crash logs and the diagnostic report (when agreed to).")
            .AppendLine("No photo or other file of yours is in it. Pearl sent it nowhere.")
            .AppendLine()
            .AppendLine("Files:")
            .AppendJoin(Environment.NewLine, included.DefaultIfEmpty("(none)").Select(item => "  " + item))
            .AppendLine()
            .ToString();

    private static IEnumerable<FileInfo> Files(string folder, string pattern)
    {
        try
        {
            return Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFiles(pattern).ToList() : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static async Task<string> ReadSharedAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"(Could not be read: {ex.Message})";
        }
    }

    private static async Task AddTextAsync(ZipArchive zip, string name, string text, CancellationToken cancellationToken)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        await using var entryStream = entry.Open();
        await using var writer = new StreamWriter(entryStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        await writer.WriteAsync(text.AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    private static string UniquePath(string folder, string name, string extension)
    {
        var path = Path.Combine(folder, name + extension);
        for (var index = 2; File.Exists(path); index++)
        {
            path = Path.Combine(folder, $"{name}-{index}{extension}");
        }

        return path;
    }
}
