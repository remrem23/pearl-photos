using PearlPhotos.Core;
using PearlPhotos.Diagnostics;
using PearlPhotos.Storage;

namespace PearlPhotos.Workers;

public sealed class JobQueue : IJobQueue
{
    private readonly IJobRepository repository;
    private readonly IDiagnosticEventWriter diagnosticWriter;

    public JobQueue(LibraryPaths paths, IJobRepository? repository = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        this.repository = repository ?? new JobRepository(paths);
        diagnosticWriter = new DiagnosticEventWriter(new DiagnosticEventRepository(paths).AddAsync);
    }

    public async Task EnqueueAsync(Job job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (string.IsNullOrWhiteSpace(job.JobType))
        {
            throw new ArgumentException("Job type cannot be empty.", nameof(job));
        }

        if (!JobTypes.IsKnown(job.JobType))
        {
            throw new ArgumentException($"Unsupported job type: {job.JobType}", nameof(job));
        }

        var now = DateTimeOffset.UtcNow;
        var createdAt = job.CreatedAtUtc == default ? now : job.CreatedAtUtc;
        var updatedAt = job.UpdatedAtUtc == default ? createdAt : job.UpdatedAtUtc;
        var normalized = job with
        {
            Id = string.IsNullOrWhiteSpace(job.Id) ? AssetId.New().Value : job.Id,
            Status = JobStatus.Pending,
            CreatedAtUtc = createdAt,
            UpdatedAtUtc = updatedAt
        };

        await repository.AddAsync(normalized, cancellationToken).ConfigureAwait(false);
        await diagnosticWriter.InfoAsync(
            DiagnosticModules.Jobs,
            DiagnosticEventCodes.JobQueued,
            $"Job queued: {normalized.JobType}.",
            operationId: normalized.Id,
            assetId: normalized.AssetId,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<Job>> GetPendingAsync(int limit = 100, CancellationToken cancellationToken = default)
        => repository.ListPendingAsync(limit, cancellationToken);
}
