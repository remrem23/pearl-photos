using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// Safety review of the duplicate actions: one physical file reached by two paths, links in library folders, failures
/// after a file reached the Recycle Bin, Live Photo pairs in one operation, time-outs, Pearl Trash rows, cloud-only
/// copies. Only the fake Recycle Bin is used here.
/// </summary>
[Trait("Category", "Slow")]
public sealed class DuplicateSafetyTests
{
    [Fact]
    public async Task Two_paths_to_one_file_are_marked_and_neither_can_be_removed_while_keeping_the_other()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => DuplicateTestFiles.Write(root, "Real/a.jpg", DuplicateTestFiles.Shared));
        Directory.CreateDirectory(Path.Combine(fixture.SourceRoot, "Second name"));
        TestLinks.HardLink(Path.Combine(fixture.SourceRoot, "Second name", "a.jpg"), Path.Combine(fixture.SourceRoot, "Real", "a.jpg"));
        await fixture.ReconcileAsync();
        await new HashBackfillRunner(fixture.Paths).RunAsync();
        var bin = new FakeRecycleBin();
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);
        try
        {
            var group = Assert.Single((await new DuplicateGroupService(fixture.Paths, bin).ListAsync()).Groups);

            Assert.True(group.HasSameFileCopies);
            Assert.False(group.CanKeepOneRemoveOthers);
            Assert.All(group.Copies, copy => Assert.True(copy.IsSameFileAsAnotherCopy));
            Assert.All(group.Copies, copy => Assert.False(copy.CanUseWindowsRecycleBin));
            Assert.All(group.Copies, copy => Assert.False(copy.CanRemoveFromPearlOnly));

            var actions = new DuplicateActionService(fixture.Paths, recycleBin: bin);
            var keep = group.Copies[0].AssetId;
            var other = group.Copies[1].AssetId;
            foreach (var mode in new[] { DuplicateRemovalMode.WindowsRecycleBin, DuplicateRemovalMode.PearlTrashOnly })
            {
                var refused = await actions.RemoveCopyAsync(group.Sha256, other, mode, keep);
                Assert.Equal(DuplicateRefusal.SameFileAsKeeper, refused.Refusal);
                Assert.Equal([other], refused.LeftUnchanged);
            }

            var keepOne = await actions.KeepOneRemoveOthersAsync(group.Sha256, keep, DuplicateRemovalMode.WindowsRecycleBin);
            Assert.Equal(DuplicateRefusal.SameFileAsKeeper, keepOne.Refusal);
            Assert.Equal(0, bin.Calls);
            Assert.Empty(await new TrashService().ListTrashAsync(fixture.Paths));
            Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
        }
        finally
        {
            bin.Dispose();
        }
    }

    [Fact]
    public async Task A_file_lost_without_Recycle_Bin_confirmation_is_an_incident_recorded_as_missing()
    {
        await using var fixture = await DuplicateActionTests.CreatePairAsync();
        var group = await DuplicateActionTests.GroupAsync(fixture);
        var keepId = await fixture.AssetIdAsync("a.jpg");
        var removeId = await fixture.AssetIdAsync("b.jpg");
        var bin = new FakeRecycleBin { LoseWithoutConfirmation = _ => true };
        try
        {
            var result = await new DuplicateActionService(fixture.Paths, recycleBin: bin).RemoveCopyAsync(group.Sha256, removeId, DuplicateRemovalMode.WindowsRecycleBin, keepId);

            Assert.False(result.Succeeded);
            Assert.Equal(DuplicateRefusal.RecycleBinIncident, result.Refusal);
            Assert.Contains("Look for it in the Windows Recycle Bin", result.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("Nothing was changed", result.Message, StringComparison.Ordinal);
            Assert.Equal("Missing", await DuplicateActionTests.SourceStateAsync(fixture.Paths, removeId));
            Assert.Equal(1, await DuplicateSafetyHelpers.ScalarAsync(fixture.Paths, "SELECT COUNT(*) FROM diagnostic_events WHERE event_code = 'DuplicateRecycleBinIncident' AND severity = 'Error';"));
            Assert.True(File.Exists(Path.Combine(fixture.SourceRoot, "a.jpg")));
        }
        finally
        {
            bin.Dispose();
        }
    }

    [Fact]
    public async Task A_Shell_error_after_the_file_moved_still_records_it_as_missing()
    {
        await using var fixture = await DuplicateActionTests.CreatePairAsync();
        var group = await DuplicateActionTests.GroupAsync(fixture);
        var keepId = await fixture.AssetIdAsync("a.jpg");
        var removeId = await fixture.AssetIdAsync("b.jpg");
        var bin = new FakeRecycleBin { ThrowAfterFirstFile = true };
        try
        {
            var result = await new DuplicateActionService(fixture.Paths, recycleBin: bin).RemoveCopyAsync(group.Sha256, removeId, DuplicateRemovalMode.WindowsRecycleBin, keepId);

            Assert.False(result.Succeeded);
            Assert.Equal(DuplicateRefusal.RecycleBinIncident, result.Refusal);
            Assert.Equal("Missing", await DuplicateActionTests.SourceStateAsync(fixture.Paths, removeId));
            Assert.Equal("Present", await DuplicateActionTests.SourceStateAsync(fixture.Paths, keepId));
        }
        finally
        {
            bin.Dispose();
        }
    }

    [Fact]
    public async Task After_a_file_moved_neither_cancellation_nor_a_catalog_failure_hides_it()
    {
        // Cancelled while Windows moves the file: the catalog write still happens.
        await using (var fixture = await DuplicateActionTests.CreatePairAsync())
        {
            var group = await DuplicateActionTests.GroupAsync(fixture);
            var removeId = await fixture.AssetIdAsync("b.jpg");
            using var cancellation = new CancellationTokenSource();
            var bin = new HookedRecycleBin(new FakeRecycleBin(), () => cancellation.Cancel());
            try
            {
                var result = await new DuplicateActionService(fixture.Paths, recycleBin: bin)
                    .RemoveCopyAsync(group.Sha256, removeId, DuplicateRemovalMode.WindowsRecycleBin, await fixture.AssetIdAsync("a.jpg"), cancellationToken: cancellation.Token);

                Assert.True(result.Succeeded, result.Message);
                Assert.Equal([removeId], result.MovedToWindowsRecycleBin);
                Assert.Equal("Missing", await DuplicateActionTests.SourceStateAsync(fixture.Paths, removeId));
            }
            finally
            {
                bin.Dispose();
            }
        }

        // The catalog changes while Windows moves the file (the kept copy goes to Pearl Trash elsewhere): the action's
        // transaction is refused, but the moved file is still recorded as missing, and the result says so.
        await using (var fixture = await DuplicateActionTests.CreatePairAsync())
        {
            var group = await DuplicateActionTests.GroupAsync(fixture);
            var keepId = await fixture.AssetIdAsync("a.jpg");
            var removeId = await fixture.AssetIdAsync("b.jpg");
            var bin = new HookedRecycleBin(new FakeRecycleBin(), () => DuplicateSafetyHelpers.ScalarAsync(fixture.Paths, $"UPDATE assets SET is_deleted = 1 WHERE id = '{keepId}'; SELECT 0;").GetAwaiter().GetResult());
            try
            {
                var result = await new DuplicateActionService(fixture.Paths, recycleBin: bin).RemoveCopyAsync(group.Sha256, removeId, DuplicateRemovalMode.WindowsRecycleBin, keepId);

                Assert.False(result.Succeeded);
                Assert.Equal(DuplicateRefusal.CatalogUpdateFailed, result.Refusal);
                Assert.Equal([removeId], result.MovedToWindowsRecycleBin);
                Assert.Equal("Missing", await DuplicateActionTests.SourceStateAsync(fixture.Paths, removeId));
                Assert.Equal(1, await DuplicateSafetyHelpers.ScalarAsync(fixture.Paths, "SELECT COUNT(*) FROM diagnostic_events WHERE event_code = 'DuplicateRecycleBinIncident';"));
            }
            finally
            {
                bin.Dispose();
            }
        }
    }

    [Fact]
    public async Task A_Live_Photo_copy_goes_to_the_Recycle_Bin_in_one_operation_and_its_movie_is_checked_first()
    {
        await using var fixture = await DuplicateTestFiles.CreateLivePhotoCopiesAsync(identicalMovies: true);
        var movieRefused = new FakeRecycleBin { Availability = RecycleBinAvailability.Available };
        var noMovieBin = new MovieAwareBin();
        var group = Assert.Single((await new DuplicateGroupService(fixture.Paths, noMovieBin).ListAsync()).Groups);
        Assert.All(group.Copies, copy => Assert.False(copy.CanUseWindowsRecycleBin));
        Assert.All(group.Copies, copy => Assert.StartsWith("The Live Photo movie", copy.WindowsRecycleBinUnavailableReason, StringComparison.Ordinal));

        var keep = group.Copies.Single(copy => copy.AssetId == group.SuggestedKeeperId);
        var removed = group.Copies.Single(copy => copy.AssetId != keep.AssetId);
        try
        {
            var result = await new DuplicateActionService(fixture.Paths, recycleBin: movieRefused).RemoveCopyAsync(group.Sha256, removed.AssetId, DuplicateRemovalMode.WindowsRecycleBin, keep.AssetId);

            Assert.True(result.Succeeded, result.Message);
            Assert.Equal(1, movieRefused.Calls);
            Assert.Equal(2, movieRefused.Recycled.Count);
            Assert.Equal("Missing", await DuplicateActionTests.SourceStateAsync(fixture.Paths, removed.AssetId));
            Assert.Equal("Missing", await DuplicateActionTests.SourceStateAsync(fixture.Paths, removed.MotionAssetId!));
        }
        finally
        {
            movieRefused.Dispose();
        }
    }

    [Fact]
    public async Task A_time_out_stops_the_action_and_records_files_that_already_left()
    {
        await using var fixture = await DuplicateActionTests.CreatePairAsync();
        var group = await DuplicateActionTests.GroupAsync(fixture);
        var removeId = await fixture.AssetIdAsync("b.jpg");
        var bin = new FakeRecycleBin { TimeOut = true };
        try
        {
            var result = await new DuplicateActionService(fixture.Paths, recycleBin: bin).RemoveCopyAsync(group.Sha256, removeId, DuplicateRemovalMode.WindowsRecycleBin, await fixture.AssetIdAsync("a.jpg"));

            Assert.False(result.Succeeded);
            Assert.Equal(DuplicateRefusal.RecycleBinTimedOut, result.Refusal);
            Assert.Equal("Missing", await DuplicateActionTests.SourceStateAsync(fixture.Paths, removeId));
        }
        finally
        {
            bin.Dispose();
        }
    }

    [Fact]
    public void The_Shell_operation_has_a_time_limit()
    {
        var blocked = new ManualResetEventSlim();
        var bin = new WindowsRecycleBin(
            checkVolumeFirst: true,
            timeout: TimeSpan.FromMilliseconds(300),
            operationForTest: paths =>
            {
                blocked.Wait(TimeSpan.FromSeconds(10));
                return paths.Select(path => new RecycleOutcome(path, RecycleStatus.Recycled, null)).ToList();
            });
        var watch = Stopwatch.StartNew();

        var outcome = Assert.Single(bin.MoveToRecycleBin([@"C:\not-used\photo.jpg"]));

        Assert.Equal(RecycleStatus.TimedOut, outcome.Status);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
        Assert.NotNull(outcome.LateResult);
        Assert.False(outcome.LateResult!.IsCompleted);

        // When the Shell finally finishes, its real outcome arrives.
        blocked.Set();
        Assert.True(outcome.LateResult.Wait(TimeSpan.FromSeconds(10)));
        Assert.Equal(RecycleStatus.Recycled, Assert.Single(outcome.LateResult.Result).Status);
    }

    [Fact]
    public async Task While_a_timed_out_move_is_still_running_no_other_copy_goes_to_the_Recycle_Bin_and_its_result_is_recorded_later()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            DuplicateTestFiles.Write(root, "a.jpg", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "b.jpg", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "c.jpg", DuplicateTestFiles.Content(1200, 5));
            DuplicateTestFiles.Write(root, "d.jpg", DuplicateTestFiles.Content(1200, 5));
        });
        await new HashBackfillRunner(fixture.Paths).RunAsync();
        var release = new TaskCompletionSource();
        var bin = new FakeRecycleBin { LateRelease = release };
        try
        {
            var groups = (await new DuplicateGroupService(fixture.Paths, bin).ListAsync()).Groups;
            var first = groups.Single(group => group.FileSize == 1000).Sha256;
            var second = groups.Single(group => group.FileSize == 1200).Sha256;
            var a = await fixture.AssetIdAsync("a.jpg");
            var b = await fixture.AssetIdAsync("b.jpg");
            var c = await fixture.AssetIdAsync("c.jpg");
            var d = await fixture.AssetIdAsync("d.jpg");
            var actions = new DuplicateActionService(fixture.Paths, recycleBin: bin);

            var timedOut = await actions.RemoveCopyAsync(first, b, DuplicateRemovalMode.WindowsRecycleBin, a);

            Assert.Equal(DuplicateRefusal.RecycleBinTimedOut, timedOut.Refusal);
            Assert.Contains("did not finish within", timedOut.Message, StringComparison.Ordinal);
            Assert.Contains("Pearl will check and update the library", timedOut.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("Nothing was changed", timedOut.Message, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(fixture.SourceRoot, "b.jpg")));
            Assert.True(PendingRecycleOperations.HasPending(fixture.Paths));

            // Another move to the Recycle Bin waits; the copies of the running move can be neither kept nor removed.
            var otherMove = await actions.RemoveCopyAsync(second, d, DuplicateRemovalMode.WindowsRecycleBin, c);
            Assert.Equal(DuplicateRefusal.RecycleBinBusy, otherMove.Refusal);
            var keepBusy = await actions.RemoveCopyAsync(first, a, DuplicateRemovalMode.PearlTrashOnly, b);
            Assert.Equal(DuplicateRefusal.RecycleBinBusy, keepBusy.Refusal);
            var busyGroup = (await new DuplicateGroupService(fixture.Paths, bin).ListAsync()).Groups.Single(group => group.Sha256 == first);
            Assert.True(busyGroup.Copies.Single(copy => copy.AssetId == b).IsBusy);
            Assert.False(busyGroup.Copies.Single(copy => copy.AssetId == b).CanBeKept);
            Assert.All(busyGroup.Copies, copy => Assert.False(copy.CanUseWindowsRecycleBin));
            Assert.True(File.Exists(Path.Combine(fixture.SourceRoot, "d.jpg")));
            Assert.Equal(1, bin.Calls);

            // The Shell finishes: the file is in the Recycle Bin, and the catalog and Diagnostics learn it.
            release.SetResult();
            await PendingRecycleOperations.WhenAllFinishedAsync(fixture.Paths);

            Assert.False(PendingRecycleOperations.HasPending(fixture.Paths));
            Assert.False(File.Exists(Path.Combine(fixture.SourceRoot, "b.jpg")));
            Assert.Equal("Missing", await DuplicateActionTests.SourceStateAsync(fixture.Paths, b));
            Assert.Equal(1, await DuplicateSafetyHelpers.ScalarAsync(fixture.Paths, $"SELECT COUNT(*) FROM diagnostic_events WHERE event_code = 'DuplicateCopyMovedToWindowsRecycleBin' AND asset_id = '{b}';"));
        }
        finally
        {
            release.TrySetResult();
            await PendingRecycleOperations.WhenAllFinishedAsync(fixture.Paths);
            bin.Dispose();
        }

        // Afterwards moves to the Recycle Bin work again.
        var freeBin = new FakeRecycleBin();
        try
        {
            var group = (await new DuplicateGroupService(fixture.Paths, freeBin).ListAsync()).Groups.Single(item => item.FileSize == 1200);
            var moved = await new DuplicateActionService(fixture.Paths, recycleBin: freeBin)
                .RemoveCopyAsync(group.Sha256, await fixture.AssetIdAsync("d.jpg"), DuplicateRemovalMode.WindowsRecycleBin, await fixture.AssetIdAsync("c.jpg"));
            Assert.True(moved.Succeeded, moved.Message);
        }
        finally
        {
            freeBin.Dispose();
        }
    }

    [Fact]
    public async Task A_cloud_only_copy_in_Pearl_Originals_is_not_removed_without_a_content_check()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => DuplicateTestFiles.Write(root, "beach.jpg", DuplicateTestFiles.Shared));
        var importSource = TestLibraryFactory.CreateTempLibraryPath();
        var bin = new FakeRecycleBin();
        string? managed = null;
        try
        {
            DuplicateTestFiles.Write(importSource, "beach copy.jpg", DuplicateTestFiles.Shared);
            await new FolderImportExecutor().PlanAndExecuteAsync(fixture.Paths, importSource);
            await new HashBackfillRunner(fixture.Paths).RunAsync();
            managed = Directory.EnumerateFiles(fixture.Paths.Originals, "*.jpg", SearchOption.AllDirectories).Single();
            File.SetAttributes(managed, File.GetAttributes(managed) | FileAttributes.Offline);
            var group = await DuplicateActionTests.GroupAsync(fixture, bin);
            var originals = group.Copies.Single(copy => copy.Location == DuplicateCopyLocation.PearlOriginals);
            Assert.True(originals.IsCloudOnly);
            Assert.False(originals.CanRemoveFromPearlOnly);

            var refused = await new DuplicateActionService(fixture.Paths, recycleBin: bin)
                .RemoveCopyAsync(group.Sha256, originals.AssetId, DuplicateRemovalMode.PearlTrashOnly, await fixture.AssetIdAsync("beach.jpg"));

            Assert.Equal(DuplicateRefusal.CopyCloudOnly, refused.Refusal);
            Assert.Empty(await new TrashService().ListTrashAsync(fixture.Paths));
            Assert.True(File.Exists(managed));
        }
        finally
        {
            if (managed is not null)
            {
                File.SetAttributes(managed, FileAttributes.Normal);
            }

            TestLibraryFactory.DeleteTempLibrary(importSource);
            bin.Dispose();
        }
    }

    [Fact]
    public async Task Pearl_Trash_rows_are_not_doubled_and_the_Trash_event_is_written()
    {
        await using var fixture = await DuplicateActionTests.CreatePairAsync();
        var group = await DuplicateActionTests.GroupAsync(fixture);
        var removeId = await fixture.AssetIdAsync("b.jpg");
        await DuplicateSafetyHelpers.ScalarAsync(fixture.Paths, $"INSERT INTO trash_items (id, asset_id, deleted_at_utc, original_location, reason) VALUES ('stray', '{removeId}', '2026-01-01T00:00:00.0000000Z', 'x', 'stray'); SELECT 0;");

        var result = await new DuplicateActionService(fixture.Paths, recycleBin: new FakeRecycleBin()).RemoveCopyAsync(group.Sha256, removeId, DuplicateRemovalMode.PearlTrashOnly);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(1, await DuplicateSafetyHelpers.ScalarAsync(fixture.Paths, $"SELECT COUNT(*) FROM trash_items WHERE asset_id = '{removeId}';"));
        Assert.Equal(1, await DuplicateSafetyHelpers.ScalarAsync(fixture.Paths, $"SELECT COUNT(*) FROM diagnostic_events WHERE event_code = 'AssetMovedToTrash' AND asset_id = '{removeId}';"));
    }

    [Fact]
    public async Task A_cloud_only_copy_can_be_removed_from_Pearl_only_without_reading_it()
    {
        await using var fixture = await DuplicateActionTests.CreatePairAsync();
        var keepId = await fixture.AssetIdAsync("a.jpg");
        var removeId = await fixture.AssetIdAsync("b.jpg");
        var cloud = Path.Combine(fixture.SourceRoot, "b.jpg");
        File.SetAttributes(cloud, File.GetAttributes(cloud) | FileAttributes.Offline);
        var bin = new FakeRecycleBin();
        try
        {
            var group = await DuplicateActionTests.GroupAsync(fixture, bin);
            var cloudCopy = group.Copies.Single(copy => copy.AssetId == removeId);
            Assert.True(cloudCopy.IsCloudOnly);
            Assert.True(cloudCopy.CanRemoveFromPearlOnly);
            Assert.False(cloudCopy.CanUseWindowsRecycleBin);
            var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);
            var actions = new DuplicateActionService(fixture.Paths, recycleBin: bin);

            var recycle = await actions.RemoveCopyAsync(group.Sha256, removeId, DuplicateRemovalMode.WindowsRecycleBin, keepId);
            Assert.False(recycle.Succeeded);
            Assert.Equal(0, bin.Calls);

            var pearlOnly = await actions.RemoveCopyAsync(group.Sha256, removeId, DuplicateRemovalMode.PearlTrashOnly, keepId);
            Assert.True(pearlOnly.Succeeded, pearlOnly.Message);
            Assert.Contains(await new TrashService().ListTrashAsync(fixture.Paths), item => item.AssetId == removeId);
            Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));

            await new TrashService().RestoreAsync(fixture.Paths, removeId);
            Assert.False((await new AssetRepository(fixture.Paths).GetByIdAsync(removeId))!.IsDeleted);
        }
        finally
        {
            File.SetAttributes(cloud, FileAttributes.Normal);
            bin.Dispose();
        }
    }

    [Fact]
    public void Only_the_duplicate_action_service_moves_files_to_the_Recycle_Bin()
    {
        var src = Path.Combine(DuplicateSafetyHelpers.RepositoryRoot(), "src");
        var callers = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Where(file => SourceText.Read(file).Contains(".MoveToRecycleBin(", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();
        var constructions = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Where(file => SourceText.Read(file).Contains("new WindowsRecycleBin(", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();

        // T114 (D44 1A): clearing a backup place's previous versions, asked first, sends them to the Recycle Bin too
        // (only files inside that place's "Previous versions" folder).
        Assert.Equal(["DuplicateActionService.cs", "LibraryShellViewModel.BackupsScreen.cs"], callers.Order(StringComparer.Ordinal));
        Assert.Equal(["DuplicateGroupService.cs", "LibraryShellViewModel.BackupsScreen.cs"], constructions.Order(StringComparer.Ordinal));
    }

    /// <summary>A Recycle Bin that refuses movies (to prove the movie is checked before the choice is offered).</summary>
    private sealed class MovieAwareBin : IRecycleBin
    {
        public RecycleBinAvailability Check(string path, long size)
            => path.EndsWith(".MOV", StringComparison.OrdinalIgnoreCase)
                ? RecycleBinAvailability.Unavailable("no Recycle Bin for movies in this test")
                : RecycleBinAvailability.Available;

        public IReadOnlyList<RecycleOutcome> MoveToRecycleBin(IReadOnlyList<string> paths)
            => throw new InvalidOperationException("must not be called");
    }

    /// <summary>Runs a hook while the files move (to cancel or change the catalog at that moment).</summary>
    private sealed class HookedRecycleBin(FakeRecycleBin inner, Action hook) : IRecycleBin, IDisposable
    {
        public RecycleBinAvailability Check(string path, long size) => inner.Check(path, size);

        public IReadOnlyList<RecycleOutcome> MoveToRecycleBin(IReadOnlyList<string> paths)
        {
            var outcomes = inner.MoveToRecycleBin(paths);
            hook();
            return outcomes;
        }

        public void Dispose() => inner.Dispose();
    }
}

internal static class DuplicateSafetyHelpers
{
    public static async Task<int> ScalarAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    public static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PearlPhotos.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
