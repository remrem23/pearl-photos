using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface IAssetSidecarService
{
    /// <summary>
    /// Writes a sidecar. Existing sidecars are overwritten only when they belong to the same asset id.
    /// </summary>
    Task WriteAsync(AssetFileLayout layout, AssetSidecar sidecar, CancellationToken cancellationToken = default);

    Task<AssetSidecar?> ReadAsync(string sidecarPath, CancellationToken cancellationToken = default);

    Task<bool> ExistsAsync(string sidecarPath, CancellationToken cancellationToken = default);
}
