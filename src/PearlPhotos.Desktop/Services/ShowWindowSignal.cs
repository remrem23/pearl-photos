using System.Runtime.InteropServices;

namespace PearlPhotos.Desktop;

/// <summary>
/// T123: a second start of Pearl while it runs (in the tray or not) shows the running window instead of opening a second
/// copy. The running Pearl owns a named event for this Windows user (Local\, the user's SID in the name); a second start
/// sets it and ends. It carries nothing but "show the window": a file to find goes through the path channel as before.
/// </summary>
public sealed class ShowWindowSignal : IDisposable
{
    private readonly EventWaitHandle handle;
    private readonly ManualResetEvent stop = new(false);
    private readonly Thread listener;
    private bool disposed;

    // T134: a thread of its own, not ThreadPool.RegisterWaitForSingleObject: the pool's wait thread keeps the event open
    // for a moment after unregistering, and a second start could still set it, count its start as handed over and end,
    // with no one left to show a window. Here Dispose joins the thread and closes the only handle: the event is gone.
    private ShowWindowSignal(EventWaitHandle handle, Action show)
    {
        this.handle = handle;
        listener = new Thread(() =>
        {
            var handles = new WaitHandle[] { handle, stop };
            while (WaitHandle.WaitAny(handles) == 0)
            {
                show();
            }
        })
        {
            IsBackground = true,
            Name = nameof(ShowWindowSignal)
        };
        listener.Start();
    }

    public static string NameFor() => $@"Local\{QuickView.PathChannel.NameFor("Show")}";

    /// <summary>The running Pearl listens; <paramref name="show"/> runs on a background thread.</summary>
    public static ShowWindowSignal Listen(Action show, string? name = null)
        => new(new EventWaitHandle(false, EventResetMode.AutoReset, name ?? NameFor()), show);

    /// <summary>A second start: asks the running Pearl to show its window. False when none listens.</summary>
    public static bool TrySignal(string? name = null)
    {
        if (!EventWaitHandle.TryOpenExisting(name ?? NameFor(), out var existing))
        {
            return false;
        }

        using (existing)
        {
            // The person just started Pearl: the running copy may come to the front.
            AllowSetForegroundWindow(-1);
            return existing.Set();
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        stop.Set();
        // show only queues work on the dispatcher: the thread ends at once. Should it not, the handles stay open (they
        // are in use) and go with the process.
        if (listener.Join(TimeSpan.FromSeconds(1)))
        {
            handle.Dispose();
            stop.Dispose();
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}
