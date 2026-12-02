using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>An iPhone Pearl has read from: by the hash of its device id ("iphone-366a0767915b").</summary>
public sealed record IPhoneKnownDevice(
    string Id,
    string DeviceKey,
    string DisplayName,
    string? Model,
    DateTimeOffset FirstSeenUtc,
    DateTimeOffset LastSeenUtc,
    DateTimeOffset? PreviousVisitUtc);

/// <summary>A photo folder of a known iPhone: how many objects it held when last listed, and how many of them were read.</summary>
public sealed record IPhoneKnownFolder(string Path, int? ChildCount, int ReadCount, DateTimeOffset? ListedAtUtc, DateTimeOffset? ReadAtUtc, DateTimeOffset? MissingSinceUtc = null, DateTimeOffset? AbsentSinceUtc = null)
{
    /// <summary>Read in full at its last listing: its saved files stand for it until its count changes.</summary>
    public bool IsRead => ChildCount is { } count && ReadAtUtc is not null && ReadCount >= count;
}

/// <summary>What a scan reads of a file. Folder, name, size and creation date are its key (T73a: the iPhone's numbers change).</summary>
public sealed record IPhoneFileFacts(
    string FolderPath,
    string Name,
    long? Size,
    DateTimeOffset? CreatedAtUtc,
    DateTimeOffset? ModifiedAtUtc = null,
    string? MediaType = null,
    // The object number it had when last read: a hint only, valid in that connection (T73a), never part of the key.
    string? ObjectId = null);

/// <summary>A file of a known iPhone as saved: since when it was seen, whether it went, changed on the phone or was imported.</summary>
public sealed record IPhoneKnownFile(
    IPhoneFileFacts Facts,
    DateTimeOffset FirstSeenUtc,
    DateTimeOffset LastSeenUtc,
    DateTimeOffset? GoneSinceUtc,
    DateTimeOffset? ChangedOnPhoneUtc,
    string? AssetId,
    // When it came to the iPhone as far as Pearl can tell; null for old files merely read for the first time (T73c).
    DateTimeOffset? ArrivedUtc = null);

/// <summary>What saving one folder's read changed: files in it now, new ones, gone ones, and ones changed on the phone.</summary>
public sealed record IPhoneFolderSaved(int Files, int New, int Gone, int Changed);

/// <summary>
/// What Pearl has read from each iPhone (schema v17, T73b): saved folder by folder as a scan reads, so a pulled cable, a
/// lock, a time limit or closing Pearl loses nothing, and a known iPhone shows its list at once. Nothing here is ever sent
/// to the iPhone; forgetting an iPhone deletes only these rows.
/// </summary>
public sealed class IPhoneMemoryStore : SqliteRepositoryBase
{
    // Unknown size or date are stored as these, so the key columns hold no NULL.
    private const long UnknownSize = -1;
    private const string UnknownDate = "";

    public IPhoneMemoryStore(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    public async Task<IPhoneKnownDevice?> FindDeviceAsync(string deviceKey, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("SELECT * FROM iphone_devices WHERE device_key = $key;");
        command.AddParameter("$key", deviceKey);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadDevice(reader) : null;
    }

    public async Task<IReadOnlyList<IPhoneKnownDevice>> ListDevicesAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("SELECT * FROM iphone_devices ORDER BY last_seen_utc DESC;");
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var devices = new List<IPhoneKnownDevice>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            devices.Add(ReadDevice(reader));
        }

        return devices;
    }

    /// <summary>
    /// The iPhone is connected (again): known by its key, or remembered now. When it comes back after a while (more than
    /// <see cref="VisitGap"/> since it was last seen), its previous visit becomes when it was last seen, so "new since last
    /// time" means first seen after that; a scan resumed after a pulled cable or a lock is the same visit.
    /// </summary>
    public async Task<IPhoneKnownDevice> BeginVisitAsync(string deviceKey, string displayName, string? model, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var known = await FindDeviceAsync(deviceKey, cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        if (known is null)
        {
            await using var insert = connection.CreateCommand(
                """
                INSERT INTO iphone_devices (id, device_key, display_name, model, first_seen_utc, last_seen_utc, previous_visit_utc)
                VALUES ($id, $key, $name, $model, $now, $now, NULL);
                """);
            insert.AddParameter("$id", AssetId.New().Value);
            insert.AddParameter("$key", deviceKey);
            insert.AddParameter("$name", displayName);
            insert.AddParameter("$model", model);
            insert.AddParameter("$now", SqliteValue.ToUtcString(now));
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var previous = now - known.LastSeenUtc > VisitGap ? known.LastSeenUtc : known.PreviousVisitUtc;
            await using var update = connection.CreateCommand(
                """
                UPDATE iphone_devices
                SET display_name = $name, model = COALESCE($model, model), last_seen_utc = $now, previous_visit_utc = $previous
                WHERE id = $id;
                """);
            update.AddParameter("$id", known.Id);
            update.AddParameter("$name", displayName);
            update.AddParameter("$model", model);
            update.AddParameter("$now", SqliteValue.ToUtcString(now));
            update.AddParameter("$previous", SqliteValue.ToDbDate(previous));
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return (await FindDeviceAsync(deviceKey, cancellationToken).ConfigureAwait(false))!;
    }

    /// <summary>How long an iPhone must have been away for its next connection to count as a new visit.</summary>
    public static readonly TimeSpan VisitGap = TimeSpan.FromMinutes(10);

    /// <summary>Still connected and being read: last seen now (the previous visit stays).</summary>
    public async Task TouchAsync(string deviceId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("UPDATE iphone_devices SET last_seen_utc = $now WHERE id = $id;");
        command.AddParameter("$id", deviceId);
        command.AddParameter("$now", SqliteValue.ToUtcString(now));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<IPhoneKnownFolder>> ListFoldersAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            "SELECT path, child_count, read_count, listed_at_utc, read_at_utc, missing_since_utc, absent_since_utc FROM iphone_folders WHERE device_id = $id ORDER BY path DESC;");
        command.AddParameter("$id", deviceId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var folders = new List<IPhoneKnownFolder>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            folders.Add(new IPhoneKnownFolder(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetInt32(1),
                reader.GetInt32(2),
                SqliteValue.GetNullableDate(reader, "listed_at_utc"),
                SqliteValue.GetNullableDate(reader, "read_at_utc"),
                SqliteValue.GetNullableDate(reader, "missing_since_utc"),
                SqliteValue.GetNullableDate(reader, "absent_since_utc")));
        }

        return folders;
    }

    /// <summary>
    /// The folders as listed now, with how many objects each holds (listing ids is cheap: T73a, 6 s on the 15 Pro). A
    /// folder whose count changed is no longer read in full. A saved folder not listed is returned and kept, with its
    /// files: an iPhone can show only part of its folders (T73b: 96 of 118 on the 15 Pro), and people report it lasting
    /// over reconnects and days, so not listed never means deleted. "Forget this iPhone" is what removes them.
    /// </summary>
    public async Task<IReadOnlyList<string>> SaveListingAsync(
        string deviceId,
        IReadOnlyDictionary<string, int> childCounts,
        DateTimeOffset now,
        CancellationToken cancellationToken = default,
        bool leftOutMayBeThere = false)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (var upsert = connection.CreateCommand(
            """
            INSERT INTO iphone_folders (device_id, path, child_count, read_count, listed_at_utc, read_at_utc)
            VALUES ($device, $path, $count, 0, $now, NULL)
            ON CONFLICT(device_id, path) DO UPDATE SET
                read_count = CASE WHEN iphone_folders.child_count = excluded.child_count THEN iphone_folders.read_count ELSE 0 END,
                -- A folder read in full keeps that date when its listing changes: a file that comes to it later has arrived.
                read_at_utc = CASE
                    WHEN iphone_folders.child_count = excluded.child_count THEN iphone_folders.read_at_utc
                    WHEN excluded.child_count > 0 AND iphone_folders.read_count >= iphone_folders.child_count THEN iphone_folders.read_at_utc
                    ELSE NULL END,
                child_count = excluded.child_count,
                listed_at_utc = excluded.listed_at_utc,
                missing_since_utc = NULL,
                absent_since_utc = NULL;
            """,
            transaction))
        {
            upsert.AddParameter("$device", deviceId);
            upsert.AddParameter("$now", SqliteValue.ToUtcString(now));
            var path = upsert.AddParameter("$path", null);
            var count = upsert.AddParameter("$count", null);
            foreach (var (folder, children) in childCounts)
            {
                path.Value = folder;
                count.Value = children;
                await upsert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        var hidden = (await ListFolderPathsAsync(connection, transaction, deviceId, cancellationToken).ConfigureAwait(false))
            .Where(folder => !childCounts.ContainsKey(folder))
            .ToList();
        foreach (var folder in hidden)
        {
            // Left out of a short listing, or one that can't be checked, it may well be there; left out of a whole one it isn't
            // (T77). A folder already known to be away stays so: such a listing says nothing about it.
            await using var mark = connection.CreateCommand(
                leftOutMayBeThere
                    ? "UPDATE iphone_folders SET missing_since_utc = COALESCE(missing_since_utc, $now) WHERE device_id = $device AND path = $path AND absent_since_utc IS NULL;"
                    : "UPDATE iphone_folders SET absent_since_utc = COALESCE(absent_since_utc, $now), missing_since_utc = NULL WHERE device_id = $device AND path = $path;",
                transaction);
            mark.AddParameter("$device", deviceId);
            mark.AddParameter("$path", folder);
            mark.AddParameter("$now", SqliteValue.ToUtcString(now));
            await mark.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return hidden;
    }

    /// <summary>
    /// A folder read in full: its files now, in one transaction. Files seen before keep when they were first seen; new ones
    /// are first seen now; saved ones not there any more are gone since now. A new file with the name stem and creation
    /// date of one that just went (an edited Live Photo delivered as HEIC instead of JPG, or with another size) is the same
    /// photo changed on the phone, not a new one.
    /// </summary>
    public async Task<IPhoneFolderSaved> SaveFolderAsync(
        string deviceId,
        string folderPath,
        IReadOnlyList<IPhoneFileFacts> files,
        int objectsRead,
        DateTimeOffset now,
        CancellationToken cancellationToken = default,
        int? objectsListed = null)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var saved = await ReadFolderFilesAsync(connection, transaction, deviceId, folderPath, cancellationToken).ConfigureAwait(false);
        var present = files.GroupBy(Key).Select(group => group.First()).ToDictionary(Key);
        // Objects that answered nothing may be any file: nothing is taken for gone from a read like that (T73c), and the
        // folder stays "not read in full", so the next look tries them again.
        var complete = objectsListed is not { } listed || objectsRead >= listed;
        var goneNow = !complete ? [] : saved.Values.Where(file => file.GoneSinceUtc is null && !present.ContainsKey(Key(file.Facts))).ToList();
        var stamp = SqliteValue.ToUtcString(now);
        var baseline = await ReadBaselineAsync(connection, transaction, deviceId, cancellationToken).ConfigureAwait(false);
        var readBefore = saved.Count > 0 && await WasReadInFullAsync(connection, transaction, deviceId, folderPath, cancellationToken).ConfigureAwait(false);

        int added = 0, changed = 0;
        foreach (var (key, facts) in present)
        {
            var known = saved.GetValueOrDefault(key);
            var replaces = known is null && goneNow.Any(old => SamePhoto(old.Facts, facts));
            await using var upsert = connection.CreateCommand(
                """
                INSERT INTO iphone_files (device_id, folder_path, name, size, created_utc, modified_utc, media_type, first_seen_utc, last_seen_utc, gone_since_utc, changed_on_phone_utc, asset_id, object_id, arrived_utc)
                VALUES ($device, $folder, $name, $size, $created, $modified, $media, $now, $now, NULL, $changed, NULL, $object, $arrived)
                ON CONFLICT(device_id, folder_path, name, size, created_utc) DO UPDATE SET
                    modified_utc = excluded.modified_utc,
                    object_id = COALESCE(excluded.object_id, iphone_files.object_id),
                    media_type = COALESCE(excluded.media_type, iphone_files.media_type),
                    last_seen_utc = excluded.last_seen_utc,
                    gone_since_utc = NULL;
                """,
                transaction);
            upsert.AddParameter("$device", deviceId);
            upsert.AddParameter("$folder", folderPath);
            upsert.AddParameter("$name", facts.Name);
            upsert.AddParameter("$size", facts.Size ?? UnknownSize);
            upsert.AddParameter("$created", facts.CreatedAtUtc is { } created ? SqliteValue.ToUtcString(created) : UnknownDate);
            upsert.AddParameter("$modified", SqliteValue.ToDbDate(facts.ModifiedAtUtc));
            upsert.AddParameter("$media", facts.MediaType);
            upsert.AddParameter("$object", facts.ObjectId);
            upsert.AddParameter("$now", stamp);
            upsert.AddParameter("$changed", replaces ? stamp : null);
            upsert.AddParameter("$arrived", !replaces && IsArrival(readBefore, folderPath, facts, baseline) ? stamp : null);
            await upsert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (known is null)
            {
                if (replaces)
                {
                    changed++;
                }
                else
                {
                    added++;
                }
            }
        }

        foreach (var old in goneNow)
        {
            await using var gone = connection.CreateCommand(
                "UPDATE iphone_files SET gone_since_utc = $now WHERE device_id = $device AND folder_path = $folder AND name = $name AND size = $size AND created_utc = $created;",
                transaction);
            gone.AddParameter("$device", deviceId);
            gone.AddParameter("$folder", folderPath);
            AddKey(gone, old.Facts);
            gone.AddParameter("$now", stamp);
            await gone.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var folder = connection.CreateCommand(
            """
            INSERT INTO iphone_folders (device_id, path, child_count, read_count, listed_at_utc, read_at_utc)
            VALUES ($device, $path, $count, $read, $now, $now)
            ON CONFLICT(device_id, path) DO UPDATE SET
                child_count = excluded.child_count,
                read_count = excluded.read_count,
                listed_at_utc = excluded.listed_at_utc,
                read_at_utc = excluded.read_at_utc;
            """,
            transaction))
        {
            folder.AddParameter("$device", deviceId);
            folder.AddParameter("$path", folderPath);
            folder.AddParameter("$count", objectsListed ?? objectsRead);
            folder.AddParameter("$read", objectsRead);
            folder.AddParameter("$now", stamp);
            await folder.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new IPhoneFolderSaved(present.Count, added, goneNow.Count, changed);
    }

    /// <summary>
    /// Whether a file read for the first time really came to the iPhone since the last visit, not merely hadn't been read
    /// (T73c: a first scan cut off, a hidden folder that appears, a month removed from the list, files that didn't answer at
    /// the folder's first read). It did when its folder had been read in full before (any new file there, even with an old
    /// date: AirDrop, saved pictures); when it was made since; or when
    /// its month folder is later than the last visit's month. "Since" is the previous visit, on a first visit the first look.
    /// </summary>
    private static bool IsArrival(bool folderWasRead, string folderPath, IPhoneFileFacts facts, DateTimeOffset baseline)
    {
        if (folderWasRead || facts.CreatedAtUtc >= baseline)
        {
            return true;
        }

        var name = folderPath[(folderPath.LastIndexOf('/') + 1)..];
        return name.Length >= 6 && int.TryParse(name.AsSpan(0, 6), out var month) && month > (baseline.UtcDateTime.Year * 100) + baseline.UtcDateTime.Month;
    }

    /// <summary>Read in full as of the last listing: all it listed, or it kept its date when the listing changed and its count was reset.</summary>
    private static async Task<bool> WasReadInFullAsync(SqliteConnection connection, SqliteTransaction transaction, string deviceId, string folderPath, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand(
            """
            SELECT 1 FROM iphone_folders
            WHERE device_id = $device AND path = $path AND read_at_utc IS NOT NULL AND (read_count = 0 OR read_count >= child_count);
            """,
            transaction);
        command.AddParameter("$device", deviceId);
        command.AddParameter("$path", folderPath);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    private static async Task<DateTimeOffset> ReadBaselineAsync(SqliteConnection connection, SqliteTransaction transaction, string deviceId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand("SELECT * FROM iphone_devices WHERE id = $id;", transaction);
        command.AddParameter("$id", deviceId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return DateTimeOffset.MaxValue;
        }

        var device = ReadDevice(reader);
        return device.PreviousVisitUtc ?? device.FirstSeenUtc;
    }

    /// <summary>"New since last time": files that came to the iPhone since its previous visit, not changed and not imported.</summary>
    public async Task<IReadOnlyList<IPhoneKnownFile>> ListNewSinceLastVisitAsync(IPhoneKnownDevice device, CancellationToken cancellationToken = default)
        => (await ListFilesAsync(device.Id, cancellationToken: cancellationToken).ConfigureAwait(false))
            .Where(file => file.ArrivedUtc is { } arrived
                           && (device.PreviousVisitUtc is not { } previous || arrived > previous)
                           && file.ChangedOnPhoneUtc is null
                           && file.AssetId is null)
            .ToList();

    /// <summary>
    /// "Forget these months" (T73c, T77): the saved record of the folders the iPhone doesn't show, and only that. A
    /// month that is really still there comes back by itself the next time it is read, and its files aren't new.
    /// </summary>
    public async Task<int> ForgetHiddenFoldersAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            DELETE FROM iphone_files WHERE device_id = $id AND folder_path IN (SELECT path FROM iphone_folders WHERE device_id = $id AND missing_since_utc IS NOT NULL);
            DELETE FROM iphone_folders WHERE device_id = $id AND missing_since_utc IS NOT NULL;
            """,
            transaction);
        command.AddParameter("$id", deviceId);
        var changed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return changed;
    }

    /// <summary>
    /// The device's files, newest folder first: not those of a folder a whole listing doesn't have. Asked for those gone too
    /// (<paramref name="includeGone"/>): every row Pearl keeps.
    /// </summary>
    public async Task<IReadOnlyList<IPhoneKnownFile>> ListFilesAsync(string deviceId, bool includeGone = false, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $"SELECT * FROM iphone_files WHERE device_id = $device{(includeGone ? "" : " AND gone_since_utc IS NULL AND folder_path NOT IN (SELECT path FROM iphone_folders WHERE device_id = $device AND absent_since_utc IS NOT NULL)")} ORDER BY folder_path DESC, name;");
        command.AddParameter("$device", deviceId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var files = new List<IPhoneKnownFile>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            files.Add(ReadFile(reader));
        }

        return files;
    }

    /// <summary>The file was imported into the library as this asset.</summary>
    public async Task MarkImportedAsync(string deviceKey, IPhoneFileFacts facts, string assetId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            UPDATE iphone_files SET asset_id = $asset
            WHERE device_id = (SELECT id FROM iphone_devices WHERE device_key = $key)
              AND folder_path = $folder AND name = $name AND size = $size AND created_utc = $created;
            """);
        command.AddParameter("$asset", assetId);
        command.AddParameter("$key", deviceKey);
        command.AddParameter("$folder", facts.FolderPath);
        AddKey(command, facts);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// A known iPhone of this model whose saved folders the iPhone shows now with the same counts (T73b: the fallback
    /// when its device hash is not the saved one). At least three folders and nine in ten of its saved folders must
    /// match, so another iPhone of the same model isn't taken for it. Null when none or more than one matches.
    /// </summary>
    public async Task<IPhoneKnownDevice?> FindByListingAsync(string? model, IReadOnlyDictionary<string, int> childCounts, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(model) || childCounts.Count < 3)
        {
            return null;
        }

        var matches = new List<IPhoneKnownDevice>();
        foreach (var device in await ListDevicesAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!string.Equals(device.Model, model, StringComparison.Ordinal))
            {
                continue;
            }

            var folders = await ListFoldersAsync(device.Id, cancellationToken).ConfigureAwait(false);
            var same = folders.Count(folder => childCounts.TryGetValue(folder.Path, out var count) && count == folder.ChildCount);
            if (same >= 3 && same * 10 >= folders.Count * 9)
            {
                matches.Add(device);
            }
        }

        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>The known iPhone is now known by this key (its device hash changed: another Windows, a reset).</summary>
    public async Task RekeyAsync(string deviceId, string deviceKey, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("UPDATE iphone_devices SET device_key = $key WHERE id = $id;");
        command.AddParameter("$id", deviceId);
        command.AddParameter("$key", deviceKey);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>"Forget this iPhone": everything Pearl saved about it, and only that. Nothing on the iPhone is touched.</summary>
    public async Task ForgetAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (var command = connection.CreateCommand(
            """
            DELETE FROM iphone_files WHERE device_id = $id;
            DELETE FROM iphone_folders WHERE device_id = $id;
            DELETE FROM iphone_devices WHERE id = $id;
            """,
            transaction))
        {
            command.AddParameter("$id", deviceId);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The same photo by its name without extension and its creation date (what an edit on the phone keeps).</summary>
    private static bool SamePhoto(IPhoneFileFacts old, IPhoneFileFacts now)
        => old.CreatedAtUtc is not null
           && old.CreatedAtUtc == now.CreatedAtUtc
           && string.Equals(Path.GetFileNameWithoutExtension(old.Name), Path.GetFileNameWithoutExtension(now.Name), StringComparison.OrdinalIgnoreCase);

    private static (string Name, long Size, string Created) Key(IPhoneFileFacts facts)
        => (facts.Name, facts.Size ?? UnknownSize, facts.CreatedAtUtc is { } created ? SqliteValue.ToUtcString(created) : UnknownDate);

    private static void AddKey(SqliteCommand command, IPhoneFileFacts facts)
    {
        var (name, size, created) = Key(facts);
        command.AddParameter("$name", name);
        command.AddParameter("$size", size);
        command.AddParameter("$created", created);
    }

    private static async Task<Dictionary<(string, long, string), IPhoneKnownFile>> ReadFolderFilesAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string deviceId,
        string folderPath,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand("SELECT * FROM iphone_files WHERE device_id = $device AND folder_path = $folder;", transaction);
        command.AddParameter("$device", deviceId);
        command.AddParameter("$folder", folderPath);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var files = new Dictionary<(string, long, string), IPhoneKnownFile>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var file = ReadFile(reader);
            files[Key(file.Facts)] = file;
        }

        return files;
    }

    private static async Task<List<string>> ListFolderPathsAsync(SqliteConnection connection, SqliteTransaction transaction, string deviceId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand("SELECT path FROM iphone_folders WHERE device_id = $device;", transaction);
        command.AddParameter("$device", deviceId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var paths = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            paths.Add(reader.GetString(0));
        }

        return paths;
    }

    private static IPhoneKnownDevice ReadDevice(SqliteDataReader reader)
        => new(
            reader.GetString(reader.GetOrdinal("id")),
            reader.GetString(reader.GetOrdinal("device_key")),
            reader.GetString(reader.GetOrdinal("display_name")),
            SqliteValue.GetNullableString(reader, "model"),
            SqliteValue.ParseDate(reader.GetString(reader.GetOrdinal("first_seen_utc"))),
            SqliteValue.ParseDate(reader.GetString(reader.GetOrdinal("last_seen_utc"))),
            SqliteValue.GetNullableDate(reader, "previous_visit_utc"));

    private static IPhoneKnownFile ReadFile(SqliteDataReader reader)
    {
        var size = reader.GetInt64(reader.GetOrdinal("size"));
        var created = reader.GetString(reader.GetOrdinal("created_utc"));
        return new IPhoneKnownFile(
            new IPhoneFileFacts(
                reader.GetString(reader.GetOrdinal("folder_path")),
                reader.GetString(reader.GetOrdinal("name")),
                size == UnknownSize ? null : size,
                created.Length == 0 ? null : SqliteValue.ParseDate(created),
                SqliteValue.GetNullableDate(reader, "modified_utc"),
                SqliteValue.GetNullableString(reader, "media_type"),
                SqliteValue.GetNullableString(reader, "object_id")),
            SqliteValue.ParseDate(reader.GetString(reader.GetOrdinal("first_seen_utc"))),
            SqliteValue.ParseDate(reader.GetString(reader.GetOrdinal("last_seen_utc"))),
            SqliteValue.GetNullableDate(reader, "gone_since_utc"),
            SqliteValue.GetNullableDate(reader, "changed_on_phone_utc"),
            SqliteValue.GetNullableString(reader, "asset_id"),
            SqliteValue.GetNullableDate(reader, "arrived_utc"));
    }
}
