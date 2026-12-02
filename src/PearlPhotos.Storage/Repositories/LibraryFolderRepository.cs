using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public sealed class LibraryFolderRepository : SqliteRepositoryBase, ILibraryFolderRepository
{
    public const string InternalOriginalsFolderId = "internal-originals";

    public LibraryFolderRepository(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    public async Task AddAsync(LibraryFolder folder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(folder);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateInsertCommand(connection);
        AddParameters(command, folder);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UpsertAsync(LibraryFolder folder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(folder);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            INSERT INTO library_folders (
                id, display_name, root_path, root_path_key, kind, is_active,
                is_default_import_destination, created_at_utc, updated_at_utc,
                is_recursive, availability, last_reconciled_at_utc, file_count, last_error
            )
            VALUES (
                $id, $display_name, $root_path, $root_path_key, $kind, $is_active,
                $is_default_import_destination, $created_at_utc, $updated_at_utc,
                $is_recursive, $availability, $last_reconciled_at_utc, $file_count, $last_error
            )
            ON CONFLICT(id) DO UPDATE SET
                display_name = excluded.display_name,
                root_path = excluded.root_path,
                root_path_key = excluded.root_path_key,
                kind = excluded.kind,
                is_recursive = excluded.is_recursive,
                is_active = excluded.is_active,
                is_default_import_destination = excluded.is_default_import_destination,
                updated_at_utc = excluded.updated_at_utc;
            """);
        AddParameters(command, folder);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<LibraryFolder?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("Library folder id cannot be empty.", nameof(id));
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("SELECT * FROM library_folders WHERE id = $id LIMIT 1;");
        command.AddParameter("$id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadFolder(reader) : null;
    }

    public async Task<LibraryFolder?> FindByRootPathAsync(string rootPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            throw new ArgumentException("Library folder root path cannot be empty.", nameof(rootPath));
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            "SELECT * FROM library_folders WHERE root_path_key = $root_path_key OR root_path = $root_path LIMIT 1;");
        command.AddParameter("$root_path", rootPath);
        command.AddParameter("$root_path_key", LibraryPathKeys.RootKey(rootPath));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadFolder(reader) : null;
    }

    public async Task<IReadOnlyList<LibraryFolder>> ListAsync(bool includeInactive = false, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            includeInactive
                ? """
                  SELECT *
                  FROM library_folders
                  ORDER BY is_active DESC, is_default_import_destination DESC, kind, display_name COLLATE NOCASE, id;
                  """
                : """
                  SELECT *
                  FROM library_folders
                  WHERE is_active = 1
                  ORDER BY is_default_import_destination DESC, kind, display_name COLLATE NOCASE, id;
                  """);
        var folders = new List<LibraryFolder>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            folders.Add(ReadFolder(reader));
        }

        return folders;
    }

    public async Task SetActiveAsync(string id, bool isActive, DateTimeOffset updatedAtUtc, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            UPDATE library_folders
            SET is_active = $is_active,
                is_default_import_destination = CASE WHEN $is_active = 0 THEN 0 ELSE is_default_import_destination END,
                updated_at_utc = $updated_at_utc
            WHERE id = $id;
            """);
        command.AddParameter("$id", id);
        command.AddParameter("$is_active", isActive ? 1 : 0);
        command.AddParameter("$updated_at_utc", SqliteValue.ToUtcString(updatedAtUtc));
        var changed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (changed == 0)
        {
            throw new InvalidOperationException($"Library folder was not found: {id}");
        }
    }

    public async Task SetDefaultImportDestinationAsync(string id, DateTimeOffset updatedAtUtc, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using (var clear = connection.CreateCommand(
                             "UPDATE library_folders SET is_default_import_destination = 0, updated_at_utc = $updated_at_utc;",
                             (SqliteTransaction)transaction))
            {
                clear.AddParameter("$updated_at_utc", SqliteValue.ToUtcString(updatedAtUtc));
                await clear.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var set = connection.CreateCommand(
                             """
                             UPDATE library_folders
                             SET is_default_import_destination = 1,
                                 is_active = 1,
                                 updated_at_utc = $updated_at_utc
                             WHERE id = $id;
                             """,
                             (SqliteTransaction)transaction))
            {
                set.AddParameter("$id", id);
                set.AddParameter("$updated_at_utc", SqliteValue.ToUtcString(updatedAtUtc));
                var changed = await set.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                if (changed == 0)
                {
                    throw new InvalidOperationException($"Library folder was not found: {id}");
                }
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Records the outcome of a reconciliation pass (or an unavailable root) without touching assets.</summary>
    public async Task UpdateReconciliationStateAsync(
        string id,
        LibraryFolderAvailability availability,
        DateTimeOffset? reconciledAtUtc,
        int? fileCount,
        string? lastError,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            UPDATE library_folders
            SET availability = $availability,
                last_reconciled_at_utc = COALESCE($reconciled_at_utc, last_reconciled_at_utc),
                file_count = COALESCE($file_count, file_count),
                last_error = $last_error,
                updated_at_utc = $updated_at_utc
            WHERE id = $id;
            """);
        command.AddParameter("$id", id);
        command.AddParameter("$availability", availability.ToString());
        command.AddParameter("$reconciled_at_utc", reconciledAtUtc is null ? null : SqliteValue.ToUtcString(reconciledAtUtc.Value));
        command.AddParameter("$file_count", fileCount);
        command.AddParameter("$last_error", lastError);
        command.AddParameter("$updated_at_utc", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static SqliteCommand CreateInsertCommand(SqliteConnection connection)
        => connection.CreateCommand(
            """
            INSERT INTO library_folders (
                id, display_name, root_path, root_path_key, kind, is_active,
                is_default_import_destination, created_at_utc, updated_at_utc,
                is_recursive, availability, last_reconciled_at_utc, file_count, last_error
            )
            VALUES (
                $id, $display_name, $root_path, $root_path_key, $kind, $is_active,
                $is_default_import_destination, $created_at_utc, $updated_at_utc,
                $is_recursive, $availability, $last_reconciled_at_utc, $file_count, $last_error
            );
            """);

    private static void AddParameters(SqliteCommand command, LibraryFolder folder)
    {
        command.Parameters.Clear();
        command.AddParameter("$id", folder.Id);
        command.AddParameter("$display_name", folder.DisplayName);
        command.AddParameter("$root_path", folder.RootPath);
        command.AddParameter("$root_path_key", LibraryPathKeys.RootKey(folder.RootPath));
        command.AddParameter("$kind", folder.Kind.ToString());
        command.AddParameter("$is_recursive", folder.IsRecursive ? 1 : 0);
        command.AddParameter("$availability", folder.Availability.ToString());
        command.AddParameter("$last_reconciled_at_utc", folder.LastReconciledAtUtc is null ? null : SqliteValue.ToUtcString(folder.LastReconciledAtUtc.Value));
        command.AddParameter("$file_count", folder.FileCount);
        command.AddParameter("$last_error", folder.LastError);
        command.AddParameter("$is_active", folder.IsActive ? 1 : 0);
        command.AddParameter("$is_default_import_destination", folder.IsDefaultImportDestination ? 1 : 0);
        command.AddParameter("$created_at_utc", SqliteValue.ToUtcString(folder.CreatedAtUtc));
        command.AddParameter("$updated_at_utc", SqliteValue.ToUtcString(folder.UpdatedAtUtc));
    }

    private static LibraryFolder ReadFolder(SqliteDataReader reader)
        => new(
            Id: reader.GetString(reader.GetOrdinal("id")),
            DisplayName: reader.GetString(reader.GetOrdinal("display_name")),
            RootPath: reader.GetString(reader.GetOrdinal("root_path")),
            Kind: Enum.Parse<LibraryFolderKind>(reader.GetString(reader.GetOrdinal("kind"))),
            IsActive: reader.GetInt32(reader.GetOrdinal("is_active")) == 1,
            IsDefaultImportDestination: reader.GetInt32(reader.GetOrdinal("is_default_import_destination")) == 1,
            CreatedAtUtc: SqliteValue.ParseDate(reader.GetString(reader.GetOrdinal("created_at_utc"))),
            UpdatedAtUtc: SqliteValue.ParseDate(reader.GetString(reader.GetOrdinal("updated_at_utc"))),
            IsRecursive: reader.GetInt32(reader.GetOrdinal("is_recursive")) != 0,
            Availability: Enum.TryParse<LibraryFolderAvailability>(reader.GetString(reader.GetOrdinal("availability")), out var availability)
                ? availability
                : LibraryFolderAvailability.Unknown,
            LastReconciledAtUtc: reader.IsDBNull(reader.GetOrdinal("last_reconciled_at_utc"))
                ? null
                : SqliteValue.ParseDate(reader.GetString(reader.GetOrdinal("last_reconciled_at_utc"))),
            FileCount: reader.GetInt32(reader.GetOrdinal("file_count")),
            LastError: reader.IsDBNull(reader.GetOrdinal("last_error")) ? null : reader.GetString(reader.GetOrdinal("last_error")),
            ImportSubfolder: ReadImportSubfolder(reader));

    private static string? ReadImportSubfolder(SqliteDataReader reader)
    {
        for (var index = 0; index < reader.FieldCount; index++)
        {
            if (string.Equals(reader.GetName(index), "import_subfolder", StringComparison.OrdinalIgnoreCase))
            {
                return reader.IsDBNull(index) ? null : reader.GetString(index);
            }
        }

        return null;
    }

    /// <summary>T127: where in this folder iPhone imports go (relative; null for the folder itself).</summary>
    public async Task SetImportSubfolderAsync(string id, string? subfolder, DateTimeOffset updatedAtUtc, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("UPDATE library_folders SET import_subfolder = $subfolder, updated_at_utc = $now WHERE id = $id;");
        command.AddParameter("$id", id);
        command.AddParameter("$subfolder", string.IsNullOrWhiteSpace(subfolder) ? null : subfolder);
        command.AddParameter("$now", SqliteValue.ToUtcString(updatedAtUtc));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
