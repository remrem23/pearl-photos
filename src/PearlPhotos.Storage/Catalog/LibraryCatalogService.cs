using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Storage;

public sealed class LibraryCatalogService : ILibraryCatalogService
{
    private const int MaxCatalogLimit = 5000;

    private readonly IDatabaseConnectionFactory connectionFactory;
    private readonly IPerformanceMonitor performanceMonitor;

    public LibraryCatalogService(
        IDatabaseConnectionFactory? connectionFactory = null,
        IPerformanceMonitor? performanceMonitor = null)
    {
        this.connectionFactory = connectionFactory ?? new SqliteConnectionFactory();
        this.performanceMonitor = performanceMonitor ?? NullPerformanceMonitor.Instance;
    }

    public async Task<IReadOnlyList<LibraryAssetView>> ListAssetsAsync(
        LibraryPaths paths,
        LibraryCatalogQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ValidateQuery(query);

        var operationName = string.IsNullOrWhiteSpace(query.SearchText) ? "CatalogQuery" : "SearchQuery";
        using var _ = performanceMonitor.Measure(operationName, DiagnosticModules.Library);
        await using var connection = await OpenConnectionAsync(paths, cancellationToken, query).ConfigureAwait(false);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        // Phase 1: the page's ids straight from the order index (cheap even deep into the library).
        var ids = new List<string>(Math.Min(query.Limit, 1024));
        await using (var idCommand = BuildFilteredIdCommand(connection, query, "a.id"))
        {
            idCommand.CommandText += GetOrderByClause(query) + "\nLIMIT $limit OFFSET $offset;";
            idCommand.AddParameter("$limit", query.Limit);
            idCommand.AddParameter("$offset", query.Offset);
            await using var idReader = await idCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await idReader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                ids.Add(idReader.GetString(0));
            }
        }

        if (ids.Count == 0)
        {
            PerformanceCounters.CatalogQuery(stopwatch.Elapsed);
            return [];
        }

        // Phase 2: the full rows (folder, metadata, thumbnail state, Live Photo) for those ids only. The ids already
        // matched the search; looking it up again would read every match of a broad search a second time.
        await using var command = BuildAssetQueryCommand(connection, query with { Offset = 0, Limit = ids.Count, SearchText = null }, singleAssetId: null);
        command.CommandText = ReplaceFirst(command.CommandText, "WHERE 1 = 1", "WHERE a.id IN (SELECT value FROM json_each($page_ids))");
        command.AddParameter("$page_ids", System.Text.Json.JsonSerializer.Serialize(ids));
        var rows = await ReadAssetViewsAsync(paths, command, cancellationToken).ConfigureAwait(false);
        PerformanceCounters.CatalogQuery(stopwatch.Elapsed);
        return rows;
    }

    private static string ReplaceFirst(string text, string value, string replacement)
    {
        var index = text.IndexOf(value, StringComparison.Ordinal);
        return index < 0 ? throw new InvalidOperationException("Catalog query shape changed.") : text[..index] + replacement + text[(index + value.Length)..];
    }

    /// <summary>T190: the key of the one group of a grid without headers (every page of it joins the same group).</summary>
    public const string HeaderlessKey = "all";

    public async Task<IReadOnlyList<LibraryTimelineGroup>> GetTimelineAsync(
        LibraryPaths paths,
        LibraryCatalogQuery query,
        CancellationToken cancellationToken = default)
    {
        var assets = await ListAssetsAsync(paths, query, cancellationToken).ConfigureAwait(false);
        // A photo belongs to the day it was taken where the computer is (its local date), as the details and the viewer
        // show it; a UTC day would put a photo taken just after local midnight on the day before.
        var zone = query.Zone;
        // T185: sorted by import date, the headers are the days of import (the order the photos are in). T190: Favorites and
        // an open album are one grid without headers, in the chosen order (one group, whatever the order).
        var byImport = ResolveSortMode(query) is LibraryCatalogSortMode.ImportedNewestFirst or LibraryCatalogSortMode.ImportedOldestFirst;
        DateTimeOffset When(LibraryAssetView asset) => byImport ? asset.ImportedAtUtc : asset.DisplayDateUtc;
        if (query.Grouping == LibraryTimelineGrouping.None)
        {
            if (assets.Count == 0)
            {
                return [];
            }

            var first = TimeZoneInfo.ConvertTime(When(assets[0]), zone);
            return [new LibraryTimelineGroup(HeaderlessKey, first.Year, first.Month, first.Day, "", assets.ToList(), IsHeaderless: true)];
        }

        var orderedGroups = assets
            .GroupBy(asset => CatalogLocalTime.DayKey(When(asset), zone))
            .Select(group =>
            {
                var first = TimeZoneInfo.ConvertTime(When(group.First()), zone);
                return new LibraryTimelineGroup(
                    DateKey: group.Key,
                    Year: first.Year,
                    Month: first.Month,
                    Day: first.Day,
                    DisplayLabel: group.Key,
                    Items: group.ToList());
            });

        return IsOldestSort(query)
            ? orderedGroups.OrderBy(group => group.DateKey, StringComparer.Ordinal).ToList()
            : orderedGroups.OrderByDescending(group => group.DateKey, StringComparer.Ordinal).ToList();
    }

    public async Task<IReadOnlyList<LibraryDateTimelineEntry>> GetDateTimelineAsync(
        LibraryPaths paths,
        LibraryCatalogQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ValidateQuery(query);

        using var _ = performanceMonitor.Measure("CatalogDateTimelineQuery", DiagnosticModules.Library);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        await using var connection = await OpenConnectionAsync(paths, cancellationToken, query).ConfigureAwait(false);
        var dateSorted = ResolveSortMode(query) is LibraryCatalogSortMode.NewestFirst or LibraryCatalogSortMode.OldestFirst;
        var zone = query.Zone;

        // One scan, as before: SQL counts per UTC month (per minute on the few days a local month begins), and the months
        // of the person's time zone are made from those counts here (CatalogLocalTime).
        var buckets = await ReadTimelineBucketsAsync(connection, query, dateSorted, zone, cancellationToken).ConfigureAwait(false);
        var entries = dateSorted
            ? MonthsInDateOrder(buckets, zone, ResolveSortMode(query) == LibraryCatalogSortMode.NewestFirst)
            : MonthsByFirstIndex(buckets, zone);
        PerformanceCounters.CatalogQuery(stopwatch.Elapsed);
        return entries;
    }

    /// <summary>Rows of one bucket ("2024-05", or "2024-05-01T23:45" on a local month boundary day): how many, and the first row index.</summary>
    private sealed record TimelineBucket(string Key, long Count, long FirstIndex, long Total);

    /// <summary>
    /// Date-sorted timelines: rows of a local month are contiguous in date order, so start positions are running sums
    /// (no window function over the whole library).
    /// </summary>
    private static IReadOnlyList<LibraryDateTimelineEntry> MonthsInDateOrder(IReadOnlyList<TimelineBucket> buckets, TimeZoneInfo zone, bool newestFirst)
    {
        var grouped = buckets
            .GroupBy(bucket => CatalogLocalTime.MonthOf(bucket.Key, zone))
            .Select(group => (group.Key.Year, group.Key.Month, Count: group.Sum(bucket => bucket.Count)));
        var months = (newestFirst
                ? grouped.OrderByDescending(item => item.Year).ThenByDescending(item => item.Month)
                : grouped.OrderBy(item => item.Year).ThenBy(item => item.Month))
            .ToList();

        var total = months.Sum(item => item.Count);
        var entries = new List<LibraryDateTimelineEntry>(months.Count);
        var start = 0L;
        foreach (var (year, month, count) in months)
        {
            entries.Add(new LibraryDateTimelineEntry(year, month, start, count, total));
            start += count;
        }

        return entries;
    }

    /// <summary>Other sorts: a local month starts at its first row in the grid's order.</summary>
    private static IReadOnlyList<LibraryDateTimelineEntry> MonthsByFirstIndex(IReadOnlyList<TimelineBucket> buckets, TimeZoneInfo zone)
        => buckets
            .GroupBy(bucket => CatalogLocalTime.MonthOf(bucket.Key, zone))
            .Select(group => new LibraryDateTimelineEntry(
                group.Key.Year,
                group.Key.Month,
                group.Min(bucket => bucket.FirstIndex),
                group.Sum(bucket => bucket.Count),
                group.Max(bucket => bucket.Total)))
            .OrderBy(entry => entry.StartIndex)
            .ToList();

    private static async Task<IReadOnlyList<TimelineBucket>> ReadTimelineBucketsAsync(
        SqliteConnection connection,
        LibraryCatalogQuery query,
        bool dateSorted,
        TimeZoneInfo zone,
        CancellationToken cancellationToken)
    {
        var bucket = CatalogLocalTime.BucketSql("display_date", zone);
        await using var command = dateSorted
            ? BuildMonthCountCommand(connection, query, bucket)
            : BuildDateTimelineQueryCommand(connection, query, bucket);
        var buckets = new List<TimelineBucket>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            buckets.Add(new TimelineBucket(reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3)));
        }

        return buckets;
    }

    /// <summary>Date-sorted: counts per bucket from one index-ordered scan, in the grid's order.</summary>
    private static SqliteCommand BuildMonthCountCommand(SqliteConnection connection, LibraryCatalogQuery query, string bucketSql)
    {
        var descending = ResolveSortMode(query) == LibraryCatalogSortMode.NewestFirst;
        var command = connection.CreateCommand();
        var sql = new StringBuilder(
            $$"""
            SELECT {{bucketSql}} AS bucket,
                   COUNT(*) AS item_count,
                   0 AS start_index,
                   0 AS total_count
            FROM (
                SELECT {{LogicalAssetSql.DisplayDate("a")}} AS display_date
                FROM assets a
                LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
                {{(NeedsMetadataJoin(query) ? "LEFT JOIN asset_metadata am ON am.asset_id = a.id" : "")}}
                {{(query.IsLivePhoto is null ? "" : "LEFT JOIN live_photos lp_still ON lp_still.still_asset_id = a.id AND lp_still.status = 'Complete' LEFT JOIN live_photos lp_motion ON lp_motion.motion_asset_id = a.id AND lp_motion.status = 'Complete'")}}
                WHERE 1 = 1
            """);
        sql.AppendLine();
        AppendCatalogFilters(sql, command, query, includeActiveFolderFilter: true);
        sql.AppendLine(")");
        sql.AppendLine("WHERE display_date IS NOT NULL");
        sql.AppendLine($"GROUP BY bucket ORDER BY bucket {(descending ? "DESC" : "ASC")};");
        command.CommandText = sql.ToString();
        return command;
    }

    // The search reads its own index (CatalogSearch), not the metadata: on 100k assets that join alone cost ~370 ms. The
    // camera filter reads the metadata as a set of ids (T08); only the GPS filter needs the row-by-row join.
    private static bool NeedsMetadataJoin(LibraryCatalogQuery query)
        => query.HasGps is not null;

    public async Task<IReadOnlyList<RecentImportView>> ListRecentImportsAsync(
        LibraryPaths paths,
        int limit = 20,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ValidateLimit(limit);

        await using var connection = await OpenConnectionAsync(paths, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $$"""
            SELECT
                s.id,
                s.source_type,
                s.source_name,
                s.source_path,
                s.status,
                s.started_at_utc,
                s.finished_at_utc,
                s.total_found,
                -- Items, not files: the movie of a Live Photo is part of its photo.
                MAX(0, s.imported_count - (
                    SELECT COUNT(*)
                    FROM import_session_items isi
                    INNER JOIN assets a ON a.id = isi.asset_id
                    WHERE isi.session_id = s.id AND isi.status = 'Imported' AND NOT {{LogicalAssetSql.IsVisible("a")}}
                )) AS imported_count,
                s.skipped_duplicates,
                s.error_count
            FROM import_sessions s
            ORDER BY s.started_at_utc DESC, s.id DESC
            LIMIT $limit;
            """);
        command.AddParameter("$limit", limit);

        var sessions = new List<RecentImportView>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            sessions.Add(new RecentImportView(
                SessionId: reader.GetString(reader.GetOrdinal("id")),
                SourceType: reader.GetString(reader.GetOrdinal("source_type")),
                SourceName: GetNullableString(reader, "source_name"),
                SourcePath: GetNullableString(reader, "source_path"),
                Status: Enum.Parse<ImportSessionStatus>(reader.GetString(reader.GetOrdinal("status"))),
                StartedAtUtc: ParseDate(reader.GetString(reader.GetOrdinal("started_at_utc"))),
                FinishedAtUtc: GetNullableDate(reader, "finished_at_utc"),
                TotalFound: reader.GetInt32(reader.GetOrdinal("total_found")),
                ImportedCount: reader.GetInt32(reader.GetOrdinal("imported_count")),
                SkippedDuplicates: reader.GetInt32(reader.GetOrdinal("skipped_duplicates")),
                ErrorCount: reader.GetInt32(reader.GetOrdinal("error_count"))));
        }

        return sessions;
    }

    public async Task<IReadOnlyList<RecentImportView>> ListImportHistoryAsync(
        LibraryPaths paths,
        int limit = 500,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ValidateLimit(limit);

        await using var connection = await OpenConnectionAsync(paths, cancellationToken).ConfigureAwait(false);
        // A scan of an iPhone creates a session with planning counts (its likely duplicates) and status Pending; only an
        // import moves it on. The destination is the library folder of the first item imported (indexed by
        // import_session_items(session_id, status, asset_id)).
        await using var command = connection.CreateCommand(
            $$"""
            SELECT
                s.id,
                s.source_type,
                s.source_name,
                s.source_path,
                s.status,
                s.started_at_utc,
                s.finished_at_utc,
                s.total_found,
                -- Items, not files: the movie of a Live Photo is part of its photo.
                MAX(0, s.imported_count - (
                    SELECT COUNT(*)
                    FROM import_session_items isi
                    INNER JOIN assets a ON a.id = isi.asset_id
                    WHERE isi.session_id = s.id AND isi.status = 'Imported' AND NOT {{LogicalAssetSql.IsVisible("a")}}
                )) AS imported_count,
                s.skipped_duplicates,
                s.error_count,
                (
                    SELECT lf.root_path
                    FROM import_session_items isi_destination
                    INNER JOIN assets a_destination ON a_destination.id = isi_destination.asset_id
                    INNER JOIN library_folders lf ON lf.id = a_destination.storage_folder_id
                    WHERE isi_destination.session_id = s.id AND isi_destination.status = 'Imported'
                    LIMIT 1
                ) AS destination_path
            FROM import_sessions s
            WHERE s.status <> 'Pending'
              AND s.imported_count + s.skipped_duplicates + s.error_count > 0
            ORDER BY s.started_at_utc DESC, s.id DESC
            LIMIT $limit;
            """);
        command.AddParameter("$limit", limit);

        var sessions = new List<RecentImportView>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            sessions.Add(new RecentImportView(
                SessionId: reader.GetString(reader.GetOrdinal("id")),
                SourceType: reader.GetString(reader.GetOrdinal("source_type")),
                SourceName: GetNullableString(reader, "source_name"),
                SourcePath: GetNullableString(reader, "source_path"),
                Status: Enum.Parse<ImportSessionStatus>(reader.GetString(reader.GetOrdinal("status"))),
                StartedAtUtc: ParseDate(reader.GetString(reader.GetOrdinal("started_at_utc"))),
                FinishedAtUtc: GetNullableDate(reader, "finished_at_utc"),
                TotalFound: reader.GetInt32(reader.GetOrdinal("total_found")),
                ImportedCount: reader.GetInt32(reader.GetOrdinal("imported_count")),
                SkippedDuplicates: reader.GetInt32(reader.GetOrdinal("skipped_duplicates")),
                ErrorCount: reader.GetInt32(reader.GetOrdinal("error_count")),
                DestinationPath: GetNullableString(reader, "destination_path")));
        }

        return sessions;
    }

    public async Task<IReadOnlyList<ImportPreviewView>> ListImportPreviewsAsync(
        LibraryPaths paths,
        string importSessionId,
        int limit = 8,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (string.IsNullOrWhiteSpace(importSessionId))
        {
            throw new ArgumentException("Import session id cannot be empty.", nameof(importSessionId));
        }

        ValidateLimit(limit);
        await using var connection = await OpenConnectionAsync(paths, cancellationToken).ConfigureAwait(false);
        // From the session's items (indexed), not through the catalog's display order: an old import is as quick as a new one.
        await using var command = connection.CreateCommand(
            $"""
            SELECT a.id, a.original_filename, a.media_type, ts.small_path, ts.small_status
            FROM import_session_items isi
            INNER JOIN assets a ON a.id = isi.asset_id
            LEFT JOIN thumbnail_status ts ON ts.asset_id = a.id
            WHERE isi.session_id = $session_id
              AND isi.status = 'Imported'
              AND a.is_deleted = 0
              AND a.is_hidden = 0
              AND {LogicalAssetSql.IsVisible("a")}
            ORDER BY isi.rowid
            LIMIT $limit;
            """);
        command.AddParameter("$session_id", importSessionId);
        command.AddParameter("$limit", limit);

        var previews = new List<ImportPreviewView>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            previews.Add(new ImportPreviewView(
                AssetId: reader.GetString(0),
                OriginalFilename: reader.GetString(1),
                MediaType: Enum.TryParse<MediaType>(reader.GetString(2), out var mediaType) ? mediaType : MediaType.Photo,
                SmallThumbnailPath: GetNullableString(reader, "small_path"),
                SmallThumbnailStatus: GetThumbnailStatus(reader, "small_status")));
        }

        return previews;
    }

    public async Task<IReadOnlyList<ImportPreviewView>> ListAssetPreviewsAsync(
        LibraryPaths paths,
        IReadOnlyCollection<string> assetIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(assetIds);
        var previews = new List<ImportPreviewView>();
        if (assetIds.Count == 0)
        {
            return previews;
        }

        await using var connection = await OpenConnectionAsync(paths, cancellationToken).ConfigureAwait(false);
        // In chunks: SQLite limits the number of parameters of one statement.
        foreach (var chunk in assetIds.Distinct(StringComparer.Ordinal).Chunk(400))
        {
            await using var command = connection.CreateCommand();
            var names = new List<string>();
            for (var index = 0; index < chunk.Length; index++)
            {
                names.Add($"$id{index}");
                command.AddParameter($"$id{index}", chunk[index]);
            }

            command.CommandText =
                $"""
                SELECT a.id, a.original_filename, a.media_type, ts.small_path, ts.small_status
                FROM assets a
                LEFT JOIN thumbnail_status ts ON ts.asset_id = a.id
                WHERE a.id IN ({string.Join(", ", names)});
                """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                previews.Add(new ImportPreviewView(
                    AssetId: reader.GetString(0),
                    OriginalFilename: reader.GetString(1),
                    MediaType: Enum.TryParse<MediaType>(reader.GetString(2), out var mediaType) ? mediaType : MediaType.Photo,
                    SmallThumbnailPath: GetNullableString(reader, "small_path"),
                    SmallThumbnailStatus: GetThumbnailStatus(reader, "small_status")));
            }
        }

        return previews;
    }

    public async Task<IReadOnlyList<ImportFailureView>> ListImportFailuresAsync(
        LibraryPaths paths,
        string importSessionId,
        int limit = 200,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (string.IsNullOrWhiteSpace(importSessionId))
        {
            throw new ArgumentException("Import session id cannot be empty.", nameof(importSessionId));
        }

        ValidateLimit(limit);
        await using var connection = await OpenConnectionAsync(paths, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT source_name, error_code, error_message
            FROM import_session_items
            WHERE session_id = $session_id
              AND status = 'Failed'
              -- What an import tried: an iPhone scan marks unreadable items Failed before any import; they were never
              -- importable (folder items have no planning status).
              AND (planning_status IS NULL OR planning_status IN ('New', 'Unknown', 'LikelyExisting'))
            ORDER BY source_name, id
            LIMIT $limit;
            """);
        command.AddParameter("$session_id", importSessionId);
        command.AddParameter("$limit", limit);

        var failures = new List<ImportFailureView>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            failures.Add(new ImportFailureView(
                Filename: reader.GetString(0),
                ErrorCode: GetNullableString(reader, "error_code"),
                ErrorMessage: GetNullableString(reader, "error_message")));
        }

        return failures;
    }

    public Task<IReadOnlyList<LibraryAssetView>> ListAssetsByImportSessionAsync(
        LibraryPaths paths,
        string importSessionId,
        int limit = 200,
        int offset = 0,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(importSessionId))
        {
            throw new ArgumentException("Import session id cannot be empty.", nameof(importSessionId));
        }

        var query = new LibraryCatalogQuery(
            ImportSessionId: importSessionId,
            Limit: limit,
            Offset: offset);
        return ListAssetsAsync(paths, query, cancellationToken);
    }

    public async Task<LibraryAssetView?> GetAssetViewByIdAsync(
        LibraryPaths paths,
        string assetId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (string.IsNullOrWhiteSpace(assetId))
        {
            throw new ArgumentException("Asset id cannot be empty.", nameof(assetId));
        }

        await using var connection = await OpenConnectionAsync(paths, cancellationToken).ConfigureAwait(false);
        await using var command = BuildAssetQueryCommand(
            connection,
            new LibraryCatalogQuery(IncludeDeleted: true, IncludeHidden: true, Limit: 1),
            assetId);
        var rows = await ReadAssetViewsAsync(paths, command, cancellationToken).ConfigureAwait(false);
        return rows.Count == 0 ? null : rows[0];
    }

    public async Task<AssetDetailsView?> GetAssetDetailsAsync(
        LibraryPaths paths,
        string assetId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (string.IsNullOrWhiteSpace(assetId))
        {
            throw new ArgumentException("Asset id cannot be empty.", nameof(assetId));
        }

        await using var connection = await OpenConnectionAsync(paths, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT
                a.id,
                a.media_type,
                a.library_path,
                a.original_filename,
                a.library_filename,
                a.file_size,
                a.taken_at_utc,
                a.imported_at_utc,
                a.modified_at_utc,
                a.width,
                a.height,
                a.duration_ms,
                a.is_favorite,
                a.is_hidden,
                a.is_deleted,
                a.storage_folder_id,
                a.relative_path_within_folder,
                lf.display_name AS library_folder_display_name,
                lf.root_path AS library_folder_root_path,
                lf.kind AS library_folder_kind,
                lf.is_active AS library_folder_is_active,
                am.camera_make,
                am.camera_model,
                am.lens_model,
                am.gps_lat,
                am.gps_lon,
                am.orientation,
                am.format,
                am.iso,
                am.aperture,
                am.shutter_speed,
                am.focal_length,
                am.metadata_source,
                am.metadata_confidence,
                ah.hash_value AS sha256,
                ts.small_status,
                ts.small_error,
                (SELECT dvd.is_complete FROM dvd_movies dvd WHERE dvd.asset_id = a.id) AS dvd_complete,
                ts.medium_status,
                ts.small_path,
                ts.medium_path,
                COALESCE(lp_still.id, lp_motion.id) AS live_photo_id,
                COALESCE(lp_still.status, lp_motion.status) AS live_photo_status,
                COALESCE(lp_still.pairing_confidence_score, lp_motion.pairing_confidence_score) AS live_photo_confidence_score,
                COALESCE(lp_still.pairing_method, lp_motion.pairing_method) AS live_photo_pairing_method,
                COALESCE(lp_still.still_asset_id, lp_motion.still_asset_id) AS live_photo_still_asset_id,
                COALESCE(lp_still.motion_asset_id, lp_motion.motion_asset_id) AS live_photo_motion_asset_id,
                CASE WHEN lp_still.id IS NOT NULL THEN 1 ELSE 0 END AS is_live_photo_still_component,
                CASE WHEN lp_motion.id IS NOT NULL THEN 1 ELSE 0 END AS is_live_photo_motion_component,
                (
                    SELECT COALESCE(ma.duration_ms, lpe.duration_ms)
                    FROM assets ma
                    LEFT JOIN live_photo_evidence lpe ON lpe.asset_id = ma.id
                    WHERE ma.id = lp_still.motion_asset_id
                ) AS live_motion_duration_ms,
                (
                    SELECT isi.session_id
                    FROM import_session_items isi
                    WHERE isi.asset_id = a.id AND isi.status = 'Imported'
                    ORDER BY isi.id
                    LIMIT 1
                ) AS import_session_id,
                (
                    SELECT COALESCE(s.source_name, s.source_path, s.source_type)
                    FROM import_session_items isi_source
                    INNER JOIN import_sessions s ON s.id = isi_source.session_id
                    WHERE isi_source.asset_id = a.id AND isi_source.status = 'Imported'
                    ORDER BY isi_source.id
                    LIMIT 1
                ) AS import_session_source
            FROM assets a
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            LEFT JOIN asset_metadata am ON am.asset_id = a.id
            LEFT JOIN asset_hashes ah ON ah.asset_id = a.id AND ah.hash_type = 'SHA256'
            LEFT JOIN thumbnail_status ts ON ts.asset_id = a.id
            LEFT JOIN live_photos lp_still ON lp_still.still_asset_id = a.id AND lp_still.status = 'Complete'
            LEFT JOIN live_photos lp_motion ON lp_motion.motion_asset_id = a.id AND lp_motion.status = 'Complete'
            WHERE a.id = $asset_id
              AND a.is_deleted = 0
              AND a.source_state <> 'Missing'
              AND (a.storage_folder_id IS NULL OR lf.is_active = 1)
            LIMIT 1;
            """);
        command.AddParameter("$asset_id", assetId);

        // T145: the camera as most of the library writes it.
        var spellings = CameraSpellings.For(command.Connection!, paths.DatabaseFile);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var camera = spellings.Canonical(GetNullableString(reader, "camera_make"), GetNullableString(reader, "camera_model"));

        var relativePath = reader.GetString(reader.GetOrdinal("library_path"));
        var storageFolderId = GetNullableString(reader, "storage_folder_id");
        var relativePathWithinFolder = GetNullableString(reader, "relative_path_within_folder");
        var libraryFolderRootPath = GetNullableString(reader, "library_folder_root_path");
        var libraryFolderKind = GetNullableEnum<LibraryFolderKind>(reader, "library_folder_kind");
        return new AssetDetailsView(
            AssetId: reader.GetString(reader.GetOrdinal("id")),
            MediaType: Enum.Parse<MediaType>(reader.GetString(reader.GetOrdinal("media_type"))),
            OriginalFilename: reader.GetString(reader.GetOrdinal("original_filename")),
            LibraryFilename: reader.GetString(reader.GetOrdinal("library_filename")),
            RelativeLibraryPath: relativePath,
            AbsoluteLibraryPath: ResolveAssetOriginalPath(paths, libraryFolderRootPath, relativePathWithinFolder, relativePath),
            FileSize: reader.GetInt64(reader.GetOrdinal("file_size")),
            ImportedAtUtc: ParseDate(reader.GetString(reader.GetOrdinal("imported_at_utc"))),
            TakenAtUtc: GetNullableDate(reader, "taken_at_utc"),
            ModifiedAtUtc: GetNullableDate(reader, "modified_at_utc"),
            Width: GetNullableInt32(reader, "width"),
            Height: GetNullableInt32(reader, "height"),
            DurationMs: GetNullableInt64(reader, "duration_ms"),
            CameraMake: camera.Make,
            CameraModel: camera.Model,
            LensModel: GetNullableString(reader, "lens_model"),
            GpsLat: GetNullableDouble(reader, "gps_lat"),
            GpsLon: GetNullableDouble(reader, "gps_lon"),
            Orientation: GetNullableString(reader, "orientation"),
            Format: GetNullableString(reader, "format"),
            Iso: GetNullableString(reader, "iso"),
            Aperture: GetNullableString(reader, "aperture"),
            ShutterSpeed: GetNullableString(reader, "shutter_speed"),
            FocalLength: GetNullableString(reader, "focal_length"),
            LivePhotoMotionDurationMs: GetNullableInt64(reader, "live_motion_duration_ms"),
            MetadataSource: GetNullableString(reader, "metadata_source"),
            MetadataConfidence: GetNullableString(reader, "metadata_confidence"),
            Sha256: GetNullableString(reader, "sha256"),
            SmallThumbnailPath: GetNullableString(reader, "small_path"),
            SmallThumbnailStatus: GetThumbnailStatus(reader, "small_status"),
            MediumThumbnailPath: GetNullableString(reader, "medium_path"),
            MediumThumbnailStatus: GetThumbnailStatus(reader, "medium_status"),
            ImportSessionId: GetNullableString(reader, "import_session_id"),
            ImportSessionSource: GetNullableString(reader, "import_session_source"),
            SidecarPath: GetSidecarPath(storageFolderId, relativePathWithinFolder, relativePath),
            IsDeleted: reader.GetInt32(reader.GetOrdinal("is_deleted")) == 1,
            IsHidden: reader.GetInt32(reader.GetOrdinal("is_hidden")) == 1,
            IsFavorite: reader.GetInt32(reader.GetOrdinal("is_favorite")) == 1,
            IsLivePhoto: !string.IsNullOrWhiteSpace(GetNullableString(reader, "live_photo_id")),
            LivePhotoId: GetNullableString(reader, "live_photo_id"),
            LivePhotoStatus: GetNullableEnum<LivePhotoPairingStatus>(reader, "live_photo_status"),
            LivePhotoConfidenceScore: GetNullableInt32(reader, "live_photo_confidence_score"),
            LivePhotoPairingMethod: GetNullableEnum<LivePhotoPairingMethod>(reader, "live_photo_pairing_method"),
            LivePhotoMotionAssetId: GetNullableString(reader, "live_photo_motion_asset_id"),
            LivePhotoStillAssetId: GetNullableString(reader, "live_photo_still_asset_id"),
            IsLivePhotoMotionComponent: GetNullableInt32(reader, "is_live_photo_motion_component") == 1,
            IsLivePhotoStillComponent: GetNullableInt32(reader, "is_live_photo_still_component") == 1,
            StorageFolderId: storageFolderId,
            LibraryFolderDisplayName: GetNullableString(reader, "library_folder_display_name"),
            LibraryFolderRootPath: libraryFolderRootPath,
            LibraryFolderKind: libraryFolderKind,
            RelativePathWithinFolder: relativePathWithinFolder,
            IsLibraryFolderActive: GetNullableInt32(reader, "library_folder_is_active") != 0,
            IsLibraryManagedOriginal: libraryFolderKind is null or LibraryFolderKind.InternalOriginals);
    }

    public async Task<ViewerAssetView?> GetViewerAssetAsync(
        LibraryPaths paths,
        string assetId,
        CancellationToken cancellationToken = default)
    {
        var details = await GetAssetDetailsAsync(paths, assetId, cancellationToken).ConfigureAwait(false);
        return details is null ? null : BuildViewerAssetView(paths, details);
    }

    /// <summary>How many items the viewer's strip shows on each side of the current one (T54).</summary>
    public const int ViewerStripRadius = 60;

    public async Task<ViewerNavigationContext> GetNavigationContextAsync(
        LibraryPaths paths,
        LibraryCatalogQuery query,
        string currentAssetId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (string.IsNullOrWhiteSpace(currentAssetId))
        {
            throw new ArgumentException("Current asset id cannot be empty.", nameof(currentAssetId));
        }

        ValidateQuery(query);
        if (ResolveSortMode(query) is LibraryCatalogSortMode.FilenameAscending or LibraryCatalogSortMode.FilenameDescending)
        {
            return await GetNavigationContextByScanAsync(paths, query, currentAssetId, cancellationToken).ConfigureAwait(false);
        }

        // Date and import-date orders: the neighbours come from the sort index around the current item (keyset),
        // so next/previous costs the same at position 10 and at position 50,000.
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        await using var connection = await OpenConnectionAsync(paths, cancellationToken, query).ConfigureAwait(false);
        var key = await ReadSortKeyAsync(connection, currentAssetId, cancellationToken).ConfigureAwait(false);
        if (key is null)
        {
            return new ViewerNavigationContext(currentAssetId, null, null, 0, 0, BuildQuerySummary(query));
        }

        // The viewer's strip: up to ViewerStripRadius items on each side (the whole collection when it is small, T54).
        var following = await ReadNeighbourIdsAsync(connection, query, key.Value, after: true, limit: ViewerStripRadius, cancellationToken).ConfigureAwait(false);
        var preceding = await ReadNeighbourIdsAsync(connection, query, key.Value, after: false, limit: ViewerStripRadius, cancellationToken).ConfigureAwait(false);
        var position = await CountKeysetAsync(connection, query, key.Value, cancellationToken).ConfigureAwait(false);
        var total = await CountVisibleCachedAsync(paths, connection, query, cancellationToken).ConfigureAwait(false);

        var windowIds = preceding.AsEnumerable().Reverse().Append(currentAssetId).Concat(following).ToList();
        var views = await ListAssetsByIdsAsync(paths, connection, windowIds, cancellationToken).ConfigureAwait(false);
        var visibleItems = windowIds.Select(id => views.TryGetValue(id, out var view) ? view : null).OfType<LibraryAssetView>().ToArray();
        PerformanceCounters.CatalogQuery(stopwatch.Elapsed);
        return new ViewerNavigationContext(
            CurrentAssetId: currentAssetId,
            PreviousAssetId: preceding.FirstOrDefault(),
            NextAssetId: following.FirstOrDefault(),
            TotalCount: (int)Math.Min(int.MaxValue, total),
            CurrentIndex: (int)Math.Min(int.MaxValue, position + 1),
            QuerySummary: BuildQuerySummary(query),
            VisibleItems: visibleItems);
    }

    /// <summary>
    /// Where the photo is in the query's order now (0 is the first), counted on the sort index like the viewer's
    /// position; null when it is not in the catalog. The grid keeps that photo on screen while rows are added and capture
    /// dates move photos (T95).
    /// </summary>
    public async Task<long?> GetPositionAsync(
        LibraryPaths paths,
        LibraryCatalogQuery query,
        string assetId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentException.ThrowIfNullOrWhiteSpace(assetId);
        ValidateQuery(query);
        if (ResolveSortMode(query) is LibraryCatalogSortMode.FilenameAscending or LibraryCatalogSortMode.FilenameDescending)
        {
            var rows = await ListAssetsAsync(paths, query with { Offset = 0, Limit = MaxCatalogLimit }, cancellationToken).ConfigureAwait(false);
            var index = rows.ToList().FindIndex(asset => string.Equals(asset.AssetId, assetId, StringComparison.Ordinal));
            return index < 0 ? null : index;
        }

        await using var connection = await OpenConnectionAsync(paths, cancellationToken, query).ConfigureAwait(false);
        var key = await ReadSortKeyAsync(connection, assetId, cancellationToken).ConfigureAwait(false);
        return key is null ? null : await CountKeysetAsync(connection, query, key.Value, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> ListAssetIdsAsync(
        LibraryPaths paths,
        LibraryCatalogQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ValidateQuery(query);
        await using var connection = await OpenConnectionAsync(paths, cancellationToken, query).ConfigureAwait(false);
        await using var command = BuildFilteredIdCommand(connection, query, "a.id");
        command.CommandText += GetOrderByClause(query) + ";";
        var ids = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    private async Task<ViewerNavigationContext> GetNavigationContextByScanAsync(
        LibraryPaths paths,
        LibraryCatalogQuery query,
        string currentAssetId,
        CancellationToken cancellationToken)
    {
        var navigationQuery = query with
        {
            IncludeLivePhotoComponents = query.IncludeLivePhotoComponents,
            Offset = 0,
            Limit = MaxCatalogLimit
        };
        var rows = await ListAssetsAsync(paths, navigationQuery, cancellationToken).ConfigureAwait(false);
        var index = rows.ToList().FindIndex(asset => string.Equals(asset.AssetId, currentAssetId, StringComparison.Ordinal));
        var previous = index > 0 ? rows[index - 1].AssetId : null;
        var next = index >= 0 && index < rows.Count - 1 ? rows[index + 1].AssetId : null;
        var visibleItems = index < 0
            ? Array.Empty<LibraryAssetView>()
            : rows.Skip(Math.Max(0, index - ViewerStripRadius)).Take((ViewerStripRadius * 2) + 1).ToArray();

        return new ViewerNavigationContext(
            CurrentAssetId: currentAssetId,
            PreviousAssetId: previous,
            NextAssetId: next,
            TotalCount: rows.Count,
            CurrentIndex: index < 0 ? 0 : index + 1,
            QuerySummary: BuildQuerySummary(query),
            VisibleItems: visibleItems);
    }

    private readonly record struct SortKey(string DisplayDate, string ImportedAt, string AssetId);

    private static async Task<SortKey?> ReadSortKeyAsync(SqliteConnection connection, string assetId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand($"SELECT {LogicalAssetSql.DisplayDate("a")}, a.imported_at_utc, a.id FROM assets a WHERE a.id = $id;");
        command.AddParameter("$id", assetId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new SortKey(reader.GetString(0), reader.GetString(1), reader.GetString(2))
            : null;
    }

    /// <summary>
    /// Condition "the row comes after the key in the query's order" (or before it), written as a range on the
    /// leading sort column plus tie-breakers so SQLite can seek in the order index.
    /// </summary>
    private static (string Condition, string Order) KeysetCondition(LibraryCatalogQuery query, bool after)
    {
        var display = LogicalAssetSql.DisplayDate("a");
        var sortMode = ResolveSortMode(query);
        var importedFirst = sortMode is LibraryCatalogSortMode.ImportedNewestFirst or LibraryCatalogSortMode.ImportedOldestFirst;
        var descending = sortMode is LibraryCatalogSortMode.NewestFirst or LibraryCatalogSortMode.ImportedNewestFirst;
        var goesDown = descending == after;
        var (first, firstParam, second, secondParam) = importedFirst
            ? ("a.imported_at_utc", "$key_imported", display, "$key_display")
            : (display, "$key_display", "a.imported_at_utc", "$key_imported");
        var strict = goesDown ? "<" : ">";
        var range = goesDown ? "<=" : ">=";
        var condition = $"AND {first} {range} {firstParam} AND ({first} {strict} {firstParam} OR {second} {strict} {secondParam} OR ({second} = {secondParam} AND a.id {strict} $key_id))";
        var direction = goesDown ? "DESC" : "ASC";
        var order = $"ORDER BY {first} {direction}, {second} {direction}, a.id {direction}";
        return (condition, order);
    }

    private static SqliteCommand BuildFilteredIdCommand(SqliteConnection connection, LibraryCatalogQuery query, string select)
    {
        var command = connection.CreateCommand();
        var sql = new StringBuilder(
            $$"""
            SELECT {{select}}
            FROM assets a
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            {{(NeedsMetadataJoin(query) ? "LEFT JOIN asset_metadata am ON am.asset_id = a.id" : "")}}
            {{(query.IsLivePhoto is null ? "" : "LEFT JOIN live_photos lp_still ON lp_still.still_asset_id = a.id AND lp_still.status = 'Complete' LEFT JOIN live_photos lp_motion ON lp_motion.motion_asset_id = a.id AND lp_motion.status = 'Complete'")}}
            WHERE 1 = 1
            """);
        sql.AppendLine();
        AppendCatalogFilters(sql, command, query, includeActiveFolderFilter: true);
        command.CommandText = sql.ToString();
        return command;
    }

    private static void BindKey(SqliteCommand command, SortKey key)
    {
        command.AddParameter("$key_display", key.DisplayDate);
        command.AddParameter("$key_imported", key.ImportedAt);
        command.AddParameter("$key_id", key.AssetId);
    }

    private static async Task<List<string>> ReadNeighbourIdsAsync(
        SqliteConnection connection,
        LibraryCatalogQuery query,
        SortKey key,
        bool after,
        int limit,
        CancellationToken cancellationToken)
    {
        var (condition, order) = KeysetCondition(query, after);
        await using var command = BuildFilteredIdCommand(connection, query, "a.id");
        command.CommandText += $"{condition}\n{order}\nLIMIT {limit};";
        BindKey(command, key);
        var ids = new List<string>(limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    /// <summary>Number of rows before the key in the query's order (the item's zero-based position).</summary>
    private static async Task<long> CountKeysetAsync(SqliteConnection connection, LibraryCatalogQuery query, SortKey key, CancellationToken cancellationToken)
    {
        var (condition, _) = KeysetCondition(query, after: false);
        await using var command = BuildFilteredIdCommand(connection, query, "COUNT(*)");
        command.CommandText += condition + ";";
        BindKey(command, key);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Count, DateTime AtUtc)> visibleCountCache = new(StringComparer.Ordinal);

    /// <summary>Total rows of the query; cached for a few seconds (it only labels "n of total" in the viewer).</summary>
    private async Task<long> CountVisibleCachedAsync(LibraryPaths paths, SqliteConnection connection, LibraryCatalogQuery query, CancellationToken cancellationToken)
    {
        var cacheKey = paths.DatabaseFile + "|" + (query with { Offset = 0, Limit = 1 });
        if (visibleCountCache.TryGetValue(cacheKey, out var cached) && DateTime.UtcNow - cached.AtUtc < TimeSpan.FromSeconds(10))
        {
            return cached.Count;
        }

        await using var command = BuildFilteredIdCommand(connection, query, "COUNT(*)");
        command.CommandText += ";";
        var count = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
        visibleCountCache[cacheKey] = (count, DateTime.UtcNow);
        return count;
    }

    private static async Task<Dictionary<string, LibraryAssetView>> ListAssetsByIdsAsync(
        LibraryPaths paths,
        SqliteConnection connection,
        IReadOnlyCollection<string> ids,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, LibraryAssetView>(StringComparer.Ordinal);
        foreach (var id in ids.Distinct(StringComparer.Ordinal))
        {
            await using var command = BuildAssetQueryCommand(connection, new LibraryCatalogQuery(Limit: 1, IncludeLivePhotoComponents: true), singleAssetId: id);
            foreach (var view in await ReadAssetViewsAsync(paths, command, cancellationToken).ConfigureAwait(false))
            {
                result[view.AssetId] = view;
            }
        }

        return result;
    }

    public async Task<LibraryCatalogSummary> GetSummaryAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);

        using var _ = performanceMonitor.Measure("CatalogQuery", DiagnosticModules.Library, "summary");
        await using var connection = await OpenConnectionAsync(paths, cancellationToken).ConfigureAwait(false);

        // One pass over the visible catalog instead of one full scan per number.
        await using var visible = connection.CreateCommand(
            $"""
            SELECT
                COUNT(*),
                -- T121: a RAW file is a photo (Home showed photos + videos without the 339 RAW of the owner's folder).
                COALESCE(SUM(CASE WHEN a.media_type IN ('Photo', 'LivePhotoStill', 'Raw') THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN a.media_type IN ('Video', 'LivePhotoMotion') THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN a.media_type = 'Raw' THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN a.is_hidden = 1 THEN 1 ELSE 0 END), 0)
            FROM assets a
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            WHERE a.is_deleted = 0 AND a.source_state <> 'Missing' AND (a.storage_folder_id IS NULL OR lf.is_active = 1)
              AND {LogicalAssetSql.IsVisible("a")};
            """);
        int total, photos, videos, raw, hidden;
        await using (var reader = await visible.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            (total, photos, videos, raw, hidden) = (reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4));
        }

        return new LibraryCatalogSummary(
            TotalAssets: total,
            PhotosCount: photos,
            VideosCount: videos,
            RawCount: raw,
            DeletedCount: await CountAsync(connection, $"SELECT COUNT(*) FROM assets a WHERE a.is_deleted = 1 AND {LogicalAssetSql.IsVisible("a")};", cancellationToken).ConfigureAwait(false),
            HiddenCount: hidden,
            CompletedSmallThumbnailsCount: await CountAsync(connection, "SELECT COUNT(*) FROM thumbnail_status WHERE small_status = 'Completed';", cancellationToken).ConfigureAwait(false),
            CompletedMediumThumbnailsCount: await CountAsync(connection, "SELECT COUNT(*) FROM thumbnail_status WHERE medium_status = 'Completed';", cancellationToken).ConfigureAwait(false),
            RecentImportSessionsCount: await CountAsync(connection, "SELECT COUNT(*) FROM import_sessions;", cancellationToken).ConfigureAwait(false));
    }

    private static SqliteCommand BuildAssetQueryCommand(
        SqliteConnection connection,
        LibraryCatalogQuery query,
        string? singleAssetId)
    {
        var command = connection.CreateCommand();
        var sql = new StringBuilder(
            $$"""
            SELECT
                a.id,
                a.media_type,
                {{LogicalAssetSql.DisplayDate("a")}} AS display_date_utc,
                a.library_path,
                a.original_filename,
                a.library_filename,
                a.file_size,
                a.taken_at_utc,
                a.imported_at_utc,
                a.width,
                a.height,
                a.duration_ms,
                a.is_favorite,
                a.is_hidden,
                a.is_deleted,
                a.storage_folder_id,
                a.relative_path_within_folder,
                lf.display_name AS library_folder_display_name,
                lf.root_path AS library_folder_root_path,
                lf.kind AS library_folder_kind,
                lf.is_active AS library_folder_is_active,
                am.camera_make,
                am.camera_model,
                am.lens_model,
                am.gps_lat,
                am.gps_lon,
                am.orientation,
                am.format,
                am.metadata_source,
                am.metadata_confidence,
                ts.small_status,
                ts.small_error,
                (SELECT dvd.is_complete FROM dvd_movies dvd WHERE dvd.asset_id = a.id) AS dvd_complete,
                ts.medium_status,
                ts.small_path,
                ts.medium_path,
                COALESCE(lp_still.id, lp_motion.id) AS live_photo_id,
                COALESCE(lp_still.status, lp_motion.status) AS live_photo_status,
                COALESCE(lp_still.pairing_confidence_score, lp_motion.pairing_confidence_score) AS live_photo_confidence_score,
                COALESCE(lp_still.still_asset_id, lp_motion.still_asset_id) AS live_photo_still_asset_id,
                COALESCE(lp_still.motion_asset_id, lp_motion.motion_asset_id) AS live_photo_motion_asset_id,
                CASE WHEN lp_still.id IS NOT NULL THEN 1 ELSE 0 END AS is_live_photo_still_component,
                CASE WHEN lp_motion.id IS NOT NULL THEN 1 ELSE 0 END AS is_live_photo_motion_component,
                (
                    SELECT COALESCE(ma.duration_ms, lpe.duration_ms)
                    FROM assets ma
                    LEFT JOIN live_photo_evidence lpe ON lpe.asset_id = ma.id
                    WHERE ma.id = lp_still.motion_asset_id
                ) AS live_motion_duration_ms,
                (
                    SELECT isi.session_id
                    FROM import_session_items isi
                    WHERE isi.asset_id = a.id AND isi.status = 'Imported'
                    ORDER BY isi.id
                    LIMIT 1
                ) AS import_session_id
            FROM assets a
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            LEFT JOIN asset_metadata am ON am.asset_id = a.id
            LEFT JOIN thumbnail_status ts ON ts.asset_id = a.id
            LEFT JOIN live_photos lp_still ON lp_still.still_asset_id = a.id AND lp_still.status = 'Complete'
            LEFT JOIN live_photos lp_motion ON lp_motion.motion_asset_id = a.id AND lp_motion.status = 'Complete'
            WHERE 1 = 1
            """);
        sql.AppendLine();

        if (!query.IncludeDeleted)
        {
            sql.AppendLine("AND a.is_deleted = 0");
            sql.AppendLine("AND a.source_state <> 'Missing'");
        }

        if (!query.IncludeHidden)
        {
            sql.AppendLine("AND a.is_hidden = 0");
        }

        if (singleAssetId is null)
        {
            sql.AppendLine("AND (a.storage_folder_id IS NULL OR lf.is_active = 1)");
        }

        if (singleAssetId is not null)
        {
            sql.AppendLine("AND a.id = $asset_id");
            command.AddParameter("$asset_id", singleAssetId);
        }
        else if (!query.IncludeLivePhotoComponents)
        {
            sql.AppendLine($"AND {LogicalAssetSql.IsVisible("a")}");
        }

        AppendMediaFilter(sql, command, query.MediaType);

        if (!string.IsNullOrWhiteSpace(query.ImportSessionId))
        {
            sql.AppendLine(
                """
                AND EXISTS (
                    SELECT 1
                    FROM import_session_items isi_filter
                    WHERE isi_filter.asset_id = a.id
                      AND isi_filter.session_id = $import_session_id
                      AND isi_filter.status = 'Imported'
                )
                """);
            command.AddParameter("$import_session_id", query.ImportSessionId);
        }

        if (!string.IsNullOrWhiteSpace(query.AlbumId))
        {
            sql.AppendLine(
                """
                AND EXISTS (
                    SELECT 1
                    FROM album_assets album_filter
                    WHERE album_filter.asset_id = a.id
                      AND album_filter.album_id = $album_id
                )
                """);
            command.AddParameter("$album_id", query.AlbumId);
        }

        // T201: the photos of a place on the map, or those without one ("Open all N"): exactly these ids.
        if (query.AssetIds is { } assetIds)
        {
            sql.AppendLine("AND a.id IN (SELECT value FROM json_each($asset_ids))");
            command.AddParameter("$asset_ids", System.Text.Json.JsonSerializer.Serialize(assetIds));
        }

        CatalogSearch.AppendFilter(sql, command, query.SearchText);

        AppendDateRangeFilter(sql, command, query);
        AppendImportedDateRangeFilter(sql, command, query);
        AppendCameraFilter(sql, command, query);
        AppendGpsFilter(sql, query.HasGps);
        AppendFavoriteFilter(sql, command, query.IsFavorite);
        AppendLivePhotoFilter(sql, query.IsLivePhoto);

        AppendSort(sql, query);
        sql.AppendLine("LIMIT $limit OFFSET $offset;");
        command.AddParameter("$limit", query.Limit);
        command.AddParameter("$offset", query.Offset);
        command.CommandText = sql.ToString();
        return command;
    }

    private static SqliteCommand BuildDateTimelineQueryCommand(
        SqliteConnection connection,
        LibraryCatalogQuery query,
        string bucketSql)
    {
        var command = connection.CreateCommand();
        var sql = new StringBuilder(
            $$"""
            WITH ordered_assets AS (
                SELECT
                    {{LogicalAssetSql.DisplayDate("a")}} AS display_date,
                    ROW_NUMBER() OVER ({{GetOrderByClause(query)}}) - 1 AS row_index,
                    COUNT(*) OVER () AS total_count
                FROM assets a
                LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
                LEFT JOIN asset_metadata am ON am.asset_id = a.id
                LEFT JOIN live_photos lp_still ON lp_still.still_asset_id = a.id AND lp_still.status = 'Complete'
                LEFT JOIN live_photos lp_motion ON lp_motion.motion_asset_id = a.id AND lp_motion.status = 'Complete'
                WHERE 1 = 1
            """);
        sql.AppendLine();

        AppendCatalogFilters(sql, command, query, includeActiveFolderFilter: true);
        sql.AppendLine(
            $"""
            )
            SELECT
                {bucketSql} AS bucket,
                COUNT(*) AS item_count,
                MIN(row_index) AS start_index,
                MAX(total_count) AS total_count
            FROM ordered_assets
            WHERE display_date IS NOT NULL
            GROUP BY bucket ORDER BY start_index;
            """);
        command.CommandText = sql.ToString();
        return command;
    }

    private static void AppendCatalogFilters(
        StringBuilder sql,
        SqliteCommand command,
        LibraryCatalogQuery query,
        bool includeActiveFolderFilter)
    {
        if (!query.IncludeDeleted)
        {
            sql.AppendLine("AND a.is_deleted = 0");
            sql.AppendLine("AND a.source_state <> 'Missing'");
        }

        if (!query.IncludeHidden)
        {
            sql.AppendLine("AND a.is_hidden = 0");
        }

        if (includeActiveFolderFilter)
        {
            sql.AppendLine("AND (a.storage_folder_id IS NULL OR lf.is_active = 1)");
        }

        if (!query.IncludeLivePhotoComponents)
        {
            sql.AppendLine($"AND {LogicalAssetSql.IsVisible("a")}");
        }

        AppendMediaFilter(sql, command, query.MediaType);

        if (!string.IsNullOrWhiteSpace(query.ImportSessionId))
        {
            sql.AppendLine(
                """
                AND EXISTS (
                    SELECT 1
                    FROM import_session_items isi_filter
                    WHERE isi_filter.asset_id = a.id
                      AND isi_filter.session_id = $import_session_id
                      AND isi_filter.status = 'Imported'
                )
                """);
            command.AddParameter("$import_session_id", query.ImportSessionId);
        }

        if (!string.IsNullOrWhiteSpace(query.AlbumId))
        {
            sql.AppendLine(
                """
                AND EXISTS (
                    SELECT 1
                    FROM album_assets album_filter
                    WHERE album_filter.asset_id = a.id
                      AND album_filter.album_id = $album_id
                )
                """);
            command.AddParameter("$album_id", query.AlbumId);
        }

        // T201: the photos of a place on the map, or those without one ("Open all N"): exactly these ids.
        if (query.AssetIds is { } assetIds)
        {
            sql.AppendLine("AND a.id IN (SELECT value FROM json_each($asset_ids))");
            command.AddParameter("$asset_ids", System.Text.Json.JsonSerializer.Serialize(assetIds));
        }

        CatalogSearch.AppendFilter(sql, command, query.SearchText);

        AppendDateRangeFilter(sql, command, query);
        AppendImportedDateRangeFilter(sql, command, query);
        AppendCameraFilter(sql, command, query);
        AppendGpsFilter(sql, query.HasGps);
        AppendFavoriteFilter(sql, command, query.IsFavorite);
        AppendLivePhotoFilter(sql, query.IsLivePhoto);
    }

    private static void AppendMediaFilter(StringBuilder sql, SqliteCommand command, MediaType? mediaType)
    {
        if (mediaType is null)
        {
            return;
        }

        switch (mediaType.Value)
        {
            case MediaType.Photo:
                sql.AppendLine("AND a.media_type IN ($media_photo, $media_live_photo_still)");
                command.AddParameter("$media_photo", MediaType.Photo.ToString());
                command.AddParameter("$media_live_photo_still", MediaType.LivePhotoStill.ToString());
                break;
            case MediaType.Video:
                sql.AppendLine("AND a.media_type IN ($media_video, $media_live_photo_motion)");
                command.AddParameter("$media_video", MediaType.Video.ToString());
                command.AddParameter("$media_live_photo_motion", MediaType.LivePhotoMotion.ToString());
                break;
            default:
                sql.AppendLine("AND a.media_type = $media_type");
                command.AddParameter("$media_type", mediaType.Value.ToString());
                break;
        }
    }

    private static void AppendDateRangeFilter(StringBuilder sql, SqliteCommand command, LibraryCatalogQuery query)
    {
        if (query.DateFromUtc is not null)
        {
            sql.AppendLine($"AND {LogicalAssetSql.DisplayDate("a")} >= $date_from_utc");
            command.AddParameter("$date_from_utc", SqliteValue.ToUtcString(query.DateFromUtc.Value));
        }

        if (query.DateToUtc is not null)
        {
            sql.AppendLine($"AND {LogicalAssetSql.DisplayDate("a")} <= $date_to_utc");
            command.AddParameter("$date_to_utc", SqliteValue.ToUtcString(query.DateToUtc.Value));
        }
    }

    private static void AppendImportedDateRangeFilter(StringBuilder sql, SqliteCommand command, LibraryCatalogQuery query)
    {
        if (query.ImportedFromUtc is not null)
        {
            sql.AppendLine("AND a.imported_at_utc >= $imported_from_utc");
            command.AddParameter("$imported_from_utc", SqliteValue.ToUtcString(query.ImportedFromUtc.Value));
        }

        if (query.ImportedToUtc is not null)
        {
            sql.AppendLine("AND a.imported_at_utc <= $imported_to_utc");
            command.AddParameter("$imported_to_utc", SqliteValue.ToUtcString(query.ImportedToUtc.Value));
        }
    }

    /// <summary>
    /// T145: the camera, whatever its case in any alphabet ("Canon" and "CANON", "NIKON CORPORATION" and "Nikon
    /// Corporation", "ЗЕНИТ" and "Зенит" are one camera), compared as the search box compares
    /// (<see cref="CatalogSearch.ContainsFunction"/>). SQLite's NOCASE folds only A–Z.
    /// </summary>
    /// <summary>
    /// The camera, as a set of the matching records' ids read from the metadata alone (T08 at 100k): joined row by row to
    /// every asset, the filter cost the timeline ~650 ms on 100k assets, read as a set ~200 ms. An ASCII camera (almost
    /// all) is matched by SQLite's LIKE, not a call into .NET per row (<see cref="CatalogSearch.ContainsCondition(string, string, string, SqliteCommand)"/>).
    /// </summary>
    private static void AppendCameraFilter(StringBuilder sql, SqliteCommand command, LibraryCatalogQuery query)
    {
        var conditions = new List<string>();
        if (!string.IsNullOrWhiteSpace(query.CameraMake) && string.IsNullOrWhiteSpace(query.CameraModel))
        {
            conditions.Add(CatalogSearch.ContainsCondition(["am_f.camera_make", "am_f.camera_model"], "$camera_make", query.CameraMake.Trim(), command));
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(query.CameraMake))
            {
                conditions.Add(CatalogSearch.ContainsCondition("am_f.camera_make", "$camera_make", query.CameraMake.Trim(), command));
            }

            if (!string.IsNullOrWhiteSpace(query.CameraModel))
            {
                conditions.Add(CatalogSearch.ContainsCondition("am_f.camera_model", "$camera_model", query.CameraModel.Trim(), command));
            }
        }

        if (conditions.Count > 0)
        {
            sql.AppendLine($"AND a.id IN (SELECT am_f.asset_id FROM asset_metadata am_f WHERE {string.Join(" AND ", conditions)})");
        }
    }

    private static void AppendGpsFilter(StringBuilder sql, bool? hasGps)
    {
        if (hasGps is null)
        {
            return;
        }

        sql.AppendLine(hasGps.Value
            ? "AND am.gps_lat IS NOT NULL AND am.gps_lon IS NOT NULL"
            : "AND (am.gps_lat IS NULL OR am.gps_lon IS NULL)");
    }

    private static void AppendFavoriteFilter(StringBuilder sql, SqliteCommand command, bool? isFavorite)
    {
        if (isFavorite is null)
        {
            return;
        }

        sql.AppendLine("AND a.is_favorite = $is_favorite");
        command.AddParameter("$is_favorite", isFavorite.Value ? 1 : 0);
    }

    private static void AppendLivePhotoFilter(StringBuilder sql, bool? isLivePhoto)
    {
        if (isLivePhoto is null)
        {
            return;
        }

        if (isLivePhoto.Value)
        {
            sql.AppendLine("AND COALESCE(lp_still.id, lp_motion.id) IS NOT NULL");
            return;
        }

        sql.AppendLine("AND COALESCE(lp_still.id, lp_motion.id) IS NULL");
    }

    private static void AppendSort(StringBuilder sql, LibraryCatalogQuery query)
    {
        sql.AppendLine(GetOrderByClause(query));
    }

    private static string GetOrderByClause(LibraryCatalogQuery query)
    {
        var sortMode = ResolveSortMode(query);
        return sortMode switch
        {
            LibraryCatalogSortMode.OldestFirst =>
                $"ORDER BY {LogicalAssetSql.DisplayDate("a")} ASC, a.imported_at_utc ASC, a.id ASC",
            LibraryCatalogSortMode.ImportedNewestFirst =>
                $"ORDER BY a.imported_at_utc DESC, {LogicalAssetSql.DisplayDate("a")} DESC, a.id DESC",
            LibraryCatalogSortMode.ImportedOldestFirst =>
                $"ORDER BY a.imported_at_utc ASC, {LogicalAssetSql.DisplayDate("a")} ASC, a.id ASC",
            LibraryCatalogSortMode.FilenameAscending =>
                "ORDER BY a.original_filename COLLATE NOCASE ASC, a.imported_at_utc DESC, a.id ASC",
            LibraryCatalogSortMode.FilenameDescending =>
                "ORDER BY a.original_filename COLLATE NOCASE DESC, a.imported_at_utc DESC, a.id DESC",
            _ =>
                $"ORDER BY {LogicalAssetSql.DisplayDate("a")} DESC, a.imported_at_utc DESC, a.id DESC"
        };
    }

    private static async Task<IReadOnlyList<LibraryAssetView>> ReadAssetViewsAsync(
        LibraryPaths paths,
        SqliteCommand command,
        CancellationToken cancellationToken)
    {
        var rows = new List<LibraryAssetView>();
        // T145: each camera as most of the library writes it.
        var spellings = CameraSpellings.For(command.Connection!, paths.DatabaseFile);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var takenAtUtc = GetNullableDate(reader, "taken_at_utc");
            var camera = spellings.Canonical(GetNullableString(reader, "camera_make"), GetNullableString(reader, "camera_model"));
            var importedAtUtc = ParseDate(reader.GetString(reader.GetOrdinal("imported_at_utc")));
            var relativePath = reader.GetString(reader.GetOrdinal("library_path"));
            var storageFolderId = GetNullableString(reader, "storage_folder_id");
            var relativePathWithinFolder = GetNullableString(reader, "relative_path_within_folder");
            var libraryFolderRootPath = GetNullableString(reader, "library_folder_root_path");
            var libraryFolderKind = GetNullableEnum<LibraryFolderKind>(reader, "library_folder_kind");
            var displayDateUtc = GetNullableDate(reader, "display_date_utc") ?? takenAtUtc ?? importedAtUtc;
            rows.Add(new LibraryAssetView(
                AssetId: reader.GetString(reader.GetOrdinal("id")),
                MediaType: Enum.Parse<MediaType>(reader.GetString(reader.GetOrdinal("media_type"))),
                OriginalFilename: reader.GetString(reader.GetOrdinal("original_filename")),
                LibraryFilename: reader.GetString(reader.GetOrdinal("library_filename")),
                RelativeLibraryPath: relativePath,
                AbsoluteLibraryPath: ResolveAssetOriginalPath(paths, libraryFolderRootPath, relativePathWithinFolder, relativePath),
                FileSize: reader.GetInt64(reader.GetOrdinal("file_size")),
                TakenAtUtc: takenAtUtc,
                ImportedAtUtc: importedAtUtc,
                Width: GetNullableInt32(reader, "width"),
                Height: GetNullableInt32(reader, "height"),
                DurationMs: GetNullableInt64(reader, "duration_ms"),
                CameraMake: camera.Make,
                CameraModel: camera.Model,
                LensModel: GetNullableString(reader, "lens_model"),
                GpsLat: GetNullableDouble(reader, "gps_lat"),
                GpsLon: GetNullableDouble(reader, "gps_lon"),
                Orientation: GetNullableString(reader, "orientation"),
                Format: GetNullableString(reader, "format"),
                MetadataSource: GetNullableString(reader, "metadata_source"),
                MetadataConfidence: GetNullableString(reader, "metadata_confidence"),
                IsFavorite: reader.GetInt32(reader.GetOrdinal("is_favorite")) == 1,
                IsHidden: reader.GetInt32(reader.GetOrdinal("is_hidden")) == 1,
                IsDeleted: reader.GetInt32(reader.GetOrdinal("is_deleted")) == 1,
                SmallThumbnailPath: GetNullableString(reader, "small_path"),
                SmallThumbnailStatus: GetThumbnailStatus(reader, "small_status"),
                MediumThumbnailPath: GetNullableString(reader, "medium_path"),
                MediumThumbnailStatus: GetThumbnailStatus(reader, "medium_status"),
                ImportSessionId: GetNullableString(reader, "import_session_id"),
                DisplayDateUtc: displayDateUtc,
                IsLivePhoto: !string.IsNullOrWhiteSpace(GetNullableString(reader, "live_photo_id")),
                LivePhotoId: GetNullableString(reader, "live_photo_id"),
                LivePhotoStatus: GetNullableEnum<LivePhotoPairingStatus>(reader, "live_photo_status"),
                LivePhotoConfidenceScore: GetNullableInt32(reader, "live_photo_confidence_score"),
                LivePhotoMotionAssetId: GetNullableString(reader, "live_photo_motion_asset_id"),
                LivePhotoStillAssetId: GetNullableString(reader, "live_photo_still_asset_id"),
                IsLivePhotoMotionComponent: GetNullableInt32(reader, "is_live_photo_motion_component") == 1,
                IsLivePhotoStillComponent: GetNullableInt32(reader, "is_live_photo_still_component") == 1,
                StorageFolderId: storageFolderId,
                LibraryFolderDisplayName: GetNullableString(reader, "library_folder_display_name"),
                LibraryFolderRootPath: libraryFolderRootPath,
                LibraryFolderKind: libraryFolderKind,
                RelativePathWithinFolder: relativePathWithinFolder,
                IsLibraryFolderActive: GetNullableInt32(reader, "library_folder_is_active") != 0,
                IsLibraryManagedOriginal: libraryFolderKind is null or LibraryFolderKind.InternalOriginals,
                SmallThumbnailError: OptionalString(reader, "small_error"),
                IsDvdMovie: OptionalInt(reader, "dvd_complete") is not null,
                IsDvdIncomplete: OptionalInt(reader, "dvd_complete") == 0));
        }

        return rows;
    }

    /// <summary>A column some of the queries that build asset views select (T130: the preview's error); null when absent.</summary>
    private static string? OptionalString(SqliteDataReader reader, string name)
        => OptionalOrdinal(reader, name) is { } index && !reader.IsDBNull(index) ? reader.GetString(index) : null;

    /// <summary>A column only some of the queries that build asset views select (T100: a DVD movie's state); null when absent or empty.</summary>
    private static int? OptionalInt(SqliteDataReader reader, string name)
        => OptionalOrdinal(reader, name) is { } index && !reader.IsDBNull(index) ? reader.GetInt32(index) : null;

    private static int? OptionalOrdinal(SqliteDataReader reader, string name)
    {
        for (var index = 0; index < reader.FieldCount; index++)
        {
            if (string.Equals(reader.GetName(index), name, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return null;
    }

    private static ViewerAssetView BuildViewerAssetView(LibraryPaths paths, AssetDetailsView details)
    {
        var mode = DetermineViewerMode(details, out var unsupportedReason);
        var absolutePath = details.AbsoluteLibraryPath;
        var missingOriginal = string.IsNullOrWhiteSpace(absolutePath) || !File.Exists(absolutePath);
        if (missingOriginal)
        {
            mode = ViewerMode.Missing;
            unsupportedReason = Strings.Storage_ViewerOriginalMissing;
        }

        return new ViewerAssetView(
            AssetId: details.AssetId,
            MediaType: details.MediaType,
            OriginalFilename: details.OriginalFilename,
            LibraryFilename: details.LibraryFilename,
            RelativeLibraryPath: details.RelativeLibraryPath,
            AbsoluteLibraryPath: absolutePath,
            FileSize: details.FileSize,
            TakenAtUtc: details.TakenAtUtc,
            ImportedAtUtc: details.ImportedAtUtc,
            Width: details.Width,
            Height: details.Height,
            DurationMs: details.DurationMs,
            Orientation: details.Orientation,
            IsFavorite: details.IsFavorite,
            SmallThumbnailPath: ResolveOptionalExistingPath(paths, details.SmallThumbnailPath),
            MediumThumbnailPath: ResolveOptionalExistingPath(paths, details.MediumThumbnailPath),
            IsLivePhoto: details.IsLivePhoto,
            LivePhotoId: details.LivePhotoId,
            LivePhotoStatus: details.LivePhotoStatus,
            LivePhotoMotionAssetId: details.LivePhotoMotionAssetId,
            LivePhotoStillAssetId: details.LivePhotoStillAssetId,
            IsLivePhotoMotionComponent: details.IsLivePhotoMotionComponent,
            IsLivePhotoStillComponent: details.IsLivePhotoStillComponent,
            ViewerMode: mode,
            CanLoadOriginal: !missingOriginal && mode is ViewerMode.Photo or ViewerMode.Video or ViewerMode.LivePhoto,
            MissingOriginal: missingOriginal,
            UnsupportedReason: unsupportedReason,
            CameraMake: details.CameraMake,
            CameraModel: details.CameraModel,
            LensModel: details.LensModel,
            Format: details.Format,
            MetadataConfidence: details.MetadataConfidence,
            Iso: details.Iso,
            Aperture: details.Aperture,
            ShutterSpeed: details.ShutterSpeed,
            FocalLength: details.FocalLength,
            // T201: the place, for the viewer's "Show on the map".
            GpsLat: details.GpsLat,
            GpsLon: details.GpsLon);
    }

    private static ViewerMode DetermineViewerMode(AssetDetailsView details, out string? unsupportedReason)
    {
        unsupportedReason = null;
        var extension = Path.GetExtension(details.LibraryFilename);

        if (details.IsLivePhoto && details.IsLivePhotoStillComponent && details.LivePhotoStatus == LivePhotoPairingStatus.Complete)
        {
            return ViewerMode.LivePhoto;
        }

        if (details.MediaType is MediaType.Photo or MediaType.LivePhotoStill)
        {
            // A photo with a movie extension is an image saved as ".MOV" and cataloged by its content; the viewer
            // shows it from its thumbnail, as it does for HEIC.
            if (IsSupportedStillPreviewExtension(extension) || MediaContentSniffer.IsVideoExtension(extension))
            {
                return ViewerMode.Photo;
            }

            unsupportedReason = Strings.Storage_ViewerPhotoFormat;
            return ViewerMode.Unsupported;
        }

        if (details.MediaType is MediaType.Video or MediaType.LivePhotoMotion)
        {
            if (IsSupportedVideoPreviewExtension(extension))
            {
                return ViewerMode.Video;
            }

            unsupportedReason = Strings.Storage_ViewerVideoFormat;
            return ViewerMode.Unsupported;
        }

        if (details.MediaType == MediaType.Raw && extension is not null && extension.Equals(".arw", StringComparison.OrdinalIgnoreCase))
        {
            // T99: Sony RAW is shown whole, decoded as its thumbnail is.
            return ViewerMode.Photo;
        }

        unsupportedReason = details.MediaType == MediaType.Raw
            ? Strings.Storage_ViewerRaw
            : Strings.Storage_ViewerMediaType;
        return ViewerMode.Unsupported;
    }

    private static bool IsSupportedStillPreviewExtension(string? extension)
        => extension is not null
           && (extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".tif", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".tiff", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".heic", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".heif", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".avif", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".gif", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Played by Windows' own player. T99: the older formats too; one Windows cannot decode says so in the viewer and
    /// offers another program, instead of the viewer refusing it.
    /// </summary>
    private static readonly HashSet<string> PlayableVideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".m4v", ".3gp", ".vob", ".mpg", ".mpeg", ".avi", ".wmv", ".mkv", ".webm"
    };

    private static bool IsSupportedVideoPreviewExtension(string? extension)
        => extension is not null && PlayableVideoExtensions.Contains(extension);

    private static string BuildQuerySummary(LibraryCatalogQuery query)
    {
        var parts = new List<string>();
        if (query.MediaType is not null)
        {
            parts.Add($"media={query.MediaType}");
        }

        if (!string.IsNullOrWhiteSpace(query.SearchText))
        {
            parts.Add($"search=\"{query.SearchText.Trim()}\"");
        }

        if (!string.IsNullOrWhiteSpace(query.ImportSessionId))
        {
            parts.Add($"import_session={query.ImportSessionId}");
        }

        if (query.DateFromUtc is not null || query.DateToUtc is not null)
        {
            parts.Add($"date={FormatOptionalDate(query.DateFromUtc)}..{FormatOptionalDate(query.DateToUtc)}");
        }

        if (query.ImportedFromUtc is not null || query.ImportedToUtc is not null)
        {
            parts.Add($"imported={FormatOptionalDate(query.ImportedFromUtc)}..{FormatOptionalDate(query.ImportedToUtc)}");
        }

        if (!string.IsNullOrWhiteSpace(query.CameraMake))
        {
            parts.Add($"camera={query.CameraMake.Trim()}");
        }

        if (!string.IsNullOrWhiteSpace(query.CameraModel))
        {
            parts.Add($"model={query.CameraModel.Trim()}");
        }

        if (query.HasGps is not null)
        {
            parts.Add(query.HasGps.Value ? "gps" : "no gps");
        }

        if (query.IsFavorite is not null)
        {
            parts.Add(query.IsFavorite.Value ? "favorites" : "not favorite");
        }

        if (query.IsLivePhoto is not null)
        {
            parts.Add(query.IsLivePhoto.Value ? "live photos" : "not live");
        }

        parts.Add(ResolveSortMode(query).ToString());
        return string.Join(", ", parts);
    }

    private static string FormatOptionalDate(DateTimeOffset? value)
        => value is null ? "-" : value.Value.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string? ResolveOptionalExistingPath(LibraryPaths paths, string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return null;
        }

        var absolute = ResolveLibraryPath(paths, relativePath);
        return absolute is not null && File.Exists(absolute) ? absolute : null;
    }

    private static string? ResolveAssetOriginalPath(
        LibraryPaths paths,
        string? storageRootPath,
        string? relativePathWithinFolder,
        string relativeLibraryPath)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(storageRootPath)
                && !string.IsNullOrWhiteSpace(relativePathWithinFolder))
            {
                var storageRoot = AssetOriginalPathResolver.ResolveStorageRoot(paths, storageRootPath);
                return AssetOriginalPathResolver.ResolveInsideDirectory(storageRoot, relativePathWithinFolder);
            }

            return ResolveLibraryPath(paths, relativeLibraryPath);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <param name="query">A query with a search: assets not yet in the search index are added to it first.</param>
    private async Task<SqliteConnection> OpenConnectionAsync(LibraryPaths paths, CancellationToken cancellationToken, LibraryCatalogQuery? query = null)
    {
        var connection = connectionFactory.CreateConnection(paths);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        CatalogSearch.Register(connection);
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys = ON; " + SqliteCommandExtensions.BusyTimeoutPragma;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (CatalogSearch.Normalize(query?.SearchText) is not null)
        {
            try
            {
                await CatalogSearch.CatchUpAsync(connection, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (SqliteException ex) when (StorageErrors.IsCatalogBusy(ex))
            {
                // Another write holds the catalog: search what is indexed; the walk indexes its new files at its end.
            }
        }

        return connection;
    }

    private static async Task<int> CountAsync(SqliteConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private static string? ResolveLibraryPath(LibraryPaths paths, string relativePath)
    {
        var absolute = Path.GetFullPath(Path.Combine(paths.Root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        var root = Path.GetFullPath(paths.Root);
        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        return absolute.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase) ? absolute : null;
    }

    private static string GetSidecarPath(
        string? storageFolderId,
        string? relativePathWithinFolder,
        string relativeLibraryPath)
    {
        if (!string.IsNullOrWhiteSpace(storageFolderId)
            && !string.Equals(storageFolderId, LibraryFolderRepository.InternalOriginalsFolderId, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(relativePathWithinFolder))
        {
            return $"Sidecars/LibraryFolders/{storageFolderId}/{relativePathWithinFolder.Replace('\\', '/')}.json";
        }

        const string originalsPrefix = "Originals/";
        var normalized = relativeLibraryPath.Replace('\\', '/');
        return normalized.StartsWith(originalsPrefix, StringComparison.OrdinalIgnoreCase)
            ? $"Sidecars/{normalized[originalsPrefix.Length..]}.json"
            : $"Sidecars/{normalized}.json";
    }

    private static DateTimeOffset ParseDate(string value)
        => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static DateTimeOffset? GetNullableDate(SqliteDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : ParseDate(reader.GetString(ordinal));
    }

    private static string? GetNullableString(SqliteDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    private static int? GetNullableInt32(SqliteDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);
    }

    private static long? GetNullableInt64(SqliteDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetInt64(ordinal);
    }

    private static double? GetNullableDouble(SqliteDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal);
    }

    private static TEnum? GetNullableEnum<TEnum>(SqliteDataReader reader, string column)
        where TEnum : struct
    {
        var value = GetNullableString(reader, column);
        return Enum.TryParse<TEnum>(value, out var parsed) ? parsed : null;
    }

    private static ThumbnailStatus GetThumbnailStatus(SqliteDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal)
            ? ThumbnailStatus.Pending
            : Enum.Parse<ThumbnailStatus>(reader.GetString(ordinal));
    }

    private static void ValidateQuery(LibraryCatalogQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidateLimit(query.Limit);
        if (query.Offset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(query), "Catalog query offset cannot be negative.");
        }

        if (query.DateFromUtc is not null && query.DateToUtc is not null && query.DateFromUtc > query.DateToUtc)
        {
            throw new ArgumentOutOfRangeException(nameof(query), "Catalog query date range is invalid.");
        }

        if (query.ImportedFromUtc is not null && query.ImportedToUtc is not null && query.ImportedFromUtc > query.ImportedToUtc)
        {
            throw new ArgumentOutOfRangeException(nameof(query), "Catalog query imported date range is invalid.");
        }
    }

    private static void ValidateLimit(int limit)
    {
        if (limit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Limit must be greater than zero.");
        }

        if (limit > MaxCatalogLimit)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), $"Limit cannot exceed {MaxCatalogLimit} for bounded catalog queries.");
        }
    }

    private static LibraryCatalogSortMode ResolveSortMode(LibraryCatalogQuery query)
        => query.SortMode == LibraryCatalogSortMode.NewestFirst && !query.OrderDescending
            ? LibraryCatalogSortMode.OldestFirst
            : query.SortMode;

    private static bool IsOldestSort(LibraryCatalogQuery query)
        => ResolveSortMode(query) is LibraryCatalogSortMode.OldestFirst or LibraryCatalogSortMode.ImportedOldestFirst;
}
