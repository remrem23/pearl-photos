using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public sealed class DiagnosticService : IDiagnosticService
{
    private readonly IDatabaseConnectionFactory connectionFactory;
    private static readonly string[] SlowOperationCodes =
    [
        DiagnosticEventCodes.PerformanceSlowOperation,
        DiagnosticEventCodes.PerformanceBudgetWarning,
        DiagnosticEventCodes.CatalogQuerySlow,
        DiagnosticEventCodes.SearchQuerySlow,
        DiagnosticEventCodes.ThumbnailJobSlow,
        DiagnosticEventCodes.ImportScanSlow,
        DiagnosticEventCodes.ViewerOpenSlow
    ];

    /// <summary>T130: at most this many files whose preview or details failed are listed in a report.</summary>
    public const int PreviewFailureLimit = 5000;

    public DiagnosticService(IDatabaseConnectionFactory? connectionFactory = null)
    {
        this.connectionFactory = connectionFactory ?? new SqliteConnectionFactory();
    }

    public async Task<DiagnosticSummaryView> GetSummaryAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var repository = new DiagnosticEventRepository(paths, connectionFactory);
        await using var connection = await OpenConnectionAsync(paths, cancellationToken).ConfigureAwait(false);
        var lastErrorAtUtc = await GetLastErrorAtUtcAsync(connection, cancellationToken).ConfigureAwait(false);
        var lastImportSessionId = await GetLastImportSessionIdAsync(connection, cancellationToken).ConfigureAwait(false);

        return new DiagnosticSummaryView(
            TotalEvents: await CountAsync(connection, "SELECT COUNT(*) FROM diagnostic_events;", cancellationToken).ConfigureAwait(false),
            InfoCount: await repository.CountBySeverityAsync(DiagnosticSeverity.Info, cancellationToken).ConfigureAwait(false),
            WarningCount: await repository.CountBySeverityAsync(DiagnosticSeverity.Warning, cancellationToken).ConfigureAwait(false),
            ErrorCount: await repository.CountBySeverityAsync(DiagnosticSeverity.Error, cancellationToken).ConfigureAwait(false),
            FailedJobsCount: await CountAsync(connection, "SELECT COUNT(*) FROM jobs WHERE status = 'Failed';", cancellationToken).ConfigureAwait(false),
            PendingJobsCount: await CountAsync(connection, "SELECT COUNT(*) FROM jobs WHERE status IN ('Pending', 'Retrying');", cancellationToken).ConfigureAwait(false),
            FailedThumbnailCount: await CountAsync(connection, "SELECT COUNT(*) FROM thumbnail_status WHERE small_status IN ('Failed', 'Unsupported') OR medium_status IN ('Failed', 'Unsupported');", cancellationToken).ConfigureAwait(false),
            MetadataPendingCount: await CountAsync(connection, "SELECT COUNT(*) FROM jobs WHERE job_type = 'ExtractMetadata' AND status IN ('Pending', 'Retrying');", cancellationToken).ConfigureAwait(false),
            LastErrorAtUtc: lastErrorAtUtc,
            LastImportSessionId: lastImportSessionId,
            DatabasePath: paths.DatabaseFile,
            LibraryPath: paths.Root,
            AssetCount: await CountAsync(connection, "SELECT COUNT(*) FROM assets;", cancellationToken).ConfigureAwait(false),
            // Thumbnail work lives in thumbnail_status (the thumbnail service), not in the jobs table.
            PendingThumbnailCount: await CountAsync(
                connection,
                $"SELECT COUNT(*) FROM thumbnail_status t JOIN assets a ON a.id = t.asset_id WHERE t.small_status IN ('Pending', 'Running') AND a.is_deleted = 0 AND a.source_state <> 'Missing' AND {LogicalAssetSql.IsVisible("a")};",
                cancellationToken).ConfigureAwait(false));
    }

    public async Task<PerformanceSummaryView> GetPerformanceSummaryAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);

        await using var connection = await OpenConnectionAsync(paths, cancellationToken).ConfigureAwait(false);
        return new PerformanceSummaryView(
            LibraryAssetCount: await CountAsync(connection, "SELECT COUNT(*) FROM assets;", cancellationToken).ConfigureAwait(false),
            DatabaseSizeBytes: File.Exists(paths.DatabaseFile) ? new FileInfo(paths.DatabaseFile).Length : 0,
            ThumbnailCacheSizeBytes: Directory.Exists(paths.ThumbnailCache) ? GetDirectorySize(paths.ThumbnailCache, cancellationToken) : 0,
            PendingJobsCount: await CountAsync(connection, "SELECT COUNT(*) FROM jobs WHERE status IN ('Pending', 'Retrying');", cancellationToken).ConfigureAwait(false),
            FailedJobsCount: await CountAsync(connection, "SELECT COUNT(*) FROM jobs WHERE status = 'Failed';", cancellationToken).ConfigureAwait(false),
            SlowOperationCount: await CountSlowOperationsAsync(connection, cancellationToken).ConfigureAwait(false),
            LastCatalogQueryMs: await GetLastDurationMsAsync(connection, DiagnosticEventCodes.CatalogQuerySlow, cancellationToken).ConfigureAwait(false),
            LastSearchQueryMs: await GetLastDurationMsAsync(connection, DiagnosticEventCodes.SearchQuerySlow, cancellationToken).ConfigureAwait(false),
            AverageThumbnailJobMs: await GetAverageDurationMsAsync(connection, DiagnosticEventCodes.ThumbnailJobSlow, cancellationToken).ConfigureAwait(false),
            LastImportScanMs: await GetLastDurationMsAsync(connection, DiagnosticEventCodes.ImportScanSlow, cancellationToken).ConfigureAwait(false));
    }

    public async Task<IReadOnlyList<DiagnosticEventView>> ListRecentAsync(
        LibraryPaths paths,
        int limit = 200,
        CancellationToken cancellationToken = default)
    {
        ValidateLimit(limit);
        var events = await new DiagnosticEventRepository(paths, connectionFactory)
            .ListRecentAsync(limit, cancellationToken)
            .ConfigureAwait(false);
        return events.Select(ToView).ToList();
    }

    public async Task<IReadOnlyList<DiagnosticEventView>> ListErrorsAsync(
        LibraryPaths paths,
        int limit = 200,
        CancellationToken cancellationToken = default)
    {
        ValidateLimit(limit);
        var events = await new DiagnosticEventRepository(paths, connectionFactory)
            .ListBySeverityAsync(DiagnosticSeverity.Error, limit, cancellationToken)
            .ConfigureAwait(false);
        return events.Select(ToView).ToList();
    }

    public async Task<string> ExportReportAsync(
        LibraryPaths paths,
        DiagnosticExportOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        Directory.CreateDirectory(paths.Logs);

        var now = DateTimeOffset.UtcNow;
        var summary = await GetSummaryAsync(paths, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<DiagnosticEventView> recentEvents = options.IncludeRecentEvents
            ? await ListRecentAsync(paths, limit: 200, cancellationToken).ConfigureAwait(false)
            : [];
        IReadOnlyList<Job> failedJobs = options.IncludeJobStats
            ? await GetFailedJobsAsync(paths, cancellationToken).ConfigureAwait(false)
            : [];
        // T130: the files whose preview or details failed, by signature and reason (no names, no pictures).
        IReadOnlyList<PreviewFailureRow> previewFailures = options.IncludeJobStats
            ? await new PreviewFailureList(paths, connectionFactory).ListAsync(PreviewFailureLimit, cancellationToken).ConfigureAwait(false)
            : [];

        var report = new
        {
            ReportType = "Pearl Photos Local Diagnostic Report",
            GeneratedAtUtc = now,
            AppVersion = GetAppVersion(),
            Privacy = new
            {
                Uploads = "No diagnostics are uploaded by Pearl Photos.",
                IncludesFilePaths = options.IncludeFilePaths,
                Excludes = "Original media, thumbnails, raw metadata dumps, and private derived data."
            },
            Library = options.IncludeLibraryStats
                ? new
                {
                    Path = options.IncludeFilePaths ? summary.LibraryPath : null,
                    DatabasePath = options.IncludeFilePaths ? summary.DatabasePath : null,
                    summary.AssetCount,
                    summary.TotalEvents,
                    summary.InfoCount,
                    summary.WarningCount,
                    summary.ErrorCount,
                    summary.PendingJobsCount,
                    summary.FailedJobsCount,
                    summary.FailedThumbnailCount,
                    summary.PendingThumbnailCount,
                    summary.MetadataPendingCount,
                    summary.LastErrorAtUtc,
                    summary.LastImportSessionId
                }
                : null,
            RecentEvents = recentEvents.Select(@event => new
            {
                @event.CreatedAtUtc,
                Severity = @event.Severity.ToString(),
                @event.Module,
                @event.EventCode,
                Message = Redact(@event.Message, options),
                AssetId = ShortId(@event.AssetId),
                @event.OperationId,
                Recommendation = Redact(@event.Recommendation, options)
            }),
            PreviewFailures = new
            {
                Listed = previewFailures.Count,
                Limit = PreviewFailureLimit,
                Files = previewFailures.Select(row => new
                {
                    row.AssetId,
                    row.MediaType,
                    row.Extension,
                    row.SizeBytes,
                    FirstBytes = row.Header,
                    row.PreviewStatus,
                    row.PreviewReason,
                    DetailsError = Redact(row.DetailsError, options)
                })
            },
            FailedJobs = failedJobs.Select(job => new
            {
                job.Id,
                job.JobType,
                AssetId = ShortId(job.AssetId),
                Status = job.Status.ToString(),
                job.AttemptCount,
                LastError = Redact(job.LastError, options),
                job.UpdatedAtUtc
            })
        };

        var fileName = $"diagnostic_report_{now.UtcDateTime.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)}.json";
        var reportPath = Path.Combine(paths.Logs, fileName);
        await File.WriteAllTextAsync(
            reportPath,
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }),
            cancellationToken).ConfigureAwait(false);
        return reportPath;
    }

    /// <summary>
    /// Without folder paths (the default), a path inside an event message or a job's error is written as [path]: a
    /// drive path (C:\...) or a network path (\\server\...), up to the next quote or line end.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex PathPattern = new(
        @"(?:[A-Za-z]:[\\/]|\\\\)[^""'\r\n<>|]*",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    internal static string? Redact(string? text, DiagnosticExportOptions options)
        => options.IncludeFilePaths || string.IsNullOrEmpty(text) ? text : PathPattern.Replace(text, "[path]");

    private async Task<SqliteConnection> OpenConnectionAsync(LibraryPaths paths, CancellationToken cancellationToken)
    {
        var connection = connectionFactory.CreateConnection(paths);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys = ON; " + SqliteCommandExtensions.BusyTimeoutPragma;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private static async Task<int> CountAsync(SqliteConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private static async Task<int> CountSlowOperationsAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand(
            $"""
            SELECT COUNT(*)
            FROM diagnostic_events
            WHERE event_code IN ({string.Join(", ", SlowOperationCodes.Select((_, index) => $"$code{index}"))});
            """);
        for (var index = 0; index < SlowOperationCodes.Length; index++)
        {
            command.AddParameter($"$code{index}", SlowOperationCodes[index]);
        }

        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private static async Task<long?> GetLastDurationMsAsync(
        SqliteConnection connection,
        string eventCode,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand(
            """
            SELECT message
            FROM diagnostic_events
            WHERE event_code = $event_code
            ORDER BY created_at_utc DESC, id DESC
            LIMIT 1;
            """);
        command.AddParameter("$event_code", eventCode);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return TryParseDurationMs(Convert.ToString(value, CultureInfo.InvariantCulture), out var durationMs)
            ? durationMs
            : null;
    }

    private static async Task<long?> GetAverageDurationMsAsync(
        SqliteConnection connection,
        string eventCode,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand(
            """
            SELECT message
            FROM diagnostic_events
            WHERE event_code = $event_code
            ORDER BY created_at_utc DESC, id DESC
            LIMIT 100;
            """);
        command.AddParameter("$event_code", eventCode);

        var durations = new List<long>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (TryParseDurationMs(reader.GetString(0), out var durationMs))
            {
                durations.Add(durationMs);
            }
        }

        return durations.Count == 0 ? null : Convert.ToInt64(durations.Average());
    }

    private static bool TryParseDurationMs(string? message, out long durationMs)
    {
        durationMs = 0;
        if (string.IsNullOrWhiteSpace(message))
        {
            return false;
        }

        var tookIndex = message.IndexOf(" took ", StringComparison.Ordinal);
        var msIndex = message.IndexOf(" ms", StringComparison.Ordinal);
        if (tookIndex < 0 || msIndex <= tookIndex)
        {
            return false;
        }

        var durationText = message[(tookIndex + " took ".Length)..msIndex];
        return long.TryParse(durationText, NumberStyles.Integer, CultureInfo.InvariantCulture, out durationMs);
    }

    private static long GetDirectorySize(string path, CancellationToken cancellationToken)
    {
        try
        {
            return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                .TakeWhile(_ => !cancellationToken.IsCancellationRequested)
                .Sum(file =>
                {
                    try
                    {
                        return new FileInfo(file).Length;
                    }
                    catch (IOException)
                    {
                        return 0;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        return 0;
                    }
                });
        }
        catch (DirectoryNotFoundException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static async Task<DateTimeOffset?> GetLastErrorAtUtcAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand(
            """
            SELECT created_at_utc
            FROM diagnostic_events
            WHERE severity = 'Error'
            ORDER BY created_at_utc DESC, id
            LIMIT 1;
            """);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null || value is DBNull
            ? null
            : SqliteValue.ParseDate(Convert.ToString(value, CultureInfo.InvariantCulture)!);
    }

    private static async Task<string?> GetLastImportSessionIdAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand(
            """
            SELECT id
            FROM import_sessions
            ORDER BY started_at_utc DESC, id DESC
            LIMIT 1;
            """);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null || value is DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    private async Task<IReadOnlyList<Job>> GetFailedJobsAsync(LibraryPaths paths, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(paths, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT *
            FROM jobs
            WHERE status = 'Failed'
            ORDER BY updated_at_utc DESC, id
            LIMIT 100;
            """);

        var jobs = new List<Job>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            jobs.Add(new Job(
                Id: reader.GetString(reader.GetOrdinal("id")),
                JobType: reader.GetString(reader.GetOrdinal("job_type")),
                Status: Enum.Parse<JobStatus>(reader.GetString(reader.GetOrdinal("status"))),
                CreatedAtUtc: SqliteValue.ParseDate(reader.GetString(reader.GetOrdinal("created_at_utc"))),
                UpdatedAtUtc: SqliteValue.ParseDate(reader.GetString(reader.GetOrdinal("updated_at_utc"))),
                AssetId: SqliteValue.GetNullableString(reader, "asset_id"),
                Priority: reader.GetInt32(reader.GetOrdinal("priority")),
                AttemptCount: reader.GetInt32(reader.GetOrdinal("attempt_count")),
                LastError: SqliteValue.GetNullableString(reader, "last_error")));
        }

        return jobs;
    }

    private static DiagnosticEventView ToView(DiagnosticEvent diagnosticEvent)
        => new(
            Id: diagnosticEvent.Id,
            Severity: diagnosticEvent.Severity,
            Module: diagnosticEvent.Module,
            EventCode: diagnosticEvent.EventCode,
            Message: diagnosticEvent.Message,
            CreatedAtUtc: diagnosticEvent.CreatedAtUtc,
            AssetId: diagnosticEvent.AssetId,
            OperationId: diagnosticEvent.OperationId,
            Recommendation: DiagnosticRecommendations.GetRecommendation(diagnosticEvent.EventCode));

    private static string GetAppVersion()
        => Assembly.GetEntryAssembly()?.GetName().Version?.ToString()
            ?? typeof(DiagnosticService).Assembly.GetName().Version?.ToString()
            ?? "0.1.0-dev";

    private static string? ShortId(string? id)
        => string.IsNullOrWhiteSpace(id) ? null : id[..Math.Min(id.Length, 12)];

    private static void ValidateLimit(int limit)
    {
        if (limit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Limit must be greater than zero.");
        }
    }
}
