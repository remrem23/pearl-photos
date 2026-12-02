using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public sealed class LivePhotoRepository : SqliteRepositoryBase, ILivePhotoRepository
{
    public LivePhotoRepository(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    public async Task UpsertAsync(LivePhoto livePhoto, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(livePhoto);
        if (string.IsNullOrWhiteSpace(livePhoto.Id))
        {
            throw new ArgumentException("Live Photo id cannot be empty.", nameof(livePhoto));
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        if (livePhoto.Status == LivePhotoPairingStatus.Complete)
        {
            await EnsureCompletePairDoesNotConflictAsync(connection, livePhoto, cancellationToken).ConfigureAwait(false);
        }

        await using var command = connection.CreateCommand(
            """
            INSERT INTO live_photos (
                id,
                still_asset_id,
                motion_asset_id,
                content_identifier,
                pairing_method,
                pairing_confidence_score,
                status,
                warning_code,
                warning_message,
                created_at_utc,
                updated_at_utc
            )
            VALUES (
                $id,
                $still_asset_id,
                $motion_asset_id,
                $content_identifier,
                $pairing_method,
                $pairing_confidence_score,
                $status,
                $warning_code,
                $warning_message,
                $created_at_utc,
                $updated_at_utc
            )
            ON CONFLICT(id) DO UPDATE SET
                still_asset_id = excluded.still_asset_id,
                motion_asset_id = excluded.motion_asset_id,
                content_identifier = excluded.content_identifier,
                pairing_method = excluded.pairing_method,
                pairing_confidence_score = excluded.pairing_confidence_score,
                status = excluded.status,
                warning_code = excluded.warning_code,
                warning_message = excluded.warning_message,
                updated_at_utc = excluded.updated_at_utc;
            """);
        AddParameters(command, livePhoto);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<LivePhoto?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
        => GetSingleAsync("id = $value", id, cancellationToken);

    public Task<LivePhoto?> GetByStillAssetIdAsync(string stillAssetId, CancellationToken cancellationToken = default)
        => GetSingleAsync("still_asset_id = $value", stillAssetId, cancellationToken);

    public Task<LivePhoto?> GetCompleteByStillAssetIdAsync(string stillAssetId, CancellationToken cancellationToken = default)
        => GetSingleAsync("still_asset_id = $value AND status = 'Complete'", stillAssetId, cancellationToken);

    public Task<LivePhoto?> GetByMotionAssetIdAsync(string motionAssetId, CancellationToken cancellationToken = default)
        => GetSingleAsync("motion_asset_id = $value", motionAssetId, cancellationToken);

    public async Task<IReadOnlyList<LivePhoto>> ListAsync(int limit = 200, int offset = 0, CancellationToken cancellationToken = default)
    {
        ValidateLimit(limit);
        if (offset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(offset), "Offset cannot be negative.");
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT *
            FROM live_photos
            ORDER BY updated_at_utc DESC, id
            LIMIT $limit OFFSET $offset;
            """);
        command.AddParameter("$limit", limit);
        command.AddParameter("$offset", offset);
        return await ReadLivePhotosAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<LivePhoto>> ListIncompleteAsync(int limit = 200, CancellationToken cancellationToken = default)
    {
        ValidateLimit(limit);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT *
            FROM live_photos
            WHERE status IN ($still_only, $motion_only, $candidate, $unknown)
            ORDER BY updated_at_utc DESC, id
            LIMIT $limit;
            """);
        command.AddParameter("$still_only", LivePhotoPairingStatus.IncompleteStillOnly.ToString());
        command.AddParameter("$motion_only", LivePhotoPairingStatus.IncompleteMotionOnly.ToString());
        command.AddParameter("$candidate", LivePhotoPairingStatus.Candidate.ToString());
        command.AddParameter("$unknown", LivePhotoPairingStatus.Unknown.ToString());
        return await ReadLivePhotosAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> CountByStatusAsync(LivePhotoPairingStatus status, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("SELECT COUNT(*) FROM live_photos WHERE status = $status;");
        command.AddParameter("$status", status.ToString());
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(result);
    }

    private async Task<LivePhoto?> GetSingleAsync(string predicate, string value, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Lookup value cannot be empty.", nameof(value));
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand($"SELECT * FROM live_photos WHERE {predicate} ORDER BY updated_at_utc DESC LIMIT 1;");
        command.AddParameter("$value", value);
        var rows = await ReadLivePhotosAsync(command, cancellationToken).ConfigureAwait(false);
        return rows.FirstOrDefault();
    }

    private static async Task EnsureCompletePairDoesNotConflictAsync(
        SqliteConnection connection,
        LivePhoto livePhoto,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand(
            """
            SELECT id
            FROM live_photos
            WHERE id <> $id
              AND status = $status
              AND (
                    ($still_asset_id IS NOT NULL AND still_asset_id = $still_asset_id)
                 OR ($motion_asset_id IS NOT NULL AND motion_asset_id = $motion_asset_id)
              )
            LIMIT 1;
            """);
        command.AddParameter("$id", livePhoto.Id);
        command.AddParameter("$status", LivePhotoPairingStatus.Complete.ToString());
        command.AddParameter("$still_asset_id", livePhoto.StillAssetId);
        command.AddParameter("$motion_asset_id", livePhoto.MotionAssetId);
        var conflictId = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (conflictId is not null)
        {
            throw new InvalidOperationException("A complete Live Photo pair already exists for one of these assets.");
        }
    }

    private static async Task<IReadOnlyList<LivePhoto>> ReadLivePhotosAsync(SqliteCommand command, CancellationToken cancellationToken)
    {
        var rows = new List<LivePhoto>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new LivePhoto(
                Id: reader.GetString(reader.GetOrdinal("id")),
                StillAssetId: SqliteValue.GetNullableString(reader, "still_asset_id"),
                MotionAssetId: SqliteValue.GetNullableString(reader, "motion_asset_id"),
                ContentIdentifier: SqliteValue.GetNullableString(reader, "content_identifier"),
                PairingMethod: Enum.Parse<LivePhotoPairingMethod>(reader.GetString(reader.GetOrdinal("pairing_method"))),
                PairingConfidenceScore: reader.GetInt32(reader.GetOrdinal("pairing_confidence_score")),
                Status: Enum.Parse<LivePhotoPairingStatus>(reader.GetString(reader.GetOrdinal("status"))),
                CreatedAtUtc: SqliteValue.ParseDate(reader.GetString(reader.GetOrdinal("created_at_utc"))),
                UpdatedAtUtc: SqliteValue.ParseDate(reader.GetString(reader.GetOrdinal("updated_at_utc"))),
                WarningCode: SqliteValue.GetNullableString(reader, "warning_code"),
                WarningMessage: SqliteValue.GetNullableString(reader, "warning_message")));
        }

        return rows;
    }

    private static void AddParameters(SqliteCommand command, LivePhoto livePhoto)
    {
        command.AddParameter("$id", livePhoto.Id);
        command.AddParameter("$still_asset_id", livePhoto.StillAssetId);
        command.AddParameter("$motion_asset_id", livePhoto.MotionAssetId);
        command.AddParameter("$content_identifier", livePhoto.ContentIdentifier);
        command.AddParameter("$pairing_method", livePhoto.PairingMethod.ToString());
        command.AddParameter("$pairing_confidence_score", livePhoto.PairingConfidenceScore);
        command.AddParameter("$status", livePhoto.Status.ToString());
        command.AddParameter("$warning_code", livePhoto.WarningCode);
        command.AddParameter("$warning_message", livePhoto.WarningMessage);
        command.AddParameter("$created_at_utc", SqliteValue.ToUtcString(livePhoto.CreatedAtUtc));
        command.AddParameter("$updated_at_utc", SqliteValue.ToUtcString(livePhoto.UpdatedAtUtc));
    }

    private static void ValidateLimit(int limit)
    {
        if (limit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Limit must be greater than zero.");
        }
    }
}
