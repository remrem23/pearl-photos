using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>A title VOB in the catalog (VTS_NN_K.VOB, K ≥ 1).</summary>
public sealed record DvdTitleVobRow(string AssetId, string OriginalFilename, string? AbsolutePath, bool IsMissing, bool IsDeleted, int TitleSet, int Part);

/// <summary>A DVD movie as the catalog keeps it (T100 stage C).</summary>
public sealed record DvdMovieRow(
    string AssetId,
    string FolderPath,
    int TitleSet,
    int Titles,
    long? DurationMs,
    bool Widescreen,
    string? Standard,
    bool IsComplete,
    int PartsMissing,
    string Source,
    DateTimeOffset? UserDateUtc,
    IReadOnlyList<string> PartAssetIds);

/// <summary>
/// T100 stage C: the catalog side of DVD movies: the title VOBs it holds, the movies made of them and their hidden parts.
/// Only catalog rows change; files are never touched.
/// </summary>
public sealed partial class DvdMovieStore : SqliteRepositoryBase
{
    public DvdMovieStore(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    /// <summary>The title VOBs in folders indexed in place (where the disc's VIDEO_TS is as it was), with their paths.</summary>
    public async Task<IReadOnlyList<DvdTitleVobRow>> ListTitleVobsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT a.id, a.original_filename, a.library_path, a.relative_path_within_folder, lf.root_path, a.source_state, a.is_deleted
            FROM assets a
            JOIN library_folders lf ON lf.id = a.storage_folder_id
            WHERE a.deleted_permanently_at_utc IS NULL
              AND lf.is_active = 1
              AND upper(a.original_filename) GLOB 'VTS_[0-9][0-9]_[1-9].VOB';
            """);
        var rows = new List<DvdTitleVobRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string? Text(int index) => reader.IsDBNull(index) ? null : reader.GetString(index);
            var name = reader.GetString(1);
            var match = TitleVob().Match(Path.GetFileNameWithoutExtension(name));
            if (!match.Success)
            {
                continue;
            }

            rows.Add(new DvdTitleVobRow(
                reader.GetString(0),
                name,
                ResolveAbsolutePath(Text(2), Text(3), Text(4)),
                string.Equals(Text(5), "Missing", StringComparison.OrdinalIgnoreCase),
                reader.GetInt32(6) != 0,
                int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture),
                int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture)));
        }

        return rows;
    }

    public async Task<IReadOnlyList<DvdMovieRow>> ListMoviesAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await ListMoviesAsync(connection, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The DVD movie whose tile is <paramref name="assetId"/>; null for any other asset.</summary>
    public async Task<DvdMovieRow?> FindAsync(string assetId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return (await ListMoviesAsync(connection, assetId, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
    }

    /// <summary>
    /// Writes the movies found now (every title VOB of the catalog was looked at): each movie's row and its hidden parts.
    /// A movie not among them any more is removed, and its VOBs show as the videos they are. The person's date stays with
    /// the recording (its folder and title set), also when its tile moves to another part.
    /// </summary>
    public async Task SaveAsync(IReadOnlyList<DvdMovieRow> movies, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var now = SqliteValue.ToUtcString(DateTimeOffset.UtcNow);
        var existing = await ListMoviesAsync(connection, null, cancellationToken, transaction).ConfigureAwait(false);
        var keep = movies.Select(movie => movie.AssetId).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in existing.Where(movie => !keep.Contains(movie.AssetId)))
        {
            await ExecuteAsync(connection, transaction, "DELETE FROM dvd_movie_parts WHERE movie_asset_id = $id; DELETE FROM dvd_movies WHERE asset_id = $id;", cancellationToken, ("$id", gone.AssetId)).ConfigureAwait(false);
        }

        foreach (var movie in movies)
        {
            var userDate = existing.FirstOrDefault(old => string.Equals(old.FolderPath, movie.FolderPath, StringComparison.OrdinalIgnoreCase) && old.TitleSet == movie.TitleSet)?.UserDateUtc;
            await ExecuteAsync(
                    connection,
                    transaction,
                    """
                    DELETE FROM dvd_movies WHERE folder_path = $folder AND title_set = $set AND asset_id <> $id;
                    INSERT INTO dvd_movies (asset_id, folder_path, title_set, titles, duration_ms, widescreen, standard, is_complete, parts_missing, source, user_date_utc, updated_at_utc)
                    VALUES ($id, $folder, $set, $titles, $duration, $wide, $standard, $complete, $missing, $source, $user_date, $now)
                    ON CONFLICT(asset_id) DO UPDATE SET
                        folder_path = excluded.folder_path, title_set = excluded.title_set, titles = excluded.titles,
                        duration_ms = excluded.duration_ms, widescreen = excluded.widescreen, standard = excluded.standard,
                        is_complete = excluded.is_complete, parts_missing = excluded.parts_missing, source = excluded.source,
                        user_date_utc = COALESCE(dvd_movies.user_date_utc, excluded.user_date_utc), updated_at_utc = excluded.updated_at_utc;
                    DELETE FROM dvd_movie_parts WHERE movie_asset_id = $id OR part_asset_id = $id;
                    """,
                    cancellationToken,
                    ("$id", movie.AssetId),
                    ("$folder", movie.FolderPath),
                    ("$set", movie.TitleSet),
                    ("$titles", movie.Titles),
                    ("$duration", movie.DurationMs),
                    ("$wide", movie.Widescreen ? 1 : 0),
                    ("$standard", movie.Standard),
                    ("$complete", movie.IsComplete ? 1 : 0),
                    ("$missing", movie.PartsMissing),
                    ("$source", movie.Source),
                    ("$user_date", userDate is { } date ? SqliteValue.ToUtcString(date) : null),
                    ("$now", now))
                .ConfigureAwait(false);
            for (var index = 0; index < movie.PartAssetIds.Count; index++)
            {
                await ExecuteAsync(
                        connection,
                        transaction,
                        """
                        INSERT INTO dvd_movie_parts (part_asset_id, movie_asset_id, sort_order) VALUES ($part, $id, $order)
                        ON CONFLICT(part_asset_id) DO UPDATE SET movie_asset_id = excluded.movie_asset_id, sort_order = excluded.sort_order;
                        """,
                        cancellationToken,
                        ("$part", movie.PartAssetIds[index]),
                        ("$id", movie.AssetId),
                        ("$order", index + 1))
                    .ConfigureAwait(false);
            }

            if (userDate is { } given)
            {
                await ExecuteAsync(connection, transaction, "UPDATE assets SET taken_at_utc = $date WHERE id = $id;", cancellationToken, ("$date", SqliteValue.ToUtcString(given)), ("$id", movie.AssetId))
                    .ConfigureAwait(false);
            }

            // The tile tells the whole recording's length (the disc's, when it gives one).
            if (movie.DurationMs is { } duration)
            {
                await ExecuteAsync(connection, transaction, "UPDATE assets SET duration_ms = $duration WHERE id = $id;", cancellationToken, ("$duration", duration), ("$id", movie.AssetId))
                    .ConfigureAwait(false);
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// D29: the date of a DVD movie, which only the person knows (a disc says nothing of when the tape was filmed). It is
    /// kept in Pearl's catalog only (nothing is written to the files) and places the movie in the timeline. Null clears it.
    /// </summary>
    public async Task<bool> SetUserDateAsync(string movieAssetId, DateTimeOffset? date, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            UPDATE dvd_movies SET user_date_utc = $date, updated_at_utc = $now WHERE asset_id = $id;
            UPDATE assets SET taken_at_utc = $date WHERE id = $id AND EXISTS (SELECT 1 FROM dvd_movies WHERE asset_id = $id);
            """,
            transaction);
        command.AddParameter("$id", movieAssetId);
        command.AddParameter("$date", date is { } value ? SqliteValue.ToUtcString(value) : null);
        command.AddParameter("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));
        var changed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return changed;
    }

    /// <summary>The movies that miss a part (for Library Health): their asset ids.</summary>
    public async Task<IReadOnlyList<string>> ListIncompleteAsync(CancellationToken cancellationToken = default)
        => (await ListMoviesAsync(cancellationToken).ConfigureAwait(false)).Where(movie => !movie.IsComplete).Select(movie => movie.AssetId).ToList();

    private static async Task<IReadOnlyList<DvdMovieRow>> ListMoviesAsync(SqliteConnection connection, string? assetId, CancellationToken cancellationToken, SqliteTransaction? transaction = null)
    {
        await using var command = connection.CreateCommand(
            """
            SELECT m.asset_id, m.folder_path, m.title_set, m.titles, m.duration_ms, m.widescreen, m.standard, m.is_complete,
                   m.parts_missing, m.source, m.user_date_utc,
                   (SELECT group_concat(part_asset_id, '|') FROM (SELECT part_asset_id FROM dvd_movie_parts WHERE movie_asset_id = m.asset_id ORDER BY sort_order))
            FROM dvd_movies m
            WHERE $id IS NULL OR m.asset_id = $id;
            """,
            transaction);
        command.AddParameter("$id", assetId);
        var rows = new List<DvdMovieRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new DvdMovieRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetInt32(3),
                reader.IsDBNull(4) ? null : reader.GetInt64(4),
                reader.GetInt32(5) != 0,
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.GetInt32(7) != 0,
                reader.GetInt32(8),
                reader.GetString(9),
                reader.IsDBNull(10) ? null : SqliteValue.ParseDate(reader.GetString(10)),
                reader.IsDBNull(11) ? [] : reader.GetString(11).Split('|', StringSplitOptions.RemoveEmptyEntries)));
        }

        return rows;
    }

    private static async Task ExecuteAsync(SqliteConnection connection, SqliteTransaction transaction, string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand(sql, transaction);
        foreach (var (name, value) in parameters)
        {
            command.AddParameter(name, value);
        }

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private string? ResolveAbsolutePath(string? libraryPath, string? relative, string? rootPath)
    {
        try
        {
            if (relative is not null && rootPath is not null)
            {
                var root = AssetOriginalPathResolver.ResolveStorageRoot(Paths, rootPath);
                return Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            }

            return libraryPath is null ? null : AssetOriginalPathResolver.ResolveInsideDirectory(Paths.Root, libraryPath);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"^VTS_(\d\d)_([1-9])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TitleVob();
}
