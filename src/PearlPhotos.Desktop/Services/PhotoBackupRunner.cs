using System.IO;
using System.Collections.Concurrent;
using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

/// <summary>
/// Keeps the photo backups (T114) up to date while Pearl runs, in its window or in the tray; nothing starts it with
/// Windows. One loop per open library: a pass over every place that is on when the library opens, after the folder check
/// finds new or changed files, after an iPhone import, and when an unplugged place comes back; besides that a full look
/// every 30 minutes. Each pass waits while background work is paused from the tray and while the person is scrolling.
/// </summary>
public sealed class PhotoBackupRunner : IAsyncDisposable
{
    /// <summary>How often places that are not there are looked for, and the loop wakes.</summary>
    public static readonly TimeSpan LookInterval = TimeSpan.FromSeconds(30);

    /// <summary>A full pass even without news: originals changed while Pearl was not watching are caught.</summary>
    public static readonly TimeSpan FullPassInterval = TimeSpan.FromMinutes(30);

    private readonly PhotoBackupService service;
    private readonly PhotoBackupPassOptions options;
    private readonly SemaphoreSlim wake = new(0);
    private readonly CancellationTokenSource stopping = new();
    private readonly ConcurrentDictionary<string, PhotoBackupStatus> statuses = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTime> lastPass = new(StringComparer.Ordinal);
    private volatile bool dirty = true;
    private Task? loop;

    public PhotoBackupRunner(PhotoBackupService service, Func<bool> isPaused)
    {
        this.service = service;
        options = new PhotoBackupPassOptions
        {
            IsPaused = isPaused,
            WaitWhileBusy = token => InteractionGovernor.IsInteracting ? InteractionGovernor.WaitForQuietAsync(token) : Task.CompletedTask,
            Progress = new Progress(this)
        };
    }

    /// <summary>A place's state changed (on a pool thread).</summary>
    public event EventHandler<PhotoBackupStatus>? StatusChanged;

    public PhotoBackupService Service => service;

    /// <summary>The last known state of each place.</summary>
    public IReadOnlyList<PhotoBackupStatus> Statuses => statuses.Values.OrderBy(status => status.Destination.CreatedAtUtc).ToList();

    /// <summary>The last pass's work, awaited by tests.</summary>
    public Task Idle => idle.Task;

    private TaskCompletionSource idle = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Start() => loop ??= Task.Run(() => LoopAsync(stopping.Token));

    /// <summary>News for the copies (files added or changed, a place added or turned on): a pass soon.</summary>
    public void RequestPass()
    {
        dirty = true;
        wake.Release();
    }

    /// <summary>Forgets a place's state (after it was forgotten).</summary>
    public void Forget(string destinationId) => statuses.TryRemove(destinationId, out _);

    private async Task LoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var news = dirty;
                dirty = false;
                if (idle.Task.IsCompleted)
                {
                    idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }

                foreach (var destination in await service.ListDestinationsAsync(cancellationToken).ConfigureAwait(false))
                {
                    await PassIfDueAsync(destination, news, cancellationToken).ConfigureAwait(false);
                }

                idle.TrySetResult();
                await wake.WaitAsync(LookInterval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PearlLog.Warning("backup", "A backup pass stopped; it is tried again.", ex);
                idle.TrySetResult();
                try
                {
                    await Task.Delay(LookInterval, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        idle.TrySetResult();
    }

    private async Task PassIfDueAsync(PhotoBackupDestination destination, bool news, CancellationToken cancellationToken)
    {
        var pass = new PhotoBackupPass(service, options);
        var previous = statuses.TryGetValue(destination.Id, out var known) ? known : null;
        var available = Directory.Exists(destination.RootPath);
        var cameBack = available && previous?.State == PhotoBackupState.Waiting;
        var due = !lastPass.TryGetValue(destination.Id, out var last) || DateTime.UtcNow - last > FullPassInterval;
        if (!destination.IsEnabled)
        {
            Publish(await pass.LookAsync(destination, cancellationToken).ConfigureAwait(false));
            return;
        }

        if (!available)
        {
            // Not there: said once (with the files waiting), then only looked for every 30 s.
            if (previous?.State != PhotoBackupState.Waiting || news)
            {
                Publish(await pass.RunAsync(destination, cancellationToken).ConfigureAwait(false));
            }

            return;
        }

        if (news || cameBack || due || previous is null || previous.State is PhotoBackupState.Error or PhotoBackupState.LowSpace or PhotoBackupState.Copying)
        {
            if (cameBack)
            {
                PearlLog.Info("backup", $"{destination.RootPath} is back: copying what waited.");
            }

            lastPass[destination.Id] = DateTime.UtcNow;
            Publish(await pass.RunAsync(destination, cancellationToken).ConfigureAwait(false));
        }
    }

    private void Publish(PhotoBackupStatus status)
    {
        statuses[status.Destination.Id] = status;
        StatusChanged?.Invoke(this, status);
    }

    public async ValueTask DisposeAsync()
    {
        stopping.Cancel();
        wake.Release();
        if (loop is { } running)
        {
            try
            {
                await running.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
            {
                // A copy in the middle of a file leaves only its temporary file: cleaned by the next pass.
            }
        }

        stopping.Dispose();
    }

    /// <summary>Progress straight to the statuses (no synchronization context: the loop runs on the pool).</summary>
    private sealed class Progress(PhotoBackupRunner runner) : IProgress<PhotoBackupStatus>
    {
        public void Report(PhotoBackupStatus value) => runner.Publish(value);
    }
}
