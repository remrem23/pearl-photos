using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace PearlPhotos.Desktop.QuickView;

/// <summary>
/// Hands a file path to the Pearl process that already shows them, for the current Windows user only: a named mutex
/// says who owns the channel, a named pipe carries the path. A message is one full path and nothing else; the owner
/// checks every message (<see cref="QuickViewPath.IsAcceptableMessage"/>) and drops anything that is not a path, so
/// the channel can never carry a command. Used twice: by the quick viewer (show this file) and by the main window
/// (find this file in the library, from "Open in Pearl").
/// </summary>
public sealed class PathChannel : IDisposable
{
    public const string QuickViewName = "QuickView";
    public const string MainWindowName = "Main";

    private const int MaxMessageBytes = QuickViewPath.MaxLength * 4;
    private readonly string pipeName;
    private readonly Mutex mutex;
    // T134: StopServing ends the waiting for new senders; a sender already connected still gets its path read (its own
    // 5 s limit), because it has been told the path arrived and starts no Pearl of its own. Dispose ends that read too.
    private readonly CancellationTokenSource stopping = new();
    private readonly CancellationTokenSource ending = new();
    private bool ownsMutex;
    private Task? serving;

    private PathChannel(string pipeName, Mutex mutex, bool ownsMutex)
    {
        this.pipeName = pipeName;
        this.mutex = mutex;
        this.ownsMutex = ownsMutex;
    }

    /// <summary>True when this process owns the channel (the first one); otherwise send the path to the owner.</summary>
    public bool IsOwner => ownsMutex;

    /// <summary>
    /// The names for <paramref name="purpose"/> and this user (its SID): per user, never shared between users. T137: a
    /// Pearl started with its own settings file (PEARL_PHOTOS_SETTINGS_PATH: tests, checks, a second copy) has channels of
    /// its own too, as it has its own log: a check never shows, hands a file to, or waits for the person's own Pearl.
    /// </summary>
    public static string NameFor(string purpose)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var name = $"PearlPhotos.{purpose}.{identity.User?.Value ?? Environment.UserName}";
        return Environment.GetEnvironmentVariable(PearlPhotos.Storage.AppSettingsService.SettingsPathEnvironmentVariable) is { Length: > 0 } settings
            ? $"{name}.{SettingsKey(settings)}"
            : name;
    }

    /// <summary>A short, stable key of a settings file's full path (case-insensitive, as Windows paths are).</summary>
    private static string SettingsKey(string settingsPath)
    {
        string full;
        try
        {
            full = System.IO.Path.GetFullPath(settingsPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or System.IO.PathTooLongException)
        {
            full = settingsPath;
        }

        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(full.ToUpperInvariant()));
        return Convert.ToHexString(hash, 0, 8);
    }

    /// <summary>Takes the channel when no other process of this user has it.</summary>
    public static PathChannel Acquire(string name)
    {
        var mutex = new Mutex(initiallyOwned: false, $@"Local\{name}");
        bool owns;
        try
        {
            owns = mutex.WaitOne(TimeSpan.Zero);
        }
        catch (AbandonedMutexException)
        {
            // The previous owner ended without letting go (a crash): the channel is this process's now.
            owns = true;
        }

        return new PathChannel(name, mutex, owns);
    }

    /// <summary>Starts receiving paths (owner only). <paramref name="received"/> runs on a background thread.</summary>
    public void Serve(Action<string> received)
    {
        ArgumentNullException.ThrowIfNull(received);
        if (!ownsMutex)
        {
            throw new InvalidOperationException("Only the owner of the channel receives paths.");
        }

        serving ??= Task.Run(() => ServeAsync(received, stopping.Token, ending.Token));
    }

    private async Task ServeAsync(Action<string> received, CancellationToken cancellationToken, CancellationToken endingToken)
    {
        // Failures before anyone connected (the pipe could not be made): the next try waits longer, up to 2 s, instead of
        // spinning a core (T91).
        var failuresInARow = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            var connected = false;
            try
            {
                await using var server = new NamedPipeServerStream(
                    pipeName,
                    PipeDirection.In,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                connected = true;
                failuresInARow = 0;
                // Not cut by StopServing: TrySend returns true once the bytes are in the pipe, so the sender counts this
                // path as delivered (the trailing end-of-message read used to be cancelled here, and the path was lost).
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(endingToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var message = await ReadMessageAsync(server, timeout.Token).ConfigureAwait(false);
                if (QuickViewPath.IsAcceptableMessage(message))
                {
                    received(message!);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || endingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // A client that went away, sent too much, too slowly or bytes that are not text: dropped, and the next one
                // is served. Whatever it was, the channel keeps listening (T91): an invalid byte used to end it for the
                // session, and every later double click opened a second viewer.
                if (!connected)
                {
                    failuresInARow++;
                    try
                    {
                        await Task.Delay(Math.Min(2000, 50 << Math.Min(failuresInARow, 6)), cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Sends <paramref name="path"/> to the owner. False when no owner answered in time (it may be closing).
    /// The owner may bring its window to the front (the user just asked for it): allowed here first.
    /// </summary>
    public static bool TrySend(string name, string path, TimeSpan timeout)
    {
        if (!QuickViewPath.IsAcceptableMessage(path))
        {
            return false;
        }

        try
        {
            using var client = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect((int)Math.Max(1, timeout.TotalMilliseconds));
            if (GetNamedPipeServerProcessId(client.SafePipeHandle, out var serverProcessId))
            {
                AllowSetForegroundWindow(serverProcessId);
            }

            var bytes = Encoding.UTF8.GetBytes(path);
            Span<byte> length = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
            client.Write(length);
            client.Write(bytes);
            client.Flush();
            client.WaitForPipeDrain();
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Tests: writes raw bytes to the owner, as a hostile or broken client could (the owner may hang up).</summary>
    internal static void SendRaw(string name, byte[] payload, TimeSpan timeout)
    {
        using var client = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
        client.Connect((int)timeout.TotalMilliseconds);
        try
        {
            client.Write(payload);
            client.Flush();
            client.WaitForPipeDrain();
        }
        catch (IOException)
        {
            // Cut off by the owner, which refused the message.
        }
    }

    private static async Task<string?> ReadMessageAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        var length = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is <= 0 or > MaxMessageBytes)
        {
            throw new InvalidDataException("Not a path message.");
        }

        var body = new byte[length];
        await stream.ReadExactlyAsync(body, cancellationToken).ConfigureAwait(false);
        // One message per connection: anything after the path makes the whole message invalid.
        var extra = new byte[1];
        if (await stream.ReadAsync(extra, cancellationToken).ConfigureAwait(false) != 0)
        {
            throw new InvalidDataException("More than one path.");
        }

        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(body);
    }

    /// <summary>
    /// T134: Pearl is closing: no more paths are taken (a sender gets no answer and starts its own Pearl after this one),
    /// but the channel stays this process's until it ends. A sender already connected is still read to the end: it was
    /// told its path arrived.
    /// </summary>
    public void StopServing()
    {
        if (!stopping.IsCancellationRequested)
        {
            stopping.Cancel();
        }
    }

    /// <summary>
    /// T134: a second start whose hand-over found no one listening (the running Pearl is closing): waits for it to end and
    /// takes the channel. False when it is still running after <paramref name="timeout"/>.
    /// </summary>
    public bool TryTakeOwnership(TimeSpan timeout)
    {
        if (ownsMutex)
        {
            return true;
        }

        try
        {
            ownsMutex = mutex.WaitOne(timeout);
        }
        catch (AbandonedMutexException)
        {
            ownsMutex = true;
        }

        return ownsMutex;
    }

    public void Dispose()
    {
        stopping.Cancel();
        try
        {
            // A path already being read gets a moment to arrive; then that read is ended too.
            serving?.Wait(TimeSpan.FromSeconds(1));
        }
        catch (AggregateException)
        {
            // Stopping: nothing more to receive.
        }

        ending.Cancel();

        if (ownsMutex)
        {
            ownsMutex = false;
            try
            {
                mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Released on another thread already (process ending).
            }
        }

        mutex.Dispose();
        stopping.Dispose();
        ending.Dispose();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint serverProcessId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
