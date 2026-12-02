using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

public sealed class FolderImportExecutorTests
{
    [Fact]
    public async Task ExecuteAsync_imports_supported_files_through_staging_and_preserves_sources()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var sourceFiles = await CreateFixtureSetAsync(source);
            var plan = await new FolderImportPlanner().PlanAsync(paths, source);
            var result = await new FolderImportExecutor().ExecuteAsync(paths, plan.ImportSession.Id);

            Assert.Equal(4, result.TotalItems);
            Assert.Equal(4, result.ImportedCount);
            Assert.Equal(0, result.SkippedDuplicates);
            Assert.Equal(0, result.FailedCount);
            Assert.Empty(result.Errors);
            Assert.Equal(4, result.ImportedAssetIds.Count);

            var assets = await new AssetRepository(paths).ListAsync();
            var items = await new ImportSessionItemRepository(paths).ListBySessionIdAsync(plan.ImportSession.Id);
            var session = await new ImportSessionRepository(paths).GetByIdAsync(plan.ImportSession.Id);

            Assert.Equal(4, assets.Count);
            Assert.Equal(4, await CountRowsAsync(paths, "asset_hashes"));
            Assert.Equal(5, await CountRowsAsync(paths, "jobs"));
            Assert.Equal(4, await CountRowsAsync(paths, "thumbnail_status"));
            Assert.Equal(ImportSessionStatus.Completed, session?.Status);
            Assert.Equal(4, session?.ImportedCount);
            Assert.Equal(0, session?.SkippedDuplicates);
            Assert.Equal(0, session?.ErrorCount);
            Assert.All(items, item =>
            {
                Assert.Equal(ImportItemStatus.Imported, item.Status);
                Assert.False(string.IsNullOrWhiteSpace(item.AssetId));
                Assert.Null(item.ErrorCode);
            });

            Assert.Equal(4, CountFiles(paths.Originals));
            Assert.Equal(4, CountFiles(paths.Sidecars));
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));
            foreach (var sourceFile in sourceFiles)
            {
                Assert.True(File.Exists(sourceFile.Path));
                Assert.Equal(sourceFile.Content, await File.ReadAllTextAsync(sourceFile.Path));
            }

            foreach (var asset in assets)
            {
                Assert.StartsWith("Originals/", asset.LibraryPath, StringComparison.Ordinal);
                Assert.True(File.Exists(Path.Combine(paths.Root, asset.LibraryPath.Replace('/', Path.DirectorySeparatorChar))));
            }

            foreach (var sidecarPath in Directory.EnumerateFiles(paths.Sidecars, "*.json", SearchOption.AllDirectories))
            {
                var sidecar = await new AssetSidecarService().ReadAsync(sidecarPath);
                Assert.NotNull(sidecar);
                Assert.False(string.IsNullOrWhiteSpace(sidecar.OriginalFilename));
                Assert.False(string.IsNullOrWhiteSpace(sidecar.RelativeOriginalsPath));
                Assert.False(string.IsNullOrWhiteSpace(sidecar.Sha256));
            }

            foreach (var asset in assets)
            {
                var thumbnail = await new ThumbnailRepository(paths).GetAsync(asset.Id);
                Assert.NotNull(thumbnail);
                Assert.Equal(ThumbnailStatus.Pending, thumbnail.SmallStatus);
                Assert.Equal(ThumbnailStatus.Pending, thumbnail.MediumStatus);

                // Thumbnails come from the pending thumbnail_status row above; they are never queued as jobs.
                var jobs = await new JobRepository(paths).ListByAssetIdAsync(asset.Id);
                Assert.Equal([JobTypes.ExtractMetadata], jobs.Select(job => job.JobType).ToArray());
                Assert.All(jobs, job => Assert.Equal(JobStatus.Pending, job.Status));
            }
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task PlanAndExecuteAsync_skips_exact_duplicates_on_second_import()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var sourceFiles = await CreateFixtureSetAsync(source);
            var executor = new FolderImportExecutor();

            var first = await executor.PlanAndExecuteAsync(paths, source);
            var originalsAfterFirst = CountFiles(paths.Originals);
            var sidecarsAfterFirst = CountFiles(paths.Sidecars);
            var jobsAfterFirst = await CountRowsAsync(paths, "jobs");
            var second = await executor.PlanAndExecuteAsync(paths, source);

            Assert.Equal(4, first.ImportedCount);
            Assert.Equal(0, first.SkippedDuplicates);
            Assert.Equal(0, second.ImportedCount);
            Assert.Equal(4, second.SkippedDuplicates);
            Assert.Equal(0, second.FailedCount);
            Assert.Equal(4, await new AssetRepository(paths).CountAsync());
            Assert.Equal(5, jobsAfterFirst); // 4 metadata jobs + one Live Photo pass; thumbnails are not jobs
            Assert.Equal(jobsAfterFirst, await CountRowsAsync(paths, "jobs"));
            Assert.Equal(4, await CountRowsAsync(paths, "thumbnail_status"));
            Assert.Equal(originalsAfterFirst, CountFiles(paths.Originals));
            Assert.Equal(sidecarsAfterFirst, CountFiles(paths.Sidecars));
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));

            var secondItems = await new ImportSessionItemRepository(paths).ListBySessionIdAsync(second.SessionId);
            Assert.All(secondItems, item =>
            {
                Assert.Equal(ImportItemStatus.SkippedDuplicate, item.Status);
                Assert.False(string.IsNullOrWhiteSpace(item.AssetId));
            });

            var hash = await new FileHashService().ComputeSha256Async(sourceFiles.Single(file => file.Path.EndsWith("photo1.jpg", StringComparison.Ordinal)).Path);
            var assetId = await new AssetHashRepository(paths).FindAssetIdByHashAsync(FolderImportExecutor.Sha256HashType, hash);
            Assert.False(string.IsNullOrWhiteSpace(assetId));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task PlanAndExecuteAsync_allows_exact_duplicate_import_when_option_is_disabled()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var sourceFiles = await CreateFixtureSetAsync(source);
            var executor = new FolderImportExecutor();

            var first = await executor.PlanAndExecuteAsync(paths, source);
            var second = await executor.PlanAndExecuteAsync(
                paths,
                source,
                ImportOptions.Default with { SkipExactDuplicates = false });

            Assert.Equal(4, first.ImportedCount);
            Assert.Equal(4, second.ImportedCount);
            Assert.Equal(0, second.SkippedDuplicates);
            Assert.Equal(4, second.ImportedDuplicatesCount);
            Assert.False(second.SkipExactDuplicates);
            Assert.Equal(8, await new AssetRepository(paths).CountAsync());
            Assert.Equal(8, await CountRowsAsync(paths, "asset_hashes"));
            Assert.Equal(10, await CountRowsAsync(paths, "jobs"));
            Assert.Equal(8, await CountRowsAsync(paths, "thumbnail_status"));
            Assert.Equal(8, CountFiles(paths.Originals));
            Assert.Equal(8, CountFiles(paths.Sidecars));
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));

            var hash = await new FileHashService().ComputeSha256Async(sourceFiles.Single(file => file.Path.EndsWith("photo1.jpg", StringComparison.Ordinal)).Path);
            var matchingAssets = await new AssetHashRepository(paths).FindAssetsByHashAsync(FolderImportExecutor.Sha256HashType, hash);
            Assert.Equal(2, matchingAssets.Count);

            foreach (var sourceFile in sourceFiles)
            {
                Assert.True(File.Exists(sourceFile.Path));
                Assert.Equal(sourceFile.Content, await File.ReadAllTextAsync(sourceFile.Path));
            }

            var secondItems = await new ImportSessionItemRepository(paths).ListBySessionIdAsync(second.SessionId);
            Assert.All(secondItems, item => Assert.Equal(ImportItemStatus.Imported, item.Status));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task PlanAndExecuteAsync_preserves_source_hashes_across_duplicate_policy_and_trash_delete()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            await CreateFixtureSetAsync(source);
            var baseline = await SnapshotSourceHashesAsync(source);
            var executor = new FolderImportExecutor();

            var first = await executor.PlanAndExecuteAsync(paths, source);
            var skipped = await executor.PlanAndExecuteAsync(paths, source);
            var allowed = await executor.PlanAndExecuteAsync(
                paths,
                source,
                ImportOptions.Default with { SkipExactDuplicates = false });
            var assetToDelete = (await new AssetRepository(paths).ListAsync()).First();

            await new TrashService().MoveToTrashAsync(paths, assetToDelete.Id, "source-preservation-test");
            await new TrashService().PermanentlyDeleteAsync(paths, assetToDelete.Id, confirmPermanentDelete: true);

            Assert.Equal(4, first.ImportedCount);
            Assert.Equal(4, skipped.SkippedDuplicates);
            Assert.Equal(4, allowed.ImportedDuplicatesCount);
            await AssertSourceHashesUnchangedAsync(source, baseline);
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task PlanAsync_rejects_a_source_inside_Pearls_own_folders_but_not_the_persons_folder_in_the_library()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            // Pearl's own folders (here Originals) are never a source.
            var source = Path.Combine(paths.Originals, "ImportSourceInsideLibrary");
            Directory.CreateDirectory(source);
            await File.WriteAllTextAsync(Path.Combine(source, "inside.jpg"), "inside");

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => new FolderImportPlanner().PlanAsync(paths, source));

            Assert.Contains("Pearl's own folder", exception.Message);
            Assert.True(File.Exists(Path.Combine(source, "inside.jpg")));
            await Assert.ThrowsAsync<InvalidOperationException>(() => new FolderImportPlanner().PlanAsync(paths, paths.Root));

            // T135 (D40): the person's own folder inside the library's folder is theirs.
            var own = Path.Combine(paths.Root, "My photos");
            Directory.CreateDirectory(own);
            TestImageFactory.CreatePng(Path.Combine(own, "mine.png"));
            var plan = await new FolderImportPlanner().PlanAsync(paths, own);
            Assert.NotNull(plan);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task ImportSourceSafetyGuard_blocks_non_staging_cleanup_paths()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var outside = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(outside);
            var outsideFile = Path.Combine(outside, "outside.jpg");
            await File.WriteAllTextAsync(outsideFile, "outside");

            var exception = Assert.Throws<InvalidOperationException>(
                () => ImportSourceSafetyGuard.EnsureSafeStagingCleanup(paths, outsideFile));

            Assert.Contains("outside the Pearl Photos library", exception.Message);
            Assert.True(File.Exists(outsideFile));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(outside);
        }
    }

    [Fact]
    public async Task ExecuteAsync_imports_read_only_source_without_mutating_it()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            var sourceFile = Path.Combine(source, "readonly.jpg");
            await File.WriteAllTextAsync(sourceFile, "readonly-content");
            File.SetAttributes(sourceFile, File.GetAttributes(sourceFile) | FileAttributes.ReadOnly);
            var baselineHash = await new FileHashService().ComputeSha256Async(sourceFile);

            var result = await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);

            Assert.Equal(1, result.ImportedCount);
            Assert.True(File.Exists(sourceFile));
            Assert.True(File.GetAttributes(sourceFile).HasFlag(FileAttributes.ReadOnly));
            Assert.Equal(baselineHash, await new FileHashService().ComputeSha256Async(sourceFile));
        }
        finally
        {
            foreach (var file in Directory.Exists(source)
                         ? Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
                         : [])
            {
                File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
            }

            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task ExecuteAsync_continues_after_missing_source_file_failure()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            var validPath = Path.Combine(source, "valid.jpg");
            var deletedPath = Path.Combine(source, "deleted.mov");
            await File.WriteAllTextAsync(validPath, "valid");
            await File.WriteAllTextAsync(deletedPath, "deleted");
            var plan = await new FolderImportPlanner().PlanAsync(paths, source);
            File.Delete(deletedPath);

            var result = await new FolderImportExecutor().ExecuteAsync(paths, plan.ImportSession.Id);

            Assert.Equal(2, result.TotalItems);
            Assert.Equal(1, result.ImportedCount);
            Assert.Equal(1, result.FailedCount);
            Assert.Single(result.Errors);
            Assert.Equal("SOURCE_NOT_FOUND", result.Errors[0].ErrorCode);
            Assert.True(File.Exists(validPath));

            var session = await new ImportSessionRepository(paths).GetByIdAsync(plan.ImportSession.Id);
            var items = await new ImportSessionItemRepository(paths).ListBySessionIdAsync(plan.ImportSession.Id);

            Assert.Equal(ImportSessionStatus.Completed, session?.Status);
            Assert.Equal(1, session?.ImportedCount);
            Assert.Equal(1, session?.ErrorCount);
            Assert.Contains(items, item => item.Status == ImportItemStatus.Imported);
            Assert.Contains(items, item => item.Status == ImportItemStatus.Failed && item.ErrorCode == "SOURCE_NOT_FOUND");
            Assert.Equal(2, await CountRowsAsync(paths, "jobs"));
            Assert.Equal(1, await CountRowsAsync(paths, "thumbnail_status"));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task PlanAndExecuteAsync_creates_thumbnail_status_and_real_jobs_for_supported_still_images()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "photo1.png"));
            TestImageFactory.CreateJpeg(Path.Combine(source, "photo2.jpg"));
            var executor = new FolderImportExecutor();

            var first = await executor.PlanAndExecuteAsync(paths, source);
            var pendingRows = await new ThumbnailRepository(paths).ListAllAsync();
            var drained = await ThumbnailDrain.RunAsync(paths);
            var completedRows = await new ThumbnailRepository(paths).ListAllAsync();
            var jobsAfterRun = await new JobRepository(paths).ListRecentAsync();
            var smallCount = Directory.EnumerateFiles(Path.Combine(paths.ThumbnailCache, $"v{ThumbnailRenderer.CacheVersion}", "small"), "*.jpg", SearchOption.AllDirectories).Count();
            var mediumCount = Directory.EnumerateFiles(Path.Combine(paths.ThumbnailCache, $"v{ThumbnailRenderer.CacheVersion}", "medium"), "*.jpg", SearchOption.AllDirectories).Count();
            var jobsAfterFirst = await CountRowsAsync(paths, "jobs");

            var second = await executor.PlanAndExecuteAsync(paths, source);

            Assert.Equal(2, first.ImportedCount);
            Assert.Equal(2, pendingRows.Count);
            Assert.All(pendingRows, row =>
            {
                Assert.Equal(ThumbnailStatus.Pending, row.SmallStatus);
                Assert.Equal(ThumbnailStatus.Pending, row.MediumStatus);
            });
            Assert.Equal(4, drained.Requested);
            Assert.Equal(4, drained.Generated);
            Assert.All(completedRows, row =>
            {
                Assert.Equal(ThumbnailStatus.Completed, row.SmallStatus);
                Assert.Equal(ThumbnailStatus.Completed, row.MediumStatus);
                Assert.False(string.IsNullOrWhiteSpace(row.SmallPath));
                Assert.False(string.IsNullOrWhiteSpace(row.MediumPath));
                Assert.True(File.Exists(Path.Combine(paths.Root, row.SmallPath!.Replace('/', Path.DirectorySeparatorChar))));
                Assert.True(File.Exists(Path.Combine(paths.Root, row.MediumPath!.Replace('/', Path.DirectorySeparatorChar))));
            });
            Assert.DoesNotContain(jobsAfterRun, job => JobTypes.IsRetired(job.JobType));
            Assert.Equal(2, jobsAfterRun.Count(job => job.Status == JobStatus.Pending && job.JobType == JobTypes.ExtractMetadata));
            Assert.Equal(2, smallCount);
            Assert.Equal(2, mediumCount);

            Assert.Equal(0, second.ImportedCount);
            Assert.Equal(2, second.SkippedDuplicates);
            Assert.Equal(jobsAfterFirst, await CountRowsAsync(paths, "jobs"));
            Assert.Equal(smallCount, Directory.EnumerateFiles(Path.Combine(paths.ThumbnailCache, $"v{ThumbnailRenderer.CacheVersion}", "small"), "*.jpg", SearchOption.AllDirectories).Count());
            Assert.Equal(mediumCount, Directory.EnumerateFiles(Path.Combine(paths.ThumbnailCache, $"v{ThumbnailRenderer.CacheVersion}", "medium"), "*.jpg", SearchOption.AllDirectories).Count());
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task ExecuteAsync_empty_session_completes_with_zero_counts()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            var plan = await new FolderImportPlanner().PlanAsync(paths, source);

            var result = await new FolderImportExecutor().ExecuteAsync(paths, plan.ImportSession.Id);
            var session = await new ImportSessionRepository(paths).GetByIdAsync(plan.ImportSession.Id);

            Assert.Equal(0, result.TotalItems);
            Assert.Equal(0, result.ImportedCount);
            Assert.Equal(0, result.SkippedDuplicates);
            Assert.Equal(0, result.FailedCount);
            Assert.Equal(ImportSessionStatus.Completed, session?.Status);
            Assert.Empty(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task ExecuteAsync_keeps_final_sidecar_and_staging_paths_inside_library_folders()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            await CreateFixtureSetAsync(source);

            await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);

            var originalsRoot = Path.GetFullPath(paths.Originals);
            var sidecarsRoot = Path.GetFullPath(paths.Sidecars);
            var stagingRoot = Path.GetFullPath(paths.Staging);

            foreach (var original in Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories))
            {
                Assert.StartsWith(originalsRoot, Path.GetFullPath(original), StringComparison.OrdinalIgnoreCase);
            }

            foreach (var sidecar in Directory.EnumerateFiles(paths.Sidecars, "*", SearchOption.AllDirectories))
            {
                Assert.StartsWith(sidecarsRoot, Path.GetFullPath(sidecar), StringComparison.OrdinalIgnoreCase);
            }

            foreach (var stagingFile in Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories))
            {
                Assert.StartsWith(stagingRoot, Path.GetFullPath(stagingFile), StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    private static async Task<IReadOnlyList<(string Path, string Content)>> CreateFixtureSetAsync(string source)
    {
        Directory.CreateDirectory(Path.Combine(source, "nested"));
        var files = new List<(string Path, string Content)>
        {
            (Path.Combine(source, "photo1.jpg"), "photo1"),
            (Path.Combine(source, "nested", "photo2.HEIC"), "photo2"),
            (Path.Combine(source, "video1.mov"), "video1"),
            (Path.Combine(source, "raw1.dng"), "raw1")
        };

        foreach (var file in files)
        {
            await File.WriteAllTextAsync(file.Path, file.Content);
        }

        await File.WriteAllTextAsync(Path.Combine(source, "notes.txt"), "notes");
        return files;
    }

    private static int CountFiles(string path)
        => Directory.Exists(path) ? Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Count() : 0;

    private static async Task<Dictionary<string, string>> SnapshotSourceHashesAsync(string source)
    {
        var hashService = new FileHashService();
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            hashes[relative] = await hashService.ComputeSha256Async(file);
        }

        return hashes;
    }

    private static async Task AssertSourceHashesUnchangedAsync(string source, IReadOnlyDictionary<string, string> baseline)
    {
        var current = await SnapshotSourceHashesAsync(source);
        Assert.Equal(baseline.Count, current.Count);
        foreach (var expected in baseline)
        {
            Assert.True(current.TryGetValue(expected.Key, out var actualHash), $"Missing source file {expected.Key}");
            Assert.Equal(expected.Value, actualHash);
        }
    }

    private static async Task<int> CountRowsAsync(LibraryPaths paths, string tableName)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {tableName};";
        var result = await command.ExecuteScalarAsync();
        return Convert.ToInt32(result);
    }
}
