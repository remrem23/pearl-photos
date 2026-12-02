using System.IO;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop.QuickView;

public enum LibraryFileState
{
    /// <summary>The photo is in the library: <see cref="LibraryFileMatch.AssetId"/> is the one to select.</summary>
    InLibrary,

    /// <summary>Its folder is part of the library, but the file is not in the catalog (new, or in Trash).</summary>
    FolderInLibrary,

    /// <summary>Neither the file nor its folder is in the library: Pearl can offer to add the folder.</summary>
    NotInLibrary,

    /// <summary>The catalog could not be read now (busy, from another Pearl version, missing): "don't know", not an error.</summary>
    Unknown
}

public sealed record LibraryFileMatch(LibraryFileState State, string? AssetId = null, string? Folder = null)
{
    public static LibraryFileMatch Unknown { get; } = new(LibraryFileState.Unknown);
}

/// <summary>
/// Is this file in the library? Answered from the catalog strictly read-only: no migration, no health check, no lock,
/// and no file created beside the catalog. A catalog that is busy, damaged or from another version of Pearl gives
/// <see cref="LibraryFileState.Unknown"/>, never an error.
/// </summary>
public static class LibraryFileLookup
{
    public static async Task<LibraryFileMatch> FindAsync(string libraryRoot, string filePath, CancellationToken cancellationToken = default)
    {
        string folder;
        LibraryPaths paths;
        try
        {
            folder = Path.GetDirectoryName(Path.GetFullPath(filePath)) ?? "";
            paths = LibraryPaths.FromRoot(libraryRoot);
            if (!File.Exists(paths.DatabaseFile) || folder.Length == 0)
            {
                return LibraryFileMatch.Unknown;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return LibraryFileMatch.Unknown;
        }

        if (OpenReadOnly(paths.DatabaseFile) is not { } connection)
        {
            return LibraryFileMatch.Unknown;
        }

        try
        {
            await using (connection.ConfigureAwait(false))
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                await using (var busy = connection.CreateCommand())
                {
                    busy.CommandText = "PRAGMA busy_timeout = 300;";
                    await busy.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                if (await ReadSchemaVersionAsync(connection, cancellationToken).ConfigureAwait(false) != LibraryDatabaseService.CurrentMigrations[^1].Version)
                {
                    return LibraryFileMatch.Unknown;
                }

                return await FindCoreAsync(connection, paths, filePath, folder, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is SqliteException or IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            return LibraryFileMatch.Unknown;
        }
    }

    /// <summary>
    /// A read-only connection that creates nothing beside the catalog (even a read-only SQLite connection makes a -wal
    /// and -shm for a WAL catalog, and deletes them again when it closes):
    /// - Pearl has the catalog open (-wal and -shm exist): an ordinary read-only connection, which only reads them and
    ///   waits for, or reports, a writer like any reader;
    /// - a -wal without its -shm (a catalog held in exclusive mode, a migration or a restore): busy, so "don't know";
    /// - neither (nobody has it open; a writer would make the -wal first): the file is read as immutable.
    /// </summary>
    internal static SqliteConnection? OpenReadOnly(string databaseFile)
    {
        var hasWal = File.Exists(databaseFile + "-wal");
        var hasShm = File.Exists(databaseFile + "-shm");
        if (hasWal && hasShm)
        {
            return new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = databaseFile,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
        }

        if (hasWal || File.Exists(databaseFile + "-journal") || databaseFile.StartsWith(@"\\", StringComparison.Ordinal))
        {
            // Busy, or on a network share (SQLite's immutable URI has no form for one): "don't know".
            return null;
        }

        return new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = ImmutableUri(databaseFile),
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
    }

    internal static string ImmutableUri(string path)
    {
        var builder = new System.Text.StringBuilder("file:///");
        foreach (var character in Path.GetFullPath(path).Replace('\\', '/'))
        {
            builder.Append(character switch
            {
                '%' => "%25",
                '?' => "%3f",
                '#' => "%23",
                ' ' => "%20",
                _ => character.ToString()
            });
        }

        return builder.Append("?immutable=1").ToString();
    }

    private static async Task<long> ReadSchemaVersionAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_migrations;";
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<LibraryFileMatch> FindCoreAsync(SqliteConnection connection, LibraryPaths paths, string filePath, string folder, CancellationToken cancellationToken)
    {
        var fullPath = Path.GetFullPath(filePath);
        var folders = new List<(string Id, string Root, bool Recursive)>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT id, root_path, is_recursive FROM library_folders WHERE is_active = 1;";
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                folders.Add((reader.GetString(0), AssetOriginalPathResolver.ResolveStorageRoot(paths, reader.GetString(1)), reader.GetInt64(2) != 0));
            }
        }

        var covered = false;
        foreach (var (id, root, recursive) in folders.OrderByDescending(entry => entry.Root.Length))
        {
            var relative = Path.GetRelativePath(root, fullPath);
            if (relative == "." || relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative)
                || (!recursive && relative.Contains(Path.DirectorySeparatorChar)))
            {
                continue;
            }

            covered = true;
            if (await FindAssetAsync(connection, id, relative, cancellationToken).ConfigureAwait(false) is { } assetId)
            {
                return new LibraryFileMatch(LibraryFileState.InLibrary, assetId, folder);
            }
        }

        return new LibraryFileMatch(covered ? LibraryFileState.FolderInLibrary : LibraryFileState.NotInLibrary, Folder: folder);
    }

    private static async Task<string?> FindAssetAsync(SqliteConnection connection, string folderId, string relative, CancellationToken cancellationToken)
    {
        // The case-insensitive key first (indexed); rows from before the key existed by their stored path.
        foreach (var sql in new[]
                 {
                     "SELECT id, media_type FROM assets WHERE storage_folder_id = $folder AND relative_path_key = $value AND is_deleted = 0 LIMIT 1;",
                     "SELECT id, media_type FROM assets WHERE storage_folder_id = $folder AND relative_path_within_folder = $value AND is_deleted = 0 LIMIT 1;"
                 })
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("$folder", folderId);
            command.Parameters.AddWithValue("$value", sql.Contains("relative_path_key", StringComparison.Ordinal)
                ? LibraryPathKeys.RelativeKey(relative)
                : LibraryPathKeys.ToStoredRelative(relative));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            var id = reader.GetString(0);
            if (!string.Equals(reader.GetString(1), nameof(MediaType.LivePhotoMotion), StringComparison.Ordinal))
            {
                return id;
            }

            // A Live Photo's movie: the library shows its still.
            await using var still = connection.CreateCommand();
            still.CommandText = "SELECT still_asset_id FROM live_photos WHERE motion_asset_id = $id AND still_asset_id IS NOT NULL ORDER BY status = 'Complete' DESC LIMIT 1;";
            still.Parameters.AddWithValue("$id", id);
            return await still.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string ?? id;
        }

        return null;
    }
}
