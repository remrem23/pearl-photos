using System.Text.Json;

namespace PearlPhotos.Import;

/// <summary>How far an iPhone scan has got: media files found so far, and when the device last answered (T64).</summary>
public sealed record IPhoneScanProgress(
    int Found,
    DateTimeOffset ActivityAtUtc,
    // A scan that saves as it goes (T73b): its phase, photo folders read of all, files known and objects on the iPhone.
    string Phase = "",
    int FoldersRead = 0,
    int FoldersTotal = 0,
    int FilesKnown = 0,
    int ObjectsTotal = 0,
    // What this run has to read and how far it is, file by file (T73d): the check's bar counts files, not months.
    int FilesToRead = 0,
    int FilesRead = 0,
    int FoldersToRead = 0,
    int FoldersReadNow = 0);

/// <summary>
/// How the isolated helper tells the desktop how a scan is going (T64): it replaces a small JSON file next to its
/// request while WPD is still answering (each object listed), at most a few times a second. The desktop shows the count
/// and treats a file that stops changing as a scan that stopped answering. Nothing about the scan itself changes.
/// </summary>
public static class IPhoneScanProgressFile
{
    /// <summary>How often the helper looks at the scan's progress (it writes only when the device did something).</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(250);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    public static void Write(string path, IPhoneScanProgress progress)
    {
        // Replaced in one step, so a reader never sees half a file.
        var temporary = $"{path}.{Environment.ProcessId}.tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(progress, JsonOptions));
        try
        {
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Refused while the desktop reads the file: the next write makes a new one, so this one isn't left behind.
            File.Delete(temporary);
            throw;
        }
    }

    public static IPhoneScanProgress? TryRead(string path)
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<IPhoneScanProgress>(File.ReadAllText(path), JsonOptions)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Being replaced right now: the next read gets it.
            return null;
        }
    }

    /// <summary>
    /// The helper's side, until <paramref name="cancellationToken"/>: writes the files found so far whenever the WPD layer
    /// did something since the last look, so a scan that is still reading keeps the file moving and a hung one doesn't.
    /// </summary>
    public static async Task ReportAsync(string path, WpdOperationProgress progress, CancellationToken cancellationToken, TimeSpan? interval = null)
    {
        var last = DateTimeOffset.MinValue;
        // True when the file holds the latest count.
        bool WriteIfMoved()
        {
            var snapshot = progress.Snapshot();
            if (snapshot.UpdatedAtUtc == last)
            {
                return true;
            }

            try
            {
                Write(path, new IPhoneScanProgress(
                    snapshot.FilesFound,
                    snapshot.UpdatedAtUtc,
                    snapshot.Phase,
                    snapshot.FoldersRead,
                    snapshot.FoldersTotal,
                    snapshot.FilesKnown,
                    snapshot.ObjectsTotal,
                    snapshot.FilesToRead,
                    snapshot.FilesRead,
                    snapshot.FoldersToRead,
                    snapshot.FoldersReadNow));
                last = snapshot.UpdatedAtUtc;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The desktop was reading the file just then (Windows refuses to replace an open file): the next look
                // writes it again. Marked written only once it was, or the scan's last count could be lost (T72).
                return false;
            }
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            WriteIfMoved();
            try
            {
                await Task.Delay(interval ?? Interval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        // The final count, so the desktop's last "found" is the whole scan; tried again for a moment while it is being read.
        for (var attempt = 0; attempt < 20 && !WriteIfMoved(); attempt++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(25), CancellationToken.None).ConfigureAwait(false);
        }
    }
}
