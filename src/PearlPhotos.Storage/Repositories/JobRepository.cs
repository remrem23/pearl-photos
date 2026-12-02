using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public sealed class JobRepository : SqliteRepositoryBase, IJobRepository
{
    public JobRepository(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    public async Task AddAsync(Job job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (JobTypes.IsRetired(job.JobType))
        {
            // Nothing runs these any more; a new row would only sit in the queue as fake pending work.
            throw new InvalidOperationException($"Job type {job.JobType} is retired: thumbnails are made by the thumbnail service.");
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(job.AssetId)
            && await HasUnfinishedDuplicateAsync(connection, job.AssetId, job.JobType, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        await using var command = connection.CreateCommand(
            """
            INSERT INTO jobs (
                id,
                job_type,
                asset_id,
                status,
                priority,
                attempt_count,
                last_error,
                created_at_utc,
                updated_at_utc
            )
            VALUES (
                $id,
                $job_type,
                $asset_id,
                $status,
                $priority,
                $attempt_count,
                $last_error,
                $created_at_utc,
                $updated_at_utc
            );
            """);
        AddJobParameters(command, job);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<Job?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("Job id cannot be empty.", nameof(id));
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("SELECT * FROM jobs WHERE id = $id;");
        command.AddParameter("$id", id);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadJob(reader) : null;
    }

    public async Task<IReadOnlyList<Job>> ListByAssetIdAsync(string assetId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(assetId))
        {
            throw new ArgumentException("Asset id cannot be empty.", nameof(assetId));
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT *
            FROM jobs
            WHERE asset_id = $asset_id
            ORDER BY created_at_utc ASC, id;
            """);
        command.AddParameter("$asset_id", assetId);
        return await ReadJobsAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Job>> ListPendingAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        ValidateLimit(limit);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT *
            FROM jobs
            WHERE status IN ($pending, $retrying)
            ORDER BY priority DESC, created_at_utc ASC, id
            LIMIT $limit;
            """);
        command.AddParameter("$pending", JobStatus.Pending.ToString());
        command.AddParameter("$retrying", JobStatus.Retrying.ToString());
        command.AddParameter("$limit", limit);
        return await ReadJobsAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Job>> ListPendingByTypesAsync(
        IReadOnlyCollection<string> jobTypes,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobTypes);
        ValidateLimit(limit);

        var normalizedTypes = jobTypes
            .Where(type => !string.IsNullOrWhiteSpace(type))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (normalizedTypes.Length == 0)
        {
            return [];
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var typeParameters = string.Join(", ", normalizedTypes.Select((_, index) => $"$job_type_{index}"));
        await using var command = connection.CreateCommand(
            $"""
             SELECT *
             FROM jobs
             WHERE status IN ($pending, $retrying)
               AND job_type IN ({typeParameters})
             ORDER BY priority DESC, created_at_utc ASC, id
             LIMIT $limit;
             """);
        command.AddParameter("$pending", JobStatus.Pending.ToString());
        command.AddParameter("$retrying", JobStatus.Retrying.ToString());
        command.AddParameter("$limit", limit);
        for (var index = 0; index < normalizedTypes.Length; index++)
        {
            command.AddParameter($"$job_type_{index}", normalizedTypes[index]);
        }

        return await ReadJobsAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Job>> ListRecentAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        ValidateLimit(limit);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT *
            FROM jobs
            ORDER BY updated_at_utc DESC, created_at_utc DESC, id
            LIMIT $limit;
            """);
        command.AddParameter("$limit", limit);
        return await ReadJobsAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateAsync(Job job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            UPDATE jobs
            SET
                job_type = $job_type,
                asset_id = $asset_id,
                status = $status,
                priority = $priority,
                attempt_count = $attempt_count,
                last_error = $last_error,
                created_at_utc = $created_at_utc,
                updated_at_utc = $updated_at_utc
            WHERE id = $id;
            """);
        AddJobParameters(command, job);
        var changed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (changed == 0)
        {
            throw new InvalidOperationException($"Job was not found: {job.Id}");
        }
    }

    public async Task<int> CountByStatusAsync(JobStatus status, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("SELECT COUNT(*) FROM jobs WHERE status = $status;");
        command.AddParameter("$status", status.ToString());
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(result);
    }

    /// <summary>
    /// Returns jobs left in Running by a crashed or killed process to Pending. Only jobs untouched for
    /// <paramref name="staleAfter"/> are recovered, so a job another process is running right now is left alone.
    /// </summary>
    public async Task<int> RecoverInterruptedAsync(TimeSpan staleAfter, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            UPDATE jobs
            SET status = 'Pending', updated_at_utc = $now
            WHERE status = 'Running' AND updated_at_utc < $stale_before
              AND job_type NOT IN ('GenerateSmallThumbnail', 'GenerateMediumThumbnail');
            """);
        var now = DateTimeOffset.UtcNow;
        command.AddParameter("$now", SqliteValue.ToUtcString(now));
        command.AddParameter("$stale_before", SqliteValue.ToUtcString(now - staleAfter));
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> RetryFailedAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        ValidateLimit(limit);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var now = SqliteValue.ToUtcString(DateTimeOffset.UtcNow);

        await using var command = connection.CreateCommand(
            """
            UPDATE jobs
            SET status = $pending,
                last_error = NULL,
                updated_at_utc = $updated_at_utc
            WHERE id IN (
                SELECT id
                FROM jobs
                WHERE status = $failed
                  AND attempt_count < $max_attempts
                  AND COALESCE(last_error, '') NOT LIKE 'Permanent failure:%'
                  AND COALESCE(last_error, '') NOT LIKE 'No job handler%'
                  AND job_type NOT IN ($retired_small, $retired_medium)
                ORDER BY updated_at_utc ASC, id
                LIMIT $limit
            );
            """,
            transaction);
        command.AddParameter("$pending", JobStatus.Pending.ToString());
        command.AddParameter("$failed", JobStatus.Failed.ToString());
        command.AddParameter("$max_attempts", 3);
        command.AddParameter("$retired_small", JobTypes.GenerateSmallThumbnail);
        command.AddParameter("$retired_medium", JobTypes.GenerateMediumThumbnail);
        command.AddParameter("$updated_at_utc", now);
        command.AddParameter("$limit", limit);

        var changed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return changed;
    }

    private static async Task<bool> HasUnfinishedDuplicateAsync(
        SqliteConnection connection,
        string assetId,
        string jobType,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand(
            """
            SELECT COUNT(*)
            FROM jobs
            WHERE asset_id = $asset_id
              AND job_type = $job_type
              AND status IN ($pending, $running, $retrying);
            """);
        command.AddParameter("$asset_id", assetId);
        command.AddParameter("$job_type", jobType);
        command.AddParameter("$pending", JobStatus.Pending.ToString());
        command.AddParameter("$running", JobStatus.Running.ToString());
        command.AddParameter("$retrying", JobStatus.Retrying.ToString());
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(result) > 0;
    }

    private static async Task<IReadOnlyList<Job>> ReadJobsAsync(SqliteCommand command, CancellationToken cancellationToken)
    {
        var jobs = new List<Job>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            jobs.Add(ReadJob(reader));
        }

        return jobs;
    }

    private static void AddJobParameters(SqliteCommand command, Job job)
    {
        command.AddParameter("$id", job.Id);
        command.AddParameter("$job_type", job.JobType);
        command.AddParameter("$asset_id", job.AssetId);
        command.AddParameter("$status", job.Status.ToString());
        command.AddParameter("$priority", job.Priority);
        command.AddParameter("$attempt_count", job.AttemptCount);
        command.AddParameter("$last_error", job.LastError);
        command.AddParameter("$created_at_utc", SqliteValue.ToUtcString(job.CreatedAtUtc));
        command.AddParameter("$updated_at_utc", SqliteValue.ToUtcString(job.UpdatedAtUtc));
    }

    private static Job ReadJob(SqliteDataReader reader)
        => new(
            Id: reader.GetString(reader.GetOrdinal("id")),
            JobType: reader.GetString(reader.GetOrdinal("job_type")),
            Status: Enum.Parse<JobStatus>(reader.GetString(reader.GetOrdinal("status"))),
            CreatedAtUtc: SqliteValue.ParseDate(reader.GetString(reader.GetOrdinal("created_at_utc"))),
            UpdatedAtUtc: SqliteValue.ParseDate(reader.GetString(reader.GetOrdinal("updated_at_utc"))),
            AssetId: SqliteValue.GetNullableString(reader, "asset_id"),
            Priority: reader.GetInt32(reader.GetOrdinal("priority")),
            AttemptCount: reader.GetInt32(reader.GetOrdinal("attempt_count")),
            LastError: SqliteValue.GetNullableString(reader, "last_error"));

    private static void ValidateLimit(int limit)
    {
        if (limit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Limit must be greater than zero.");
        }
    }
}
