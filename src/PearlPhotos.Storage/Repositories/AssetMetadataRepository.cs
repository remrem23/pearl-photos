using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public sealed class AssetMetadataRepository : SqliteRepositoryBase, IAssetMetadataRepository
{
    public AssetMetadataRepository(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    internal const string UpsertSql =
        """
        INSERT INTO asset_metadata (
            asset_id,
            camera_make,
            camera_model,
            lens_model,
            gps_lat,
            gps_lon,
            orientation,
            format,
            iso,
            aperture,
            shutter_speed,
            focal_length,
            content_identifier,
            media_group_uuid,
            quicktime_content_identifier,
            live_photo_hint,
            metadata_source,
            metadata_confidence,
            raw_json
        )
        VALUES (
            $asset_id,
            $camera_make,
            $camera_model,
            $lens_model,
            $gps_lat,
            $gps_lon,
            $orientation,
            $format,
            $iso,
            $aperture,
            $shutter_speed,
            $focal_length,
            $content_identifier,
            $media_group_uuid,
            $quicktime_content_identifier,
            $live_photo_hint,
            $metadata_source,
            $metadata_confidence,
            $raw_json
        )
        ON CONFLICT(asset_id) DO UPDATE SET
            camera_make = excluded.camera_make,
            camera_model = excluded.camera_model,
            lens_model = excluded.lens_model,
            gps_lat = excluded.gps_lat,
            gps_lon = excluded.gps_lon,
            orientation = excluded.orientation,
            format = excluded.format,
            iso = excluded.iso,
            aperture = excluded.aperture,
            shutter_speed = excluded.shutter_speed,
            focal_length = excluded.focal_length,
            content_identifier = excluded.content_identifier,
            media_group_uuid = excluded.media_group_uuid,
            quicktime_content_identifier = excluded.quicktime_content_identifier,
            live_photo_hint = excluded.live_photo_hint,
            metadata_source = excluded.metadata_source,
            metadata_confidence = excluded.metadata_confidence,
            raw_json = excluded.raw_json;
        """;

    public async Task UpsertAsync(ExtractedMetadata metadata, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        if (string.IsNullOrWhiteSpace(metadata.AssetId))
        {
            throw new ArgumentException("Asset id cannot be empty.", nameof(metadata));
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(UpsertSql);
        AddMetadataParameters(command, metadata);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<ExtractedMetadata?> GetByAssetIdAsync(string assetId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(assetId))
        {
            throw new ArgumentException("Asset id cannot be empty.", nameof(assetId));
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT
                am.*,
                a.taken_at_utc,
                a.width,
                a.height,
                a.duration_ms
            FROM asset_metadata am
            INNER JOIN assets a ON a.id = am.asset_id
            WHERE am.asset_id = $asset_id;
            """);
        command.AddParameter("$asset_id", assetId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadMetadata(reader) : null;
    }

    public async Task<IReadOnlyList<ExtractedMetadata>> ListRecentAsync(
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        if (limit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Limit must be greater than zero.");
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT
                am.*,
                a.taken_at_utc,
                a.width,
                a.height,
                a.duration_ms
            FROM asset_metadata am
            INNER JOIN assets a ON a.id = am.asset_id
            ORDER BY a.imported_at_utc DESC, am.asset_id
            LIMIT $limit;
            """);
        command.AddParameter("$limit", limit);

        var rows = new List<ExtractedMetadata>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(ReadMetadata(reader));
        }

        return rows;
    }

    internal static void AddMetadataParameters(SqliteCommand command, ExtractedMetadata metadata)
    {
        command.AddParameter("$asset_id", metadata.AssetId);
        command.AddParameter("$camera_make", metadata.CameraMake);
        command.AddParameter("$camera_model", metadata.CameraModel);
        command.AddParameter("$lens_model", metadata.LensModel);
        // T125: whatever a reader hands over, the catalog stores a coordinate only when it is one.
        command.AddParameter("$gps_lat", MetadataValues.Latitude(metadata.GpsLat));
        command.AddParameter("$gps_lon", MetadataValues.Longitude(metadata.GpsLon));
        command.AddParameter("$orientation", metadata.Orientation);
        command.AddParameter("$format", metadata.Format);
        command.AddParameter("$iso", metadata.Iso);
        command.AddParameter("$aperture", metadata.Aperture);
        command.AddParameter("$shutter_speed", metadata.ShutterSpeed);
        command.AddParameter("$focal_length", metadata.FocalLength);
        command.AddParameter("$content_identifier", metadata.ContentIdentifier);
        command.AddParameter("$media_group_uuid", metadata.MediaGroupUuid);
        command.AddParameter("$quicktime_content_identifier", metadata.QuickTimeContentIdentifier);
        command.AddParameter("$live_photo_hint", metadata.LivePhotoHint is null ? null : metadata.LivePhotoHint.Value ? 1 : 0);
        command.AddParameter("$metadata_source", metadata.MetadataSource);
        command.AddParameter("$metadata_confidence", metadata.MetadataConfidence);
        command.AddParameter("$raw_json", metadata.RawJson);
    }

    private static ExtractedMetadata ReadMetadata(SqliteDataReader reader)
        => new(
            AssetId: reader.GetString(reader.GetOrdinal("asset_id")),
            MetadataSource: SqliteValue.GetNullableString(reader, "metadata_source") ?? MetadataSources.Unknown,
            MetadataConfidence: SqliteValue.GetNullableString(reader, "metadata_confidence") ?? MetadataConfidence.Unknown.ToString(),
            TakenAtUtc: SqliteValue.GetNullableDate(reader, "taken_at_utc"),
            Width: SqliteValue.GetNullableInt32(reader, "width"),
            Height: SqliteValue.GetNullableInt32(reader, "height"),
            DurationMs: SqliteValue.GetNullableInt64(reader, "duration_ms"),
            CameraMake: SqliteValue.GetNullableString(reader, "camera_make"),
            CameraModel: SqliteValue.GetNullableString(reader, "camera_model"),
            LensModel: SqliteValue.GetNullableString(reader, "lens_model"),
            GpsLat: GetNullableDouble(reader, "gps_lat"),
            GpsLon: GetNullableDouble(reader, "gps_lon"),
            Orientation: SqliteValue.GetNullableString(reader, "orientation"),
            Format: SqliteValue.GetNullableString(reader, "format"),
            Iso: SqliteValue.GetNullableString(reader, "iso"),
            Aperture: SqliteValue.GetNullableString(reader, "aperture"),
            ShutterSpeed: SqliteValue.GetNullableString(reader, "shutter_speed"),
            FocalLength: SqliteValue.GetNullableString(reader, "focal_length"),
            ContentIdentifier: SqliteValue.GetNullableString(reader, "content_identifier"),
            MediaGroupUuid: SqliteValue.GetNullableString(reader, "media_group_uuid"),
            QuickTimeContentIdentifier: SqliteValue.GetNullableString(reader, "quicktime_content_identifier"),
            LivePhotoHint: GetNullableBoolean(reader, "live_photo_hint"),
            RawJson: SqliteValue.GetNullableString(reader, "raw_json"));

    private static double? GetNullableDouble(SqliteDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal);
    }

    private static bool? GetNullableBoolean(SqliteDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal) == 1;
    }
}
