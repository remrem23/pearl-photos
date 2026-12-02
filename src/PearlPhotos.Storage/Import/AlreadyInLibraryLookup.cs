using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>
/// Before a folder is imported: how many of its files are already in the library (T55, I16), from the catalog alone —
/// no file is read or hashed. A file counts when its path is one the library knows (a folder added in place, or a file
/// copied from there before) or when a photo in the library has its name and size. The copy itself still checks each
/// file byte for byte; this only says what to expect, as the iPhone page does before an import.
/// </summary>
public sealed class AlreadyInLibraryLookup : SqliteRepositoryBase
{
    public AlreadyInLibraryLookup(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    public async Task<int> CountAsync(IReadOnlyCollection<(string Path, string Name, long Size)> files, CancellationToken cancellationToken = default)
    {
        if (files.Count == 0)
        {
            return 0;
        }

        var knownPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var knownNames = new HashSet<(string Name, long Size)>();
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT original_filename, file_size FROM assets WHERE is_deleted = 0;";
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                knownNames.Add((reader.GetString(0).ToUpperInvariant(), reader.GetInt64(1)));
            }
        }

        await using (var command = connection.CreateCommand())
        {
            // Files copied in before, by where they came from.
            command.CommandText = """
                SELECT i.source_path
                FROM import_session_items i
                JOIN assets a ON a.id = i.asset_id
                WHERE i.source_path IS NOT NULL AND a.is_deleted = 0;
                """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                knownPaths.Add(Normalize(reader.GetString(0)));
            }
        }

        await using (var command = connection.CreateCommand())
        {
            // Files of folders added in place, where they are.
            command.CommandText = """
                SELECT f.root_path, a.relative_path_within_folder
                FROM assets a
                JOIN library_folders f ON f.id = a.storage_folder_id
                WHERE a.is_deleted = 0 AND a.relative_path_within_folder IS NOT NULL AND a.relative_path_within_folder <> '';
                """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                knownPaths.Add(Normalize(Path.Combine(reader.GetString(0), reader.GetString(1))));
            }
        }

        return files.Count(file => knownPaths.Contains(Normalize(file.Path)) || knownNames.Contains((file.Name.ToUpperInvariant(), file.Size)));
    }

    private static string Normalize(string path)
    {
        try
        {
            return Path.GetFullPath(path.Replace('/', Path.DirectorySeparatorChar));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }
}
