using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>
/// T200 (D54): the catalog side of Places. Every photo and video the library shows (not in Pearl's trash, not missing or
/// removed by the person, not in a folder that is off or unreachable; a Live Photo once, by its photo, with its movie's
/// place when the photo has none; a DVD once) with a usable place (<see cref="PhotoPlaceRules"/>); the number without
/// one; the photos of a place by their ids or a rectangle, newest first; the version of all this. Reads only.
/// </summary>
public sealed class PhotoPlaceStore : SqliteRepositoryBase
{
    public PhotoPlaceStore(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    /// <summary>A usable place in SQL: in range and not 0, 0 (the same rule as <see cref="PhotoPlaceRules.IsUsable"/>).</summary>
    private static string Usable(string alias)
        => $"({alias}.gps_lat IS NOT NULL AND {alias}.gps_lon IS NOT NULL AND {alias}.gps_lat BETWEEN -90 AND 90 AND {alias}.gps_lon BETWEEN -180 AND 180"
           + $" AND NOT (abs({alias}.gps_lat) < {PhotoPlaceRules.NullIsland.ToString("R", CultureInfo.InvariantCulture)} AND abs({alias}.gps_lon) < {PhotoPlaceRules.NullIsland.ToString("R", CultureInfo.InvariantCulture)}))";

    /// <summary>Each shown photo or video once, with its place (or none) and its date.</summary>
    private static string Shown(string extraWhere = "")
        => $"""
            SELECT a.id,
                   CASE WHEN {Usable("am")} THEN am.gps_lat WHEN {Usable("mm")} THEN mm.gps_lat END AS lat,
                   CASE WHEN {Usable("am")} THEN am.gps_lon WHEN {Usable("mm")} THEN mm.gps_lon END AS lon,
                   {LogicalAssetSql.DisplayDate("a")} AS shown_date,
                   a.media_type
            FROM assets a
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            LEFT JOIN asset_metadata am ON am.asset_id = a.id
            LEFT JOIN live_photos lp ON lp.still_asset_id = a.id AND lp.status = 'Complete'
            LEFT JOIN asset_metadata mm ON mm.asset_id = lp.motion_asset_id
            WHERE a.is_deleted = 0 AND a.deleted_permanently_at_utc IS NULL AND a.is_hidden = 0
              AND a.source_state = 'Present' AND a.removed_by_person IS NULL
              AND (a.storage_folder_id IS NULL OR lf.kind = 'InternalOriginals' OR (lf.is_active = 1 AND lf.availability <> 'Unavailable'))
              AND {LogicalAssetSql.IsVisible("a")}
              {extraWhere}
            """;

    /// <summary>The points of the map, the number without a place, and the version they are of. 100,000 photos: a few hundred ms.</summary>
    public async Task<PhotoPlaceSet> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var version = await VersionAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(Shown(), transaction);
        var points = new List<PhotoPlacePoint>();
        var without = 0;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (reader.IsDBNull(1) || reader.IsDBNull(2))
                {
                    without++;
                    continue;
                }

                points.Add(Point(reader));
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new PhotoPlaceSet(points, without, version);
    }

    /// <summary>"The photos of this place": these ids (a cluster on the map), the ones with a place, newest first.</summary>
    public async Task<IReadOnlyList<PhotoPlacePoint>> ListByIdsAsync(IReadOnlyCollection<string> assetIds, CancellationToken cancellationToken = default)
    {
        if (assetIds.Count == 0)
        {
            return [];
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $"SELECT * FROM ({Shown("AND a.id IN (SELECT value FROM json_each($ids))")}) WHERE lat IS NOT NULL ORDER BY shown_date DESC, id;");
        command.AddParameter("$ids", JsonSerializer.Serialize(assetIds));
        return await ReadPointsAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>"The photos of this place": those inside a rectangle of the map, newest first.</summary>
    public async Task<IReadOnlyList<PhotoPlacePoint>> ListInBoundsAsync(PhotoPlaceBounds bounds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var longitude = bounds.CrossesAntimeridian ? "(lon >= $west OR lon <= $east)" : "(lon BETWEEN $west AND $east)";
        await using var command = connection.CreateCommand(
            $"SELECT * FROM ({Shown()}) WHERE lat BETWEEN $south AND $north AND {longitude} ORDER BY shown_date DESC, id;");
        command.AddParameter("$south", bounds.South);
        command.AddParameter("$north", bounds.North);
        command.AddParameter("$west", bounds.West);
        command.AddParameter("$east", bounds.East);
        return await ReadPointsAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// D56: "N photos without a place", the list: the shown photos and videos with no usable place, newest first (their
    /// latitude and longitude are 0 here and mean nothing).
    /// </summary>
    public async Task<IReadOnlyList<PhotoPlacePoint>> ListWithoutPlaceAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $"SELECT id, 0.0, 0.0, shown_date, media_type FROM ({Shown()}) WHERE lat IS NULL ORDER BY shown_date DESC, id;");
        return await ReadPointsAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The version of the map's data: it moves whenever a place or what is shown changes (schema v25 triggers).</summary>
    public async Task<long> GetVersionAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await VersionAsync(connection, null, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<long> VersionAsync(SqliteConnection connection, SqliteTransaction? transaction, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand("SELECT version FROM places_version WHERE id = 1;", transaction);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is long version ? version : 0;
    }

    private static async Task<IReadOnlyList<PhotoPlacePoint>> ReadPointsAsync(SqliteCommand command, CancellationToken cancellationToken)
    {
        var points = new List<PhotoPlacePoint>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            points.Add(Point(reader));
        }

        return points;
    }

    private static PhotoPlacePoint Point(SqliteDataReader reader)
        => new(
            reader.GetString(0),
            reader.GetDouble(1),
            reader.GetDouble(2),
            reader.IsDBNull(3) ? DateTimeOffset.MinValue : ParseDate(reader.GetString(3)),
            string.Equals(reader.GetString(4), "Video", StringComparison.OrdinalIgnoreCase));

    /// <summary>The catalog writes dates as round-trip UTC text ("2014-01-20T18:10:15.0000000Z").</summary>
    private static DateTimeOffset ParseDate(string text)
        => DateTimeOffset.TryParseExact(text, "O", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
            ? date
            : DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out date) ? date : DateTimeOffset.MinValue;
}
