using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// Duplicate actions. Tests that remove nothing check that the user's folder is unchanged; tests that remove a copy
/// check that exactly that file left the folder. A fake Recycle Bin moves files into a holding folder.
/// </summary>
public sealed class DuplicateActionTests
{
    [Trait("Category", "Slow")]
    [Fact]
    public async Task Remove_from_Pearl_only_leaves_the_file_and_the_copy_can_be_restored_from_Pearl_Trash()
    {
        await using var fixture = await CreatePairAsync();
        var group = await GroupAsync(fixture);
        var removeId = group.Copies.Single(copy => copy.AssetId != group.SuggestedKeeperId).AssetId;
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);

        var result = await new DuplicateActionService(fixture.Paths, recycleBin: new FakeRecycleBin()).RemoveCopyAsync(group.Sha256, removeId, DuplicateRemovalMode.PearlTrashOnly);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal([removeId], result.MovedToPearlTrash);
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
        Assert.Contains(await new TrashService().ListTrashAsync(fixture.Paths), item => item.AssetId == removeId);
        Assert.Empty((await new DuplicateGroupService(fixture.Paths, new FakeRecycleBin()).ListAsync()).Groups);

        await new TrashService().RestoreAsync(fixture.Paths, removeId);
        Assert.Equal(2, Assert.Single((await new DuplicateGroupService(fixture.Paths, new FakeRecycleBin()).ListAsync()).Groups).CopyCount);
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
    }

    [Fact]
    public async Task Keep_one_sends_folder_copies_to_the_Recycle_Bin_and_Pearl_Originals_copies_only_to_Pearl_Trash()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            DuplicateTestFiles.Write(root, "keep.jpg", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "Old/copy.jpg", DuplicateTestFiles.Shared);
        });
        var importSource = TestLibraryFactory.CreateTempLibraryPath();
        var bin = new FakeRecycleBin();
        try
        {
            DuplicateTestFiles.Write(importSource, "imported.jpg", DuplicateTestFiles.Shared);
            await new FolderImportExecutor().PlanAndExecuteAsync(fixture.Paths, importSource);
            await new HashBackfillRunner(fixture.Paths).RunAsync();
            var group = await GroupAsync(fixture, bin);
            Assert.Equal(3, group.CopyCount);
            var keepId = await fixture.AssetIdAsync("keep.jpg");
            var folderCopyId = await fixture.AssetIdAsync("copy.jpg");
            var originalsCopyId = group.Copies.Single(copy => copy.Location == DuplicateCopyLocation.PearlOriginals).AssetId;
            var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);

            var result = await new DuplicateActionService(fixture.Paths, recycleBin: bin)
                .KeepOneRemoveOthersAsync(group.Sha256, keepId, DuplicateRemovalMode.WindowsRecycleBin);

            Assert.True(result.Succeeded, result.Message);
            Assert.Equal([folderCopyId], result.MovedToWindowsRecycleBin);
            Assert.Equal([originalsCopyId], result.MovedToPearlTrash);
            Assert.Equal([Path.Combine(fixture.SourceRoot, "Old", "copy.jpg")], bin.Recycled);
            before.Remove(Path.Combine("Old", "copy.jpg"));
            Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));

            // The recycled copy is Missing (its file is gone), not deleted: if it comes back, Pearl shows it again.
            var recycled = (await new AssetRepository(fixture.Paths).GetByIdAsync(folderCopyId))!;
            Assert.Equal("Missing", await SourceStateAsync(fixture.Paths, folderCopyId));
            Assert.False(recycled.IsDeleted);
            Assert.Null(recycled.DeletedPermanentlyAtUtc);
            Assert.Contains(await new TrashService().ListTrashAsync(fixture.Paths), item => item.AssetId == originalsCopyId);
            Assert.Empty((await new DuplicateGroupService(fixture.Paths, bin).ListAsync()).Groups);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(importSource);
            bin.Dispose();
        }
    }

    [Fact]
    public async Task Nothing_changes_when_the_copy_to_keep_is_unreachable_or_differs_now_or_a_copy_to_remove_changed()
    {
        await using var fixture = await CreatePairAsync();
        var group = await GroupAsync(fixture);
        var keepId = await fixture.AssetIdAsync("a.jpg");
        var removeId = await fixture.AssetIdAsync("b.jpg");
        var actions = new DuplicateActionService(fixture.Paths, recycleBin: new FakeRecycleBin());

        // The copy to keep now has other bytes (same size and time, so the catalog still thinks it is current).
        var keepPath = Path.Combine(fixture.SourceRoot, "a.jpg");
        var keepTime = File.GetLastWriteTimeUtc(keepPath);
        File.WriteAllBytes(keepPath, DuplicateTestFiles.Content(1000, 77));
        File.SetLastWriteTimeUtc(keepPath, keepTime);
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);
        var keeperChanged = await actions.RemoveCopyAsync(group.Sha256, removeId, DuplicateRemovalMode.PearlTrashOnly, keepId);
        Assert.Equal(DuplicateRefusal.KeeperChanged, keeperChanged.Refusal);
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
        await AssertNothingRemovedAsync(fixture, keepId, removeId);
        File.WriteAllBytes(keepPath, DuplicateTestFiles.Shared);
        File.SetLastWriteTimeUtc(keepPath, keepTime);

        // The copy to remove changed the same way.
        var removePath = Path.Combine(fixture.SourceRoot, "b.jpg");
        var removeTime = File.GetLastWriteTimeUtc(removePath);
        File.WriteAllBytes(removePath, DuplicateTestFiles.Content(1000, 78));
        File.SetLastWriteTimeUtc(removePath, removeTime);
        before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);
        var copyChanged = await actions.RemoveCopyAsync(group.Sha256, removeId, DuplicateRemovalMode.PearlTrashOnly, keepId);
        Assert.Equal(DuplicateRefusal.CopyChanged, copyChanged.Refusal);
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
        await AssertNothingRemovedAsync(fixture, keepId, removeId);
        File.WriteAllBytes(removePath, DuplicateTestFiles.Shared);
        File.SetLastWriteTimeUtc(removePath, removeTime);

        // The copy to keep is in a folder that is gone (drive unplugged).
        var parked = fixture.SourceRoot + "-offline";
        Directory.Move(fixture.SourceRoot, parked);
        try
        {
            await fixture.ReconcileAsync();
            var unreachable = await actions.RemoveCopyAsync(group.Sha256, removeId, DuplicateRemovalMode.PearlTrashOnly, keepId);
            Assert.Equal(DuplicateRefusal.KeeperUnavailable, unreachable.Refusal);
            await AssertNothingRemovedAsync(fixture, keepId, removeId);
        }
        finally
        {
            Directory.Move(parked, fixture.SourceRoot);
        }
    }

    [Fact]
    public async Task The_Windows_Recycle_Bin_choice_is_refused_where_Windows_has_none_and_for_Pearl_Originals()
    {
        await using var fixture = await CreatePairAsync();
        var noBin = new FakeRecycleBin { Availability = RecycleBinAvailability.Unavailable("This drive (removable or network) has no Windows Recycle Bin.") };
        var group = await GroupAsync(fixture, noBin);
        Assert.All(group.Copies, copy => Assert.False(copy.CanUseWindowsRecycleBin));
        Assert.All(group.Copies, copy => Assert.Contains("no Windows Recycle Bin", copy.WindowsRecycleBinUnavailableReason, StringComparison.Ordinal));
        var removeId = group.Copies[1].AssetId;
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);

        var refused = await new DuplicateActionService(fixture.Paths, recycleBin: noBin).RemoveCopyAsync(group.Sha256, removeId, DuplicateRemovalMode.WindowsRecycleBin);

        Assert.Equal(DuplicateRefusal.RecycleBinUnavailable, refused.Refusal);
        Assert.Empty(noBin.Recycled);
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
        await AssertNothingRemovedAsync(fixture, group.Copies[0].AssetId, removeId);

        var importSource = TestLibraryFactory.CreateTempLibraryPath();
        var bin = new FakeRecycleBin();
        try
        {
            DuplicateTestFiles.Write(importSource, "imported.jpg", DuplicateTestFiles.Shared);
            await new FolderImportExecutor().PlanAndExecuteAsync(fixture.Paths, importSource);
            var withOriginals = await GroupAsync(fixture, bin);
            var originals = withOriginals.Copies.Single(copy => copy.Location == DuplicateCopyLocation.PearlOriginals);
            Assert.False(originals.CanUseWindowsRecycleBin);

            var originalsRefused = await new DuplicateActionService(fixture.Paths, recycleBin: bin).RemoveCopyAsync(withOriginals.Sha256, originals.AssetId, DuplicateRemovalMode.WindowsRecycleBin);
            Assert.Equal(DuplicateRefusal.RecycleBinOnlyForLibraryFolders, originalsRefused.Refusal);
            Assert.Empty(bin.Recycled);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(importSource);
            bin.Dispose();
        }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task A_Live_Photo_copy_leaves_with_its_movie_and_copies_with_different_movies_are_refused_as_a_group()
    {
        await using (var identical = await DuplicateTestFiles.CreateLivePhotoCopiesAsync(identicalMovies: true))
        {
            var group = await GroupAsync(identical);
            Assert.Equal(DuplicateGroupMotion.AllSame, group.Motion);
            var keeper = group.Copies.Single(copy => copy.AssetId == group.SuggestedKeeperId);
            var removed = group.Copies.Single(copy => copy.AssetId != group.SuggestedKeeperId);
            var before = LibraryRootIndexingTests.SnapshotFiles(identical.SourceRoot);

            var result = await new DuplicateActionService(identical.Paths, recycleBin: new FakeRecycleBin()).KeepOneRemoveOthersAsync(group.Sha256, keeper.AssetId, DuplicateRemovalMode.PearlTrashOnly);

            Assert.True(result.Succeeded, result.Message);
            var trash = await new TrashService().ListTrashAsync(identical.Paths);
            Assert.Contains(trash, item => item.AssetId == removed.AssetId);
            Assert.Equal(DuplicateActionStore.MotionReason, (await new TrashRepository(identical.Paths).GetByAssetIdAsync(removed.MotionAssetId!))!.Reason);
            Assert.False((await new AssetRepository(identical.Paths).GetByIdAsync(keeper.MotionAssetId!))!.IsDeleted);
            Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(identical.SourceRoot));
        }

        await using var different = await DuplicateTestFiles.CreateLivePhotoCopiesAsync(identicalMovies: false, plainPhotoCopy: true);
        var mixed = await GroupAsync(different);
        var keep = mixed.Copies.Single(copy => copy.AssetId == mixed.SuggestedKeeperId);
        var beforeMixed = LibraryRootIndexingTests.SnapshotFiles(different.SourceRoot);
        var actions = new DuplicateActionService(different.Paths, recycleBin: new FakeRecycleBin());

        var refused = await actions.KeepOneRemoveOthersAsync(mixed.Sha256, keep.AssetId, DuplicateRemovalMode.PearlTrashOnly);
        Assert.Equal(DuplicateRefusal.MotionDiffers, refused.Refusal);
        var otherLive = mixed.Copies.Single(copy => copy.IsLivePhoto && copy.AssetId != keep.AssetId);
        var refusedOne = await actions.RemoveCopyAsync(mixed.Sha256, otherLive.AssetId, DuplicateRemovalMode.PearlTrashOnly, keep.AssetId);
        Assert.Equal(DuplicateRefusal.MotionDiffers, refusedOne.Refusal);
        Assert.Empty(await new TrashService().ListTrashAsync(different.Paths));

        // One copy at a time is fine when nothing is lost: the plain photo copy without a movie.
        var plain = mixed.Copies.Single(copy => !copy.IsLivePhoto);
        var single = await actions.RemoveCopyAsync(mixed.Sha256, plain.AssetId, DuplicateRemovalMode.PearlTrashOnly, keep.AssetId);
        Assert.True(single.Succeeded, single.Message);
        Assert.Equal(beforeMixed, LibraryRootIndexingTests.SnapshotFiles(different.SourceRoot));
    }

    [Fact]
    public async Task Favorites_and_albums_of_removed_copies_move_to_the_kept_copy_unless_turned_off()
    {
        foreach (var transfer in new[] { true, false })
        {
            await using var fixture = await CreatePairAsync();
            var group = await GroupAsync(fixture);
            var keepId = await fixture.AssetIdAsync("a.jpg");
            var removeId = await fixture.AssetIdAsync("b.jpg");
            await new AssetRepository(fixture.Paths).SetFavoriteAsync(removeId, isFavorite: true);
            var album = await new AlbumRepository(fixture.Paths).CreateAsync("Holiday");
            await new AlbumRepository(fixture.Paths).AddAssetAsync(album.AlbumId, removeId);

            var result = await new DuplicateActionService(fixture.Paths, recycleBin: new FakeRecycleBin()).RemoveCopyAsync(group.Sha256, removeId, DuplicateRemovalMode.PearlTrashOnly, keepId, transferMemberships: transfer);

            Assert.True(result.Succeeded, result.Message);
            var keeper = (await new AssetRepository(fixture.Paths).GetByIdAsync(keepId))!;
            Assert.Equal(transfer, keeper.IsFavorite);
            Assert.Equal(transfer ? 1 : 0, result.AlbumMembershipsTransferred);
            Assert.Equal(transfer ? 1 : 0, await CountAsync(fixture.Paths, $"SELECT COUNT(*) FROM album_assets WHERE album_id = '{album.AlbumId}' AND asset_id = '{keepId}';"));
        }
    }

    [Fact]
    public async Task When_the_movie_is_not_taken_by_the_Recycle_Bin_the_action_stops_and_says_what_happened()
    {
        await using var fixture = await DuplicateTestFiles.CreateLivePhotoCopiesAsync(identicalMovies: true);
        var group = await GroupAsync(fixture);
        var keep = group.Copies.Single(copy => copy.AssetId == group.SuggestedKeeperId);
        var removed = group.Copies.Single(copy => copy.AssetId != keep.AssetId);
        var bin = new FakeRecycleBin { Refuse = path => path.EndsWith(".MOV", StringComparison.OrdinalIgnoreCase) };
        try
        {
            var result = await new DuplicateActionService(fixture.Paths, recycleBin: bin).RemoveCopyAsync(group.Sha256, removed.AssetId, DuplicateRemovalMode.WindowsRecycleBin, keep.AssetId);

            Assert.False(result.Succeeded);
            Assert.Equal(DuplicateRefusal.RecycleBinFailed, result.Refusal);
            Assert.Equal([removed.AssetId], result.MovedToWindowsRecycleBin);
            Assert.Contains("movie stayed", result.Message, StringComparison.Ordinal);
            Assert.Equal("Missing", await SourceStateAsync(fixture.Paths, removed.AssetId));
            Assert.Equal("Present", await SourceStateAsync(fixture.Paths, removed.MotionAssetId!));
            Assert.True(File.Exists(Path.Combine(fixture.SourceRoot, "Backup", "IMG_9930.MOV")) || File.Exists(Path.Combine(fixture.SourceRoot, "IMG_9930.MOV")));
        }
        finally
        {
            bin.Dispose();
        }
    }

    internal static async Task<IndexedRootFixture> CreatePairAsync()
    {
        var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            DuplicateTestFiles.Write(root, "a.jpg", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "b.jpg", DuplicateTestFiles.Shared);
        });
        await new HashBackfillRunner(fixture.Paths).RunAsync();
        return fixture;
    }

    internal static async Task<DuplicateGroupView> GroupAsync(IndexedRootFixture fixture, IRecycleBin? bin = null)
        => Assert.Single((await new DuplicateGroupService(fixture.Paths, bin ?? new FakeRecycleBin()).ListAsync(new DuplicateGroupQuery(IncludeDismissed: true))).Groups);

    private static async Task AssertNothingRemovedAsync(IndexedRootFixture fixture, params string[] assetIds)
    {
        foreach (var id in assetIds)
        {
            var asset = (await new AssetRepository(fixture.Paths).GetByIdAsync(id))!;
            Assert.False(asset.IsDeleted);
            Assert.Null(asset.DeletedPermanentlyAtUtc);
        }

        Assert.Empty(await new TrashService().ListTrashAsync(fixture.Paths));
    }

    internal static async Task<string> SourceStateAsync(LibraryPaths paths, string assetId)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT source_state FROM assets WHERE id = $id;";
        command.Parameters.AddWithValue("$id", assetId);
        return Convert.ToString(await command.ExecuteScalarAsync())!;
    }

    private static async Task<int> CountAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }
}

/// <summary>
/// A stand-in Recycle Bin for tests: "recycles" by moving the file into a holding folder. It can also refuse a file,
/// lose one (moved away but not confirmed), throw after moving the first file, or time out.
/// </summary>
internal sealed class FakeRecycleBin : IRecycleBin, IDisposable
{
    private readonly string holding = TestLibraryFactory.CreateTempLibraryPath();

    public RecycleBinAvailability Availability { get; init; } = RecycleBinAvailability.Available;

    /// <summary>Files Windows does not take: they stay where they are.</summary>
    public Func<string, bool> Refuse { get; init; } = _ => false;

    /// <summary>Files that leave their folder without Windows confirming the Recycle Bin (an incident).</summary>
    public Func<string, bool> LoseWithoutConfirmation { get; init; } = _ => false;

    /// <summary>Throw (like a COM error) after the first file of the call has moved.</summary>
    public bool ThrowAfterFirstFile { get; init; }

    /// <summary>Report a time-out for every file (after moving them, as a Shell that finishes late would).</summary>
    public bool TimeOut { get; init; }

    /// <summary>
    /// Report a time-out now and move the files only when this is released, delivering the real outcomes through
    /// <see cref="RecycleOutcome.LateResult"/> (a Shell that keeps working after the time limit).
    /// </summary>
    public TaskCompletionSource? LateRelease { get; init; }

    public List<string> Recycled { get; } = [];

    public List<string> Lost { get; } = [];

    public int Calls { get; private set; }

    /// <summary>T180: files on a drive without a Recycle Bin (a removable or network drive), the others as <see cref="Availability"/>.</summary>
    public Func<string, bool> NoRecycleBin { get; init; } = _ => false;

    public RecycleBinAvailability Check(string path, long size) => NoRecycleBin(path) ? RecycleBinAvailability.Unavailable(PearlPhotos.Core.Localization.Strings.DuplicateRemoval_RecycleRemovableDrive) : Availability;

    public IReadOnlyList<RecycleOutcome> MoveToRecycleBin(IReadOnlyList<string> paths)
    {
        Calls++;
        if (LateRelease is { } release)
        {
            var late = Task.Run<IReadOnlyList<RecycleOutcome>>(async () =>
            {
                await release.Task;
                return MoveNow(paths);
            });
            return paths.Select(path => new RecycleOutcome(path, RecycleStatus.TimedOut, "timed out in test") { LateResult = late }).ToList();
        }

        return MoveNow(paths);
    }

    private IReadOnlyList<RecycleOutcome> MoveNow(IReadOnlyList<string> paths)
    {
        var outcomes = new List<RecycleOutcome>();
        foreach (var path in paths)
        {
            if (!Availability.IsAvailable || Refuse(path))
            {
                outcomes.Add(new RecycleOutcome(path, RecycleStatus.NotMoved, "refused in test"));
                continue;
            }

            Directory.CreateDirectory(holding);
            File.Move(path, Path.Combine(holding, Guid.NewGuid().ToString("N") + Path.GetExtension(path)));
            if (LoseWithoutConfirmation(path))
            {
                Lost.Add(path);
                outcomes.Add(new RecycleOutcome(path, RecycleStatus.GoneWithoutConfirmation, "lost in test"));
                continue;
            }

            Recycled.Add(path);
            if (ThrowAfterFirstFile)
            {
                throw new System.Runtime.InteropServices.COMException("Shell failure in test");
            }

            outcomes.Add(new RecycleOutcome(path, TimeOut ? RecycleStatus.TimedOut : RecycleStatus.Recycled, TimeOut ? "timed out in test" : null));
        }

        return outcomes;
    }

    public void Dispose() => TestLibraryFactory.DeleteTempLibrary(holding);
}
