using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Diagnostics;

namespace PearlPhotos.Storage;

/// <summary>What "Remove folder" will take out of the library (T126): the real numbers for its question.</summary>
/// <param name="Items">The folder's items (снимки: tiles of All photos, a Live Photo with its movie is one).</param>
/// <param name="InAlbumsOrFavorites">Of them, those in an album or marked as favorite.</param>
/// <param name="Records">Every record of the folder (Live Photo movies, items in Trash too).</param>
public sealed record LibraryFolderRemovalPreview(int Items, int InAlbumsOrFavorites, int Records);

/// <summary>What was removed, and the catalog backup made first.</summary>
public sealed record LibraryFolderRemovalResult(int Records, int Thumbnails, int Jobs, string BackupPath);

/// <summary>
/// T126, the owner's decision D38 (replaces "a removed folder's records are kept hidden" of T116): a folder removed from
/// the library goes completely. Its records, their details, hashes, Live Photo links, album places, Trash entries and
/// background jobs leave the catalog, and their previews leave the cache; the catalog is backed up first. Files on disk
/// are never touched: only Pearl's catalog and Pearl's own thumbnail cache change. Adding the same folder again reads
/// it as a new one.
/// Libraries removed folders from before this (the records stayed, hidden) are cleaned the same way, once, when the
/// library opens (<see cref="RemoveLeftoversAsync"/>).
/// </summary>
public sealed class LibraryFolderRemovalService : SqliteRepositoryBase
{
    /// <summary>A record no active folder holds: of a removed folder, or of a folder record that no longer exists.</summary>
    private const string LeftoverCondition =
        """
        storage_folder_id IS NOT NULL AND storage_folder_id <> 'internal-originals'
        AND NOT EXISTS (SELECT 1 FROM library_folders lf WHERE lf.id = assets.storage_folder_id AND lf.is_active = 1)
        """;

    private readonly Func<Func<Task>, CancellationToken, Task> writeGate;

    /// <param name="writeGate">Wraps the catalog write (the library write lock). Null runs it directly.</param>
    public LibraryFolderRemovalService(LibraryPaths paths, Func<Func<Task>, CancellationToken, Task>? writeGate = null, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
        this.writeGate = writeGate ?? ((write, _) => write());
    }

    /// <summary>The numbers for "Remove folder"'s question.</summary>
    public async Task<LibraryFolderRemovalPreview> PreviewAsync(string folderId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $"""
            SELECT
                COALESCE(SUM(CASE WHEN a.is_deleted = 0 AND a.is_hidden = 0 AND {LogicalAssetSql.IsVisible("a")} THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN a.is_deleted = 0 AND a.is_hidden = 0 AND {LogicalAssetSql.IsVisible("a")}
                                   AND (a.is_favorite = 1 OR EXISTS (SELECT 1 FROM album_assets aa WHERE aa.asset_id = a.id)) THEN 1 ELSE 0 END), 0),
                COUNT(*)
            FROM assets a
            WHERE a.storage_folder_id = $folder AND a.deleted_permanently_at_utc IS NULL;
            """);
        command.AddParameter("$folder", folderId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return new LibraryFolderRemovalPreview(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2));
    }

    /// <summary>
    /// Takes the folder out of the library: marked removed (so it is no longer watched or listed) and every record of it
    /// deleted, after a catalog backup. Throws, with nothing changed, when the backup cannot be made.
    /// </summary>
    /// <param name="progress">
    /// T172: how far it is, 0 to 1, by its steps: the catalog backup (to 0.15), the deletes of the one transaction (to
    /// 0.85, one step a statement), then the preview files (to 1). Nothing else changes.
    /// </param>
    public async Task<LibraryFolderRemovalResult> RemoveFolderAsync(string folderId, CancellationToken cancellationToken = default, IProgress<double>? progress = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderId);
        if (folderId == LibraryFolderRepository.InternalOriginalsFolderId)
        {
            throw new InvalidOperationException(PearlPhotos.Core.Localization.Strings.Folders_OriginalsCannotBeRemoved);
        }

        progress?.Report(0);
        var backup = await BackupFirstAsync(cancellationToken).ConfigureAwait(false);
        progress?.Report(BackupShare);
        var (records, thumbnails, jobs) = await DeleteRecordsAsync(
                "storage_folder_id = $folder",
                folderId,
                markFolderRemoved: true,
                cancellationToken,
                progress)
            .ConfigureAwait(false);
        progress?.Report(1);
        var message = $"Folder {folderId} removed from the library: {records} record(s), {thumbnails} preview file(s) and {jobs} job(s) removed. No file on disk was touched. Catalog backup first: {Path.GetFileName(backup)}.";
        PearlLog.Info("folders", message);
        await RecordAsync(DiagnosticEventCodes.LibraryFolderRecordsRemoved, message, cancellationToken).ConfigureAwait(false);
        return new LibraryFolderRemovalResult(records, thumbnails, jobs, backup);
    }

    /// <summary>
    /// Records of folders removed before T126 (they stayed in the catalog, hidden, and were counted in the size and the
    /// background work): removed the same way, after a catalog backup. Null when there is nothing to remove (the usual
    /// case: one count). Once done, the next opening finds nothing.
    /// </summary>
    public async Task<LibraryFolderRemovalResult?> RemoveLeftoversAsync(CancellationToken cancellationToken = default)
    {
        int leftovers;
        await using (var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        await using (var count = connection.CreateCommand($"SELECT COUNT(*) FROM assets WHERE {LeftoverCondition};"))
        {
            leftovers = Convert.ToInt32(await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        }

        if (leftovers == 0)
        {
            return null;
        }

        var backup = await BackupFirstAsync(cancellationToken).ConfigureAwait(false);
        var (records, thumbnails, jobs) = await DeleteRecordsAsync(LeftoverCondition, null, markFolderRemoved: false, cancellationToken).ConfigureAwait(false);
        var message = $"Records of removed folders cleaned up: {records} record(s), {thumbnails} preview file(s) and {jobs} job(s) removed. No file on disk was touched. Catalog backup first: {Path.GetFileName(backup)}.";
        PearlLog.Info("folders", message);
        await RecordAsync(DiagnosticEventCodes.RemovedFolderLeftoversRemoved, message, cancellationToken).ConfigureAwait(false);
        return new LibraryFolderRemovalResult(records, thumbnails, jobs, backup);
    }

    private async Task<string> BackupFirstAsync(CancellationToken cancellationToken)
    {
        try
        {
            return (await new CatalogBackupService().CreateAsync(Paths, CatalogBackupKind.BeforeCleanup, cancellationToken: cancellationToken).ConfigureAwait(false)).Path;
        }
        catch (CatalogBackupException ex)
        {
            throw new InvalidOperationException($"Nothing was removed: the catalog backup could not be made first. {ex.Message}", ex);
        }
    }

    /// <summary>T172: the share of the backup and of the transaction in a removal's progress (the preview files: the rest).</summary>
    private const double BackupShare = 0.15, RecordsDoneShare = 0.85;

    /// <summary>Everything of the chosen records, set by set, in one transaction; the preview files after it commits.</summary>
    private async Task<(int Records, int Thumbnails, int Jobs)> DeleteRecordsAsync(string condition, string? folderId, bool markFolderRemoved, CancellationToken cancellationToken, IProgress<double>? progress = null)
    {
        var thumbnails = new List<string>();
        int records = 0, jobs = 0;
        await writeGate(async () =>
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            // T168: the one list of what refers to a record (AssetRecordRemoval), a DVD whole, in this transaction.
            await AssetRecordRemoval.PrepareAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(connection, transaction, $"INSERT INTO removing_assets (id) SELECT id FROM assets WHERE {condition};", folderId, cancellationToken).ConfigureAwait(false);
            await AssetRecordRemoval.WholeDvdsAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            thumbnails.AddRange(await AssetRecordRemoval.ThumbnailPathsAsync(connection, transaction, cancellationToken).ConfigureAwait(false));
            (records, jobs) = await AssetRecordRemoval.DeleteAsync(connection, transaction, DateTimeOffset.UtcNow, cancellationToken,
                progress is null ? null : (done, total) => progress.Report(BackupShare + ((RecordsDoneShare - BackupShare) * done / Math.Max(1, total)))).ConfigureAwait(false);

            if (markFolderRemoved && folderId is not null)
            {
                // Not listed, not watched; nothing of its last reading is kept for a later "Add folder".
                await ExecuteAsync(
                        connection,
                        transaction,
                        """
                        UPDATE library_folders
                        SET is_active = 0, is_default_import_destination = 0, file_count = 0, last_reconciled_at_utc = NULL, updated_at_utc = $now
                        WHERE id = $folder;
                        """,
                        folderId,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            await ExecuteAsync(connection, transaction, "DELETE FROM removing_assets;", folderId, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);

        var deleted = 0;
        var files = thumbnails.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        progress?.Report(RecordsDoneShare);
        for (var index = 0; index < files.Count; index++)
        {
            if (TryDeleteCacheFile(files[index]))
            {
                deleted++;
            }

            // About a hundred steps at most: the bar moves without a report for every file.
            if (progress is not null && (index + 1) % Math.Max(1, files.Count / 100) == 0)
            {
                progress.Report(RecordsDoneShare + ((1 - RecordsDoneShare) * (index + 1) / files.Count));
            }
        }

        return (records, deleted, jobs);
    }

    private static async Task<int> ExecuteAsync(SqliteConnection connection, SqliteTransaction transaction, string sql, string? folderId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand(sql, transaction);
        if (sql.Contains("$folder", StringComparison.Ordinal))
        {
            command.AddParameter("$folder", folderId ?? "");
        }

        if (sql.Contains("$now", StringComparison.Ordinal))
        {
            command.AddParameter("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));
        }

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A preview in Pearl's own cache (never a path outside it).</summary>
    private bool TryDeleteCacheFile(string relativePath)
    {
        try
        {
            var cache = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Paths.ThumbnailCache)) + Path.DirectorySeparatorChar;
            var full = AssetOriginalPathResolver.ResolveInsideDirectory(Paths.Root, relativePath);
            if (!full.StartsWith(cache, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)
                || (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            File.Delete(full);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            // Left for Library health, which finds previews no record uses.
            return false;
        }
    }

    private Task RecordAsync(string code, string message, CancellationToken cancellationToken)
        => new DiagnosticEventWriter(new DiagnosticEventRepository(Paths).AddAsync)
            .InfoAsync(DiagnosticModules.Library, code, message, cancellationToken: cancellationToken);
}
