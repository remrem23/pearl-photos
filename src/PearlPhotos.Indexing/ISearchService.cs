using PearlPhotos.Core;

namespace PearlPhotos.Indexing;

/// <summary>
/// Minimal local metadata search boundary; this is not semantic or AI search.
/// </summary>
public interface ISearchService
{
    ValueTask<IReadOnlyList<Asset>> SearchAsync(string query, CancellationToken cancellationToken = default);
}
