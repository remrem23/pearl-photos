using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public sealed class AssetHashRepository : SqliteRepositoryBase, IAssetHashRepository
{
    public AssetHashRepository(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    public async Task AddHashAsync(AssetHash hash, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(hash);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            INSERT INTO asset_hashes (asset_id, hash_type, hash_value, created_at_utc)
            VALUES ($asset_id, $hash_type, $hash_value, $created_at_utc);
            """);
        command.AddParameter("$asset_id", hash.AssetId);
        command.AddParameter("$hash_type", hash.HashType);
        command.AddParameter("$hash_value", hash.HashValue);
        command.AddParameter("$created_at_utc", SqliteValue.ToUtcString(hash.CreatedAtUtc));

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<string?> FindAssetIdByHashAsync(string hashType, string hashValue, CancellationToken cancellationToken = default)
    {
        var assetIds = await FindAssetsByHashAsync(hashType, hashValue, cancellationToken).ConfigureAwait(false);
        return assetIds.FirstOrDefault();
    }

    /// <summary>
    /// Assets whose import-time hash matches: the managed-import duplicate check. Hashes the background duplicate pass
    /// computed for files in library folders (they carry a fingerprint) are not used here, so "Skip exact duplicates"
    /// behaves as before; neither is an import hash pinned stale because its file was edited later.
    /// </summary>
    public async Task<IReadOnlyList<string>> FindAssetsByHashAsync(string hashType, string hashValue, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT asset_id
            FROM asset_hashes
            WHERE hash_type = $hash_type AND hash_value = $hash_value AND source_size IS NULL
            ORDER BY created_at_utc, asset_id;
            """);
        command.AddParameter("$hash_type", hashType);
        command.AddParameter("$hash_value", hashValue);

        var assetIds = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            assetIds.Add(reader.GetString(0));
        }

        return assetIds;
    }
}
