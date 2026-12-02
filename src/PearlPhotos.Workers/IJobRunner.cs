namespace PearlPhotos.Workers;

public interface IJobRunner
{
    Task<int> RunPendingAsync(int limit = 100, CancellationToken cancellationToken = default);
}
