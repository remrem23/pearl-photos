using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Workers;

public sealed record ThumbnailDrainResult(int Requested, long Generated, long CacheHits, long Unsupported, long Failed, long RetryLater);

/// <summary>
/// Makes the pending thumbnails of a library with the same <see cref="ThumbnailService"/> the desktop uses, for
/// callers without a grid (CLI job runs, tests). There is no other thumbnail path: thumbnails are never jobs.
/// Each asset is attempted at most once per drain, so transient failures cannot loop.
/// </summary>
public static class ThumbnailDrain
{
    public static async Task<ThumbnailDrainResult> RunAsync(
        LibraryPaths paths,
        int limit = int.MaxValue,
        bool includeMedium = true,
        ThumbnailServiceOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var store = new ThumbnailStateStore(paths);
        var startedAt = DateTimeOffset.UtcNow;
        await using var service = new ThumbnailService(paths, options: (options ?? new ThumbnailServiceOptions()) with { EnableBacklog = false });
        await service.StartAsync(cancellationToken).ConfigureAwait(false);

        var requested = 0;
        var variants = includeMedium
            ? new[] { ThumbnailVariant.Small, ThumbnailVariant.Medium }
            : new[] { ThumbnailVariant.Small };
        foreach (var variant in variants)
        {
            var requestedForVariant = 0;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (requestedForVariant < limit)
            {
                var listed = await store.ListPendingAsync(variant, Math.Min(500, limit - requestedForVariant), startedAt, cancellationToken)
                    .ConfigureAwait(false);
                var batch = listed.Where(seen.Add).ToList();
                if (batch.Count == 0)
                {
                    break;
                }

                requestedForVariant += batch.Count;
                await Task.WhenAll(batch.Select(id => service.RequestAsync(id, variant, ThumbnailPriority.Page))).ConfigureAwait(false);
            }

            requested += requestedForVariant;
        }

        var stats = service.GetStats();
        return new ThumbnailDrainResult(requested, stats.Generated, stats.CacheHits, stats.Unsupported, stats.Failed, stats.Requeued);
    }
}
