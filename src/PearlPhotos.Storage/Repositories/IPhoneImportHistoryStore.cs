using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>
/// One file an earlier iPhone import brought into the library (or found already there), as the iPhone described it
/// when it was scanned: its name, its size and its dates as the device reported them. Only items whose asset is still
/// in the library (not in Trash, not deleted) are listed.
/// </summary>
public sealed record IPhoneImportedItem(
    string SourceName,
    long? FileSize,
    DateTimeOffset? CapturedAtUtc,
    DateTimeOffset? ModifiedAtUtc,
    string AssetId);

/// <summary>
/// What earlier iPhone imports did, read from the import sessions in the catalog (T58). It lets a new scan recognise
/// items imported before without copying them again: the iPhone describes the same item the same way each time.
/// </summary>
public sealed class IPhoneImportHistoryStore : SqliteRepositoryBase
{
    public IPhoneImportHistoryStore(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    public async Task<IReadOnlyList<IPhoneImportedItem>> ListImportedItemsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT i.source_name, i.file_size, i.captured_at_utc, i.modified_at_utc, i.asset_id
            FROM import_session_items i
            JOIN import_sessions s ON s.id = i.session_id
            JOIN assets a ON a.id = i.asset_id
            WHERE s.source_type = $iphone
              AND i.status IN ($imported, $skipped)
              AND a.is_deleted = 0
              AND a.deleted_permanently_at_utc IS NULL;
            """);
        command.AddParameter("$iphone", "IPhone");
        command.AddParameter("$imported", ImportItemStatus.Imported.ToString());
        command.AddParameter("$skipped", ImportItemStatus.SkippedDuplicate.ToString());
        var items = new List<IPhoneImportedItem>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            items.Add(new IPhoneImportedItem(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetInt64(1),
                SqliteValue.GetNullableDate(reader, "captured_at_utc"),
                SqliteValue.GetNullableDate(reader, "modified_at_utc"),
                reader.GetString(4)));
        }

        return items;
    }
}
