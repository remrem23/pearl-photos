using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public sealed class LibraryLockService : ILibraryLockService
{
    public const string LockFileName = "library.lock";
    public const string MetadataFileName = "library.lock.json";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly object ProcessLockSync = new();
    private static readonly Dictionary<string, ProcessLockState> ProcessLocks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, SemaphoreSlim> MigrationGates = new(StringComparer.OrdinalIgnoreCase);

    public async Task<LibraryLockHandle> AcquireAsync(
        LibraryPaths paths,
        LibraryLockMode mode,
        LibraryLockOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        options ??= LibraryLockOptions.Default(mode);

        Directory.CreateDirectory(paths.Database);
        var lockFilePath = Path.GetFullPath(GetLockFilePath(paths));
        var metadataFilePath = Path.GetFullPath(GetMetadataFilePath(paths));
        if (mode != LibraryLockMode.MigrationExclusive)
        {
            return await AcquireCoreAsync(paths, lockFilePath, metadataFilePath, mode, options, release: null, cancellationToken).ConfigureAwait(false);
        }

        // The lock file keeps other processes out, and a process shares it with itself (below). A migration is
        // exclusive inside the process too: a second start waits here, as it would for another Pearl, instead of
        // walking into a migration in progress and copying a half-built catalog.
        var gate = MigrationGate(lockFilePath);
        var wait = options.AllowWait && options.Timeout > TimeSpan.Zero ? options.Timeout : TimeSpan.Zero;
        if (!await gate.WaitAsync(wait, cancellationToken).ConfigureAwait(false))
        {
            var status = await GetStatusAsync(paths, options, cancellationToken).ConfigureAwait(false);
            throw new LibraryLockException(CreateBusyMessage(status), status);
        }

        try
        {
            return await AcquireCoreAsync(paths, lockFilePath, metadataFilePath, mode, options, () => gate.Release(), cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            gate.Release();
            throw;
        }
    }

    private async Task<LibraryLockHandle> AcquireCoreAsync(
        LibraryPaths paths,
        string lockFilePath,
        string metadataFilePath,
        LibraryLockMode mode,
        LibraryLockOptions options,
        Action? release,
        CancellationToken cancellationToken)
    {
        if (TryAcquireReentrant(lockFilePath, mode, options.Owner, release, out var reentrantHandle))
        {
            return reentrantHandle;
        }

        var started = DateTimeOffset.UtcNow;
        Exception? lastError = null;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (lastError is not null && TryAcquireReentrant(lockFilePath, mode, options.Owner, release, out reentrantHandle))
            {
                // T137: the file was taken a moment ago by another write of this same process (two writes started together):
                // it is shared, as when it was already held. Before, this write waited for the file as if another Pearl
                // had it and failed after 5 s with "Library is busy … by another Pearl Photos process".
                return reentrantHandle;
            }

            try
            {
                var stream = new FileStream(
                    lockFilePath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.WriteThrough);

                var acquiredAt = DateTimeOffset.UtcNow;
                await WriteMetadataAsync(
                        metadataFilePath,
                        new LibraryLockMetadata(
                            ProcessId: Environment.ProcessId,
                            Owner: options.Owner,
                            Mode: mode,
                            AcquiredAtUtc: acquiredAt,
                            AppVersion: GetAppVersion()),
                        cancellationToken)
                    .ConfigureAwait(false);

                RegisterProcessLock(lockFilePath, metadataFilePath, stream);
                return new LibraryLockHandle(
                    lockFilePath,
                    mode,
                    options.Owner,
                    acquiredAt,
                    () =>
                    {
                        ReleaseProcessLock(lockFilePath);
                        release?.Invoke();
                    });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lastError = ex;
                if (!options.AllowWait || options.Timeout <= TimeSpan.Zero || DateTimeOffset.UtcNow - started >= options.Timeout)
                {
                    var status = await GetStatusAsync(paths, options, cancellationToken).ConfigureAwait(false);
                    throw new LibraryLockException(
                        CreateBusyMessage(status),
                        status,
                        lastError);
                }

                await Task.Delay(TimeSpan.FromMilliseconds(150), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public async Task<bool> IsLockedAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
        => (await GetStatusAsync(paths, cancellationToken: cancellationToken).ConfigureAwait(false)).IsLocked;

    public async Task<LibraryLockStatus> GetStatusAsync(
        LibraryPaths paths,
        LibraryLockOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        options ??= LibraryLockOptions.Default(LibraryLockMode.Write);
        cancellationToken.ThrowIfCancellationRequested();

        var lockFilePath = Path.GetFullPath(GetLockFilePath(paths));
        var metadataFilePath = Path.GetFullPath(GetMetadataFilePath(paths));
        var metadata = await ReadMetadataAsync(metadataFilePath, cancellationToken).ConfigureAwait(false);
        var metadataExists = File.Exists(metadataFilePath);
        var metadataIsStale = metadata is not null
            && DateTimeOffset.UtcNow - metadata.AcquiredAtUtc > options.StaleLockThreshold;

        try
        {
            Directory.CreateDirectory(paths.Database);
            await using var stream = new FileStream(
                lockFilePath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 1,
                FileOptions.WriteThrough);

            return new LibraryLockStatus(
                LockFilePath: lockFilePath,
                MetadataFilePath: metadataFilePath,
                IsLocked: false,
                Metadata: metadata,
                MetadataExists: metadataExists,
                MetadataIsStale: metadataIsStale,
                Message: metadataExists
                    ? "No live OS lock is held. Stale lock metadata may remain from a prior process."
                    : "Library is not locked.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new LibraryLockStatus(
                LockFilePath: lockFilePath,
                MetadataFilePath: metadataFilePath,
                IsLocked: true,
                Metadata: metadata,
                MetadataExists: metadataExists,
                MetadataIsStale: metadataIsStale,
                Message: CreateLockedStatusMessage(metadata));
        }
    }

    public static string GetLockFilePath(LibraryPaths paths)
        => Path.Combine(paths.Database, LockFileName);

    public static string GetMetadataFilePath(LibraryPaths paths)
        => Path.Combine(paths.Database, MetadataFileName);

    private static async Task WriteMetadataAsync(
        string metadataFilePath,
        LibraryLockMetadata metadata,
        CancellationToken cancellationToken)
    {
        var parent = Path.GetDirectoryName(metadataFilePath);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        await File.WriteAllTextAsync(
                metadataFilePath,
                JsonSerializer.Serialize(metadata, JsonOptions) + Environment.NewLine,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<LibraryLockMetadata?> ReadMetadataAsync(
        string metadataFilePath,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(metadataFilePath))
            {
                return null;
            }

            var json = await File.ReadAllTextAsync(metadataFilePath, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<LibraryLockMetadata>(json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static string CreateBusyMessage(LibraryLockStatus status)
    {
        var owner = status.Metadata is null
            ? "unknown owner"
            : $"{status.Metadata.Owner}, acquired {status.Metadata.AcquiredAtUtc:u}";
        return $"Library is busy or being upgraded by another Pearl Photos process ({owner}). Close the other process or try again.";
    }

    private static string CreateLockedStatusMessage(LibraryLockMetadata? metadata)
        => metadata is null
            ? "Library is locked by another Pearl Photos process."
            : $"Library is locked by {metadata.Owner} since {metadata.AcquiredAtUtc:u}.";

    private static string GetAppVersion()
        => Assembly.GetEntryAssembly()?.GetName().Version?.ToString()
            ?? typeof(LibraryLockService).Assembly.GetName().Version?.ToString()
            ?? "0.1.0-dev";

    private static bool TryAcquireReentrant(
        string lockFilePath,
        LibraryLockMode mode,
        string owner,
        Action? release,
        out LibraryLockHandle handle)
    {
        lock (ProcessLockSync)
        {
            if (ProcessLocks.TryGetValue(lockFilePath, out var state))
            {
                state.ReferenceCount++;
                handle = new LibraryLockHandle(
                    lockFilePath,
                    mode,
                    owner,
                    state.AcquiredAtUtc,
                    () =>
                    {
                        ReleaseProcessLock(lockFilePath);
                        release?.Invoke();
                    });
                return true;
            }
        }

        handle = null!;
        return false;
    }

    private static SemaphoreSlim MigrationGate(string lockFilePath)
    {
        lock (ProcessLockSync)
        {
            if (!MigrationGates.TryGetValue(lockFilePath, out var gate))
            {
                gate = new SemaphoreSlim(1, 1);
                MigrationGates[lockFilePath] = gate;
            }

            return gate;
        }
    }

    private static void RegisterProcessLock(string lockFilePath, string metadataFilePath, FileStream stream)
    {
        lock (ProcessLockSync)
        {
            ProcessLocks[lockFilePath] = new ProcessLockState(stream, metadataFilePath, DateTimeOffset.UtcNow);
        }
    }

    private static void ReleaseProcessLock(string lockFilePath)
    {
        lock (ProcessLockSync)
        {
            if (!ProcessLocks.TryGetValue(lockFilePath, out var state))
            {
                return;
            }

            state.ReferenceCount--;
            if (state.ReferenceCount > 0)
            {
                return;
            }

            ProcessLocks.Remove(lockFilePath);
            state.Stream.Dispose();
            TryDelete(state.MetadataFilePath);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class ProcessLockState
    {
        public ProcessLockState(FileStream stream, string metadataFilePath, DateTimeOffset acquiredAtUtc)
        {
            Stream = stream;
            MetadataFilePath = metadataFilePath;
            AcquiredAtUtc = acquiredAtUtc;
        }

        public FileStream Stream { get; }

        public string MetadataFilePath { get; }

        public DateTimeOffset AcquiredAtUtc { get; }

        public int ReferenceCount { get; set; } = 1;
    }
}
