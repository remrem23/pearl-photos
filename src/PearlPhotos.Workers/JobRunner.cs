using PearlPhotos.Core;
using PearlPhotos.Diagnostics;
using PearlPhotos.Storage;

namespace PearlPhotos.Workers;

public sealed class JobRunner : IJobRunner
{
    private const int MaxAttempts = 3;

    private readonly IJobRepository repository;
    private readonly Dictionary<string, IJobHandler> handlers;
    private readonly bool skipUnhandledJobs;
    private readonly IDiagnosticEventWriter diagnosticWriter;

    public JobRunner(
        LibraryPaths paths,
        IEnumerable<IJobHandler> handlers,
        IJobRepository? repository = null,
        bool skipUnhandledJobs = false)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(handlers);
        this.repository = repository ?? new JobRepository(paths);
        this.handlers = handlers.ToDictionary(handler => handler.JobType, StringComparer.Ordinal);
        this.skipUnhandledJobs = skipUnhandledJobs;
        diagnosticWriter = new DiagnosticEventWriter(new DiagnosticEventRepository(paths).AddAsync);
    }

    public async Task<int> RunPendingAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        var jobs = skipUnhandledJobs
            ? await repository.ListPendingByTypesAsync(handlers.Keys.ToArray(), limit, cancellationToken).ConfigureAwait(false)
            : await repository.ListPendingAsync(limit, cancellationToken).ConfigureAwait(false);
        var processed = 0;

        foreach (var job in jobs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (skipUnhandledJobs && !handlers.ContainsKey(job.JobType))
            {
                continue;
            }

            processed++;
            await RunJobAsync(job, cancellationToken).ConfigureAwait(false);
        }

        return processed;
    }

    private async Task RunJobAsync(Job job, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var running = job with
        {
            Status = JobStatus.Running,
            UpdatedAtUtc = now
        };
        await repository.UpdateAsync(running, cancellationToken).ConfigureAwait(false);

        if (!handlers.TryGetValue(job.JobType, out var handler))
        {
            var failed = running with
            {
                Status = JobStatus.Failed,
                AttemptCount = running.AttemptCount + 1,
                LastError = $"No job handler registered for job type '{job.JobType}'.",
                UpdatedAtUtc = DateTimeOffset.UtcNow
            };
            await repository.UpdateAsync(failed, cancellationToken).ConfigureAwait(false);
            await diagnosticWriter.ErrorAsync(
                DiagnosticModules.Jobs,
                DiagnosticEventCodes.JobNoHandler,
                failed.LastError,
                operationId: failed.Id,
                assetId: failed.AssetId,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return;
        }

        try
        {
            await handler.HandleAsync(running, cancellationToken).ConfigureAwait(false);
            await repository.UpdateAsync(running with
            {
                Status = JobStatus.Completed,
                LastError = null,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            }, cancellationToken).ConfigureAwait(false);
            await diagnosticWriter.InfoAsync(
                DiagnosticModules.Jobs,
                DiagnosticEventCodes.JobCompleted,
                $"Job completed: {job.JobType}.",
                operationId: job.Id,
                assetId: job.AssetId,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stopped mid-job (shutdown, library closed): hand the job back instead of leaving it Running forever.
            await repository.UpdateAsync(running with
            {
                Status = JobStatus.Pending,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            }, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        catch (PermanentJobException ex)
        {
            await MarkPermanentFailedAsync(running, ex.Message, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await MarkFailedAsync(running, ex.Message, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task MarkPermanentFailedAsync(Job runningJob, string error, CancellationToken cancellationToken)
    {
        var failed = runningJob with
        {
            Status = JobStatus.Failed,
            AttemptCount = runningJob.AttemptCount + 1,
            LastError = $"Permanent failure: {error}",
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
        await repository.UpdateAsync(failed, cancellationToken).ConfigureAwait(false);
        await diagnosticWriter.ErrorAsync(
            DiagnosticModules.Jobs,
            DiagnosticEventCodes.JobFailed,
            $"Job failed permanently: {runningJob.JobType}. {error}",
            operationId: runningJob.Id,
            assetId: runningJob.AssetId,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private async Task MarkFailedAsync(Job runningJob, string error, CancellationToken cancellationToken)
    {
        var attempts = runningJob.AttemptCount + 1;
        var status = attempts < MaxAttempts ? JobStatus.Retrying : JobStatus.Failed;
        var failed = runningJob with
        {
            Status = status,
            AttemptCount = attempts,
            LastError = error,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
        await repository.UpdateAsync(failed, cancellationToken).ConfigureAwait(false);
        await diagnosticWriter.WriteAsync(
            new DiagnosticEvent(
                Id: AssetId.New().Value,
                Severity: status == JobStatus.Retrying ? DiagnosticSeverity.Warning : DiagnosticSeverity.Error,
                Module: DiagnosticModules.Jobs,
                EventCode: status == JobStatus.Retrying ? DiagnosticEventCodes.JobRetrying : DiagnosticEventCodes.JobFailed,
                Message: status == JobStatus.Retrying
                    ? $"Job will retry: {runningJob.JobType}. {error}"
                    : $"Job failed: {runningJob.JobType}. {error}",
                CreatedAtUtc: DateTimeOffset.UtcNow,
                OperationId: runningJob.Id,
                AssetId: runningJob.AssetId),
            cancellationToken).ConfigureAwait(false);
    }
}
