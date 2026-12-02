using PearlPhotos.Core;

namespace PearlPhotos.Workers;

public interface IJobQueue
{
    Task EnqueueAsync(Job job, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Job>> GetPendingAsync(int limit = 100, CancellationToken cancellationToken = default);
}
