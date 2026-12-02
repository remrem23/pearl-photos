using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface IJobRepository
{
    Task AddAsync(Job job, CancellationToken cancellationToken = default);

    Task<Job?> GetByIdAsync(string id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Job>> ListByAssetIdAsync(string assetId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Job>> ListPendingAsync(int limit = 100, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Job>> ListPendingByTypesAsync(
        IReadOnlyCollection<string> jobTypes,
        int limit = 100,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Job>> ListRecentAsync(int limit = 100, CancellationToken cancellationToken = default);

    Task UpdateAsync(Job job, CancellationToken cancellationToken = default);

    Task<int> CountByStatusAsync(JobStatus status, CancellationToken cancellationToken = default);

    Task<int> RetryFailedAsync(int limit = 100, CancellationToken cancellationToken = default);
}
