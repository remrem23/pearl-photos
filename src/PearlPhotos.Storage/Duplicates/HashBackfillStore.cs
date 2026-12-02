using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>A file that needs a current SHA-256 because another file in the library has the same size.</summary>
public sealed record HashCandidate(
    string AssetId,
    string? FolderId,
    string? FolderRootPath,
    string? RelativePathWithinFolder,
    string LibraryPath,
    long FileSize,
    long? SourceMtimeTicks)
{
    /// <summary>Files under one root are read one at a time (one disk, one spindle).</summary>
    public string RootKey => FolderId ?? "";

    /// <summary>Same resolution as <see cref="AssetOriginalPathResolver.ResolveAbsolutePath"/>.</summary>
    public string ResolveAbsolutePath(LibraryPaths paths)
        => !string.IsNullOrWhiteSpace(FolderRootPath) && !string.IsNullOrWhiteSpace(RelativePathWithinFolder)
            ? AssetOriginalPathResolver.ResolveInsideDirectory(AssetOriginalPathResolver.ResolveStorageRoot(paths, FolderRootPath), RelativePathWithinFolder)
            : AssetOriginalPathResolver.ResolveInsideDirectory(paths.Root, LibraryPath);

    public string? ResolveRoot(LibraryPaths paths)
        => string.IsNullOrWhiteSpace(FolderRootPath) ? null : AssetOriginalPathResolver.ResolveStorageRoot(paths, FolderRootPath);
}

/// <summary>A SHA-256 computed from a file that had the candidate's size and modification time before and after reading.</summary>
public sealed record HashBackfillResult(string AssetId, string Sha256, long FileSize, long? SourceMtimeTicks);

/// <summary>
/// Catalog side of the background duplicate hashing. The queue is a query, not job rows: eligible assets
/// (<see cref="DuplicateHashSql.IsEligible"/>) whose size matches at least one other eligible asset and that have no
/// current hash (<see cref="DuplicateHashSql.IsCurrent"/>). Never touches files.
/// </summary>
public sealed class HashBackfillStore : SqliteRepositoryBase
{
    public HashBackfillStore(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    private static string CandidatesSql =>
        $"""
        WITH eligible AS (
            SELECT a.id, a.file_size, a.source_mtime_ticks, a.library_path, a.relative_path_within_folder,
                   a.storage_folder_id, lf.root_path, lf.kind
            FROM assets a
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            WHERE {DuplicateHashSql.IsEligible("a", "lf")}
        ),
        shared AS (
            SELECT file_size FROM eligible GROUP BY file_size HAVING COUNT(*) > 1
        )
        SELECT e.id, e.file_size, e.source_mtime_ticks, e.library_path, e.relative_path_within_folder,
               e.storage_folder_id, e.root_path, e.kind,
               EXISTS (SELECT 1 FROM asset_hashes h JOIN assets a ON a.id = h.asset_id
                       WHERE h.asset_id = e.id AND {DuplicateHashSql.IsCurrent("h", "a")}) AS has_current_hash
        FROM eligible e
        JOIN shared s ON s.file_size = e.file_size
        """;

    /// <summary>All candidates of this moment and whether each already has a current hash.</summary>
    public async Task<(int Candidates, int Hashed)> CountAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $"SELECT COUNT(*), COALESCE(SUM(has_current_hash), 0) FROM ({CandidatesSql});");
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return (reader.GetInt32(0), reader.GetInt32(1));
    }

    /// <summary>Candidates without a current hash, smallest files first (most duplicates are photos, and they are quick).</summary>
    public async Task<IReadOnlyList<HashCandidate>> ListPendingAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $"SELECT * FROM ({CandidatesSql}) WHERE has_current_hash = 0 ORDER BY file_size, id;");
        var candidates = new List<HashCandidate>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            candidates.Add(new HashCandidate(
                AssetId: reader.GetString(0),
                FolderId: reader.IsDBNull(5) ? null : reader.GetString(5),
                FolderRootPath: reader.IsDBNull(6) ? null : reader.GetString(6),
                RelativePathWithinFolder: reader.IsDBNull(4) ? null : reader.GetString(4),
                LibraryPath: reader.GetString(3),
                FileSize: reader.GetInt64(1),
                SourceMtimeTicks: reader.IsDBNull(2) ? null : reader.GetInt64(2)));
        }

        return candidates;
    }

    /// <summary>
    /// Writes a batch in one transaction. A result is written only if the asset still has the size and modification
    /// time the file had while it was read; otherwise the reconciler has seen a change meanwhile and it is dropped.
    /// Returns how many were written.
    /// </summary>
    public async Task<int> ApplyAsync(IReadOnlyList<HashBackfillResult> results, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(results);
        if (results.Count == 0)
        {
            return 0;
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (Microsoft.Data.Sqlite.SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var upsert = connection.CreateCommand(
            $"""
            INSERT INTO asset_hashes (asset_id, hash_type, hash_value, created_at_utc, source_size, source_mtime_ticks)
            SELECT a.id, '{DuplicateHashSql.HashType}', $hash, $now, $size, $mtime
            FROM assets a
            WHERE a.id = $id AND a.file_size = $size AND a.source_mtime_ticks IS $mtime
              AND a.is_deleted = 0 AND a.deleted_permanently_at_utc IS NULL
            ON CONFLICT(asset_id, hash_type) DO UPDATE SET
                hash_value = excluded.hash_value, created_at_utc = excluded.created_at_utc,
                source_size = excluded.source_size, source_mtime_ticks = excluded.source_mtime_ticks;
            """,
            transaction);
        var now = SqliteValue.ToUtcString(DateTimeOffset.UtcNow);
        var written = 0;
        try
        {
            foreach (var result in results)
            {
                upsert.Parameters.Clear();
                upsert.AddParameter("$id", result.AssetId);
                upsert.AddParameter("$hash", result.Sha256);
                upsert.AddParameter("$now", now);
                upsert.AddParameter("$size", result.FileSize);
                upsert.AddParameter("$mtime", result.SourceMtimeTicks);
                written += await upsert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        return written;
    }
}
