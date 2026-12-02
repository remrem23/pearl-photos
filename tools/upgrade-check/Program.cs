using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;

// T118: "an update never loses data" (the owner: a must). Used by scripts/check-upgrade.ps1:
//   seed <library> <photos> <iphone-destination> <fixtures>   (built against the PREVIOUS release: fills a library its way)
//   snapshot <library> <settings.json> <out.json> <folder>...  (built against the current source: reads, never writes)
//   compare <before.json> <after.json>                          (exit 0 when everything of before is in after)
return args.FirstOrDefault() switch
{
    "seed" when args.Length == 5 => await Seeder.SeedAsync(args[1], args[2], args[3], args[4]),
    "snapshot" when args.Length >= 4 => Snapshots.Take(args[1], args[2], args[3], args.Skip(4).ToArray()),
    "compare" when args.Length == 3 => Snapshots.Compare(args[1], args[2]),
    _ => Usage()
};

static int Usage()
{
    Console.Error.WriteLine("Usage: seed <library> <photos> <iphone-destination> <fixtures> | snapshot <library> <settings.json> <out.json> <folder>... | compare <before.json> <after.json>");
    return 2;
}

internal static class Seeder
{
    /// <summary>A library as a person has it: a folder, a Live Photo, an album, a favorite, Trash, an iPhone import, a note.</summary>
    public static async Task<int> SeedAsync(string libraryRoot, string photos, string iphoneDestination, string fixtures)
    {
        var paths = await new LibraryLayoutService().CreateLayoutAsync(libraryRoot);
        await new LibraryManifestService().CreateManifestAsync(paths);
        await new LibraryDatabaseService().InitializeAsync(paths);

        Directory.CreateDirectory(photos);
        Directory.CreateDirectory(Path.Combine(photos, "2024"));
        var still = await File.ReadAllBytesAsync(Path.Combine(fixtures, "LivePhoto", "live-still.jpg"));
        for (var index = 1; index <= 4; index++)
        {
            // The same picture with different bytes after it (still a JPEG): four different files.
            var folder = index <= 2 ? photos : Path.Combine(photos, "2024");
            await File.WriteAllBytesAsync(Path.Combine(folder, $"photo-{index}.jpg"), [.. still, .. System.Text.Encoding.ASCII.GetBytes($"pearl-upgrade-{index}")]);
        }

        File.Copy(Path.Combine(fixtures, "LivePhoto", "live-still.jpg"), Path.Combine(photos, "IMG_0001.JPG"), overwrite: true);
        File.Copy(Path.Combine(fixtures, "LivePhoto", "live-motion.mov"), Path.Combine(photos, "IMG_0001.MOV"), overwrite: true);

        var photoFolder = await new LibraryFolderService().AddOrReactivateAsync(paths, photos);
        await new LibraryRootReconciler().ReconcileAsync(paths, photoFolder.Id);
        await new LivePhotoLinker().LinkAsync(paths);
        long livePairs;
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = paths.DatabaseFile, Pooling = false }.ToString()))
        {
            connection.Open();
            using var count = connection.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM live_photos WHERE status = 'Complete';";
            livePairs = (long)count.ExecuteScalar()!;
        }

        var assets = (await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(Limit: 100)))
            .OrderBy(asset => asset.OriginalFilename, StringComparer.Ordinal).ToList();
        var byName = assets.ToDictionary(asset => asset.OriginalFilename, asset => asset.AssetId, StringComparer.OrdinalIgnoreCase);
        var album = await new AlbumRepository(paths).CreateAsync("Поездка");
        await new AlbumRepository(paths).AddAssetAsync(album.AlbumId, byName["photo-1.jpg"]);
        await new AlbumRepository(paths).AddAssetAsync(album.AlbumId, byName["IMG_0001.JPG"]);
        await new AssetRepository(paths).SetFavoriteAsync(byName["photo-2.jpg"], true);
        await new TrashService().MoveToTrashAsync(paths, byName["photo-4.jpg"]);

        // An iPhone import from a pretend iPhone (the test source): two photos into the import folder.
        Directory.CreateDirectory(iphoneDestination);
        var sessionId = await IPhoneSessions.CreateAsync(paths, ("IMG_0100.JPG", "device://IMG_0100.JPG"), ("IMG_0101.JPG", "device://IMG_0101.JPG"));
        var transfer = new PretendIPhone()
            .WithBytes("device://IMG_0100.JPG", [.. still, .. "iphone-100"u8.ToArray()])
            .WithBytes("device://IMG_0101.JPG", [.. still, .. "iphone-101"u8.ToArray()]);
        var import = await new IPhoneImportExecutor(transferService: transfer)
            .ExecuteAsync(paths, sessionId, ImportOptions.Default with { DestinationFolderPath = iphoneDestination });

        // What a tester wrote with "Report a problem" (it lives in the library's work log).
        PearlLog.UseLibrary(paths.Root);
        PearlLog.Feedback("Отзыв перед обновлением: всё работает.", "Upgrade check");
        PearlLog.Flush();

        Console.WriteLine($"Seeded {paths.Root}: {assets.Count} items in the folder, Live Photo pairs {livePairs}, album, favorite, Trash, iPhone import {import.ImportedCount} of 2.");
        return import.ImportedCount == 2 && livePairs >= 1 ? 0 : 1;
    }
}

internal static class IPhoneSessions
{
    public static async Task<string> CreateAsync(LibraryPaths paths, params (string Filename, string SourcePath)[] items)
    {
        var session = new ImportSession(
            Id: AssetId.New().Value,
            SourceType: ImportSourceType.IPhone.ToString(),
            Status: ImportSessionStatus.Pending,
            StartedAtUtc: DateTimeOffset.UtcNow,
            SourceName: "Upgrade check iPhone",
            SourcePath: "pretend-device",
            TotalFound: items.Length,
            ScanStatus: IPhoneMediaScanStatuses.Completed,
            ScanTerminationReason: IPhoneScanTerminationReasons.Exhausted,
            ScanBackend: "Pretend",
            IsActionable: true);
        await new ImportSessionRepository(paths).AddAsync(session);
        foreach (var item in items)
        {
            await new ImportSessionItemRepository(paths).AddAsync(new ImportSessionItem(
                Id: AssetId.New().Value,
                SessionId: session.Id,
                SourceName: item.Filename,
                Status: ImportItemStatus.Pending,
                SourcePath: item.SourcePath,
                IsSelected: true,
                SelectedAtUtc: DateTimeOffset.UtcNow,
                PlanningStatus: IPhoneMediaPlanningStatus.New.ToString(),
                MediaType: MediaType.Photo.ToString(),
                AccessStatus: IPhoneMediaAccessStatus.Readable.ToString()));
        }

        return session.Id;
    }
}

internal sealed class PretendIPhone : IIPhoneMediaTransferService
{
    private readonly Dictionary<string, byte[]> sources = new(StringComparer.OrdinalIgnoreCase);

    public PretendIPhone WithBytes(string sourcePath, byte[] bytes)
    {
        sources[sourcePath] = bytes;
        return this;
    }

    public async Task<IPhoneTransferResult> TransferToStagingAsync(LibraryPaths libraryPaths, IPhoneMediaCandidate candidate, string importSessionId, CancellationToken cancellationToken = default)
    {
        var started = DateTimeOffset.UtcNow;
        if (candidate.SourcePath is null || !sources.TryGetValue(candidate.SourcePath, out var bytes))
        {
            return new IPhoneTransferResult(candidate.CandidateId, false, null, null, 0, started, DateTimeOffset.UtcNow, IPhoneTransferErrorCodes.SourceUnavailable, "Pretend source unavailable.");
        }

        var staging = new StagingPathService().GetCandidateStagingPath(libraryPaths, importSessionId, candidate.CandidateId, candidate.Extension);
        Directory.CreateDirectory(Path.GetDirectoryName(staging)!);
        await File.WriteAllBytesAsync(staging, bytes, cancellationToken);
        return new IPhoneTransferResult(candidate.CandidateId, true, staging, bytes.LongLength, bytes.LongLength, started, DateTimeOffset.UtcNow);
    }
}

internal static class Snapshots
{
    /// <summary>Tables whose rows a person owns (or Pearl's history of them). Jobs and preview states come and go.</summary>
    private static readonly string[] Tables =
    [
        "library_info", "schema_migrations", "library_folders", "assets", "asset_metadata", "asset_hashes", "albums", "album_assets",
        "trash_items", "live_photos", "import_sessions", "import_session_items", "diagnostic_events"
    ];

    /// <summary>Columns an opening of the library rightly updates (a folder's last look).</summary>
    private static readonly HashSet<string> Volatile = new(StringComparer.OrdinalIgnoreCase)
    {
        "library_folders.updated_at_utc", "library_folders.availability", "library_folders.last_reconciled_at_utc",
        "library_folders.file_count", "library_folders.last_error"
    };

    public static int Take(string libraryRoot, string settingsPath, string outPath, string[] folders)
    {
        var paths = LibraryPaths.FromRoot(libraryRoot);
        var snapshot = new Dictionary<string, object>();
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = paths.DatabaseFile, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            connection.Open();
            foreach (var table in Tables)
            {
                using var command = connection.CreateCommand();
                command.CommandText = $"SELECT * FROM {table};";
                var rows = new List<Dictionary<string, string?>>();
                try
                {
                    using var reader = command.ExecuteReader();
                    while (reader.Read())
                    {
                        var row = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                        for (var index = 0; index < reader.FieldCount; index++)
                        {
                            row[reader.GetName(index)] = reader.IsDBNull(index) ? null : Convert.ToString(reader.GetValue(index), System.Globalization.CultureInfo.InvariantCulture);
                        }

                        rows.Add(row);
                    }
                }
                catch (SqliteException)
                {
                    // A table this release does not have yet.
                }

                snapshot["table:" + table] = rows;
            }
        }

        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in folders.Append(paths.Originals).Append(paths.Trash).Append(paths.Sidecars).Append(paths.DatabaseBackups).Append(paths.Logs))
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                files[file] = string.Equals(Path.GetFullPath(root), Path.GetFullPath(paths.Logs), StringComparison.OrdinalIgnoreCase)
                    ? "log:" + File.ReadAllText(file)
                    : Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))) + "|" + new FileInfo(file).Length;
            }
        }

        snapshot["files"] = files;
        snapshot["manifest_library_id"] = new LibraryManifestService().ReadManifestAsync(paths).GetAwaiter().GetResult()?.LibraryId.ToString() ?? "";
        snapshot["settings"] = File.Exists(settingsPath) ? File.ReadAllText(settingsPath) : "";
        File.WriteAllText(outPath, JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Snapshot {outPath}: {files.Count} files, {Tables.Sum(table => ((List<Dictionary<string, string?>>)snapshot["table:" + table]).Count)} rows.");
        return 0;
    }

    public static int Compare(string beforePath, string afterPath)
    {
        using var before = JsonDocument.Parse(File.ReadAllText(beforePath));
        using var after = JsonDocument.Parse(File.ReadAllText(afterPath));
        var problems = new List<string>();
        foreach (var table in Tables)
        {
            var old = before.RootElement.GetProperty("table:" + table).EnumerateArray().ToList();
            var now = after.RootElement.GetProperty("table:" + table).EnumerateArray().ToList();
            var nowKeys = now.Select(row => row).ToList();
            foreach (var row in old)
            {
                var columns = row.EnumerateObject().Where(column => !Volatile.Contains($"{table}.{column.Name}")).ToList();
                var match = nowKeys.Any(candidate => columns.All(column =>
                    candidate.TryGetProperty(column.Name, out var value) && JsonEquals(value, column.Value)));
                if (!match)
                {
                    problems.Add($"{table}: a row is gone or changed: {Short(row)}");
                }
            }

            Console.WriteLine($"{table}: {old.Count} before, {now.Count} after");
        }

        var oldFiles = before.RootElement.GetProperty("files").EnumerateObject().ToList();
        var newFiles = after.RootElement.GetProperty("files");
        foreach (var file in oldFiles)
        {
            if (!newFiles.TryGetProperty(file.Name, out var now))
            {
                problems.Add($"file gone: {file.Name}");
                continue;
            }

            var was = file.Value.GetString() ?? "";
            var nowText = now.GetString() ?? "";
            var kept = was.StartsWith("log:", StringComparison.Ordinal) ? nowText.StartsWith(was, StringComparison.Ordinal) : string.Equals(was, nowText, StringComparison.Ordinal);
            if (!kept)
            {
                problems.Add($"file changed: {file.Name}");
            }
        }

        Console.WriteLine($"files: {oldFiles.Count} before, {newFiles.EnumerateObject().Count()} after");
        if (!string.Equals(before.RootElement.GetProperty("manifest_library_id").GetString(), after.RootElement.GetProperty("manifest_library_id").GetString(), StringComparison.Ordinal))
        {
            problems.Add("the library's id changed (the library was made again)");
        }

        var oldSettings = before.RootElement.GetProperty("settings").GetString() ?? "";
        var newSettings = after.RootElement.GetProperty("settings").GetString() ?? "";
        if (oldSettings.Length > 0)
        {
            using var oldJson = JsonDocument.Parse(oldSettings);
            using var newJson = JsonDocument.Parse(newSettings.Length > 0 ? newSettings : "{}");
            foreach (var setting in oldJson.RootElement.EnumerateObject().Where(setting => setting.Name != "updated_at_utc"))
            {
                if (!newJson.RootElement.TryGetProperty(setting.Name, out var value) || !JsonEquals(value, setting.Value))
                {
                    problems.Add($"setting lost or changed: {setting.Name}");
                }
            }
        }

        foreach (var problem in problems)
        {
            Console.WriteLine("PROBLEM: " + problem);
        }

        Console.WriteLine(problems.Count == 0 ? "UPGRADE CHECK: everything of before is there after." : $"UPGRADE CHECK: {problems.Count} problem(s).");
        return problems.Count == 0 ? 0 : 1;
    }

    private static bool JsonEquals(JsonElement a, JsonElement b) => a.ToString() == b.ToString() && a.ValueKind == b.ValueKind;

    private static string Short(JsonElement row)
    {
        var text = row.ToString();
        return text.Length > 300 ? text[..300] + "…" : text;
    }
}
