using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>How much a place, or the library, holds: files and their size together.</summary>
public sealed record PhotoBackupAmount(int Files, long Bytes)
{
    public static PhotoBackupAmount None { get; } = new(0, 0);
}

/// <summary>
/// T114, the screen (Settings → Backups): what the screen reads besides the states the engine reports. Only reading:
/// the copies a place holds, the copies whose original is gone, the replaced versions on disk, and what the library
/// would copy. Copying, and every change to a place, stays in <see cref="PhotoBackupService"/> and <see cref="PhotoBackupPass"/>.
/// </summary>
public static class PhotoBackupReadings
{
    /// <summary>The checked copies a place holds whose original is still there ("48 189 files · 443 GB").</summary>
    public static Task<PhotoBackupAmount> CopiesAsync(PhotoBackupService service, string destinationId, CancellationToken cancellationToken = default)
        => AmountAsync(service, "SELECT COUNT(*), COALESCE(SUM(size), 0) FROM backup_files WHERE destination_id = $id AND source_gone_since_utc IS NULL;", destinationId, cancellationToken);

    /// <summary>D37: the copies a place keeps whose original was deleted (their number and size).</summary>
    public static Task<PhotoBackupAmount> DeletedInOriginalAsync(PhotoBackupService service, string destinationId, CancellationToken cancellationToken = default)
        => AmountAsync(service, "SELECT COUNT(*), COALESCE(SUM(size), 0) FROM backup_files WHERE destination_id = $id AND source_gone_since_utc IS NOT NULL;", destinationId, cancellationToken);

    /// <summary>
    /// What the library's photos and videos come to: every present file of an active folder and of Pearl Originals, not
    /// in Trash (what a pass copies; the sizes as the catalog knows them).
    /// </summary>
    public static async Task<PhotoBackupAmount> LibraryAsync(PhotoBackupService service, CancellationToken cancellationToken = default)
    {
        await using var connection = await service.OpenConnectionForBackupAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT COUNT(*), COALESCE(SUM(COALESCE(a.source_size, a.file_size, 0)), 0)
            FROM assets a
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            WHERE a.is_deleted = 0 AND a.deleted_permanently_at_utc IS NULL AND a.source_state <> 'Missing'
              AND (a.storage_folder_id IS NULL OR a.storage_folder_id = 'internal-originals' OR lf.is_active = 1);
            """);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new PhotoBackupAmount(reader.GetInt32(0), reader.GetInt64(1))
            : PhotoBackupAmount.None;
    }

    /// <summary>A copy's whole path in its place (never outside it).</summary>
    public static string CopyFullPath(PhotoBackupDestination destination, string copyPath)
        => PhotoBackupService.InsidePlace(destination.RootPath, copyPath);

    /// <summary>The replaced versions' folder of a place (&lt;place&gt;\Прежние версии).</summary>
    public static string PreviousVersionsFolder(PhotoBackupDestination destination)
        => PhotoBackupService.InsidePlace(destination.RootPath, destination.PreviousVersionsName);

    /// <summary>D37, D44: the replaced versions kept in a place, counted on disk (none when the place is not there).</summary>
    public static PhotoBackupAmount PreviousVersions(PhotoBackupDestination destination)
    {
        var folder = PreviousVersionsFolder(destination);
        if (!Directory.Exists(folder))
        {
            return PhotoBackupAmount.None;
        }

        var files = 0;
        long bytes = 0;
        try
        {
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            {
                files++;
                bytes += file.Length;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Counted as far as it could be read.
        }

        return new PhotoBackupAmount(files, bytes);
    }

    /// <summary>The replaced versions' files of a place (for clearing them: only inside that folder).</summary>
    public static IReadOnlyList<string> PreviousVersionFiles(PhotoBackupDestination destination)
    {
        var folder = PreviousVersionsFolder(destination);
        if (!Directory.Exists(folder))
        {
            return [];
        }

        try
        {
            return Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static async Task<PhotoBackupAmount> AmountAsync(PhotoBackupService service, string sql, string destinationId, CancellationToken cancellationToken)
    {
        await using var connection = await service.OpenConnectionForBackupAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(sql);
        command.AddParameter("$id", destinationId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new PhotoBackupAmount(reader.GetInt32(0), reader.GetInt64(1))
            : PhotoBackupAmount.None;
    }
}
