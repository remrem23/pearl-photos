using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>One photo or video whose preview could not be made or whose details could not be read (T130).</summary>
/// <param name="Header">The first 16 bytes of the file in hex (its signature only, nothing of its picture); null when unreadable.</param>
public sealed record PreviewFailureRow(
    string AssetId,
    string MediaType,
    string Extension,
    long SizeBytes,
    string? Header,
    string? PreviewStatus,
    string? PreviewReason,
    string? DetailsError);

/// <summary>
/// T130: the list "Export diagnostic report" adds for support: every file whose preview failed or was refused and every
/// file whose details failed, with what a developer needs to tell a damaged file from a mislabelled one (its extension,
/// size and first 16 bytes) and the decoder's reason. No name, path or picture is listed. Files are only read.
/// </summary>
public sealed class PreviewFailureList : SqliteRepositoryBase
{
    public PreviewFailureList(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    public async Task<IReadOnlyList<PreviewFailureRow>> ListAsync(int limit, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT a.id, a.media_type, a.extension, a.file_size, a.library_path, a.relative_path_within_folder, lf.root_path,
                   ts.small_status, ts.small_error,
                   (SELECT j.last_error FROM jobs j WHERE j.asset_id = a.id AND j.job_type = 'ExtractMetadata' AND j.status = 'Failed'
                    ORDER BY j.updated_at_utc DESC LIMIT 1) AS details_error
            FROM assets a
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            LEFT JOIN thumbnail_status ts ON ts.asset_id = a.id
            WHERE a.deleted_permanently_at_utc IS NULL
              AND (ts.small_status IN ('Failed', 'Unsupported')
                   OR EXISTS (SELECT 1 FROM jobs j2 WHERE j2.asset_id = a.id AND j2.job_type = 'ExtractMetadata' AND j2.status = 'Failed'))
            ORDER BY a.id
            LIMIT $limit;
            """);
        command.AddParameter("$limit", limit);
        var rows = new List<(PreviewFailureRow Row, string? Path)>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string? Text(int index) => reader.IsDBNull(index) ? null : reader.GetString(index);
                var path = ResolveAbsolutePath(Text(4), Text(5), Text(6));
                rows.Add((new PreviewFailureRow(reader.GetString(0), Text(1) ?? "", Text(2) ?? "", reader.IsDBNull(3) ? 0 : reader.GetInt64(3), null, Text(7), Text(8), Text(9)), path));
            }
        }

        return rows.Select(item => item.Row with { Header = item.Path is null ? null : ReadHeader(item.Path) }).ToList();
    }

    private static string? ReadHeader(string path)
    {
        try
        {
            var header = new byte[MediaContentSniffer.HeaderLength];
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
            var read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            return Convert.ToHexString(header, 0, read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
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
}
