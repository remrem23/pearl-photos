using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T137: "database is locked" never reaches the person. A tester removed a folder from Settings while it was still being
/// added: "Could not remove the folder: SQLite Error 5: database is locked", the walk went on, then "Could not add the
/// folder: database is locked", and the folder left a minute later. Now Remove stops the folder's walk first and waits for
/// it; every catalog write waits for another one (not 5 s, a minute) and is made again after a pause if the catalog is
/// still busy; what still fails says it in words.
/// </summary>
[Trait("Category", "Slow")]
public sealed class CatalogBusyT137Tests
{
    [Fact]
    public async Task Remove_while_the_same_folder_is_being_added_stops_its_walk_first_without_errors()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        var settings = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        var log = new List<string>();
        try
        {
            WriteJpegs(source, 6000);
            var viewModel = new LibraryShellViewModel(
                confirmationService: new Yes(),
                folderPickerService: new Picker(source),
                appSettingsService: new AppSettingsService(settings));
            await viewModel.OpenLibraryAsync(root);
            var paths = LibraryPaths.FromRoot(root);
            var errors = new List<string>();
            viewModel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(LibraryShellViewModel.NoticeText) && viewModel.IsNoticeError && viewModel.NoticeText.Length > 0)
                {
                    lock (errors)
                    {
                        errors.Add(viewModel.NoticeText);
                    }
                }
            };

            // Add folder from Settings (6,000 files, as the tester's); its row is chosen in Settings while it is read.
            var adding = viewModel.AddLibraryFolderAsync();
            await WaitUntilAsync(() => viewModel.LibraryIndexingStatus.Contains("checked", StringComparison.OrdinalIgnoreCase));
            viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
            await viewModel.SettingsPageLoad;
            viewModel.SelectedLibraryFolder = Assert.Single(viewModel.LibraryFolders, row => string.Equals(row.RootPath, source, StringComparison.OrdinalIgnoreCase));

            // A write of someone else holds the catalog, so the walk's next write waits in SQLite, as it does behind a
            // large write; Remove is pressed meanwhile.
            await using var holder = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
            await holder.OpenAsync();
            await using (var begin = holder.CreateCommand())
            {
                begin.CommandText = "BEGIN IMMEDIATE;";
                await begin.ExecuteNonQueryAsync();
            }

            Assert.True(viewModel.IsLibraryIndexing, "the folder is still being added when Remove is pressed");
            var removing = viewModel.RemoveSelectedLibraryFolderAsync();
            await Task.Delay(1500);
            await using (var commit = holder.CreateCommand())
            {
                commit.CommandText = "COMMIT;";
                await commit.ExecuteNonQueryAsync();
            }

            await removing.WaitAsync(TimeSpan.FromSeconds(90));
            await adding.WaitAsync(TimeSpan.FromSeconds(30));

            // No error on screen; the folder and every record of it gone; its files where they were.
            Assert.Empty(errors);
            Assert.False(viewModel.IsLibraryIndexing);
            Assert.DoesNotContain(viewModel.LibraryFolders, row => string.Equals(row.RootPath, source, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(await new LibraryFolderService().ListAsync(paths), folder => string.Equals(folder.RootPath, source, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(0, await ScalarAsync(paths, "SELECT COUNT(*) FROM assets WHERE storage_folder_id IS NOT NULL AND storage_folder_id <> 'internal-originals';"));
            Assert.Equal(6000, Directory.GetFiles(source).Length);
            Assert.Contains("Removed", viewModel.NoticeText, StringComparison.OrdinalIgnoreCase);
            await viewModel.ShutdownAsync();
            log.AddRange(Directory.GetFiles(paths.Logs, "*.log").SelectMany(File.ReadAllLines));
            Assert.Contains(log, line => line.Contains("its walk stops first", StringComparison.Ordinal));
            var busyAt = log.FindIndex(line => line.Contains("database is locked", StringComparison.OrdinalIgnoreCase));
            Assert.True(busyAt < 0, "no write met a locked catalog: " + string.Join(Environment.NewLine, log.Skip(Math.Max(0, busyAt - 2)).Take(30)));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task A_walk_the_background_and_a_persons_action_all_write_while_the_catalog_is_held_longer_than_5_s()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => WriteJpegs(root, 20));
        var paths = fixture.Paths;
        var coordinator = new DesktopLibraryCoordinator();
        var assetId = (await fixture.ListCatalogAsync()).First().AssetId;
        WriteJpegs(Path.Combine(fixture.SourceRoot, "new"), 200);

        // Another write holds the catalog for 8 s: longer than the 5 s every write waited before T137.
        await using var holder = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
        await holder.OpenAsync();
        await using (var begin = holder.CreateCommand())
        {
            begin.CommandText = "BEGIN IMMEDIATE; UPDATE library_folders SET updated_at_utc = updated_at_utc;";
            await begin.ExecuteNonQueryAsync();
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var walk = coordinator.ReconcileLibraryFolderAsync(paths, fixture.Folder.Id);
        var background = coordinator.RunBackgroundJobsAsync(paths, 50);
        var favorite = coordinator.SetFavoriteAsync(paths, assetId, true);
        var album = coordinator.CreateAlbumAsync(paths, "Summer");
        await Task.Delay(TimeSpan.FromSeconds(8));
        var failed = new (string Name, Task Task)[] { ("walk", walk), ("background", background), ("favorite", favorite), ("album", album) }
            .Where(write => write.Task.IsFaulted)
            .Select(write => $"{write.Name}: {write.Task.Exception!.GetBaseException()}")
            .ToList();
        Assert.True(failed.Count == 0, "nothing failed while it waited: " + string.Join(" | ", failed));
        await using (var commit = holder.CreateCommand())
        {
            commit.CommandText = "COMMIT;";
            await commit.ExecuteNonQueryAsync();
        }

        await Task.WhenAll(walk, background, favorite, album).WaitAsync(TimeSpan.FromSeconds(90));
        Assert.True(clock.Elapsed >= TimeSpan.FromSeconds(8));
        Assert.Equal(200, (await walk).Added);
        Assert.Equal(1, await ScalarAsync(paths, $"SELECT is_favorite FROM assets WHERE id = '{assetId}';"));
        Assert.Equal(1, await ScalarAsync(paths, "SELECT COUNT(*) FROM albums WHERE name = 'Summer';"));
        Assert.True(await background > 0, "the background read details meanwhile");
    }

    [Fact]
    public async Task A_write_that_still_finds_the_catalog_busy_is_made_again_and_other_failures_are_not()
    {
        var pause = CatalogWriteRetry.Pause;
        CatalogWriteRetry.Pause = TimeSpan.FromMilliseconds(10);
        try
        {
            var attempts = 0;
            var result = await CatalogWriteRetry.RunAsync("test", () =>
            {
                attempts++;
                return attempts < 3 ? throw new SqliteException("database is locked", 5) : Task.FromResult(42);
            });
            Assert.Equal((42, 3), (result, attempts));

            // Busy every time: after the last attempt the failure goes on (the screen says it in words, below).
            attempts = 0;
            await Assert.ThrowsAsync<SqliteException>(() => CatalogWriteRetry.RunAsync("test", () =>
            {
                attempts++;
                return Task.FromException(new SqliteException("database table is locked", 6));
            }));
            Assert.Equal(CatalogWriteRetry.Attempts, attempts);

            // Anything else is not made again.
            attempts = 0;
            await Assert.ThrowsAsync<InvalidOperationException>(() => CatalogWriteRetry.RunAsync("test", () =>
            {
                attempts++;
                return Task.FromException(new InvalidOperationException("no"));
            }));
            Assert.Equal(1, attempts);
        }
        finally
        {
            CatalogWriteRetry.Pause = pause;
        }

        // Every catalog connection waits a minute for another write, not 5 s.
        Assert.True(SqliteConnectionFactory.BusyWait >= TimeSpan.FromSeconds(60));
        Assert.Contains("Default Timeout=60", new SqliteConnectionFactory().CreateConnection(LibraryPaths.FromRoot(TestLibraryFactory.CreateTempLibraryPath())).ConnectionString, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_busy_catalog_is_said_in_words_never_as_SQLites_error()
    {
        var busy = new InvalidOperationException("wrapped", new SqliteException("SQLite Error 5: 'database is locked'.", 5));
        var text = LibraryShellViewModel.DescribeFailure("Could not remove the folder from the library.", busy);
        Assert.DoesNotContain("database is locked", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SQLite", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Could not remove the folder from the library: The catalog is in use by Pearl or another program. Try again in a moment.", text);
        Assert.Equal(StorageErrors.CatalogBusyMessage, LibraryShellViewModel.Reason(new SqliteException("database is locked", 5)));
    }

    private static void WriteJpegs(string folder, int count)
    {
        Directory.CreateDirectory(folder);
        var first = Path.Combine(folder, "photo-0000.jpg");
        TestImageFactory.CreateJpeg(first);
        for (var index = 1; index < count; index++)
        {
            File.Copy(first, Path.Combine(folder, $"photo-{index:0000}.jpg"));
        }
    }

    private static async Task<long> ScalarAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), "not there in 60 s");
            await Task.Delay(5);
        }
    }

    private sealed class Picker(string path) : IFolderPickerService
    {
        public string? PickFolder(string? initialPath = null, string? title = null) => path;
    }

    private sealed class Yes : IUserConfirmationService
    {
        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null) => true;

        public bool Confirm(string title, string message, string confirmText, string cancelText, ConfirmationKind kind) => true;
    }
}
