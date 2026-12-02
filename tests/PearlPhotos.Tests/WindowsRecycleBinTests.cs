using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// The real Windows Recycle Bin on synthetic files in %TEMP%\PearlPhotos.Tests (a local NTFS volume). Each test restores
/// or removes its own file from the Recycle Bin afterwards. Not part of normal runs: the category is excluded by the
/// scripts, and the tests skip unless PEARL_TEST_REAL_RECYCLE_BIN=1 (see docs/TESTING.md).
/// </summary>
[Trait("Category", "RealRecycleBin")]
public sealed class WindowsRecycleBinTests
{
    [RealRecycleBinFact]
    public void A_file_on_a_local_fixed_volume_goes_to_the_Recycle_Bin_and_can_be_restored()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"recycle-me-{Guid.NewGuid():N}.jpg");
        var content = Guid.NewGuid().ToByteArray().Concat(new byte[5000]).ToArray();
        File.WriteAllBytes(path, content);
        var mtime = File.GetLastWriteTimeUtc(path);
        var bin = new WindowsRecycleBin();
        RecycleBinTestHelper.RecycledFile? recycled = null;
        try
        {
            Assert.True(bin.Check(path, content.Length).IsAvailable, bin.Check(path, content.Length).Reason);

            var outcome = Assert.Single(bin.MoveToRecycleBin([path]));

            Assert.True(outcome.Recycled, outcome.Reason);
            Assert.False(File.Exists(path));
            recycled = RecycleBinTestHelper.Find(path);
            Assert.NotNull(recycled);
            Assert.Equal(content.Length, recycled!.Size);

            RecycleBinTestHelper.Restore(recycled);
            recycled = null;
            Assert.Equal(content, File.ReadAllBytes(path));
            Assert.Equal(mtime, File.GetLastWriteTimeUtc(path));
        }
        finally
        {
            if (recycled is not null)
            {
                RecycleBinTestHelper.Purge(recycled);
            }

            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    [RealRecycleBinFact]
    public async Task A_duplicate_sent_to_the_Recycle_Bin_comes_back_in_Pearl_when_restored_from_it()
    {
        await using var fixture = await DuplicateActionTests.CreatePairAsync();
        var bin = new WindowsRecycleBin();
        var group = Assert.Single((await new DuplicateGroupService(fixture.Paths, bin).ListAsync()).Groups);
        Assert.All(group.Copies, copy => Assert.True(copy.CanUseWindowsRecycleBin, copy.WindowsRecycleBinUnavailableReason));
        var keepId = await fixture.AssetIdAsync("a.jpg");
        var removeId = await fixture.AssetIdAsync("b.jpg");
        var removedPath = Path.Combine(fixture.SourceRoot, "b.jpg");
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);
        RecycleBinTestHelper.RecycledFile? recycled = null;
        try
        {
            var result = await new DuplicateActionService(fixture.Paths, recycleBin: bin)
                .RemoveCopyAsync(group.Sha256, removeId, Storage.DuplicateRemovalMode.WindowsRecycleBin, keepId);

            Assert.True(result.Succeeded, result.Message);
            Assert.Equal([removeId], result.MovedToWindowsRecycleBin);
            recycled = RecycleBinTestHelper.Find(removedPath);
            Assert.NotNull(recycled);
            var after = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);
            Assert.Equal(before.Where(item => item.Key != "b.jpg"), after);
            Assert.Equal("Missing", await DuplicateActionTests.SourceStateAsync(fixture.Paths, removeId));
            Assert.Empty((await new DuplicateGroupService(fixture.Paths, bin).ListAsync()).Groups);

            // The person restores it from the Windows Recycle Bin: same path, same size and time. It is not a
            // tombstone (only "Delete permanently" makes those), so the reconciler shows the same asset again.
            RecycleBinTestHelper.Restore(recycled!);
            recycled = null;
            var reconciled = await fixture.ReconcileAsync();

            Assert.Equal(1, reconciled.Restored);
            Assert.Equal(0, reconciled.Added);
            Assert.Equal("Present", await DuplicateActionTests.SourceStateAsync(fixture.Paths, removeId));
            Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
            Assert.Equal(2, Assert.Single((await new DuplicateGroupService(fixture.Paths, bin).ListAsync()).Groups).CopyCount);
        }
        finally
        {
            if (recycled is not null)
            {
                RecycleBinTestHelper.Purge(recycled);
            }
        }
    }

    [RealRecycleBinFact]
    public void Network_paths_and_missing_files_are_never_deleted()
    {
        var bin = new WindowsRecycleBin();

        Assert.False(bin.Check(@"\\server\share\photo.jpg", 100).IsAvailable);
        var missing = Path.Combine(Path.GetTempPath(), $"not-there-{Guid.NewGuid():N}.jpg");
        var outcome = Assert.Single(bin.MoveToRecycleBin([missing]));
        Assert.False(outcome.Recycled);
    }

    /// <summary>
    /// Manual safety check on a drive letter without a Recycle Bin. Set PEARL_TEST_NO_RECYCLE_BIN_FOLDER to a folder on a
    /// <c>subst</c> drive that maps a folder under %TEMP%\PearlPhotos.Tests (see docs/TESTING.md).
    /// 1. Pearl resolves the file to its real path, so it goes to the real drive's Recycle Bin (and is restored here).
    /// 2. Handed the <c>subst</c> path itself with the volume check skipped, the Shell would delete permanently: the
    ///    progress sink must stop it, and the file must stay.
    /// </summary>
    [RealRecycleBinFact]
    public void A_drive_letter_without_a_Recycle_Bin_never_loses_the_file()
    {
        var folder = Environment.GetEnvironmentVariable("PEARL_TEST_NO_RECYCLE_BIN_FOLDER");
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        var path = Path.Combine(folder, $"keep-me-{Guid.NewGuid():N}.jpg");
        File.WriteAllBytes(path, new byte[4096]);
        var realPath = PearlPhotos.Core.FileSystemLinks.TryGetFinalPath(path)!;
        RecycleBinTestHelper.RecycledFile? recycled = null;
        try
        {
            var guarded = Assert.Single(new WindowsRecycleBin(checkVolumeFirst: false, resolveFinalPath: false).MoveToRecycleBin([path]));
            Assert.False(guarded.Recycled);
            Assert.Contains("permanently", guarded.Reason, StringComparison.Ordinal);
            Assert.True(File.Exists(path));

            var bin = new WindowsRecycleBin();
            Assert.True(bin.Check(path, 4096).IsAvailable, bin.Check(path, 4096).Reason);
            var outcome = Assert.Single(bin.MoveToRecycleBin([path]));
            Assert.True(outcome.Recycled, outcome.Reason);
            recycled = RecycleBinTestHelper.Find(realPath);
            Assert.NotNull(recycled);
            RecycleBinTestHelper.Restore(recycled!);
            recycled = null;
            Assert.True(File.Exists(path));
        }
        finally
        {
            if (recycled is not null)
            {
                RecycleBinTestHelper.Purge(recycled);
            }

            File.Delete(path);
        }
    }
}

/// <summary>A test that touches the real Windows Recycle Bin: skipped unless PEARL_TEST_REAL_RECYCLE_BIN=1.</summary>
public sealed class RealRecycleBinFactAttribute : FactAttribute
{
    public const string Variable = "PEARL_TEST_REAL_RECYCLE_BIN";

    public RealRecycleBinFactAttribute()
    {
        if (Environment.GetEnvironmentVariable(Variable) != "1")
        {
            Skip = $"Uses the real Windows Recycle Bin; set {Variable}=1 to run.";
        }
    }
}
