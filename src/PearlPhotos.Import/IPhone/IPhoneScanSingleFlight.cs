namespace PearlPhotos.Import;

public sealed class IPhoneScanSingleFlight : IDisposable
{
    private readonly FileStream stream;

    private IPhoneScanSingleFlight(FileStream stream)
    {
        this.stream = stream;
    }

    public static async Task<IPhoneScanSingleFlight> AcquireAsync(CancellationToken cancellationToken = default)
    {
        var directory = Path.Combine(Path.GetTempPath(), "PearlPhotos");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "iphone-wpd-scan.lock");
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                stream.SetLength(0);
                using var writer = new StreamWriter(stream, leaveOpen: true);
                writer.Write($"pid={Environment.ProcessId}; started={DateTimeOffset.UtcNow:O}");
                writer.Flush();
                stream.Position = 0;
                return new IPhoneScanSingleFlight(stream);
            }
            catch (IOException)
            {
                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// The lock when no scan holds it, else null at once (iPhone thumbnails give way to a scan instead of waiting).
    /// </summary>
    public static IPhoneScanSingleFlight? TryAcquire()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PearlPhotos");
        Directory.CreateDirectory(directory);
        try
        {
            return new IPhoneScanSingleFlight(new FileStream(Path.Combine(directory, "iphone-wpd-scan.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        }
        catch (IOException)
        {
            return null;
        }
    }

    public void Dispose() => stream.Dispose();
}
