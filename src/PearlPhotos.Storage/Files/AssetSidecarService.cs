using System.Text.Json;
using System.Text.Json.Serialization;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public sealed class AssetSidecarService : IAssetSidecarService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    static AssetSidecarService()
    {
        JsonOptions.Converters.Add(new JsonStringEnumConverter());
    }

    public async Task WriteAsync(AssetFileLayout layout, AssetSidecar sidecar, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(sidecar);

        if (layout.AssetId != sidecar.AssetId)
        {
            throw new ArgumentException("Sidecar asset id must match the planned layout asset id.", nameof(sidecar));
        }

        var directory = Path.GetDirectoryName(layout.SidecarAbsolutePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (File.Exists(layout.SidecarAbsolutePath))
        {
            var existing = await ReadAsync(layout.SidecarAbsolutePath, cancellationToken).ConfigureAwait(false);
            if (existing is not null && existing.AssetId != sidecar.AssetId)
            {
                throw new IOException($"Sidecar exists for another asset and will not be overwritten: {layout.SidecarAbsolutePath}");
            }
        }

        await using var stream = new FileStream(
            layout.SidecarAbsolutePath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 16 * 1024,
            useAsync: true);
        await JsonSerializer.SerializeAsync(stream, sidecar, JsonOptions, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AssetSidecar?> ReadAsync(string sidecarPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sidecarPath))
        {
            throw new ArgumentException("Sidecar path cannot be empty.", nameof(sidecarPath));
        }

        if (!File.Exists(sidecarPath))
        {
            return null;
        }

        await using var stream = new FileStream(
            sidecarPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 16 * 1024,
            useAsync: true);
        return await JsonSerializer.DeserializeAsync<AssetSidecar>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> ExistsAsync(string sidecarPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(sidecarPath))
        {
            throw new ArgumentException("Sidecar path cannot be empty.", nameof(sidecarPath));
        }

        return Task.FromResult(File.Exists(sidecarPath));
    }
}
