using System.Reflection;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T29: one Library Health check, run by itself when it is due, its result kept in the catalog, and one status model for
/// the Library Health page (state, last check, safe fixes, one plain sentence per area, background work).
/// </summary>
public sealed class LibraryHealthStatusTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);

    // One service -----------------------------------------------------------------------------------------------------

    [Fact]
    public void There_is_one_health_check_and_the_old_one_is_gone()
    {
        var assemblies = new[]
        {
            typeof(LibraryPaths).Assembly,
            typeof(LibraryDatabaseService).Assembly,
            typeof(LibraryHealthReportService).Assembly,
            typeof(DesktopLibraryCoordinator).Assembly,
            typeof(PearlPhotos.App.Program).Assembly
        };
        var types = assemblies.SelectMany(assembly => assembly.GetTypes()).ToList();

        Assert.DoesNotContain(types, type => type.Name is "LibraryHealthService" or "ILibraryHealthService" or "LibraryHealthCheckResult");
        Assert.DoesNotContain(
            types.SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)),
            method => method.Name is "CheckHealthAsync" or "CheckLibraryHealthAsync" or "RunLibraryHealthReportAsync");
        Assert.Single(types, type => type == typeof(LibraryHealthReportService));
    }

    // Automatic check -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_check_runs_by_itself_when_there_is_none_or_it_is_older_than_a_day_and_not_when_it_is_fresh()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var clock = new FakeClock(Now);
            var runs = 0;
            LibraryHealthMonitor Create() => new(paths, new LibraryHealthMonitorOptions
            {
                Clock = clock,
                LowPriority = false,
                RunCheck = (options, _) =>
                {
                    Interlocked.Increment(ref runs);
                    return Task.FromResult(Report(clock.GetUtcNow(), options.Depth));
                }
            });

            await using (var first = Create())
            {
                await first.LoadAsync();
                Assert.Equal(LibraryHealthState.NotChecked, first.Current.State);
                Assert.True(await first.CheckIfDueAsync());
                Assert.Equal(1, runs);
                Assert.False(await first.CheckIfDueAsync());
                Assert.Equal(1, runs);
            }

            // After a restart: the stored result is fresh, so nothing runs.
            clock.Advance(TimeSpan.FromHours(23));
            await using (var second = Create())
            {
                await second.LoadAsync();
                Assert.Equal(Now, second.Current.LastCheckedAtUtc);
                Assert.False(second.IsDue);
                Assert.False(await second.CheckIfDueAsync());
                Assert.Equal(1, runs);
            }

            // More than a day later it runs again.
            clock.Advance(TimeSpan.FromHours(2));
            await using (var third = Create())
            {
                await third.LoadAsync();
                Assert.True(third.IsDue);
                Assert.True(await third.CheckIfDueAsync());
                Assert.Equal(2, runs);
                Assert.Equal(clock.GetUtcNow(), third.Current.LastCheckedAtUtc);
            }
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task Opening_a_library_checks_its_health_in_the_background_only_when_it_is_due()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var settings = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        try
        {
            var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settings)) { EnableHealthAutoCheck = true, HealthAutoCheckDelay = TimeSpan.Zero };
            await viewModel.OpenLibraryAsync(root);
            Assert.NotNull(viewModel.LibraryHealthAutoCheck);
            await viewModel.LibraryHealthAutoCheck!.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(1, viewModel.LibraryHealthMonitor!.ChecksStarted);
            Assert.NotEqual(LibraryHealthState.NotChecked, viewModel.LibraryHealth.State);
            Assert.StartsWith("Checked today ", viewModel.LibraryHealthLastChecked, StringComparison.Ordinal);
            await viewModel.ShutdownAsync();

            // Opened again (a restart): the stored result shows at once and is fresh, so no check runs.
            var again = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settings)) { EnableHealthAutoCheck = true, HealthAutoCheckDelay = TimeSpan.Zero };
            await again.OpenLibraryAsync(root);
            await again.LibraryHealthLoad.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.StartsWith("Checked today ", again.LibraryHealthLastChecked, StringComparison.Ordinal);
            await again.LibraryHealthAutoCheck!.WaitAsync(TimeSpan.FromSeconds(30));
            again.NavigateToPage(LibraryShellViewModel.LibraryHealthPage);
            await again.LibraryHealthPageCheck!.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(0, again.LibraryHealthMonitor!.ChecksStarted);
            await again.ShutdownAsync();

            // A result older than a day: opening the Library Health page checks again.
            var old = DateTimeOffset.UtcNow.AddDays(-2);
            await new LibraryHealthCheckStore(LibraryPaths.FromRoot(root)).SaveAsync(
                new StoredHealthCheck("Quick", old, "Healthy", 10, LibraryHealthMonitor.Serialize(Report(old, HealthCheckDepth.Quick))));
            var stale = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settings)) { EnableHealthAutoCheck = true, HealthAutoCheckDelay = TimeSpan.FromHours(1) };
            await stale.OpenLibraryAsync(root);
            await stale.LibraryHealthLoad.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.DoesNotContain("today", stale.LibraryHealthLastChecked, StringComparison.Ordinal);
            stale.NavigateToPage(LibraryShellViewModel.LibraryHealthPage);
            await stale.LibraryHealthPageCheck!.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(1, stale.LibraryHealthMonitor!.ChecksStarted);
            await stale.ShutdownAsync();
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(Path.GetDirectoryName(settings)!);
        }
    }

    // One at a time, cancelled with the library -----------------------------------------------------------------------

    [Fact]
    public async Task Only_one_check_runs_at_a_time()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var concurrent = 0;
            var maxConcurrent = 0;
            var depths = new List<HealthCheckDepth>();
            await using var monitor = new LibraryHealthMonitor(paths, new LibraryHealthMonitorOptions
            {
                LowPriority = false,
                RunCheck = async (options, token) =>
                {
                    var now = Interlocked.Increment(ref concurrent);
                    lock (depths)
                    {
                        depths.Add(options.Depth);
                        maxConcurrent = Math.Max(maxConcurrent, now);
                    }

                    await release.Task.WaitAsync(token);
                    Interlocked.Decrement(ref concurrent);
                    return Report(DateTimeOffset.UtcNow, options.Depth);
                }
            });

            var quick = monitor.CheckAsync(HealthCheckDepth.Quick);
            var quickAgain = monitor.CheckAsync(HealthCheckDepth.Quick);
            var due = monitor.CheckIfDueAsync();
            var deep = monitor.CheckAsync(HealthCheckDepth.Deep);
            await WaitUntilAsync(() => monitor.Current.IsChecking);
            Assert.Equal(LibraryHealthState.Checking, monitor.Current.State);
            release.SetResult();
            await Task.WhenAll(quick, quickAgain, due, deep);

            Assert.Equal(1, maxConcurrent);
            Assert.Equal([HealthCheckDepth.Quick, HealthCheckDepth.Deep], depths);
            Assert.Same(await quick, await quickAgain);
            Assert.Equal(HealthCheckDepth.Deep, monitor.Current.LastDepth);
            Assert.Equal(2, monitor.ChecksStarted);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Closing_the_library_cancels_a_running_check()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelled = false;
            var monitor = new LibraryHealthMonitor(paths, new LibraryHealthMonitorOptions
            {
                RunCheck = async (_, token) =>
                {
                    started.SetResult();
                    try
                    {
                        await Task.Delay(Timeout.Infinite, token);
                    }
                    catch (OperationCanceledException)
                    {
                        cancelled = true;
                        throw;
                    }

                    throw new InvalidOperationException("not reached");
                }
            });

            var check = monitor.CheckAsync(HealthCheckDepth.Quick);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await monitor.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

            Assert.True(cancelled);
            Assert.Null(await check);
            Assert.Null(await new LibraryHealthCheckStore(paths).GetLatestAsync());
            await Assert.ThrowsAsync<ObjectDisposedException>(() => monitor.CheckAsync(HealthCheckDepth.Quick));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Shutting_down_the_app_stops_the_automatic_check()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var settings = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        try
        {
            var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settings)) { EnableHealthAutoCheck = true, HealthAutoCheckDelay = TimeSpan.FromHours(1) };
            await viewModel.OpenLibraryAsync(root);
            var scheduled = viewModel.LibraryHealthAutoCheck!;
            var monitor = viewModel.LibraryHealthMonitor!;

            await viewModel.ShutdownAsync();
            await scheduled.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(0, monitor.ChecksStarted);
            Assert.Null(viewModel.LibraryHealthMonitor);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(Path.GetDirectoryName(settings)!);
        }
    }

    [Fact]
    public async Task Background_work_publishes_a_new_status_only_when_it_moved()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var counts = new BackgroundWorkCounts(10, 5, 0, 15, 3, 0);
            await using var monitor = new LibraryHealthMonitor(paths, new LibraryHealthMonitorOptions { LowPriority = false, ReadBackground = _ => Task.FromResult(counts) });
            var published = 0;
            monitor.Changed += (_, _) => Interlocked.Increment(ref published);

            await monitor.RefreshBackgroundAsync();
            await monitor.RefreshBackgroundAsync();
            Assert.Equal(1, published);
            Assert.Equal(HealthAreaState.Working, monitor.Current.Area(LibraryHealthReportService.BackgroundKey)!.State);

            counts = counts with { ThumbnailsReady = 15, ThumbnailsWaiting = 0 };
            await monitor.RefreshBackgroundAsync();
            Assert.Equal(2, published);
            Assert.Equal(15, monitor.Current.Background.ThumbnailsReady);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // Stored result ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_result_is_kept_in_the_catalog_and_read_back_after_a_restart()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => File.WriteAllText(Path.Combine(root, "a.jpg"), "a"));
        Directory.Move(fixture.SourceRoot, fixture.SourceRoot + "-away");
        try
        {
            LibraryHealthReport? first;
            await using (var monitor = new LibraryHealthMonitor(fixture.Paths, new LibraryHealthMonitorOptions { LowPriority = false }))
            {
                first = await monitor.CheckAsync(HealthCheckDepth.Quick);
            }

            Assert.NotNull(first);
            var stored = await new LibraryHealthCheckStore(fixture.Paths).GetLatestAsync();
            Assert.NotNull(stored);
            Assert.Equal("Quick", stored.Depth);
            Assert.Equal(nameof(LibraryHealthState.NeedsAttention), stored.Overall);

            await using var restarted = new LibraryHealthMonitor(fixture.Paths, new LibraryHealthMonitorOptions { LowPriority = false });
            await restarted.LoadAsync();
            var status = restarted.Current;
            Assert.Equal(0, restarted.ChecksStarted);
            Assert.Equal(LibraryHealthState.NeedsAttention, status.State);
            Assert.Equal(first.CheckedAtUtc, status.LastCheckedAtUtc);
            Assert.Equal(HealthCheckDepth.Quick, status.LastDepth);
            var folders = status.Area(LibraryHealthReportService.FoldersKey)!;
            Assert.Equal(HealthAreaState.NeedsAttention, folders.State);
            Assert.Contains(Path.GetFileName(fixture.SourceRoot), folders.Sentence, StringComparison.Ordinal);
            Assert.Equal(first.Categories.Select(category => (category.Key, category.Status)), status.Report!.Categories.Select(category => (category.Key, category.Status)));
        }
        finally
        {
            Directory.Move(fixture.SourceRoot + "-away", fixture.SourceRoot);
        }
    }

    [Fact]
    public async Task Migration_015_adds_the_table_for_the_result_and_keeps_existing_rows()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            Assert.Equal(LibraryDatabaseService.CurrentMigrations[^1].Version, await new LibraryDatabaseService().GetSchemaVersionAsync(paths));
            Assert.Null(await new LibraryHealthCheckStore(paths).GetLatestAsync());
            var row = new StoredHealthCheck("Deep", Now, "Healthy", 42, LibraryHealthMonitor.Serialize(Report(Now, HealthCheckDepth.Deep)));
            await new LibraryHealthCheckStore(paths).SaveAsync(row);
            await new LibraryHealthCheckStore(paths).SaveAsync(row with { CheckedAtUtc = Now.AddMinutes(1), ElapsedMs = 7 });

            var latest = await new LibraryHealthCheckStore(paths).GetLatestAsync();
            Assert.Equal(Now.AddMinutes(1), latest!.CheckedAtUtc);
            Assert.Equal(7, latest.ElapsedMs);
            Assert.Equal(1, await ScalarAsync(paths, "SELECT COUNT(*) FROM health_checks;"));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Migration_015_upgrades_an_older_catalog_after_a_backup()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var older = LibraryDatabaseService.CurrentMigrations.Where(migration => migration.Version < 15).ToList();
            await new LibraryDatabaseService(new SqliteConnectionFactory(), new DatabaseMigrationRunner(older)).InitializeAsync(paths);
            await ExecuteAsync(paths,
                """
                INSERT INTO assets (id, media_type, library_path, original_filename, library_filename, extension, file_size, imported_at_utc)
                VALUES ('asset-1', 'Photo', 'Originals/a.jpg', 'a.jpg', 'a.jpg', '.jpg', 1000, '2026-01-01T00:00:00.0000000Z');
                """);
            await using (var beforeMigration = new LibraryHealthMonitor(paths))
            {
                // A catalog that is not migrated yet simply has no stored result.
                await beforeMigration.LoadAsync();
                Assert.Equal(LibraryHealthState.NotChecked, beforeMigration.Current.State);
            }

            await new LibraryDatabaseService().InitializeAsync(paths);

            Assert.Equal(LibraryDatabaseService.CurrentMigrations[^1].Version, await new LibraryDatabaseService().GetSchemaVersionAsync(paths));
            Assert.Single(Directory.EnumerateFiles(paths.DatabaseBackups, $"pre_migration_v14_to_v{LibraryDatabaseService.CurrentMigrations[^1].Version}*"));
            Assert.Equal(1, await ScalarAsync(paths, "SELECT COUNT(*) FROM assets WHERE id = 'asset-1';"));
            Assert.Equal(0, await ScalarAsync(paths, "SELECT COUNT(*) FROM health_checks;"));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // No automatic repair ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_automatic_check_repairs_nothing()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            // Things a repair would touch: a leftover file in Staging, an unused thumbnail, a dead running job.
            var stray = Path.Combine(paths.Staging, "loose.jpg");
            Directory.CreateDirectory(paths.Staging);
            await File.WriteAllTextAsync(stray, "keep");
            var orphan = Path.Combine(paths.ThumbnailCache, "0123456789abcdef0123456789abcdef_0123456789ab.jpg");
            Directory.CreateDirectory(paths.ThumbnailCache);
            await File.WriteAllBytesAsync(orphan, [0xFF, 0xD8, 0xFF, 0xE0]);
            await ExecuteAsync(paths, "INSERT INTO jobs (id, job_type, asset_id, status, priority, attempt_count, created_at_utc, updated_at_utc) VALUES ('dead', 'ExtractMetadata', NULL, 'Running', 0, 0, '2024-01-01T00:00:00Z', '2024-01-01T00:00:00Z');");
            var before = await ScalarAsync(paths, "SELECT COUNT(*) FROM jobs WHERE status = 'Running';");

            await using var monitor = new LibraryHealthMonitor(paths, new LibraryHealthMonitorOptions { LowPriority = false });
            await monitor.LoadAsync();
            Assert.True(await monitor.CheckIfDueAsync());
            var status = monitor.Current;
            Assert.Equal(LibraryHealthState.NeedsAttention, status.State);
            Assert.NotEmpty(status.SafeFixes);

            Assert.True(File.Exists(stray));
            Assert.True(File.Exists(orphan));
            Assert.Equal(before, await ScalarAsync(paths, "SELECT COUNT(*) FROM jobs WHERE status = 'Running';"));
            Assert.Empty(new CatalogBackupService().List(paths));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    // Status model ----------------------------------------------------------------------------------------------------

    [Fact]
    public void Status_everything_ok()
    {
        var status = Build(Report(Now, HealthCheckDepth.Quick, folders: Folders(total: 2)), new BackgroundWorkCounts(50, 0, 0, 50, 0, 0));

        Assert.Equal(LibraryHealthState.Healthy, status.State);
        Assert.Equal("Everything looks good.", status.Headline);
        Assert.Empty(status.SafeFixes);
        Assert.False(status.CanFixSafely);
        Assert.Equal(["Catalog database", "Library folders", "Unfinished imports", "Thumbnails", "Catalog copies", "Background work"], status.Areas.Select(area => area.Title));
        Assert.All(status.Areas, area => Assert.Equal(HealthAreaState.Healthy, area.State));
        Assert.Equal("The catalog opens normally.", Sentence(status, LibraryHealthReportService.DatabaseKey));
        Assert.Equal("All 2 folders found.", Sentence(status, LibraryHealthReportService.FoldersKey));
        Assert.Equal("No unfinished imports.", Sentence(status, LibraryHealthReportService.StagingKey));
        Assert.Equal("Thumbnails are in order.", Sentence(status, LibraryHealthReportService.CacheKey));
        Assert.Equal("Last copy yesterday (3 kept).", Sentence(status, LibraryHealthReportService.BackupsKey));
        Assert.Equal("All background work is done.", Sentence(status, LibraryHealthReportService.BackgroundKey));
        Assert.Equal($"Checked today · {PearlPhotos.Core.Localization.PearlFormat.Time(new DateTime(2026, 1, 1, 12, 0, 0))}", status.LastCheckedText(Now, TimeZoneInfo.Utc));
    }

    [Fact]
    public void Status_an_unavailable_folder_needs_attention_and_names_it()
    {
        var folders = Folders(total: 3) with
        {
            Status = HealthStatus.Unavailable,
            Counts = new Dictionary<string, int> { [HealthFacts.Total] = 3, [HealthFacts.Unavailable] = 1 },
            Names = ["Drive E"]
        };
        var status = Build(Report(Now, HealthCheckDepth.Quick, folders: folders));

        Assert.Equal(LibraryHealthState.NeedsAttention, status.State);
        Assert.Equal(HealthAreaState.NeedsAttention, status.Area(LibraryHealthReportService.FoldersKey)!.State);
        Assert.Equal("1 of 3 folders can't be reached: Drive E. Their photos stay in the library and come back when they do.", Sentence(status, LibraryHealthReportService.FoldersKey));
        // One area: the headline names the problem itself (T46).
        Assert.Equal(Sentence(status, LibraryHealthReportService.FoldersKey), status.Headline);
    }

    [Fact]
    public void Status_unfinished_imports_offer_a_safe_fix()
    {
        var fix = new SafeRepairAction(SafeRepairKind.CleanPearlStaging, "Remove 2 leftover temporary import copies (4 KB) from Staging.", 2);
        var staging = Category(LibraryHealthReportService.StagingKey, HealthStatus.Repairable, [fix]) with
        {
            Counts = new Dictionary<string, int> { [HealthFacts.Leftover] = 2, [HealthFacts.Unknown] = 1 }
        };
        var status = Build(Report(Now, HealthCheckDepth.Quick, staging: staging));

        Assert.Equal(LibraryHealthState.NeedsAttention, status.State);
        Assert.Equal("2 leftover copies from unfinished imports can be removed safely; 1 other file is kept for you.", Sentence(status, LibraryHealthReportService.StagingKey));
        Assert.Equal(fix, Assert.Single(status.SafeFixes));
        Assert.True(status.CanFixSafely);
        Assert.Equal("1 issue can be fixed safely.", status.Headline);
        Assert.Equal("Unfinished imports", status.Area(LibraryHealthReportService.StagingKey)!.Title);
    }

    [Fact]
    public void Status_missing_thumbnails_will_be_made_again_and_are_not_called_damage()
    {
        var fix = new SafeRepairAction(SafeRepairKind.RequeueThumbnails, "Make 4 thumbnails again (missing, damaged or interrupted).", 4);
        var cache = Category(LibraryHealthReportService.CacheKey, HealthStatus.Repairable, [fix]) with
        {
            Counts = new Dictionary<string, int> { [HealthFacts.Missing] = 4, [HealthFacts.Remake] = 4 }
        };
        var quick = Build(Report(Now, HealthCheckDepth.Quick, cache: cache));
        var deep = Build(Report(Now, HealthCheckDepth.Deep, cache: cache));

        Assert.Equal("Some thumbnails are missing and will be made again.", Sentence(quick, LibraryHealthReportService.CacheKey));
        Assert.Equal("4 thumbnails are missing and will be made again.", Sentence(deep, LibraryHealthReportService.CacheKey));
        Assert.Equal("Thumbnails", quick.Area(LibraryHealthReportService.CacheKey)!.Title);
        foreach (var status in new[] { quick, deep })
        {
            Assert.DoesNotContain("damage", Sentence(status, LibraryHealthReportService.CacheKey), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("corrupt", Sentence(status, LibraryHealthReportService.CacheKey), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Status_no_catalog_backup_needs_attention()
    {
        var backups = Category(LibraryHealthReportService.BackupsKey, HealthStatus.Attention) with { Counts = new Dictionary<string, int> { [HealthFacts.Total] = 0 } };
        var status = Build(Report(Now, HealthCheckDepth.Quick, backups: backups));

        Assert.Equal(LibraryHealthState.NeedsAttention, status.State);
        Assert.Equal(HealthAreaState.NeedsAttention, status.Area(LibraryHealthReportService.BackupsKey)!.State);
        Assert.Equal("No catalog copy yet. A catalog copy keeps your albums, favorites and photo details; the photos themselves are not in it.", Sentence(status, LibraryHealthReportService.BackupsKey));
    }

    [Fact]
    public void Status_the_first_backup_still_to_come_is_healthy_and_only_that()
    {
        HealthCategoryResult Backups(int failed = 0, int temporary = 0)
            => Category(LibraryHealthReportService.BackupsKey, HealthStatus.Attention) with
            {
                Counts = new Dictionary<string, int> { [HealthFacts.Total] = 0, [HealthFacts.AutomaticFailed] = failed, [HealthFacts.TemporaryFiles] = temporary }
            };
        LibraryHealthSnapshot On(HealthCategoryResult backups)
            => LibraryHealthStatusBuilder.Build(Report(Now, HealthCheckDepth.Quick, backups: backups), isChecking: false, BackgroundWorkCounts.None, Now, automaticBackupsOn: true);

        var calm = On(Backups());
        Assert.Equal(LibraryHealthState.Healthy, calm.State);
        Assert.Equal("Everything looks good.", calm.Headline);
        Assert.Equal(HealthAreaState.Healthy, calm.Area(LibraryHealthReportService.BackupsKey)!.State);
        Assert.StartsWith("No catalog copy yet. Pearl makes the first one when it closes", Sentence(calm, LibraryHealthReportService.BackupsKey), StringComparison.Ordinal);

        Assert.Equal(LibraryHealthState.NeedsAttention, On(Backups(failed: 1)).State);
        Assert.Equal(LibraryHealthState.NeedsAttention, On(Backups(temporary: 1)).State);

        // A backup that has grown old is not the first to come.
        var stale = Category(LibraryHealthReportService.BackupsKey, HealthStatus.Attention) with
        {
            Counts = new Dictionary<string, int> { [HealthFacts.Total] = 2, [HealthFacts.Stale] = 1 },
            LatestAtUtc = Now.AddDays(-30)
        };
        Assert.Equal(LibraryHealthState.NeedsAttention, On(stale).State);

        // The check itself says nothing about the setting (the command line doesn't know it).
        Assert.Equal(LibraryHealthState.NeedsAttention, Build(Report(Now, HealthCheckDepth.Quick, backups: Backups())).State);
    }

    [Fact]
    public void Status_background_work_in_progress_is_not_a_problem()
    {
        var status = Build(Report(Now, HealthCheckDepth.Quick), new BackgroundWorkCounts(ThumbnailsReady: 1240, ThumbnailsWaiting: 60, ThumbnailsFailed: 0, DetailsTotal: 1300, DetailsWaiting: 220, JobsFailed: 0));

        Assert.Equal(LibraryHealthState.Healthy, status.State);
        var background = status.Area(LibraryHealthReportService.BackgroundKey)!;
        Assert.Equal(HealthAreaState.Working, background.State);
        Assert.Equal($"Making thumbnails: {PearlPhotos.Core.Localization.PearlFormat.Number(1240)} of {PearlPhotos.Core.Localization.PearlFormat.Number(1300)}. Reading photo details: {PearlPhotos.Core.Localization.PearlFormat.Number(1080)} of {PearlPhotos.Core.Localization.PearlFormat.Number(1300)}.", background.Sentence);
        Assert.Equal(1300, status.Background.ThumbnailsTotal);
        Assert.Equal(1080, status.Background.DetailsRead);

        var failed = Build(Report(Now, HealthCheckDepth.Quick), new BackgroundWorkCounts(1298, 0, 2, 1300, 0, 1));
        Assert.Equal(LibraryHealthState.NeedsAttention, failed.State);
        Assert.Equal("3 items could not be processed, for example a damaged or unreadable file.", Sentence(failed, LibraryHealthReportService.BackgroundKey));
    }

    [Fact]
    public void Status_not_checked_checking_and_a_damaged_catalog()
    {
        var never = LibraryHealthStatusBuilder.Build(null, isChecking: false, BackgroundWorkCounts.None, Now);
        Assert.Equal(LibraryHealthState.NotChecked, never.State);
        Assert.Equal("Not checked yet.", never.Headline);
        Assert.Equal("Never checked", never.LastCheckedText(Now));
        Assert.All(never.Areas, area => Assert.Equal(HealthAreaState.NotChecked, area.State));

        var checking = LibraryHealthStatusBuilder.Build(Report(Now.AddDays(-2), HealthCheckDepth.Quick), isChecking: true, BackgroundWorkCounts.None, Now, zone: TimeZoneInfo.Utc);
        Assert.Equal(LibraryHealthState.Checking, checking.State);
        Assert.Equal("Checking your library again…", checking.Headline);
        Assert.False(checking.CanFixSafely);
        Assert.Equal($"Checked 18 October 2026 · {PearlPhotos.Core.Localization.PearlFormat.Time(new DateTime(2026, 1, 1, 12, 0, 0))}", checking.LastCheckedText(Now, TimeZoneInfo.Utc));

        var damaged = new LibraryHealthReport(Now, HealthCheckDepth.Quick, TimeSpan.Zero,
            [new HealthCategoryResult(LibraryHealthReportService.DatabaseKey, "Database", HealthStatus.Blocked, 1, "The catalog database header is damaged. Restore the catalog from a backup.", [], [])]);
        var problem = Build(damaged);
        Assert.Equal(LibraryHealthState.Problem, problem.State);
        Assert.Equal(HealthAreaState.Problem, problem.Area(LibraryHealthReportService.DatabaseKey)!.State);
        Assert.Equal("Not checked: the catalog could not be read.", Sentence(problem, LibraryHealthReportService.FoldersKey));
    }

    [Fact]
    public async Task Status_from_a_real_library_with_an_unfinished_import_and_no_backup()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            Directory.CreateDirectory(paths.Staging);
            await File.WriteAllTextAsync(Path.Combine(paths.Staging, "loose.jpg"), "keep");

            await using var monitor = new LibraryHealthMonitor(paths, new LibraryHealthMonitorOptions { LowPriority = false });
            await monitor.CheckAsync(HealthCheckDepth.Quick);
            var status = monitor.Current;

            Assert.Equal(LibraryHealthState.NeedsAttention, status.State);
            Assert.Equal("1 file from imports that did not finish is kept for you; Pearl removes none of them.", Sentence(status, LibraryHealthReportService.StagingKey));
            Assert.StartsWith("No catalog copy yet.", Sentence(status, LibraryHealthReportService.BackupsKey), StringComparison.Ordinal);
            Assert.Equal("The catalog opens normally.", Sentence(status, LibraryHealthReportService.DatabaseKey));
            Assert.Equal("No library folders added. Imported photos are kept in Pearl's own folder.", Sentence(status, LibraryHealthReportService.FoldersKey));
            Assert.Equal(HealthAreaState.Healthy, status.Area(LibraryHealthReportService.FoldersKey)!.State);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Missing_files_copied_into_Pearl_are_named_as_missing_and_not_offered_for_reading()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreateJpeg(Path.Combine(source, "a.jpg"));
            TestImageFactory.CreatePng(Path.Combine(source, "b.png"));
            await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);
            // The copies in Pearl Originals are gone (moved or deleted outside Pearl); no photo details were read yet.
            foreach (var file in Directory.GetFiles(paths.Originals, "*", SearchOption.AllDirectories))
            {
                File.Delete(file);
            }

            // As on the owner's library: their photo-detail jobs are gone (the items have no details and none queued).
            await ExecuteAsync(paths, "DELETE FROM jobs WHERE job_type = 'ExtractMetadata';");

            var report = await new LibraryHealthReportService().RunAsync(paths, LibraryHealthOptions.Quick);
            var status = Build(report);

            // The row says the problem, not the volume; the details explain.
            var copied = status.Area(LibraryHealthReportService.ManagedKey)!;
            Assert.Equal(HealthAreaState.NeedsAttention, copied.State);
            Assert.Equal("2 of 2 checked files are missing.", copied.Sentence);
            Assert.Contains(copied.Details, line => line.Contains("put them back in the library's Originals folder", StringComparison.Ordinal));

            // Their photo details cannot be read: not "they can be read now", but no file on disk; no fix offered for them.
            var background = Sentence(status, LibraryHealthReportService.BackgroundKey);
            Assert.Contains("2 items have no file on disk.", background, StringComparison.Ordinal);
            Assert.DoesNotContain("can be read now", background, StringComparison.Ordinal);
            Assert.DoesNotContain(status.SafeFixes, fix => fix.Kind == SafeRepairKind.QueueMissingMetadata);

            // Several areas need a look: the headline names them.
            Assert.Contains("Photos copied into Pearl", status.Headline, StringComparison.Ordinal);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    // Helpers ---------------------------------------------------------------------------------------------------------

    private static LibraryHealthSnapshot Build(LibraryHealthReport report, BackgroundWorkCounts? background = null)
        => LibraryHealthStatusBuilder.Build(report, isChecking: false, background ?? BackgroundWorkCounts.None, Now, zone: TimeZoneInfo.Utc);

    private static string Sentence(LibraryHealthSnapshot status, string key) => status.Area(key)!.Sentence;

    private static HealthCategoryResult Category(string key, HealthStatus status, IReadOnlyList<SafeRepairAction>? actions = null)
        => new(key, key, status, status == HealthStatus.Healthy ? 0 : 1, $"{key} summary", [], actions ?? []);

    private static HealthCategoryResult Folders(int total)
        => Category(LibraryHealthReportService.FoldersKey, HealthStatus.Healthy) with { Counts = new Dictionary<string, int> { [HealthFacts.Total] = total } };

    private static LibraryHealthReport Report(
        DateTimeOffset checkedAt,
        HealthCheckDepth depth,
        HealthCategoryResult? folders = null,
        HealthCategoryResult? staging = null,
        HealthCategoryResult? cache = null,
        HealthCategoryResult? backups = null)
        => new(checkedAt, depth, TimeSpan.FromMilliseconds(12),
        [
            Category(LibraryHealthReportService.DatabaseKey, HealthStatus.Healthy),
            folders ?? Folders(total: 1),
            Category(LibraryHealthReportService.ManagedKey, HealthStatus.Healthy),
            staging ?? Category(LibraryHealthReportService.StagingKey, HealthStatus.Healthy),
            cache ?? Category(LibraryHealthReportService.CacheKey, HealthStatus.Healthy),
            Category(LibraryHealthReportService.BackgroundKey, HealthStatus.Healthy),
            backups ?? Category(LibraryHealthReportService.BackupsKey, HealthStatus.Healthy) with
            {
                Counts = new Dictionary<string, int> { [HealthFacts.Total] = 3 },
                LatestAtUtc = checkedAt.AddDays(-1)
            }
        ]);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "timed out");
            await Task.Delay(10);
        }
    }

    private static async Task ExecuteAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<int> ScalarAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private sealed class FakeClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset now = start;

        public override DateTimeOffset GetUtcNow() => now;

        public void Advance(TimeSpan by) => now += by;
    }
}
