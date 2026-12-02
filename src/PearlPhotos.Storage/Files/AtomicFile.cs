namespace PearlPhotos.Storage;

/// <summary>
/// Replaces a small file whole (T90): the new text goes to a temporary file beside it, is flushed to the disk, and is
/// then renamed over the old one. A crash or power cut leaves either the old file or the new one, never a cut-off file.
/// </summary>
public static class AtomicFile
{
    public static async Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(contents);
        var full = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(full) ?? throw new ArgumentException("The path has no folder.", nameof(path));
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            await using (var writer = new StreamWriter(stream))
            {
                await writer.WriteAsync(contents.AsMemory(), cancellationToken).ConfigureAwait(false);
                await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            await MoveWithRetryAsync(temp, full, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    /// <summary>
    /// Opens a file written by <see cref="WriteAllTextAsync"/> for reading, sharing it so a writer can still replace it
    /// meanwhile (the reader keeps the version it opened).
    /// </summary>
    public static FileStream OpenRead(string path)
        => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);

    /// <summary>How long a rename may keep being refused before the write gives up (T109).</summary>
    internal static TimeSpan MoveBudget { get; set; } = TimeSpan.FromSeconds(10);

    private static async Task MoveWithRetryAsync(string temp, string target, CancellationToken cancellationToken)
    {
        // Another process holding the old or the new file without sharing it for delete makes the rename fail for a
        // moment: a reader of an older Pearl, or the antivirus scanning the file just written. Under load that scan took
        // longer than the 2 s this waited before (T109, a -Quick run): now up to MoveBudget, 50 ms to 500 ms apart.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temp, target, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && clock.Elapsed < MoveBudget)
            {
                await Task.Delay(Math.Min(50 * attempt, 500), cancellationToken).ConfigureAwait(false);
            }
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
