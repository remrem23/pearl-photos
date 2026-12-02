using System.Management;

namespace PearlPhotos.Desktop;

/// <summary>
/// The one gate before anything opens an iPhone (T73c). Asked in the first moments after it appears, the 15 Pro lists only
/// part of its folders for that whole connection (50, 50, 45, 50, 50 of 118 at once; 118 from 5 s on), and neither waiting
/// nor locking heals it. So every read waits until no device has come or gone for <see cref="Settle"/>. It listens to
/// Windows' device changes, which touch no device; a reconnect however fast restarts the wait. The length is provisional:
/// 15 s where 5 s was enough in the two tries measured.
/// </summary>
internal sealed class IPhoneReadyGate : IDisposable
{
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(15);

    private readonly ManagementEventWatcher? watcher;
    private long lastChangeTicks = DateTime.UtcNow.Ticks;

    public IPhoneReadyGate()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            watcher = new ManagementEventWatcher(new WqlEventQuery("SELECT * FROM Win32_DeviceChangeEvent"));
            watcher.EventArrived += (_, _) => Interlocked.Exchange(ref lastChangeTicks, DateTime.UtcNow.Ticks);
            watcher.Start();
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            // Without the events only the time since Pearl started counts: the detector still catches a short list.
            watcher = null;
        }
    }

    public async Task WaitAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var left = Settle - (DateTime.UtcNow - new DateTime(Interlocked.Read(ref lastChangeTicks), DateTimeKind.Utc));
            if (left <= TimeSpan.Zero)
            {
                return;
            }

            await Task.Delay(left + TimeSpan.FromMilliseconds(50), cancellationToken).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        try
        {
            watcher?.Stop();
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException)
        {
            // Closing anyway.
        }

        watcher?.Dispose();
    }
}
