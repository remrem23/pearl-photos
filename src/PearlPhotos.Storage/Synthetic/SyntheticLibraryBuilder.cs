using System.Diagnostics;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public sealed record SyntheticLibraryResult(
    string LibraryPath,
    int AssetCount,
    int ThumbnailRows,
    long ElapsedMs);

/// <summary>
/// Extra structure for performance fixtures: Live Photo pairs (a hidden motion asset per N-th photo), one album,
/// items in Trash, and a completed small thumbnail row per asset (files are written by the caller). The album holds
/// the first <c>AlbumSize</c> photos, or with <c>AlbumSpread</c> photos spread evenly over the whole library (the
/// harder case for the album query: its pages are far apart in the library's order).
/// </summary>
public sealed record SyntheticLibraryOptions(
    int LivePhotoEvery = 0,
    int AlbumSize = 0,
    int TrashCount = 0,
    bool CompletedSmallThumbnails = false,
    bool AlbumSpread = false)
{
    public static SyntheticLibraryOptions Realistic { get; } = new(LivePhotoEvery: 40, AlbumSize: 500, TrashCount: 50, CompletedSmallThumbnails: true);
}

public sealed class SyntheticLibraryBuilder
{
    public const string SyntheticThumbnailFolder = "Cache/Thumbnails/small/synthetic";

    private const int DefaultSafetyCap = 100_000;

    private readonly ILibraryLayoutService layoutService;
    private readonly ILibraryManifestService manifestService;
    private readonly ILibraryDatabaseService databaseService;
    private readonly IDatabaseConnectionFactory connectionFactory;

    public SyntheticLibraryBuilder(
        ILibraryLayoutService? layoutService = null,
        ILibraryManifestService? manifestService = null,
        ILibraryDatabaseService? databaseService = null,
        IDatabaseConnectionFactory? connectionFactory = null)
    {
        this.layoutService = layoutService ?? new LibraryLayoutService();
        this.manifestService = manifestService ?? new LibraryManifestService();
        this.databaseService = databaseService ?? new LibraryDatabaseService();
        this.connectionFactory = connectionFactory ?? new SqliteConnectionFactory();
    }

    public async Task<SyntheticLibraryResult> CreateAsync(
        string libraryPath,
        int assetCount,
        int thumbnailRows = 0,
        CancellationToken cancellationToken = default,
        SyntheticLibraryOptions? options = null)
    {
        options ??= new SyntheticLibraryOptions();
        if (string.IsNullOrWhiteSpace(libraryPath))
        {
            throw new ArgumentException("Synthetic library path cannot be empty.", nameof(libraryPath));
        }

        if (assetCount < 0 || assetCount > DefaultSafetyCap)
        {
            throw new ArgumentOutOfRangeException(nameof(assetCount), $"Synthetic asset count must be between 0 and {DefaultSafetyCap}.");
        }

        if (thumbnailRows < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(thumbnailRows), "Thumbnail rows cannot be negative.");
        }

        var stopwatch = Stopwatch.StartNew();
        var paths = await layoutService.CreateLayoutAsync(libraryPath, cancellationToken).ConfigureAwait(false);
        await manifestService.CreateManifestAsync(paths, cancellationToken).ConfigureAwait(false);
        await databaseService.InitializeAsync(paths, cancellationToken).ConfigureAwait(false);

        await using var connection = connectionFactory.CreateConnection(paths);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await connection.EnableForeignKeysAsync(cancellationToken).ConfigureAwait(false);

        var existingAssets = await CountAssetsAsync(connection, cancellationToken).ConfigureAwait(false);
        if (existingAssets > 0)
        {
            throw new InvalidOperationException("Synthetic library creation refuses to add rows to a non-empty library.");
        }

        var sessionId = AssetId.New().Value;
        await using var transaction = connection.BeginTransaction();
        await InsertImportSessionAsync(connection, transaction, sessionId, assetCount, cancellationToken)
            .ConfigureAwait(false);

        await using var assetCommand = CreateAssetInsertCommand(connection, transaction);
        await using var thumbCommand = CreateThumbnailInsertCommand(connection, transaction);
        await using var itemCommand = CreateImportItemInsertCommand(connection, transaction);

        var albumAssets = new List<string>();
        var albumStride = options.AlbumSpread && options.AlbumSize > 0 ? Math.Max(1, assetCount / options.AlbumSize) : 1;
        var trashed = new List<string>();
        var baseImportedAt = DateTimeOffset.UtcNow.AddDays(-assetCount);
        for (var index = 0; index < assetCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = BuildSyntheticRow(index, baseImportedAt);
            BindAsset(assetCommand, row);
            await assetCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            BindImportItem(itemCommand, sessionId, row);
            await itemCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            if (options.CompletedSmallThumbnails)
            {
                BindCompletedThumbnail(thumbCommand, row.AssetId, row.ImportedAtUtc);
                await thumbCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (index < thumbnailRows)
            {
                BindThumbnail(thumbCommand, row.AssetId, row.ImportedAtUtc);
                await thumbCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            if (options.LivePhotoEvery > 0 && row.MediaType == MediaType.Photo && (index + 1) % options.LivePhotoEvery == 0)
            {
                await AddLivePhotoMotionAsync(connection, transaction, assetCommand, row, cancellationToken).ConfigureAwait(false);
            }

            if (albumAssets.Count < options.AlbumSize && index % albumStride == 0)
            {
                albumAssets.Add(row.AssetId);
            }

            if (index >= assetCount - options.TrashCount)
            {
                trashed.Add(row.AssetId);
            }
        }

        await AddAlbumAndTrashAsync(connection, transaction, albumAssets, trashed, cancellationToken).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        stopwatch.Stop();

        return new SyntheticLibraryResult(
            LibraryPath: paths.Root,
            AssetCount: assetCount,
            ThumbnailRows: Math.Min(assetCount, thumbnailRows),
            ElapsedMs: stopwatch.ElapsedMilliseconds);
    }

    private static async Task<int> CountAssetsAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand("SELECT COUNT(*) FROM assets;");
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(value);
    }

    private static async Task InsertImportSessionAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string sessionId,
        int assetCount,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        await using var command = connection.CreateCommand(
            """
            INSERT INTO import_sessions (
                id, source_type, source_name, source_path, status, started_at_utc,
                finished_at_utc, total_found, imported_count, skipped_duplicates, error_count
            )
            VALUES (
                $id, $source_type, $source_name, $source_path, $status, $started_at_utc,
                $finished_at_utc, $total_found, $imported_count, 0, 0
            );
            """,
            transaction);
        command.AddParameter("$id", sessionId);
        command.AddParameter("$source_type", "Synthetic");
        command.AddParameter("$source_name", "Synthetic large-library fixture");
        command.AddParameter("$source_path", "synthetic://local-dev-fixture");
        command.AddParameter("$status", ImportSessionStatus.Completed.ToString());
        command.AddParameter("$started_at_utc", SqliteValue.ToUtcString(now));
        command.AddParameter("$finished_at_utc", SqliteValue.ToUtcString(now));
        command.AddParameter("$total_found", assetCount);
        command.AddParameter("$imported_count", assetCount);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static SqliteCommand CreateAssetInsertCommand(SqliteConnection connection, SqliteTransaction transaction)
        => connection.CreateCommand(
            """
            INSERT INTO assets (
                id, media_type, library_path, original_filename, library_filename, extension,
                file_size, taken_at_utc, imported_at_utc, modified_at_utc, width, height,
                duration_ms, is_favorite, is_hidden, is_deleted, deleted_permanently_at_utc
            )
            VALUES (
                $id, $media_type, $library_path, $original_filename, $library_filename, $extension,
                $file_size, $taken_at_utc, $imported_at_utc, $modified_at_utc, $width, $height,
                $duration_ms, $is_favorite, 0, 0, NULL
            );
            """,
            transaction);

    private static SqliteCommand CreateThumbnailInsertCommand(SqliteConnection connection, SqliteTransaction transaction)
        => connection.CreateCommand(
            """
            INSERT INTO thumbnail_status (
                asset_id, small_status, medium_status, large_status, small_path, medium_path, large_path, updated_at_utc
            )
            VALUES (
                $asset_id, $small_status, $medium_status, $large_status, $small_path, NULL, NULL, $updated_at_utc
            );
            """,
            transaction);

    private static SqliteCommand CreateImportItemInsertCommand(SqliteConnection connection, SqliteTransaction transaction)
        => connection.CreateCommand(
            """
            INSERT INTO import_session_items (
                id, session_id, asset_id, source_name, source_path, status, error_code, error_message
            )
            VALUES (
                $id, $session_id, $asset_id, $source_name, $source_path, $status, NULL, NULL
            );
            """,
            transaction);

    private static async Task AddLivePhotoMotionAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        SqliteCommand assetCommand,
        SyntheticAssetRow still,
        CancellationToken cancellationToken)
    {
        var motionId = AssetId.New().Value;
        var motion = still with
        {
            AssetId = motionId,
            MediaType = MediaType.LivePhotoMotion,
            RelativePath = still.RelativePath[..still.RelativePath.LastIndexOf('/')] + $"/{motionId}.mov",
            OriginalFilename = Path.ChangeExtension(still.OriginalFilename, ".MOV"),
            LibraryFilename = $"{motionId}.mov",
            Extension = ".mov",
            FileSize = 3_000_000,
            DurationMs = 2_500,
            IsFavorite = false
        };
        BindAsset(assetCommand, motion);
        await assetCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await using var pair = connection.CreateCommand(
            """
            INSERT INTO live_photos (id, still_asset_id, motion_asset_id, content_identifier, pairing_method, pairing_confidence_score, status, created_at_utc, updated_at_utc)
            VALUES ($id, $still, $motion, $cid, 'ContentIdentifier', 100, 'Complete', $now, $now);
            """,
            transaction);
        pair.AddParameter("$id", AssetId.New().Value);
        pair.AddParameter("$still", still.AssetId);
        pair.AddParameter("$motion", motionId);
        pair.AddParameter("$cid", Guid.NewGuid().ToString("D").ToUpperInvariant());
        pair.AddParameter("$now", SqliteValue.ToUtcString(still.ImportedAtUtc));
        await pair.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task AddAlbumAndTrashAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyList<string> albumAssets,
        IReadOnlyList<string> trashed,
        CancellationToken cancellationToken)
    {
        var now = SqliteValue.ToUtcString(DateTimeOffset.UtcNow);
        if (albumAssets.Count > 0)
        {
            var albumId = AssetId.New().Value;
            await using (var album = connection.CreateCommand("INSERT INTO albums (id, name, created_at_utc, updated_at_utc) VALUES ($id, 'Synthetic album', $now, $now);", transaction))
            {
                album.AddParameter("$id", albumId);
                album.AddParameter("$now", now);
                await album.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using var member = connection.CreateCommand("INSERT INTO album_assets (album_id, asset_id, added_at_utc) VALUES ($album, $asset, $now);", transaction);
            foreach (var assetId in albumAssets)
            {
                member.Parameters.Clear();
                member.AddParameter("$album", albumId);
                member.AddParameter("$asset", assetId);
                member.AddParameter("$now", now);
                await member.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        await using var trash = connection.CreateCommand(
            """
            UPDATE assets SET is_deleted = 1 WHERE id = $id;
            INSERT INTO trash_items (id, asset_id, deleted_at_utc, reason) VALUES ($trash_id, $id, $now, 'Synthetic');
            """,
            transaction);
        foreach (var assetId in trashed)
        {
            trash.Parameters.Clear();
            trash.AddParameter("$id", assetId);
            trash.AddParameter("$trash_id", AssetId.New().Value);
            trash.AddParameter("$now", now);
            await trash.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Relative path of the synthetic small thumbnail of <paramref name="assetId"/> (the file is written by the caller).</summary>
    public static string SyntheticThumbnailPath(string assetId) => $"{SyntheticThumbnailFolder}/{assetId[..2]}/{assetId}.jpg";

    private static void BindCompletedThumbnail(SqliteCommand command, string assetId, DateTimeOffset updatedAtUtc)
    {
        command.Parameters.Clear();
        command.AddParameter("$asset_id", assetId);
        command.AddParameter("$small_status", ThumbnailStatus.Completed.ToString());
        command.AddParameter("$medium_status", ThumbnailStatus.Pending.ToString());
        command.AddParameter("$large_status", ThumbnailStatus.Pending.ToString());
        command.AddParameter("$updated_at_utc", SqliteValue.ToUtcString(updatedAtUtc));
        command.AddParameter("$small_path", SyntheticThumbnailPath(assetId));
    }

    private static SyntheticAssetRow BuildSyntheticRow(int index, DateTimeOffset baseImportedAt)
    {
        var number = index + 1;
        var mediaType = number % 23 == 0
            ? MediaType.Raw
            : number % 17 == 0
                ? MediaType.Video
                : MediaType.Photo;
        var extension = mediaType switch
        {
            MediaType.Raw => ".dng",
            MediaType.Video => ".mov",
            _ => ".jpg"
        };
        var originalFilename = $"IMG_{number:000000}{extension.ToUpperInvariant()}";
        var assetId = AssetId.New().Value;
        var importedAt = baseImportedAt.AddMinutes(number);
        var takenAt = importedAt.AddDays(-(number % 3650));
        var relativePath = Path.Combine(
                "Originals",
                "Synthetic",
                takenAt.UtcDateTime.Year.ToString("0000", System.Globalization.CultureInfo.InvariantCulture),
                takenAt.UtcDateTime.Month.ToString("00", System.Globalization.CultureInfo.InvariantCulture),
                $"{assetId}{extension}")
            .Replace('\\', '/');

        return new SyntheticAssetRow(
            AssetId: assetId,
            MediaType: mediaType,
            RelativePath: relativePath,
            OriginalFilename: originalFilename,
            LibraryFilename: $"{assetId}{extension}",
            Extension: extension,
            FileSize: mediaType == MediaType.Video ? 8_000_000 + number : 2_000_000 + number,
            TakenAtUtc: takenAt,
            ImportedAtUtc: importedAt,
            Width: mediaType == MediaType.Video ? 1920 : 4032,
            Height: mediaType == MediaType.Video ? 1080 : 3024,
            DurationMs: mediaType == MediaType.Video ? 15_000 + number : null,
            IsFavorite: number % 29 == 0);
    }

    private static void BindAsset(SqliteCommand command, SyntheticAssetRow row)
    {
        command.Parameters.Clear();
        command.AddParameter("$id", row.AssetId);
        command.AddParameter("$media_type", row.MediaType.ToString());
        command.AddParameter("$library_path", row.RelativePath);
        command.AddParameter("$original_filename", row.OriginalFilename);
        command.AddParameter("$library_filename", row.LibraryFilename);
        command.AddParameter("$extension", row.Extension);
        command.AddParameter("$file_size", row.FileSize);
        command.AddParameter("$taken_at_utc", SqliteValue.ToUtcString(row.TakenAtUtc));
        command.AddParameter("$imported_at_utc", SqliteValue.ToUtcString(row.ImportedAtUtc));
        command.AddParameter("$modified_at_utc", SqliteValue.ToUtcString(row.TakenAtUtc));
        command.AddParameter("$width", row.Width);
        command.AddParameter("$height", row.Height);
        command.AddParameter("$duration_ms", row.DurationMs);
        command.AddParameter("$is_favorite", row.IsFavorite ? 1 : 0);
    }

    private static void BindThumbnail(SqliteCommand command, string assetId, DateTimeOffset updatedAtUtc)
    {
        command.Parameters.Clear();
        command.AddParameter("$asset_id", assetId);
        command.AddParameter("$small_status", ThumbnailStatus.Pending.ToString());
        command.AddParameter("$medium_status", ThumbnailStatus.Pending.ToString());
        command.AddParameter("$large_status", ThumbnailStatus.Pending.ToString());
        command.AddParameter("$updated_at_utc", SqliteValue.ToUtcString(updatedAtUtc));
        command.AddParameter("$small_path", DBNull.Value);
    }

    private static void BindImportItem(SqliteCommand command, string sessionId, SyntheticAssetRow row)
    {
        command.Parameters.Clear();
        command.AddParameter("$id", AssetId.New().Value);
        command.AddParameter("$session_id", sessionId);
        command.AddParameter("$asset_id", row.AssetId);
        command.AddParameter("$source_name", row.OriginalFilename);
        command.AddParameter("$source_path", $"synthetic://{row.OriginalFilename}");
        command.AddParameter("$status", ImportItemStatus.Imported.ToString());
    }

    private sealed record SyntheticAssetRow(
        string AssetId,
        MediaType MediaType,
        string RelativePath,
        string OriginalFilename,
        string LibraryFilename,
        string Extension,
        long FileSize,
        DateTimeOffset TakenAtUtc,
        DateTimeOffset ImportedAtUtc,
        int Width,
        int Height,
        long? DurationMs,
        bool IsFavorite);
}
