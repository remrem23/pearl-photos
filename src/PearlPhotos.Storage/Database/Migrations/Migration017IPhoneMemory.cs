using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

/// <summary>
/// Schema v17: what Pearl has read from each iPhone (T73b, D22), so a scan is never lost to a pulled cable, a lock or a
/// restart, and a known iPhone shows its list at once and reads again only what changed. Three tables:
/// <c>iphone_devices</c> (one row an iPhone, by the hash of its device id), <c>iphone_folders</c> (each photo folder: how
/// many objects it held when listed and how many of them were read) and <c>iphone_files</c> (each file by folder, name,
/// size and creation date: the iPhone's object numbers change on every connection, so the last one seen is kept only as a
/// hint, used after the file is checked by its key). Additive only;
/// "Forget this iPhone" deletes a device's rows and nothing else.
/// </summary>
public sealed class Migration017IPhoneMemory : IDatabaseMigration
{
    public int Version => 17;

    public string Name => "iPhone memory";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
    {
        await using var command = connection.CreateCommand(
            """
            CREATE TABLE IF NOT EXISTS iphone_devices (
                id TEXT PRIMARY KEY,
                device_key TEXT NOT NULL,
                display_name TEXT NOT NULL,
                model TEXT NULL,
                first_seen_utc TEXT NOT NULL,
                last_seen_utc TEXT NOT NULL,
                previous_visit_utc TEXT NULL
            );

            CREATE UNIQUE INDEX IF NOT EXISTS idx_iphone_devices_key ON iphone_devices(device_key);

            CREATE TABLE IF NOT EXISTS iphone_folders (
                device_id TEXT NOT NULL REFERENCES iphone_devices(id) ON DELETE CASCADE,
                path TEXT NOT NULL,
                child_count INTEGER NULL,
                read_count INTEGER NOT NULL DEFAULT 0,
                listed_at_utc TEXT NULL,
                read_at_utc TEXT NULL,
                missing_since_utc TEXT NULL,
                PRIMARY KEY (device_id, path)
            );

            CREATE TABLE IF NOT EXISTS iphone_files (
                device_id TEXT NOT NULL REFERENCES iphone_devices(id) ON DELETE CASCADE,
                folder_path TEXT NOT NULL,
                name TEXT NOT NULL,
                size INTEGER NOT NULL,
                created_utc TEXT NOT NULL,
                modified_utc TEXT NULL,
                media_type TEXT NULL,
                first_seen_utc TEXT NOT NULL,
                last_seen_utc TEXT NOT NULL,
                gone_since_utc TEXT NULL,
                changed_on_phone_utc TEXT NULL,
                asset_id TEXT NULL,
                object_id TEXT NULL,
                arrived_utc TEXT NULL,
                PRIMARY KEY (device_id, folder_path, name, size, created_utc)
            );

            CREATE INDEX IF NOT EXISTS idx_iphone_files_first_seen ON iphone_files(device_id, first_seen_utc);
            """,
            transaction);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
