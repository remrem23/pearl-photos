namespace PearlPhotos.Storage;

public sealed class LibraryLockHandle : IDisposable, IAsyncDisposable
{
    private readonly Action release;
    private bool disposed;

    internal LibraryLockHandle(
        string lockFilePath,
        LibraryLockMode mode,
        string owner,
        DateTimeOffset acquiredAtUtc,
        Action release)
    {
        this.release = release;
        LockFilePath = lockFilePath;
        Mode = mode;
        Owner = owner;
        AcquiredAtUtc = acquiredAtUtc;
    }

    public string LockFilePath { get; }

    public LibraryLockMode Mode { get; }

    public string Owner { get; }

    public DateTimeOffset AcquiredAtUtc { get; }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        release();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
