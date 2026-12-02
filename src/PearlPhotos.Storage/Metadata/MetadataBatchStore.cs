using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>
/// Outcome of reading one file's metadata: the metadata, or why it could not be read. <paramref name="BecamePhoto"/>: a
/// video whose first bytes are an image's (T94); it is made a photo in the same transaction. <paramref name="TryAgain"/>
/// (T125): the reason may pass (the read ran out of time); the file is read again later, up to
/// <see cref="MetadataBatchStore.MaxAttempts"/> times, before it counts as failed.
/// </summary>
public sealed record MetadataBatchResult(Job Job, ExtractedMetadata? Metadata, string? Error, bool BecamePhoto = false, bool TryAgain = false, bool BecameVideo = false);

/// <summary>
/// Catalog side of the fast metadata pass: hands out pending metadata jobs and stores a whole batch of results in
/// one transaction (metadata, capture date, size, duration and job state), instead of a dozen writes per file.
/// </summary>
public sealed class MetadataBatchStore : SqliteRepositoryBase
{
    public MetadataBatchStore(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    /// <summary>T125: how often a file's details are tried for a reason that may pass, as JobRunner's jobs.</summary>
    public const int MaxAttempts = 3;

    /// <summary>
    /// T125: one file whose details could not be written (a value the catalog refused): its job fails with the reason, so
    /// it is never tried again and again, and the rest of its batch is written without it.
    /// </summary>
    public async Task FailAsync(string jobId, string reason, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            UPDATE jobs
            SET status = 'Failed', attempt_count = attempt_count + 1, last_error = $error, updated_at_utc = $now
            WHERE id = $id AND status IN ('Pending', 'Retrying', 'Running');
            """);
        command.AddParameter("$id", jobId);
        command.AddParameter("$error", $"Permanent failure: {reason}");
        command.AddParameter("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<Job>> ListPendingAsync(int limit, CancellationToken cancellationToken = default)
        => new JobRepository(Paths).ListPendingByTypesAsync([JobTypes.ExtractMetadata], limit, cancellationToken);

    public async Task<int> CountPendingAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            "SELECT COUNT(*) FROM jobs WHERE job_type = $type AND status IN ('Pending', 'Retrying');");
        command.AddParameter("$type", JobTypes.ExtractMetadata);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The ids among <paramref name="jobIds"/> whose jobs still wait. A long reading plan (T88) checks each batch against
    /// the catalog, so a file removed or already read meanwhile is not read again.
    /// </summary>
    public async Task<IReadOnlySet<string>> FilterPendingAsync(IReadOnlyCollection<string> jobIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobIds);
        var pending = new HashSet<string>(StringComparer.Ordinal);
        if (jobIds.Count == 0)
        {
            return pending;
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        foreach (var chunk in jobIds.Chunk(500))
        {
            await using var command = connection.CreateCommand(
                $"""
                 SELECT id FROM jobs
                 WHERE status IN ('Pending', 'Retrying')
                   AND id IN ({string.Join(", ", chunk.Select((_, index) => $"$id_{index}"))});
                 """);
            for (var index = 0; index < chunk.Length; index++)
            {
                command.AddParameter($"$id_{index}", chunk[index]);
            }

            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                pending.Add(reader.GetString(0));
            }
        }

        return pending;
    }

    public async Task ApplyAsync(IReadOnlyList<MetadataBatchResult> results, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(results);
        if (results.Count == 0)
        {
            return;
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var now = SqliteValue.ToUtcString(DateTimeOffset.UtcNow);
        await using var upsert = connection.CreateCommand(AssetMetadataRepository.UpsertSql, transaction);
        await using var updateAsset = connection.CreateCommand(
            """
            UPDATE assets
            SET taken_at_utc = COALESCE($taken_at_utc, taken_at_utc),
                width = COALESCE($width, width),
                height = COALESCE($height, height),
                -- T100 stage C: a DVD movie's tile keeps the whole recording's length (from the disc), not its first VOB's.
                duration_ms = CASE WHEN EXISTS (SELECT 1 FROM dvd_movies dvd WHERE dvd.asset_id = $id AND dvd.duration_ms IS NOT NULL)
                                   THEN duration_ms ELSE COALESCE($duration_ms, duration_ms) END
            WHERE id = $id;
            """,
            transaction);
        await using var updateJob = connection.CreateCommand(
            """
            UPDATE jobs
            SET status = $status, attempt_count = attempt_count + 1, last_error = $error, updated_at_utc = $now
            WHERE id = $id;
            """,
            transaction);

        foreach (var result in results)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (result.BecamePhoto && result.Job.AssetId is { } photoId)
            {
                // Its details below are read as a photo's already: no second job.
                await MediaTypeCorrectionStore.ReclassifyAsPhotoAsync(connection, transaction, photoId, now, queueMetadata: false, cancellationToken).ConfigureAwait(false);
            }

            if (result.BecameVideo && result.Job.AssetId is { } videoId)
            {
                // T130: a movie under a photo name; its details below are a movie's already.
                await MediaTypeCorrectionStore.ReclassifyAsVideoAsync(connection, transaction, videoId, now, queueMetadata: false, cancellationToken).ConfigureAwait(false);
            }

            if (result.Metadata is { } metadata)
            {
                upsert.Parameters.Clear();
                AssetMetadataRepository.AddMetadataParameters(upsert, metadata);
                await upsert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

                updateAsset.Parameters.Clear();
                updateAsset.AddParameter("$id", metadata.AssetId);
                updateAsset.AddParameter("$taken_at_utc", SqliteValue.ToDbDate(metadata.TakenAtUtc));
                updateAsset.AddParameter("$width", metadata.Width);
                updateAsset.AddParameter("$height", metadata.Height);
                updateAsset.AddParameter("$duration_ms", metadata.DurationMs);
                await updateAsset.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            // T125: a reason that may pass is tried again later, up to MaxAttempts times; then it fails for good.
            var again = result.Metadata is null && result.TryAgain && result.Job.AttemptCount + 1 < MaxAttempts;
            updateJob.Parameters.Clear();
            updateJob.AddParameter("$id", result.Job.Id);
            updateJob.AddParameter("$status", result.Metadata is not null ? JobStatus.Completed.ToString() : again ? JobStatus.Retrying.ToString() : JobStatus.Failed.ToString());
            updateJob.AddParameter("$error", result.Metadata is not null ? null
                : again ? result.Error ?? "Metadata extraction failed."
                : $"Permanent failure: {result.Error ?? "Metadata extraction failed."}");
            updateJob.AddParameter("$now", now);
            await updateJob.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
