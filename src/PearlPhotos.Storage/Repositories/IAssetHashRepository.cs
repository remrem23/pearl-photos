using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface IAssetHashRepository
{
    Task AddHashAsync(AssetHash hash, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> FindAssetsByHashAsync(string hashType, string hashValue, CancellationToken cancellationToken = default);

    Task<string?> FindAssetIdByHashAsync(string hashType, string hashValue, CancellationToken cancellationToken = default);
}
