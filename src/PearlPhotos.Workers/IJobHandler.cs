using PearlPhotos.Core;

namespace PearlPhotos.Workers;

public interface IJobHandler
{
    string JobType { get; }

    Task HandleAsync(Job job, CancellationToken cancellationToken = default);
}
