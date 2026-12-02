using System.IO;
using PearlPhotos.Core;
using PearlPhotos.Import;

namespace PearlPhotos.Desktop;

public sealed record LibraryFolderMonitorOptions
{
    /// <summary>Quiet time after the last file event before a folder is reconciled.</summary>
    public TimeSpan Debounce { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>A steady stream of events (a large copy) is still reconciled at least this often.</summary>
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Full pass over every folder, catching anything the watcher missed.</summary>
    public TimeSpan PeriodicReconcile { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>How often an unavailable folder (unplugged drive, offline share) is checked again.</summary>
    public TimeSpan AvailabilityPoll { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// True while the periodic pass should wait (T94: a folder is being added, or its photos still wait for their
    /// details): a walk of every folder would take the disk from that work. Checked again every minute.
    /// </summary>
    public Func<bool>? PostponePeriodic { get; init; }
}

/// <summary>
/// Keeps indexed-in-place library folders in sync with the disk: a FileSystemWatcher per folder with
/// debounced, folder-scoped reconciliation, a full reconciliation at startup and periodically, and polling of
/// folders that are unavailable. All work runs on a background task; files are only read.
/// </summary>
public sealed class LibraryFolderMonitor : IAsyncDisposable
{
    private readonly LibraryPaths paths;
    private readonly DesktopLibraryCoordinator coordinator;
    private readonly LibraryFolderMonitorOptions options;
    private readonly object gate = new();
    private readonly Dictionary<string, WatchedFolder> folders = new(StringComparer.Ordinal);

    /// <summary>Folders being added (by root): watched, but not in <see cref="folders"/> until their first walk ends.</summary>
    private readonly Dictionary<string, WatchedFolder> watchedBeforeAdding = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim wake = new(0);
    private readonly CancellationTokenSource shutdown = new();
    private readonly string libraryRoot;
    private Task? loop;
    private DateTime nextPeriodicUtc;
    private DateTime nextAvailabilityPollUtc;

    public LibraryFolderMonitor(LibraryPaths paths, DesktopLibraryCoordinator coordinator, LibraryFolderMonitorOptions? options = null)
    {
        this.paths = paths ?? throw new ArgumentNullException(nameof(paths));
        this.coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        this.options = options ?? new LibraryFolderMonitorOptions();
        libraryRoot = Path.GetFullPath(paths.Root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
    }

    /// <summary>Raised on a background thread after a reconciliation pass.</summary>
    public event EventHandler<LibraryRootReconcileResult>? Reconciled;

    /// <summary>Raised on a background thread while a folder is being scanned.</summary>
    public event EventHandler<LibraryRootReconcileProgress>? Progress;

    /// <summary>Raised on a background thread when a pass could not run (for example the library lock was busy).</summary>
    public event EventHandler<Exception>? ReconcileFailed;

    public bool IsReconciling { get; private set; }

    /// <summary>Starts watching all active library folders and queues the startup reconciliation.</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await RefreshFoldersAsync(reconcileAll: true, cancellationToken).ConfigureAwait(false);
        nextPeriodicUtc = DateTime.UtcNow + options.PeriodicReconcile;
        nextAvailabilityPollUtc = DateTime.UtcNow + options.AvailabilityPoll;
        loop ??= Task.Run(() => RunAsync(shutdown.Token));
    }

    /// <summary>Re-reads the folder list after folders were added or removed.</summary>
    /// <param name="justReconciledFolderId">
    /// A folder that was just added and walked whole (T94): it is watched from now on but not walked a second time.
    /// </param>
    public async Task RefreshFoldersAsync(bool reconcileAll = false, CancellationToken cancellationToken = default, string? justReconciledFolderId = null)
    {
        var active = (await coordinator.GetLibraryFoldersAsync(paths, includeInactive: false, cancellationToken).ConfigureAwait(false))
            .Where(folder => folder.Kind != LibraryFolderKind.InternalOriginals)
            .ToList();
        lock (gate)
        {
            foreach (var removed in folders.Keys.Except(active.Select(folder => folder.Id)).ToList())
            {
                folders[removed].Dispose();
                folders.Remove(removed);
            }

            foreach (var folder in active)
            {
                if (!folders.TryGetValue(folder.Id, out var watched))
                {
                    var root = AssetOriginalPathResolver.ResolveStorageRoot(paths, folder.RootPath);
                    // A folder watched since before its first walk (T97) keeps what changed during the walk.
                    if (watchedBeforeAdding.Remove(RootKey(root), out var early))
                    {
                        watched = early;
                        watched.FolderId = folder.Id;
                    }
                    else
                    {
                        watched = new WatchedFolder(folder.Id, root);
                    }

                    folders[folder.Id] = watched;
                    // Without a watcher (the folder is unreachable) the full pass stays, to report it unavailable.
                    var attached = watched.Watcher is not null || TryAttachWatcher(watched);
                    watched.FullPending |= !attached || !string.Equals(folder.Id, justReconciledFolderId, StringComparison.Ordinal);
                }
                else if (reconcileAll)
                {
                    watched.FullPending = true;
                }
            }
        }

        wake.Release();
    }

    /// <summary>
    /// Starts watching a folder before it is added and walked for the first time (T97). Files copied into it during
    /// the walk would otherwise wait for the periodic pass, which waits for the photo details. What changes is kept,
    /// not acted on, until <see cref="RefreshFoldersAsync"/> takes the folder over after the walk; then the changed
    /// subfolders are checked right away. Disposing the result stops the watch if the folder was never taken over.
    /// </summary>
    public IDisposable WatchBeforeAdding(string folderPath)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderPath));
        var key = RootKey(root);
        lock (gate)
        {
            if (!watchedBeforeAdding.TryGetValue(key, out var early))
            {
                early = new WatchedFolder(folderId: string.Empty, root);
                TryAttachWatcher(early);
                watchedBeforeAdding[key] = early;
            }

            return new EarlyWatch(this, key, early);
        }
    }

    private void StopWatchBeforeAdding(string key, WatchedFolder early)
    {
        lock (gate)
        {
            if (watchedBeforeAdding.TryGetValue(key, out var current) && ReferenceEquals(current, early))
            {
                watchedBeforeAdding.Remove(key);
                early.Dispose();
            }
        }
    }

    private static string RootKey(string root) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).ToUpperInvariant();

    /// <summary>Queues a full reconciliation of one folder, or of all folders when <paramref name="folderId"/> is null.</summary>
    public void RequestReconcile(string? folderId = null)
    {
        lock (gate)
        {
            foreach (var folder in folders.Values.Where(folder => folderId is null || folder.FolderId == folderId))
            {
                folder.FullPending = true;
            }
        }

        wake.Release();
    }

    public async ValueTask DisposeAsync()
    {
        shutdown.Cancel();
        wake.Release();
        if (loop is not null)
        {
            try
            {
                await loop.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
            {
            }
        }

        lock (gate)
        {
            foreach (var folder in folders.Values.Concat(watchedBeforeAdding.Values))
            {
                folder.Dispose();
            }

            folders.Clear();
            watchedBeforeAdding.Clear();
        }

        shutdown.Dispose();
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await wake.WaitAsync(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            var now = DateTime.UtcNow;
            List<(WatchedFolder Folder, IReadOnlyCollection<string>? Scopes)> due;
            lock (gate)
            {
                if (now >= nextPeriodicUtc && options.PostponePeriodic?.Invoke() == true)
                {
                    nextPeriodicUtc = now + TimeSpan.FromTicks(Math.Min(TimeSpan.FromMinutes(1).Ticks, options.PeriodicReconcile.Ticks));
                }
                else if (now >= nextPeriodicUtc)
                {
                    nextPeriodicUtc = now + options.PeriodicReconcile;
                    foreach (var folder in folders.Values)
                    {
                        folder.FullPending = true;
                    }
                }

                if (now >= nextAvailabilityPollUtc)
                {
                    nextAvailabilityPollUtc = now + options.AvailabilityPoll;
                    foreach (var folder in folders.Values.Where(folder => folder.Watcher is null))
                    {
                        if (TryAttachWatcher(folder))
                        {
                            // The folder is back (drive plugged in, share online): catch up with everything.
                            folder.FullPending = true;
                        }
                    }
                }

                due = [];
                foreach (var folder in folders.Values)
                {
                    if (folder.FullPending)
                    {
                        due.Add((folder, null));
                        folder.FullPending = false;
                        folder.PendingScopes.Clear();
                        folder.FirstEventUtc = null;
                    }
                    else if (folder.PendingScopes.Count > 0
                        && (now - folder.LastEventUtc >= options.Debounce || now - folder.FirstEventUtc >= options.MaxDelay))
                    {
                        due.Add((folder, folder.PendingScopes.ToList()));
                        folder.PendingScopes.Clear();
                        folder.FirstEventUtc = null;
                    }
                }
            }

            foreach (var (folder, scopes) in due)
            {
                // A folder check waits for scrolling to pause (at most a few seconds): delayed, never skipped.
                try
                {
                    await InteractionGovernor.WaitForQuietAsync(cancellationToken, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                await ReconcileAsync(folder, scopes, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task ReconcileAsync(WatchedFolder folder, IReadOnlyCollection<string>? scopes, CancellationToken cancellationToken)
    {
        IsReconciling = true;
        try
        {
            var progress = new Progress<LibraryRootReconcileProgress>(value => Progress?.Invoke(this, value));
            var result = await coordinator.ReconcileLibraryFolderAsync(paths, folder.FolderId, scopes, progress, cancellationToken).ConfigureAwait(false);
            if (!result.IsAvailable)
            {
                lock (gate)
                {
                    // Watch again once the folder is reachable; the records are kept meanwhile.
                    folder.DetachWatcher();
                }
            }

            Reconciled?.Invoke(this, result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("removed from the catalog", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains("was not found", StringComparison.OrdinalIgnoreCase))
        {
            // Folder was removed while a pass was queued.
        }
        catch (Exception ex)
        {
            // Busy lock, I/O hiccup: keep the work queued and try again on the next tick.
            lock (gate)
            {
                if (scopes is null)
                {
                    folder.FullPending = true;
                }
                else
                {
                    foreach (var scope in scopes)
                    {
                        folder.PendingScopes.Add(scope);
                    }

                    folder.LastEventUtc = DateTime.UtcNow;
                    folder.FirstEventUtc ??= DateTime.UtcNow;
                }
            }

            ReconcileFailed?.Invoke(this, ex);
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
        finally
        {
            IsReconciling = false;
        }
    }

    private bool TryAttachWatcher(WatchedFolder folder)
    {
        if (folder.Watcher is not null || !Directory.Exists(folder.Root))
        {
            return false;
        }

        try
        {
            var watcher = new FileSystemWatcher(folder.Root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 64 * 1024
            };
            watcher.Created += (_, args) => OnFileEvent(folder, args.FullPath);
            watcher.Changed += (_, args) => OnFileEvent(folder, args.FullPath);
            watcher.Deleted += (_, args) => OnFileEvent(folder, args.FullPath);
            watcher.Renamed += (_, args) =>
            {
                OnFileEvent(folder, args.OldFullPath);
                OnFileEvent(folder, args.FullPath);
            };
            watcher.Error += (_, _) =>
            {
                // Buffer overflow or the folder went away: fall back to a full pass.
                lock (gate)
                {
                    folder.FullPending = true;
                }

                wake.Release();
            };
            watcher.EnableRaisingEvents = true;
            folder.Watcher = watcher;
            return true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private void OnFileEvent(WatchedFolder folder, string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || fullPath.StartsWith(libraryRoot, StringComparison.OrdinalIgnoreCase))
        {
            // Pearl's own writes (cache, database) when the library lives inside a watched folder.
            return;
        }

        var directory = Path.GetDirectoryName(fullPath) ?? folder.Root;
        var relative = Path.GetRelativePath(folder.Root, directory);
        lock (gate)
        {
            if (relative == "." || relative.StartsWith("..", StringComparison.Ordinal))
            {
                folder.FullPending = true;
            }
            else
            {
                folder.PendingScopes.Add(relative.Replace('\\', '/'));
            }

            folder.LastEventUtc = DateTime.UtcNow;
            folder.FirstEventUtc ??= DateTime.UtcNow;
        }
    }

    private sealed class WatchedFolder : IDisposable
    {
        public WatchedFolder(string folderId, string root)
        {
            FolderId = folderId;
            Root = root;
        }

        public string FolderId { get; set; }

        public string Root { get; }

        public FileSystemWatcher? Watcher { get; set; }

        public bool FullPending { get; set; }

        public HashSet<string> PendingScopes { get; } = new(StringComparer.OrdinalIgnoreCase);

        public DateTime LastEventUtc { get; set; }

        public DateTime? FirstEventUtc { get; set; }

        public void DetachWatcher()
        {
            Watcher?.Dispose();
            Watcher = null;
        }

        public void Dispose() => DetachWatcher();
    }

    private sealed class EarlyWatch(LibraryFolderMonitor monitor, string key, WatchedFolder early) : IDisposable
    {
        public void Dispose() => monitor.StopWatchBeforeAdding(key, early);
    }
}
