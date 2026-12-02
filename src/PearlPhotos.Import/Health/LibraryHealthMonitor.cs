using System.Text.Json;
using System.Text.Json.Serialization;
using PearlPhotos.Core;
using PearlPhotos.Diagnostics;
using PearlPhotos.Storage;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Import;

public sealed record LibraryHealthMonitorOptions
{
    /// <summary>Runs one check. Default: <see cref="LibraryHealthReportService.RunAsync"/>.</summary>
    public Func<LibraryHealthOptions, CancellationToken, Task<LibraryHealthReport>>? RunCheck { get; init; }

    /// <summary>Wraps the catalog write that stores the result. Default: the library write lock (waits up to 5 s).</summary>
    public Func<Func<Task>, CancellationToken, Task>? WriteGate { get; init; }

    /// <summary>Reads the background work of right now. Default: <see cref="CatalogHealthQueries.CountBackgroundWorkAsync"/>.</summary>
    public Func<CancellationToken, Task<BackgroundWorkCounts>>? ReadBackground { get; init; }

    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>A check runs on its own thread below normal priority, so it never competes with the grid.</summary>
    public bool LowPriority { get; init; } = true;

    /// <summary>A result older than this is out of date: <see cref="LibraryHealthMonitor.CheckIfDueAsync"/> runs a new quick check.</summary>
    public TimeSpan FreshFor { get; init; } = LibraryHealthMonitor.DefaultFreshFor;
}

/// <summary>
/// The single place Library Health runs from, for one open library: at most one check at a time, the result kept in
/// the catalog (<see cref="LibraryHealthCheckStore"/>) and published as a <see cref="LibraryHealthSnapshot"/> through
/// <see cref="Changed"/>. It only checks: it never repairs anything by itself. "Fix safe issues" is a separate,
/// confirmed step (<see cref="SafeRepairService"/>) that uses <see cref="LibraryHealthSnapshot.SafeFixes"/>.
/// </summary>
public sealed class LibraryHealthMonitor : IAsyncDisposable
{
    public static readonly TimeSpan DefaultFreshFor = TimeSpan.FromHours(24);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private volatile bool automaticBackupsOn;
    private readonly LibraryPaths paths;
    private readonly LibraryHealthMonitorOptions options;
    private readonly Func<LibraryHealthOptions, CancellationToken, Task<LibraryHealthReport>> runCheck;
    private readonly Func<Func<Task>, CancellationToken, Task> writeGate;
    private readonly Func<CancellationToken, Task<BackgroundWorkCounts>> readBackground;
    private readonly CancellationTokenSource lifetime = new();
    private readonly object gate = new();
    private Task<LibraryHealthReport?>? running;
    private HealthCheckDepth runningDepth;
    private LibraryHealthReport? lastReport;
    private DateTimeOffset? automaticBackupFailedAt;
    private BackgroundWorkCounts background = BackgroundWorkCounts.None;
    private string? lastError;
    private bool checking;
    private bool disposed;
    private int checksStarted;
    private LibraryHealthSnapshot current = LibraryHealthSnapshot.NotChecked;

    public LibraryHealthMonitor(LibraryPaths paths, LibraryHealthMonitorOptions? options = null)
    {
        this.paths = paths ?? throw new ArgumentNullException(nameof(paths));
        this.options = options ?? new LibraryHealthMonitorOptions();
        runCheck = this.options.RunCheck ?? ((checkOptions, token) => new LibraryHealthReportService().RunAsync(paths, checkOptions, cancellationToken: token));
        writeGate = this.options.WriteGate ?? DefaultWriteGate;
        readBackground = this.options.ReadBackground ?? (token => new CatalogHealthQueries(paths).CountBackgroundWorkAsync(token));
    }

    /// <summary>Raised (on a worker thread) with every new snapshot: a check starts or ends, background work moves.</summary>
    public event EventHandler<LibraryHealthSnapshot>? Changed;

    public LibraryHealthSnapshot Current
    {
        get
        {
            lock (gate)
            {
                return current;
            }
        }
    }

    /// <summary>How many checks this monitor started (for tests and the benchmark).</summary>
    public int ChecksStarted => Volatile.Read(ref checksStarted);

    /// <summary>
    /// True when there is no result yet, the latest one is older than <see cref="LibraryHealthMonitorOptions.FreshFor"/>,
    /// or an automatic backup failed after it (the person would otherwise not hear of it for up to a day).
    /// </summary>
    public bool IsDue
    {
        get
        {
            lock (gate)
            {
                return lastReport is null
                       || options.Clock.GetUtcNow() - lastReport.CheckedAtUtc > options.FreshFor
                       || automaticBackupFailedAt > lastReport.CheckedAtUtc;
            }
        }
    }

    /// <summary>Reads the stored result and the background work, so the status is right before any check runs.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        LibraryHealthReport? stored = null;
        try
        {
            if (await new LibraryHealthCheckStore(paths).GetLatestAsync(linked.Token).ConfigureAwait(false) is { } row)
            {
                stored = JsonSerializer.Deserialize<LibraryHealthReport>(row.ReportJson, JsonOptions);
            }
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or Microsoft.Data.Sqlite.SqliteException or IOException)
        {
            // An unreadable stored result is the same as none: the next check replaces it.
        }

        DateTimeOffset? failedBackupAt = null;
        try
        {
            failedBackupAt = (await new CatalogHealthQueries(paths).GetLatestEventAsync(DiagnosticEventCodes.CatalogAutomaticBackupFailed, linked.Token).ConfigureAwait(false))?.At;
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException)
        {
            // Unreadable now: the daily check still reports it.
        }

        var counts = await TryReadBackgroundAsync(linked.Token).ConfigureAwait(false);
        lock (gate)
        {
            if (lastReport is null || (stored is not null && stored.CheckedAtUtc > lastReport.CheckedAtUtc))
            {
                lastReport = stored;
            }

            automaticBackupFailedAt = failedBackupAt;
            background = counts ?? background;
        }

        Publish();
    }

    /// <summary>Runs a quick check when it is due (no result yet, or older than a day). Returns true when a check ran.</summary>
    public async Task<bool> CheckIfDueAsync(CancellationToken cancellationToken = default)
    {
        if (!IsDue)
        {
            return false;
        }

        await CheckAsync(HealthCheckDepth.Quick, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Runs a check. A request while one runs joins it (a deep check also answers a quick request); a deep request
    /// during a quick check waits for it and runs next. So there is never more than one check at a time. Returns null
    /// when the check could not finish (<see cref="LibraryHealthSnapshot.LastError"/> says why) or was stopped.
    /// <paramref name="cancellationToken"/> only stops this caller's wait; disposing the monitor stops the check.
    /// </summary>
    public Task<LibraryHealthReport?> CheckAsync(HealthCheckDepth depth, CancellationToken cancellationToken = default)
    {
        Task<LibraryHealthReport?> task;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var previous = running;
            if (previous is { IsCompleted: false } && (runningDepth == depth || runningDepth == HealthCheckDepth.Deep))
            {
                task = previous;
            }
            else
            {
                task = RunAsync(depth, previous);
                running = task;
                runningDepth = depth;
            }
        }

        return task.WaitAsync(cancellationToken);
    }

    /// <summary>Reads the background counts again and publishes them (after thumbnails or photo details moved).</summary>
    public async Task RefreshBackgroundAsync(CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        if (await TryReadBackgroundAsync(linked.Token).ConfigureAwait(false) is { } counts)
        {
            lock (gate)
            {
                if (counts == background)
                {
                    // Nothing moved: no new snapshot, so nothing on the UI thread either.
                    return;
                }

                background = counts;
            }

            Publish();
        }
    }

    /// <summary>
    /// A catalog backup was just made (Back up now): the Catalog backups row says so at once, without a new check (T56).
    /// What the backup settles (none yet, an old one, one that could not be verified, a failed automatic one) goes; the
    /// unfinished backup files it does not touch stay until the next check.
    /// </summary>
    public void NoteCatalogBackup(DateTimeOffset createdAtUtc, int backupCount)
    {
        lock (gate)
        {
            if (lastReport?.Category(LibraryHealthReportService.BackupsKey) is not { } backups)
            {
                return;
            }

            var counts = backups.Counts
                .Where(entry => entry.Key is not (HealthFacts.Stale or HealthFacts.Invalid or HealthFacts.AutomaticFailed or HealthFacts.Automatic))
                .ToDictionary(entry => entry.Key, entry => entry.Value);
            counts[HealthFacts.Total] = Math.Max(1, backupCount);
            var temps = backups.Count(HealthFacts.TemporaryFiles);
            var updated = backups with
            {
                Status = temps > 0 ? HealthStatus.Repairable : HealthStatus.Healthy,
                IssueCount = temps,
                Counts = counts,
                LatestAtUtc = createdAtUtc
            };
            lastReport = lastReport with
            {
                Categories = lastReport.Categories.Select(category => category.Key == updated.Key ? updated : category).ToList()
            };
        }

        Publish();
    }

    public async ValueTask DisposeAsync()
    {
        Task? pending;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            pending = running;
        }

        lifetime.Cancel();
        if (pending is not null)
        {
            try
            {
                await pending.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Stopped with the library: nothing to report.
            }
        }

        lifetime.Dispose();
    }

    /// <summary>The stored form of a report (JSON in <c>health_checks.report_json</c>).</summary>
    public static string Serialize(LibraryHealthReport report) => JsonSerializer.Serialize(report, JsonOptions);

    public static LibraryHealthReport? Deserialize(string json) => JsonSerializer.Deserialize<LibraryHealthReport>(json, JsonOptions);

    private async Task<LibraryHealthReport?> RunAsync(HealthCheckDepth depth, Task? previous)
    {
        if (previous is not null)
        {
            try
            {
                await previous.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Its outcome was reported to its own callers.
            }
        }

        var token = lifetime.Token;
        if (token.IsCancellationRequested)
        {
            return null;
        }

        Interlocked.Increment(ref checksStarted);
        lock (gate)
        {
            checking = true;
        }

        Publish();
        var checkOptions = depth == HealthCheckDepth.Deep ? LibraryHealthOptions.Deep : LibraryHealthOptions.Quick;
        try
        {
            var report = options.LowPriority
                ? await RunBelowNormalPriority(() => runCheck(checkOptions, token)).ConfigureAwait(false)
                : await runCheck(checkOptions, token).ConfigureAwait(false);
            lock (gate)
            {
                lastReport = report;
                lastError = null;
            }

            await SaveAsync(report, token).ConfigureAwait(false);
            if (await TryReadBackgroundAsync(token).ConfigureAwait(false) is { } counts)
            {
                lock (gate)
                {
                    background = counts;
                }
            }

            return report;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            lock (gate)
            {
                lastError = PearlText.Format(Strings.Health_CheckCouldNotFinish, ex.Message);
            }

            await WriteDiagnosticAsync(DiagnosticSeverity.Error, DiagnosticEventCodes.LibraryHealthCheckFailed, $"Library health check ({depth}) failed: {ex.Message}").ConfigureAwait(false);
            return null;
        }
        finally
        {
            lock (gate)
            {
                checking = false;
            }

            Publish();
        }
    }

    private async Task SaveAsync(LibraryHealthReport report, CancellationToken cancellationToken)
    {
        var snapshot = LibraryHealthStatusBuilder.Build(report, isChecking: false, BackgroundWorkCounts.None, report.CheckedAtUtc, automaticBackupsOn: automaticBackupsOn);
        if (report.Category(LibraryHealthReportService.DatabaseKey)?.Status == HealthStatus.Blocked)
        {
            // Nothing is written into a catalog that cannot be used safely; the result is shown, not stored.
            return;
        }

        try
        {
            await writeGate(
                    () => new LibraryHealthCheckStore(paths).SaveAsync(
                        new StoredHealthCheck(report.Depth.ToString(), report.CheckedAtUtc, snapshot.State.ToString(), (long)report.Elapsed.TotalMilliseconds, Serialize(report)),
                        cancellationToken),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The library is busy (another write holds the lock) or read-only: the result is still shown, and the
            // next check stores its own.
            await WriteDiagnosticAsync(DiagnosticSeverity.Warning, DiagnosticEventCodes.LibraryHealthCheckCompleted, $"Library health result was not saved: {ex.Message}").ConfigureAwait(false);
            return;
        }

        await WriteDiagnosticAsync(
                DiagnosticSeverity.Info,
                DiagnosticEventCodes.LibraryHealthCheckCompleted,
                $"Library health check ({report.Depth}) finished in {report.Elapsed.TotalMilliseconds:0} ms: {snapshot.State}.")
            .ConfigureAwait(false);
    }

    private async Task<BackgroundWorkCounts?> TryReadBackgroundAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await readBackground(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>The Settings choice: with automatic backups on, Pearl makes the first backup by itself (the status says so at once).</summary>
    public void SetAutomaticBackups(bool on)
    {
        automaticBackupsOn = on;
        Publish();
    }

    private void Publish()
    {
        LibraryHealthSnapshot snapshot;
        lock (gate)
        {
            snapshot = LibraryHealthStatusBuilder.Build(lastReport, checking, background, options.Clock.GetUtcNow(), lastError, automaticBackupsOn: automaticBackupsOn);
            current = snapshot;
        }

        Changed?.Invoke(this, snapshot);
    }

    private async Task WriteDiagnosticAsync(DiagnosticSeverity severity, string code, string message)
    {
        if (!File.Exists(paths.DatabaseFile))
        {
            return;
        }

        try
        {
            var writer = new DiagnosticEventWriter(new DiagnosticEventRepository(paths).AddAsync);
            var task = severity switch
            {
                DiagnosticSeverity.Error => writer.ErrorAsync(DiagnosticModules.Library, code, message),
                DiagnosticSeverity.Warning => writer.WarningAsync(DiagnosticModules.Library, code, message),
                _ => writer.InfoAsync(DiagnosticModules.Library, code, message)
            };
            await task.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Diagnostics never stop the check.
        }
    }

    private async Task DefaultWriteGate(Func<Task> write, CancellationToken cancellationToken)
    {
        await using var handle = await new LibraryLockService()
            .AcquireAsync(
                paths,
                LibraryLockMode.Write,
                LibraryLockOptions.Default(LibraryLockMode.Write) with { Owner = "Library health result", Timeout = TimeSpan.FromSeconds(5), AllowWait = true },
                cancellationToken)
            .ConfigureAwait(false);
        await write().ConfigureAwait(false);
    }

    /// <summary>
    /// Runs the check on its own background thread below normal priority. The check's work is synchronous SQLite and
    /// file reads, so it stays on that thread instead of taking thread-pool threads the grid's thumbnails use.
    /// </summary>
    private static Task<T> RunBelowNormalPriority<T>(Func<Task<T>> work)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                completion.SetResult(work().GetAwaiter().GetResult());
            }
            catch (OperationCanceledException ex)
            {
                completion.SetCanceled(ex.CancellationToken);
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "Pearl library health check"
        };
        thread.Start();
        return completion.Task;
    }
}
