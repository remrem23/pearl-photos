using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>One catalog row of an indexed-in-place library root, as the reconciler sees it.</summary>
public sealed record IndexedAssetRow(
    string Id,
    string RelativePath,
    string RelativeKey,
    long FileSize,
    long? SourceSize,
    long? SourceMtimeTicks,
    AssetSourceState SourceState,
    bool IsDeleted);

public sealed record IndexedFileFacts(
    string RelativePath,
    string FileName,
    string Extension,
    MediaType MediaType,
    long Size,
    long MtimeTicks);

/// <summary>A set of catalog changes produced by one reconciliation batch, applied in a single transaction.</summary>
public sealed class LibraryRootChangeSet
{
    public List<(string AssetId, IndexedFileFacts File)> Added { get; } = [];

    public List<(string AssetId, IndexedFileFacts File)> Changed { get; } = [];

    public List<(string AssetId, IndexedFileFacts File)> Renamed { get; } = [];

    public List<(string AssetId, IndexedFileFacts File)> Restored { get; } = [];

    public List<(string AssetId, IndexedFileFacts File)> FingerprintBackfill { get; } = [];

    public List<string> Missing { get; } = [];

    /// <summary>
    /// A row indexed through a link Pearl no longer follows, whose file is in the catalog under its real path: favorites and
    /// albums move to that asset, then the alias row becomes Missing.
    /// </summary>
    public List<(string AliasId, string CanonicalId)> AliasMerged { get; } = [];

    /// <summary>A permanently deleted file that was renamed or moved on disk: only its remembered path follows it.</summary>
    public List<(string AssetId, IndexedFileFacts File)> TombstoneMoved { get; } = [];

    public int Count => Added.Count + Changed.Count + Renamed.Count + Restored.Count + FingerprintBackfill.Count + Missing.Count + TombstoneMoved.Count + AliasMerged.Count;
}

/// <summary>
/// Catalog persistence for indexed-in-place library roots. Never touches files on disk.
/// </summary>
public sealed class LibraryRootIndexStore : SqliteRepositoryBase
{
    public LibraryRootIndexStore(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    public Task<IReadOnlyList<IndexedAssetRow>> LoadFolderAssetsAsync(string folderId, CancellationToken cancellationToken = default)
        => LoadRowsAsync(folderId, permanentlyDeleted: false, cancellationToken);

    /// <summary>
    /// Rows the user deleted permanently ("tombstones"). The file of such a row stays on disk; the row remembers its
    /// path and fingerprint so reconciliation does not index the same file again.
    /// </summary>
    public Task<IReadOnlyList<IndexedAssetRow>> LoadPermanentlyDeletedAsync(string folderId, CancellationToken cancellationToken = default)
        => LoadRowsAsync(folderId, permanentlyDeleted: true, cancellationToken);

    private async Task<IReadOnlyList<IndexedAssetRow>> LoadRowsAsync(string folderId, bool permanentlyDeleted, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $"""
            SELECT id, relative_path_within_folder, relative_path_key, file_size, source_size, source_mtime_ticks,
                   source_state, is_deleted
            FROM assets
            WHERE storage_folder_id = $folder_id
              AND relative_path_within_folder IS NOT NULL
              AND deleted_permanently_at_utc IS {(permanentlyDeleted ? "NOT NULL" : "NULL")};
            """);
        command.AddParameter("$folder_id", folderId);
        var rows = new List<IndexedAssetRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var relative = reader.GetString(1);
            rows.Add(new IndexedAssetRow(
                Id: reader.GetString(0),
                RelativePath: relative,
                RelativeKey: reader.IsDBNull(2) ? LibraryPathKeys.RelativeKey(relative) : reader.GetString(2),
                FileSize: reader.GetInt64(3),
                SourceSize: reader.IsDBNull(4) ? null : reader.GetInt64(4),
                SourceMtimeTicks: reader.IsDBNull(5) ? null : reader.GetInt64(5),
                SourceState: Enum.TryParse<AssetSourceState>(reader.GetString(6), out var state) ? state : AssetSourceState.Present,
                IsDeleted: reader.GetInt32(7) != 0));
        }

        return rows;
    }

    /// <summary>Catalog assets of this size (any folder or Pearl Originals) that are present: where to look for a file's real row.</summary>
    public async Task<IReadOnlyList<(string Id, string? RootPath, string? RelativePath, string LibraryPath)>> FindPresentBySizeAsync(
        long size,
        IReadOnlyCollection<string> excludeIds,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT a.id, lf.root_path, a.relative_path_within_folder, a.library_path
            FROM assets a
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            WHERE a.file_size = $size AND a.is_deleted = 0 AND a.deleted_permanently_at_utc IS NULL
              AND a.source_state = 'Present' AND (a.storage_folder_id IS NULL OR lf.is_active = 1);
            """);
        command.AddParameter("$size", size);
        var rows = new List<(string, string?, string?, string)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var id = reader.GetString(0);
            if (!excludeIds.Contains(id))
            {
                rows.Add((id, reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3)));
            }
        }

        return rows;
    }

    public async Task<int> CountPresentAsync(string folderId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            "SELECT COUNT(*) FROM assets WHERE storage_folder_id = $folder_id AND source_state = 'Present' AND is_deleted = 0;");
        command.AddParameter("$folder_id", folderId);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// T106: a movie paired by name when its folder is added is at most this large. A Live Photo's movie is about three
    /// seconds (1–8 MB on the iPhones seen); a longer video of the same name is left alone.
    /// </summary>
    public const long ProvisionalLivePhotoMovieMaxBytes = 16L * 1024 * 1024;

    private static readonly string[] LivePhotoNameExtensions = [".MOV", ".HEIC", ".HEIF", ".JPG", ".JPEG"];

    public async Task ApplyAsync(string folderId, LibraryRootChangeSet changes, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (changes.Count == 0)
        {
            return;
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var stamp = SqliteValue.ToUtcString(now);

        await using var insertAsset = connection.CreateCommand(
            """
            INSERT INTO assets (
                id, media_type, library_path, original_filename, library_filename, extension, file_size,
                imported_at_utc, modified_at_utc, storage_folder_id, relative_path_within_folder, relative_path_key,
                source_size, source_mtime_ticks, source_state
            )
            VALUES (
                $id, $media_type, $library_path, $name, $name, $extension, $size,
                $imported_at_utc, $modified_at_utc, $folder_id, $relative, $relative_key,
                $size, $mtime, 'Present'
            );
            """,
            transaction);
        await using var insertThumbnail = connection.CreateCommand(
            """
            INSERT INTO thumbnail_status (asset_id, small_status, medium_status, large_status, updated_at_utc)
            VALUES ($id, 'Pending', 'Pending', 'Pending', $now)
            ON CONFLICT(asset_id) DO NOTHING;
            """,
            transaction);
        await using var insertMetadataJob = connection.CreateCommand(
            """
            INSERT INTO jobs (id, job_type, asset_id, status, priority, attempt_count, created_at_utc, updated_at_utc)
            SELECT $job_id, 'ExtractMetadata', $asset_id, 'Pending', 20, 0, $now, $now
            WHERE NOT EXISTS (
                SELECT 1 FROM jobs
                WHERE asset_id = $asset_id AND job_type = 'ExtractMetadata' AND status IN ('Pending', 'Running', 'Retrying')
            );
            """,
            transaction);
        // An import-time hash has no fingerprint of its own. Before the asset takes the new size and time, the hash is
        // pinned to the old ones (-1 when unknown), so it no longer counts as current (DuplicateHashSql.IsCurrent).
        await using var pinImportHash = connection.CreateCommand(
            """
            UPDATE asset_hashes
            SET source_size = COALESCE((SELECT a.source_size FROM assets a WHERE a.id = $id), -1),
                source_mtime_ticks = COALESCE((SELECT a.source_mtime_ticks FROM assets a WHERE a.id = $id), -1)
            WHERE asset_id = $id AND source_size IS NULL;
            """,
            transaction);
        await using var updateChanged = connection.CreateCommand(
            """
            UPDATE assets
            SET file_size = $size, source_size = $size, source_mtime_ticks = $mtime, modified_at_utc = $modified_at_utc,
                source_state = 'Present', missing_since_utc = NULL, removed_by_person = NULL, media_type = $media_type
            WHERE id = $id;
            """,
            transaction);
        // Paths are kept so the thumbnail service can delete the outdated cache file once it has a new one.
        await using var resetThumbnail = connection.CreateCommand(
            """
            INSERT INTO thumbnail_status (asset_id, small_status, medium_status, large_status, updated_at_utc)
            VALUES ($id, 'Pending', 'Pending', 'Pending', $now)
            ON CONFLICT(asset_id) DO UPDATE SET
                small_status = 'Pending', medium_status = 'Pending',
                small_attempts = 0, medium_attempts = 0,
                small_error = NULL, medium_error = NULL,
                small_fingerprint = NULL, medium_fingerprint = NULL,
                updated_at_utc = $now;
            """,
            transaction);
        await using var updateRenamed = connection.CreateCommand(
            """
            UPDATE assets
            SET relative_path_within_folder = $relative, relative_path_key = $relative_key, library_path = $library_path,
                original_filename = $name, library_filename = $name, extension = $extension,
                source_size = $size, source_mtime_ticks = $mtime, source_state = 'Present', missing_since_utc = NULL, removed_by_person = NULL
            WHERE id = $id;
            """,
            transaction);
        await using var updateRestored = connection.CreateCommand(
            """
            UPDATE assets
            SET source_state = 'Present', missing_since_utc = NULL, removed_by_person = NULL,
                source_size = COALESCE(source_size, $size), source_mtime_ticks = COALESCE(source_mtime_ticks, $mtime)
            WHERE id = $id;
            UPDATE thumbnail_status
            SET small_status = CASE WHEN small_status = 'Failed' THEN 'Pending' ELSE small_status END,
                medium_status = CASE WHEN medium_status = 'Failed' THEN 'Pending' ELSE medium_status END,
                small_attempts = CASE WHEN small_status = 'Failed' THEN 0 ELSE small_attempts END,
                medium_attempts = CASE WHEN medium_status = 'Failed' THEN 0 ELSE medium_attempts END
            WHERE asset_id = $id;
            """,
            transaction);
        await using var updateFingerprint = connection.CreateCommand(
            """
            UPDATE assets
            SET source_size = $size, source_mtime_ticks = $mtime, relative_path_key = COALESCE(relative_path_key, $relative_key)
            WHERE id = $id;
            """,
            transaction);
        await using var mergeFavorite = connection.CreateCommand(
            """
            UPDATE assets SET is_favorite = 1
            WHERE id = $canonical AND is_favorite = 0 AND EXISTS (SELECT 1 FROM assets WHERE id = $alias AND is_favorite = 1);
            """,
            transaction);
        await using var mergeAlbums = connection.CreateCommand(
            """
            INSERT OR IGNORE INTO album_assets (album_id, asset_id, added_at_utc)
            SELECT album_id, $canonical, $now FROM album_assets WHERE asset_id = $alias;
            """,
            transaction);
        // Only the remembered location changes; the row stays deleted, and its name and Trash history are kept.
        await using var updateTombstonePath = connection.CreateCommand(
            """
            UPDATE assets
            SET relative_path_within_folder = $relative, relative_path_key = $relative_key, library_path = $library_path
            WHERE id = $id AND deleted_permanently_at_utc IS NOT NULL;
            """,
            transaction);
        await using var updateMissing = connection.CreateCommand(
            """
            UPDATE assets
            SET source_state = 'Missing', missing_since_utc = COALESCE(missing_since_utc, $now)
            WHERE id = $id;
            """,
            transaction);
        // T106: a photo and a short movie of the same name in the same folder are paired at once, in the transaction that
        // adds them, so the movie never shows as a tile of its own (T89: 33 minutes of two-second movies until the Live
        // Photo pass, which runs after every photo's details). The pass then confirms the pair by the Apple identifier
        // or splits it (LivePhotoLinker). The pairing method FilenameOnly marks such a pair until then.
        await using var pairByName = connection.CreateCommand(
            """
            INSERT INTO live_photos (id, still_asset_id, motion_asset_id, content_identifier, pairing_method, pairing_confidence_score,
                                     status, warning_code, warning_message, created_at_utc, updated_at_utc)
            SELECT $pair_id, s.id, m.id, NULL, 'FilenameOnly', 40, 'Complete', 'Provisional',
                   'Paired by name when the folder was added; the Live Photo pass confirms or splits it.', $now, $now
            FROM assets m
            JOIN assets s ON s.storage_folder_id = m.storage_folder_id
            WHERE m.storage_folder_id = $folder_id
              AND m.relative_path_key = $stem || '.MOV'
              AND s.relative_path_key IN ($stem || '.HEIC', $stem || '.HEIF', $stem || '.JPG', $stem || '.JPEG')
              AND m.media_type = 'Video' AND s.media_type = 'Photo' AND m.file_size <= $max_motion
              AND m.is_deleted = 0 AND s.is_deleted = 0
              AND m.deleted_permanently_at_utc IS NULL AND s.deleted_permanently_at_utc IS NULL
              AND NOT EXISTS (SELECT 1 FROM live_photos lp WHERE lp.status = 'Complete' AND (lp.motion_asset_id = m.id OR lp.still_asset_id = s.id))
            ORDER BY s.relative_path_key
            LIMIT 1;
            """,
            transaction);

        try
        {
            foreach (var (assetId, file) in changes.Added)
            {
                var relative = LibraryPathKeys.ToStoredRelative(file.RelativePath);
                Bind(insertAsset,
                    ("$id", assetId),
                    ("$media_type", file.MediaType.ToString()),
                    ("$library_path", $"LibraryFolders/{folderId}/{relative}"),
                    ("$name", file.FileName),
                    ("$extension", file.Extension),
                    ("$size", file.Size),
                    ("$imported_at_utc", stamp),
                    ("$modified_at_utc", SqliteValue.ToUtcString(new DateTimeOffset(file.MtimeTicks, TimeSpan.Zero))),
                    ("$folder_id", folderId),
                    ("$relative", relative),
                    ("$relative_key", LibraryPathKeys.RelativeKey(relative)),
                    ("$mtime", file.MtimeTicks));
                await insertAsset.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                Bind(insertThumbnail, ("$id", assetId), ("$now", stamp));
                await insertThumbnail.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                await QueueMetadataAsync(insertMetadataJob, assetId, stamp, cancellationToken).ConfigureAwait(false);
            }

            foreach (var stem in changes.Added
                .Select(added => LibraryPathKeys.RelativeKey(LibraryPathKeys.ToStoredRelative(added.File.RelativePath)))
                .Where(key => LivePhotoNameExtensions.Any(extension => key.EndsWith(extension, StringComparison.Ordinal)))
                .Select(key => key[..key.LastIndexOf('.')])
                .Distinct(StringComparer.Ordinal))
            {
                Bind(pairByName,
                    ("$pair_id", AssetId.New().Value),
                    ("$folder_id", folderId),
                    ("$stem", stem),
                    ("$max_motion", ProvisionalLivePhotoMovieMaxBytes),
                    ("$now", stamp));
                await pairByName.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            foreach (var (assetId, file) in changes.Changed)
            {
                Bind(pinImportHash, ("$id", assetId));
                await pinImportHash.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                Bind(updateChanged,
                    ("$id", assetId),
                    ("$media_type", file.MediaType.ToString()),
                    ("$size", file.Size),
                    ("$mtime", file.MtimeTicks),
                    ("$modified_at_utc", SqliteValue.ToUtcString(new DateTimeOffset(file.MtimeTicks, TimeSpan.Zero))));
                await updateChanged.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                Bind(resetThumbnail, ("$id", assetId), ("$now", stamp));
                await resetThumbnail.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                await QueueMetadataAsync(insertMetadataJob, assetId, stamp, cancellationToken).ConfigureAwait(false);
            }

            foreach (var (assetId, file) in changes.Renamed)
            {
                var relative = LibraryPathKeys.ToStoredRelative(file.RelativePath);
                Bind(updateRenamed,
                    ("$id", assetId),
                    ("$relative", relative),
                    ("$relative_key", LibraryPathKeys.RelativeKey(relative)),
                    ("$library_path", $"LibraryFolders/{folderId}/{relative}"),
                    ("$name", file.FileName),
                    ("$extension", file.Extension),
                    ("$size", file.Size),
                    ("$mtime", file.MtimeTicks));
                await updateRenamed.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            foreach (var (assetId, file) in changes.Restored)
            {
                Bind(updateRestored, ("$id", assetId), ("$size", file.Size), ("$mtime", file.MtimeTicks));
                await updateRestored.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            foreach (var (assetId, file) in changes.FingerprintBackfill)
            {
                Bind(updateFingerprint,
                    ("$id", assetId),
                    ("$size", file.Size),
                    ("$mtime", file.MtimeTicks),
                    ("$relative_key", LibraryPathKeys.RelativeKey(file.RelativePath)));
                await updateFingerprint.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            foreach (var assetId in changes.Missing)
            {
                Bind(updateMissing, ("$id", assetId), ("$now", stamp));
                await updateMissing.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            foreach (var (aliasId, canonicalId) in changes.AliasMerged)
            {
                Bind(mergeFavorite, ("$alias", aliasId), ("$canonical", canonicalId));
                await mergeFavorite.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                Bind(mergeAlbums, ("$alias", aliasId), ("$canonical", canonicalId), ("$now", stamp));
                await mergeAlbums.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                Bind(updateMissing, ("$id", aliasId), ("$now", stamp));
                await updateMissing.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            foreach (var (assetId, file) in changes.TombstoneMoved)
            {
                var relative = LibraryPathKeys.ToStoredRelative(file.RelativePath);
                Bind(updateTombstonePath,
                    ("$id", assetId),
                    ("$relative", relative),
                    ("$relative_key", LibraryPathKeys.RelativeKey(relative)),
                    ("$library_path", $"LibraryFolders/{folderId}/{relative}"));
                await updateTombstonePath.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private static async Task QueueMetadataAsync(SqliteCommand command, string assetId, string stamp, CancellationToken cancellationToken)
    {
        Bind(command, ("$job_id", AssetId.New().Value), ("$asset_id", assetId), ("$now", stamp));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void Bind(SqliteCommand command, params (string Name, object? Value)[] values)
    {
        command.Parameters.Clear();
        foreach (var (name, value) in values)
        {
            command.AddParameter(name, value);
        }
    }
}
