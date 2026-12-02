namespace PearlPhotos.Workers;

/// <summary>
/// Minimal worker boundary for future durable background job execution.
/// </summary>
public interface IBackgroundJobRunner
{
    ValueTask RunOnceAsync(CancellationToken cancellationToken = default);
}
