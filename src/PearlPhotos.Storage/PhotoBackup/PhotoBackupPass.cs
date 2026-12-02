using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.Win32.SafeHandles;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>How a pass runs: when it waits, how it reports, and (tests) what the disk says.</summary>
public sealed record PhotoBackupPassOptions
{
    /// <summary>True while copying must wait (paused from the tray); checked between files and between blocks.</summary>
    public Func<bool> IsPaused { get; init; } = () => false;

    /// <summary>Waits while the person is busy with Pearl (scrolling the grid): the copy never competes with it.</summary>
    public Func<CancellationToken, Task>? WaitWhileBusy { get; init; }

    /// <summary>The state as it moves (at most a few times a second).</summary>
    public IProgress<PhotoBackupStatus>? Progress { get; init; }

    /// <summary>Free space on a place's drive; tests pretend. Null when not known.</summary>
    public Func<string, (long Free, long Total)?> DiskSpace { get; init; } = PhotoBackupDisk.Space;

    /// <summary>Tests: called after each block written to a temporary file (to break a copy in the middle).</summary>
    public Action<string, long>? AfterBlock { get; init; }

    /// <summary>Windows' I/O priority hint for reading the originals: 0 very low, 1 low, 2 normal.</summary>
    public int IoPriority { get; init; } = PhotoBackupDisk.DefaultIoPriority;

    /// <summary>
    /// Flush each copy to the disk before it is renamed into place. Off by default: measured on an HDD it cost about
    /// 110 ms a file (4.5 MB/s instead of 65); a pass that did not end (power cut) is checked again instead.
    /// </summary>
    public bool FlushEachFile { get; init; }

    /// <summary>Write the copies through Windows' cache straight to the disk.</summary>
    public bool WriteThrough { get; init; }

    /// <summary>The date the replaced versions' folder is named by (tests fix it).</summary>
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.Now;
}

/// <summary>
/// One pass over one place (T114): compares what the library holds (the catalog's present files of every library folder
/// and Pearl Originals) with what the place holds, and copies what is new or changed, each file read once at a very low
/// disk priority, written to a temporary file beside its place, flushed, read back and checked (size and SHA-256), then
/// renamed into place: a copy is whole or not there. A changed file's older copy moves to the replaced versions' folder
/// first (D37). Files whose original is gone stay and are listed. Progress is kept per file in the catalog, so a pass cut
/// off (Pearl closed, drive unplugged) goes on from where it stopped. When everything matches, a fresh copy of the
/// catalog goes beside the folders and the time is kept as the last full match.
/// </summary>
public sealed class PhotoBackupPass
{
    private const string TempSuffix = ".pearl-tmp";
    private const int BlockSize = 1024 * 1024;
    private const int RowsPerCommit = 25;

    private readonly PhotoBackupService service;
    private readonly PhotoBackupPassOptions options;
    private bool sharesDrive;

    public PhotoBackupPass(PhotoBackupService service, PhotoBackupPassOptions? options = null)
    {
        this.service = service;
        this.options = options ?? new PhotoBackupPassOptions();
    }

    private LibraryPaths Paths => service.LibraryPaths;

    /// <summary>Keeps this much free on a place's drive: 2 % of it, at least 2 GB and at most 20 GB.</summary>
    public static long ReserveFor(long totalBytes) => Math.Clamp(totalBytes / 50, 2L * 1024 * 1024 * 1024, 20L * 1024 * 1024 * 1024);

    /// <summary>The state of a place without copying (for the screen before a pass, and for places turned off).</summary>
    public async Task<PhotoBackupStatus> LookAsync(PhotoBackupDestination destination, CancellationToken cancellationToken = default)
    {
        sharesDrive = (await service.CheckPlaceAsync(destination.RootPath, cancellationToken).ConfigureAwait(false)).SharesDriveWithPhotos;
        var plan = await PlanAsync(destination, cancellationToken).ConfigureAwait(false);
        var space = Directory.Exists(destination.RootPath) ? options.DiskSpace(destination.RootPath) : null;
        var state = !destination.IsEnabled ? PhotoBackupState.Paused
            : !Directory.Exists(destination.RootPath) ? PhotoBackupState.Waiting
            : plan.ToCopy.Count == 0 ? PhotoBackupState.AllCopied
            : destination.LastError is not null ? PhotoBackupState.Error
            : PhotoBackupState.Unknown;
        return Status(destination, state, plan, 0, 0, space?.Free, destination.LastError);
    }

    /// <summary>One pass. Never throws for the place's own troubles (they are the returned state); throws on cancel.</summary>
    public async Task<PhotoBackupStatus> RunAsync(PhotoBackupDestination destination, CancellationToken cancellationToken = default)
    {
        sharesDrive = (await service.CheckPlaceAsync(destination.RootPath, cancellationToken).ConfigureAwait(false)).SharesDriveWithPhotos;
        var plan = await PlanAsync(destination, cancellationToken).ConfigureAwait(false);
        if (!destination.IsEnabled)
        {
            return Status(destination, PhotoBackupState.Paused, plan, 0, 0, null, null);
        }

        if (!Directory.Exists(destination.RootPath))
        {
            // The drive or the network folder is not there: the files wait, the next pass looks again.
            return Report(Status(destination, PhotoBackupState.Waiting, plan, 0, 0, null, null));
        }

        await MarkGoneAsync(destination, plan, cancellationToken).ConfigureAwait(false);
        CleanTemporaryFiles(destination.RootPath);
        if (await RecheckAfterUnfinishedPassAsync(destination, cancellationToken).ConfigureAwait(false) > 0)
        {
            plan = await PlanAsync(destination, cancellationToken).ConfigureAwait(false);
        }

        await SetPassStartedAsync(destination.Id, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
        try
        {
            return await CopyPlanAsync(destination, plan, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Ended (done, stopped, unplugged, Pearl closing): nothing to check again. Only a power cut or a crash leaves it.
            await SetPassStartedAsync(destination.Id, null, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task<PhotoBackupStatus> CopyPlanAsync(PhotoBackupDestination destination, Plan plan, CancellationToken cancellationToken)
    {
        if (plan.ToCopy.Count > 0)
        {
            PearlLog.Info("backup", $"Copying to {destination.RootPath}: {plan.ToCopy.Count} file(s), {plan.ToCopy.Sum(file => file.Size) / (1024 * 1024)} MB.");
        }

        int done = 0;
        long bytesDone = 0;
        var pending = new List<CopiedRow>();
        var lastReport = DateTime.MinValue;
        try
        {
            foreach (var file in plan.ToCopy)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await WaitAsync(cancellationToken).ConfigureAwait(false);
                var space = options.DiskSpace(destination.RootPath);
                if (space is { } known && known.Free - file.Size < ReserveFor(known.Total))
                {
                    await CommitAsync(destination.Id, pending, cancellationToken).ConfigureAwait(false);
                    PearlLog.Warning("backup", $"Copying to {destination.RootPath} stopped: {known.Free / (1024 * 1024)} MB free, the drive is not filled to the end.");
                    await RecordErrorAsync(destination.Id, null, cancellationToken).ConfigureAwait(false);
                    return Report(Status(destination, PhotoBackupState.LowSpace, plan, done, bytesDone, known.Free, null));
                }

                if (await CopyOneAsync(destination, file, cancellationToken).ConfigureAwait(false) is { } row)
                {
                    pending.Add(row);
                    done++;
                    bytesDone += row.Size;
                    if (pending.Count >= RowsPerCommit)
                    {
                        await CommitAsync(destination.Id, pending, cancellationToken).ConfigureAwait(false);
                    }
                }

                if (DateTime.UtcNow - lastReport > TimeSpan.FromMilliseconds(250))
                {
                    lastReport = DateTime.UtcNow;
                    Report(Status(destination, PhotoBackupState.Copying, plan, done, bytesDone, space?.Free, null));
                }
            }

            await CommitAsync(destination.Id, pending, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && !cancellationToken.IsCancellationRequested)
        {
            await CommitAsync(destination.Id, pending, CancellationToken.None).ConfigureAwait(false);
            if (!Directory.Exists(destination.RootPath))
            {
                // Unplugged in the middle: what was copied and checked stays done; the rest waits.
                PearlLog.Info("backup", $"{destination.RootPath} went away during copying: {done} file(s) copied, the rest waits.");
                return Report(Status(destination, PhotoBackupState.Waiting, plan, done, bytesDone, null, null));
            }

            PearlLog.Warning("backup", $"Copying to {destination.RootPath} stopped on an error.", ex);
            await RecordErrorAsync(destination.Id, ex.Message, CancellationToken.None).ConfigureAwait(false);
            return Report(Status(destination, PhotoBackupState.Error, plan, done, bytesDone, null, ex.Message));
        }
        catch (OperationCanceledException)
        {
            await CommitAsync(destination.Id, pending, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        // Everything matched: the catalog beside the folders, and the time of the full match.
        var catalogCopied = await CopyCatalogAsync(destination, cancellationToken).ConfigureAwait(false);
        await MarkFullMatchAsync(destination.Id, cancellationToken).ConfigureAwait(false);
        if (done > 0 || catalogCopied)
        {
            PearlLog.Info("backup", $"Copying to {destination.RootPath} done: {done} file(s), {bytesDone / (1024 * 1024)} MB; everything matches.");
        }

        var updated = await service.GetDestinationAsync(destination.Id, cancellationToken).ConfigureAwait(false) ?? destination;
        var after = await PlanAsync(updated, cancellationToken).ConfigureAwait(false);
        return Report(Status(updated, PhotoBackupState.AllCopied, after, 0, 0, options.DiskSpace(destination.RootPath)?.Free, null) with
        {
            FilesToCopy = done,
            FilesDone = done,
            BytesToCopy = bytesDone,
            BytesDone = bytesDone
        });
    }

    // What to copy ------------------------------------------------------------------------------------------------

    internal sealed record SourceFile(string Key, string AbsolutePath, string CopyPath, long Size, long MtimeTicks);

    private sealed record CopiedRow(string Key, string CopyPath, long Size, long MtimeTicks, string Sha256, bool Reappeared);

    private sealed record Plan(IReadOnlyList<SourceFile> ToCopy, IReadOnlyList<string> GoneKeys, IReadOnlyList<string> BackKeys, int Copied, int Gone);

    private sealed record StateRow(string CopyPath, long Size, long MtimeTicks, bool Gone);

    private async Task<Plan> PlanAsync(PhotoBackupDestination destination, CancellationToken cancellationToken)
    {
        var sources = await ListSourcesAsync(destination, cancellationToken).ConfigureAwait(false);
        var state = await LoadStateAsync(destination.Id, cancellationToken).ConfigureAwait(false);
        var toCopy = new List<SourceFile>();
        var back = new List<string>();
        foreach (var source in sources.Values)
        {
            if (!state.TryGetValue(source.Key, out var row) || row.Size != source.Size || row.MtimeTicks != source.MtimeTicks)
            {
                toCopy.Add(source);
            }
            else if (row.Gone)
            {
                back.Add(source.Key);
            }
        }

        var gone = state.Where(pair => !pair.Value.Gone && !sources.ContainsKey(pair.Key)).Select(pair => pair.Key).ToList();
        return new Plan(
            toCopy.OrderBy(file => file.CopyPath, StringComparer.OrdinalIgnoreCase).ToList(),
            gone,
            back,
            state.Count(pair => !pair.Value.Gone) - gone.Count + back.Count,
            state.Count(pair => pair.Value.Gone) + gone.Count - back.Count);
    }

    /// <summary>
    /// The files of the library now: every present record of an active folder and of Pearl Originals, not in Trash,
    /// keyed by folder and path; their place in the copy is the folder's name there and the same path.
    /// </summary>
    private async Task<Dictionary<string, SourceFile>> ListSourcesAsync(PhotoBackupDestination destination, CancellationToken cancellationToken)
    {
        var rows = new List<(string FolderId, LibraryFolderKind Kind, string Root, string DisplayName, string? Relative, string LibraryPath, long Size, long Mtime)>();
        await using (var connection = await service.OpenConnectionForBackupAsync(cancellationToken).ConfigureAwait(false))
        await using (var command = connection.CreateCommand(
            $"""
            SELECT COALESCE(a.storage_folder_id, 'internal-originals'), COALESCE(lf.kind, 'InternalOriginals'), COALESCE(lf.root_path, 'Originals'),
                   COALESCE(lf.display_name, 'Originals'), a.relative_path_within_folder, a.library_path,
                   COALESCE(a.source_size, a.file_size, 0), COALESCE(a.source_mtime_ticks, 0)
            FROM assets a
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            WHERE a.is_deleted = 0 AND a.deleted_permanently_at_utc IS NULL AND a.source_state <> 'Missing'
              AND (a.storage_folder_id IS NULL OR a.storage_folder_id = 'internal-originals' OR lf.is_active = 1);
            """))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add((reader.GetString(0), Enum.TryParse<LibraryFolderKind>(reader.GetString(1), out var kind) ? kind : LibraryFolderKind.UserMedia,
                    reader.GetString(2), reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetString(5),
                    reader.GetInt64(6), reader.GetInt64(7)));
            }
        }

        var names = await FolderNamesAsync(destination.Id, rows.Select(row => (row.FolderId, row.Kind, row.DisplayName)).Distinct().ToList(), cancellationToken).ConfigureAwait(false);
        var files = new Dictionary<string, SourceFile>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            string absolute, relative;
            try
            {
                if (!string.IsNullOrWhiteSpace(row.Relative))
                {
                    absolute = AssetOriginalPathResolver.ResolveInsideDirectory(AssetOriginalPathResolver.ResolveStorageRoot(Paths, row.Root), row.Relative);
                    relative = row.Relative.Replace('/', Path.DirectorySeparatorChar);
                }
                else
                {
                    absolute = AssetOriginalPathResolver.ResolveInsideDirectory(Paths.Root, row.LibraryPath);
                    relative = Path.GetRelativePath(Paths.Originals, absolute);
                    if (relative.StartsWith("..", StringComparison.Ordinal))
                    {
                        relative = Path.GetRelativePath(Paths.Root, absolute);
                    }
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
            {
                continue;
            }

            var (size, mtime) = (row.Size, row.Mtime);
            if (row.Kind == LibraryFolderKind.InternalOriginals || mtime == 0)
            {
                // The folder check keeps a library folder's size and date as on disk; Pearl Originals' copies are looked at.
                var info = new FileInfo(absolute);
                if (!info.Exists)
                {
                    continue;
                }

                (size, mtime) = (info.Length, info.LastWriteTimeUtc.Ticks);
            }

            var key = $"{row.FolderId}/{relative.Replace(Path.DirectorySeparatorChar, '/')}".ToLowerInvariant();
            files[key] = new SourceFile(key, absolute, Path.Combine(names[row.FolderId], relative), size, mtime);
        }

        return files;
    }

    /// <summary>Each folder's name in the place: its own name ("Photo"; "Photo (2)" for a second one), kept once chosen.</summary>
    private async Task<Dictionary<string, string>> FolderNamesAsync(string destinationId, IReadOnlyList<(string FolderId, LibraryFolderKind Kind, string DisplayName)> folders, CancellationToken cancellationToken)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        await using (var connection = await service.OpenConnectionForBackupAsync(cancellationToken).ConfigureAwait(false))
        await using (var command = connection.CreateCommand("SELECT folder_id, name FROM backup_folder_names WHERE destination_id = $id;"))
        {
            command.AddParameter("$id", destinationId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                names[reader.GetString(0)] = reader.GetString(1);
            }
        }

        var added = new List<(string FolderId, string Name)>();
        foreach (var (folderId, kind, displayName) in folders.DistinctBy(folder => folder.FolderId))
        {
            if (names.ContainsKey(folderId))
            {
                continue;
            }

            var wanted = kind == LibraryFolderKind.InternalOriginals ? PhotoBackupService.OriginalsFolderName : SafeName(displayName);
            var name = wanted;
            for (var number = 2; names.Values.Any(taken => string.Equals(taken, name, StringComparison.OrdinalIgnoreCase))
                                 || string.Equals(name, PhotoBackupService.CatalogFolderName, StringComparison.OrdinalIgnoreCase); number++)
            {
                name = $"{wanted} ({number})";
            }

            names[folderId] = name;
            added.Add((folderId, name));
        }

        if (added.Count > 0)
        {
            await service.WriteGate(async () =>
            {
                await using var connection = await service.OpenConnectionForBackupAsync(cancellationToken).ConfigureAwait(false);
                foreach (var (folderId, name) in added)
                {
                    await using var insert = connection.CreateCommand("INSERT OR IGNORE INTO backup_folder_names (destination_id, folder_id, name) VALUES ($id, $folder, $name);");
                    insert.AddParameter("$id", destinationId);
                    insert.AddParameter("$folder", folderId);
                    insert.AddParameter("$name", name);
                    await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }, cancellationToken).ConfigureAwait(false);
        }

        return names;
    }

    private static string SafeName(string name)
    {
        var clean = new string(name.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character).ToArray()).Trim().TrimEnd('.');
        return clean.Length == 0 ? "Folder" : clean;
    }

    private async Task<Dictionary<string, StateRow>> LoadStateAsync(string destinationId, CancellationToken cancellationToken)
    {
        var state = new Dictionary<string, StateRow>(StringComparer.Ordinal);
        await using var connection = await service.OpenConnectionForBackupAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("SELECT source_key, copy_path, size, mtime_ticks, source_gone_since_utc FROM backup_files WHERE destination_id = $id;");
        command.AddParameter("$id", destinationId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            state[reader.GetString(0)] = new StateRow(reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3), !reader.IsDBNull(4));
        }

        return state;
    }

    // Copying -----------------------------------------------------------------------------------------------------

    /// <summary>One file: whole and checked, or nothing (null when the original changed or went meanwhile).</summary>
    private async Task<CopiedRow?> CopyOneAsync(PhotoBackupDestination destination, SourceFile file, CancellationToken cancellationToken)
    {
        var source = new FileInfo(file.AbsolutePath);
        if (!source.Exists)
        {
            // The catalog has not seen it go yet (the folder check will): nothing to copy now.
            return null;
        }

        var size = source.Length;
        var mtime = source.LastWriteTimeUtc.Ticks;
        var target = PhotoBackupService.InsidePlace(destination.RootPath, file.CopyPath);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp = target + TempSuffix;
        string sourceHash;
        try
        {
            sourceHash = await WriteTemporaryAsync(file.AbsolutePath, temp, cancellationToken).ConfigureAwait(false);
            var written = new FileInfo(temp);
            if (written.Length != size || await HashFileAsync(temp, cancellationToken).ConfigureAwait(false) != sourceHash)
            {
                throw new IOException($"The copy of {file.AbsolutePath} did not match it after writing.");
            }

            source.Refresh();
            if (!source.Exists || source.Length != size || source.LastWriteTimeUtc.Ticks != mtime)
            {
                // Changed while it was being read: the next pass copies the new one.
                File.Delete(temp);
                return null;
            }

            File.SetLastWriteTimeUtc(temp, source.LastWriteTimeUtc);
            if (File.Exists(target))
            {
                if (await HashFileAsync(target, cancellationToken).ConfigureAwait(false) == sourceHash)
                {
                    // The same file is there already (a place that held this library's copy): kept, nothing replaced.
                    File.Delete(temp);
                    return new CopiedRow(file.Key, file.CopyPath, size, mtime, sourceHash, false);
                }

                MoveToPreviousVersions(destination, file.CopyPath, target);
            }

            File.Move(temp, target);
        }
        finally
        {
            if (File.Exists(temp))
            {
                TryDelete(temp);
            }
        }

        return new CopiedRow(file.Key, file.CopyPath, size, mtime, sourceHash, false);
    }

    /// <summary>D37: the older copy of a changed file goes to &lt;place&gt;\Прежние версии\&lt;date&gt;\ (same path).</summary>
    private void MoveToPreviousVersions(PhotoBackupDestination destination, string copyPath, string target)
    {
        var day = options.Now().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var aside = PhotoBackupService.InsidePlace(destination.RootPath, Path.Combine(destination.PreviousVersionsName, day, copyPath));
        Directory.CreateDirectory(Path.GetDirectoryName(aside)!);
        var free = aside;
        for (var number = 2; File.Exists(free); number++)
        {
            free = Path.Combine(Path.GetDirectoryName(aside)!, $"{Path.GetFileNameWithoutExtension(aside)} ({number}){Path.GetExtension(aside)}");
        }

        File.Move(target, free);
    }

    /// <summary>Reads the original once (very low disk priority), writes and flushes the temporary file; its SHA-256.</summary>
    private async Task<string> WriteTemporaryAsync(string sourcePath, string temp, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BlockSize];
        await using (var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan | FileOptions.Asynchronous))
        await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous | (options.WriteThrough ? FileOptions.WriteThrough : FileOptions.None)))
        {
            PhotoBackupDisk.LowerPriority(input.SafeFileHandle, options.IoPriority);
            long written = 0;
            int read;
            while ((read = await input.ReadAsync(buffer.AsMemory(0, BlockSize), cancellationToken).ConfigureAwait(false)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                written += read;
                options.AfterBlock?.Invoke(temp, written);
                if (options.IsPaused() || options.WaitWhileBusy is not null)
                {
                    await WaitAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            output.Flush(flushToDisk: options.FlushEachFile);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BlockSize, FileOptions.SequentialScan | FileOptions.Asynchronous);
        PhotoBackupDisk.LowerPriority(stream.SafeFileHandle, options.IoPriority);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
    }

    private async Task WaitAsync(CancellationToken cancellationToken)
    {
        while (options.IsPaused())
        {
            await Task.Delay(500, cancellationToken).ConfigureAwait(false);
        }

        if (options.WaitWhileBusy is { } busy)
        {
            await busy(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Temporary files a pass cut off left behind (Pearl's own: only "*.pearl-tmp", only in the place).</summary>
    private static void CleanTemporaryFiles(string root)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(root, "*" + TempSuffix, SearchOption.AllDirectories))
            {
                TryDelete(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Looked at again next pass.
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>The catalog beside the folders (&lt;place&gt;\Pearl Catalog\library.sqlite), written whole or not at all.</summary>
    private async Task<bool> CopyCatalogAsync(PhotoBackupDestination destination, CancellationToken cancellationToken)
    {
        var folder = PhotoBackupService.InsidePlace(destination.RootPath, PhotoBackupService.CatalogFolderName);
        var target = Path.Combine(folder, LibraryPaths.DatabaseFileName);
        if (File.Exists(target) && File.GetLastWriteTimeUtc(target) >= LastCatalogChangeUtc())
        {
            return false;
        }

        Directory.CreateDirectory(folder);
        var temp = target + TempSuffix;
        try
        {
            await using (var source = await service.OpenConnectionForBackupAsync(cancellationToken).ConfigureAwait(false))
            await using (var copy = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = temp, Pooling = false }.ToString()))
            {
                await copy.OpenAsync(cancellationToken).ConfigureAwait(false);
                // The copy that waits out a busy catalog (a checkpoint, a reader recovering the WAL).
                await CatalogSnapshotCopy.CopyAsync(source, copy, CatalogSnapshotCopy.DefaultWait, cancellationToken).ConfigureAwait(false);
            }

            File.Move(temp, target, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            PearlLog.Warning("backup", $"The catalog copy in {destination.RootPath} was not made this time.", ex);
            return false;
        }
        finally
        {
            if (File.Exists(temp))
            {
                TryDelete(temp);
            }
        }
    }

    private DateTime LastCatalogChangeUtc()
    {
        var wal = Paths.DatabaseFile + "-wal";
        var main = File.GetLastWriteTimeUtc(Paths.DatabaseFile);
        return File.Exists(wal) ? new[] { main, File.GetLastWriteTimeUtc(wal) }.Max() : main;
    }

    // State in the catalog ----------------------------------------------------------------------------------------

    private async Task CommitAsync(string destinationId, List<CopiedRow> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
        {
            return;
        }

        var batch = rows.ToList();
        rows.Clear();
        await service.WriteGate(async () =>
        {
            await using var connection = await service.OpenConnectionForBackupAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            foreach (var row in batch)
            {
                await using var command = connection.CreateCommand(
                    """
                    INSERT INTO backup_files (destination_id, source_key, copy_path, size, mtime_ticks, sha256, copied_at_utc, source_gone_since_utc)
                    VALUES ($id, $key, $path, $size, $mtime, $sha, $now, NULL)
                    ON CONFLICT(destination_id, source_key) DO UPDATE SET
                        copy_path = excluded.copy_path, size = excluded.size, mtime_ticks = excluded.mtime_ticks,
                        sha256 = excluded.sha256, copied_at_utc = excluded.copied_at_utc, source_gone_since_utc = NULL;
                    """,
                    transaction);
                command.AddParameter("$id", destinationId);
                command.AddParameter("$key", row.Key);
                command.AddParameter("$path", row.CopyPath);
                command.AddParameter("$size", row.Size);
                command.AddParameter("$mtime", row.MtimeTicks);
                command.AddParameter("$sha", row.Sha256);
                command.AddParameter("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>D37: originals gone since the last pass are marked (their copies stay); ones that came back are not.</summary>
    private async Task MarkGoneAsync(PhotoBackupDestination destination, Plan plan, CancellationToken cancellationToken)
    {
        if (plan.GoneKeys.Count == 0 && plan.BackKeys.Count == 0)
        {
            return;
        }

        await service.WriteGate(async () =>
        {
            await using var connection = await service.OpenConnectionForBackupAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            foreach (var (keys, sql) in new[]
                     {
                         (plan.GoneKeys, "UPDATE backup_files SET source_gone_since_utc = $now WHERE destination_id = $id AND source_key = $key AND source_gone_since_utc IS NULL;"),
                         (plan.BackKeys, "UPDATE backup_files SET source_gone_since_utc = NULL WHERE destination_id = $id AND source_key = $key;")
                     })
            {
                foreach (var key in keys)
                {
                    await using var command = connection.CreateCommand(sql, transaction);
                    command.AddParameter("$id", destination.Id);
                    command.AddParameter("$key", key);
                    command.AddParameter("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));
                    await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        if (plan.GoneKeys.Count > 0)
        {
            PearlLog.Info("backup", $"{plan.GoneKeys.Count} original(s) deleted since the last pass; their copies in {destination.RootPath} stay (listed for the person).");
        }
    }

    /// <summary>
    /// A pass that did not end (the power went, Windows crashed) may have left copies Windows had not written to the disk
    /// yet. Every file copied since that pass started is read again and checked against its SHA-256; one that does not
    /// match (or is gone) is Pearl's own unfinished write: it is removed with its record and copied again by this pass.
    /// </summary>
    private async Task<int> RecheckAfterUnfinishedPassAsync(PhotoBackupDestination destination, CancellationToken cancellationToken)
    {
        DateTimeOffset? started;
        var recent = new List<(string Key, string CopyPath, long Size, string Sha)>();
        await using (var connection = await service.OpenConnectionForBackupAsync(cancellationToken).ConfigureAwait(false))
        {
            await using (var read = connection.CreateCommand("SELECT pass_started_at_utc FROM backup_destinations WHERE id = $id;"))
            {
                read.AddParameter("$id", destination.Id);
                var value = await read.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                started = value is string text ? SqliteValue.ParseDate(text) : null;
            }

            if (started is null)
            {
                return 0;
            }

            await using var rows = connection.CreateCommand("SELECT source_key, copy_path, size, sha256 FROM backup_files WHERE destination_id = $id AND copied_at_utc >= $since;");
            rows.AddParameter("$id", destination.Id);
            rows.AddParameter("$since", SqliteValue.ToUtcString(started.Value.AddMinutes(-1)));
            await using var reader = await rows.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                recent.Add((reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetString(3)));
            }
        }

        var bad = new List<string>();
        foreach (var (key, copyPath, size, sha) in recent)
        {
            var file = PhotoBackupService.InsidePlace(destination.RootPath, copyPath);
            var fine = File.Exists(file) && new FileInfo(file).Length == size && await HashFileAsync(file, cancellationToken).ConfigureAwait(false) == sha;
            if (!fine)
            {
                if (File.Exists(file))
                {
                    TryDelete(file);
                }

                bad.Add(key);
            }
        }

        if (bad.Count > 0)
        {
            await service.WriteGate(async () =>
            {
                await using var connection = await service.OpenConnectionForBackupAsync(cancellationToken).ConfigureAwait(false);
                foreach (var key in bad)
                {
                    await using var delete = connection.CreateCommand("DELETE FROM backup_files WHERE destination_id = $id AND source_key = $key;");
                    delete.AddParameter("$id", destination.Id);
                    delete.AddParameter("$key", key);
                    await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }, cancellationToken).ConfigureAwait(false);
        }

        PearlLog.Info("backup", $"The last pass to {destination.RootPath} did not end: {recent.Count} recent copy(ies) checked again, {bad.Count} copied again.");
        return bad.Count;
    }

    private Task SetPassStartedAsync(string destinationId, DateTimeOffset? at, CancellationToken cancellationToken)
        => service.WriteGate(async () =>
        {
            await using var connection = await service.OpenConnectionForBackupAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand("UPDATE backup_destinations SET pass_started_at_utc = $at WHERE id = $id;");
            command.AddParameter("$id", destinationId);
            command.AddParameter("$at", at is { } value ? SqliteValue.ToUtcString(value) : null);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    private Task MarkFullMatchAsync(string destinationId, CancellationToken cancellationToken)
        => service.WriteGate(async () =>
        {
            await using var connection = await service.OpenConnectionForBackupAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand("UPDATE backup_destinations SET last_full_match_at_utc = $now, last_error = NULL, last_error_at_utc = NULL WHERE id = $id;");
            command.AddParameter("$id", destinationId);
            command.AddParameter("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    private Task RecordErrorAsync(string destinationId, string? error, CancellationToken cancellationToken)
        => service.WriteGate(async () =>
        {
            await using var connection = await service.OpenConnectionForBackupAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand("UPDATE backup_destinations SET last_error = $error, last_error_at_utc = CASE WHEN $error IS NULL THEN NULL ELSE $now END WHERE id = $id;");
            command.AddParameter("$id", destinationId);
            command.AddParameter("$error", error);
            command.AddParameter("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    private PhotoBackupStatus Status(PhotoBackupDestination destination, PhotoBackupState state, Plan plan, int done, long bytesDone, long? free, string? error)
        => new(
            destination,
            state,
            plan.ToCopy.Count,
            done,
            plan.ToCopy.Sum(file => file.Size),
            bytesDone,
            state is PhotoBackupState.Waiting or PhotoBackupState.LowSpace or PhotoBackupState.Error ? plan.ToCopy.Count - done : 0,
            plan.Copied + done,
            plan.Gone,
            free,
            error,
            sharesDrive);

    private PhotoBackupStatus Report(PhotoBackupStatus status)
    {
        options.Progress?.Report(status);
        return status;
    }
}

/// <summary>The place's drive: its free space, and a very low disk priority for reading (Windows I/O priority hints).</summary>
public static class PhotoBackupDisk
{
    /// <summary>Tests: the drives' free space as the test needs it (a test run must not depend on this computer's disk).</summary>
    public static Func<string, (long Free, long Total)?>? SpaceOverride { get; set; }

    public static (long Free, long Total)? Space(string path)
    {
        if (SpaceOverride is { } pretend)
        {
            return pretend(path);
        }

        try
        {
            return GetDiskFreeSpaceEx(path, out var available, out var total, out _) ? ((long)available, (long)total) : null;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The I/O priority hint used unless a pass says otherwise.</summary>
    public const int DefaultIoPriority = 0;

    /// <summary>The read goes behind the person's own (the grid, the viewer): a lower Windows I/O priority.</summary>
    public static void LowerPriority(SafeFileHandle handle, int priority = DefaultIoPriority)
    {
        if (!OperatingSystem.IsWindows() || priority >= 2)
        {
            return;
        }

        var hint = new FileIoPriorityHintInfo { PriorityHint = priority }; // 0 very low, 1 low
        SetFileInformationByHandle(handle, 12 /* FileIoPriorityHintInfo */, ref hint, Marshal.SizeOf<FileIoPriorityHintInfo>());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIoPriorityHintInfo
    {
        public int PriorityHint;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int fileInformationClass, ref FileIoPriorityHintInfo information, int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(string directory, out ulong available, out ulong total, out ulong free);
}
