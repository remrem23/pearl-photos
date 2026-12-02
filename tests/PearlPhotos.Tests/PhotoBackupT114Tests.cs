using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T114 (D36, D37): full backups of the photos and videos to one or more places. The first copy; going on after a
/// break; new and changed files (the older copy kept aside); a deleted original's copy kept and listed; two places, one
/// unplugged and caught up later; low space; a copy cut in the middle leaves no half file; which folders may be places;
/// a place opens without Pearl; the photo folders are never touched.
/// </summary>
public sealed class PhotoBackupT114Tests
{
    [Trait("Category", "Slow")]
    [Fact]
    public async Task The_first_copy_has_the_originals_shape_opens_without_Pearl_and_carries_the_catalog()
    {
        await using var fixture = await CreateFixtureAsync();
        using var place = new TempFolder();
        var service = new PhotoBackupService(fixture.Paths);
        var check = await service.CheckPlaceAsync(place.Path);
        Assert.Equal(PhotoBackupPlaceKind.Empty, check.Kind);
        Assert.True(check.SharesDriveWithPhotos, "the test's photos and place share the temp drive");
        var destination = await service.AddDestinationAsync(place.Path);
        var sources = Snapshot(fixture.SourceRoot);

        var status = await new PhotoBackupPass(service).RunAsync(destination);

        Assert.Equal(PhotoBackupState.AllCopied, status.State);
        Assert.Equal((5, 5, 0), (status.FilesDone, status.FilesCopied, status.FilesWaiting));
        // <place>\<folder name>\<same path>, byte for byte: Explorer opens it without Pearl.
        var copyRoot = Path.Combine(place.Path, Path.GetFileName(fixture.SourceRoot));
        Assert.Equal(sources, Snapshot(copyRoot));
        Assert.True(File.Exists(Path.Combine(place.Path, PhotoBackupService.MarkerFileName)));
        Assert.Empty(Directory.EnumerateFiles(place.Path, "*.pearl-tmp", SearchOption.AllDirectories));
        // The catalog beside the folders, whole.
        var catalog = Path.Combine(place.Path, PhotoBackupService.CatalogFolderName, LibraryPaths.DatabaseFileName);
        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = catalog, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            await connection.OpenAsync();
            await using var count = connection.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM assets;";
            Assert.Equal(5L, (long)(await count.ExecuteScalarAsync())!);
        }

        Assert.NotNull((await service.GetDestinationAsync(destination.Id))!.LastFullMatchAtUtc);
        // A second pass has nothing to do.
        var again = await new PhotoBackupPass(service).RunAsync((await service.GetDestinationAsync(destination.Id))!);
        Assert.Equal((PhotoBackupState.AllCopied, 0), (again.State, again.FilesDone));
        Assert.Equal(sources, Snapshot(fixture.SourceRoot));
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task A_copy_cut_off_goes_on_from_where_it_stopped_and_leaves_no_half_file()
    {
        await using var fixture = await CreateFixtureAsync();
        using var place = new TempFolder();
        var service = new PhotoBackupService(fixture.Paths);
        var destination = await service.AddDestinationAsync(place.Path);

        // The third file breaks in the middle of its first block (as an unplugged cable would).
        var written = new List<string>();
        var broken = await new PhotoBackupPass(service, new PhotoBackupPassOptions
        {
            AfterBlock = (temp, _) =>
            {
                written.Add(temp);
                if (written.Count == 3)
                {
                    throw new IOException("Pretend: the device stopped answering.");
                }
            }
        }).RunAsync(destination);
        Assert.Equal(PhotoBackupState.Error, broken.State);
        Assert.Equal(2, broken.FilesDone);
        Assert.Empty(Directory.EnumerateFiles(place.Path, "*.pearl-tmp", SearchOption.AllDirectories));
        Assert.False(File.Exists(written[2][..^".pearl-tmp".Length]), "no half file in place");

        // Pearl closed in the middle of a copy: its temporary file is cleaned up by the next pass.
        var leftover = Path.Combine(place.Path, Path.GetFileName(fixture.SourceRoot), "left.jpg.pearl-tmp");
        File.WriteAllText(leftover, "half");

        // The next pass copies only the three left.
        var copiedAgain = new List<string>();
        var next = await new PhotoBackupPass(service, new PhotoBackupPassOptions { AfterBlock = (temp, _) => copiedAgain.Add(temp) })
            .RunAsync((await service.GetDestinationAsync(destination.Id))!);
        Assert.Equal(PhotoBackupState.AllCopied, next.State);
        Assert.Equal(3, copiedAgain.Distinct().Count());
        Assert.False(File.Exists(leftover));
        Assert.Equal(Snapshot(fixture.SourceRoot), Snapshot(Path.Combine(place.Path, Path.GetFileName(fixture.SourceRoot))));

        // Cancelled (Pearl closing): what was checked stays done.
        await using var second = await CreateFixtureAsync();
        using var place2 = new TempFolder();
        var service2 = new PhotoBackupService(second.Paths);
        var destination2 = await service2.AddDestinationAsync(place2.Path);
        using var stop = new CancellationTokenSource();
        var files = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new PhotoBackupPass(service2, new PhotoBackupPassOptions
        {
            AfterBlock = (_, _) =>
            {
                if (++files == 2)
                {
                    stop.Cancel();
                }
            }
        }).RunAsync(destination2, stop.Token));
        var look = await new PhotoBackupPass(service2).LookAsync((await service2.GetDestinationAsync(destination2.Id))!);
        Assert.Equal(1, look.FilesCopied);
        Assert.Equal(4, look.FilesToCopy);
        Assert.Empty(Directory.EnumerateFiles(place2.Path, "*.pearl-tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_new_file_is_copied_a_changed_one_keeps_its_older_copy_and_a_deleted_one_stays()
    {
        await using var fixture = await CreateFixtureAsync();
        using var place = new TempFolder();
        var service = new PhotoBackupService(fixture.Paths);
        var destination = await service.AddDestinationAsync(place.Path);
        await new PhotoBackupPass(service).RunAsync(destination);
        var folderName = Path.GetFileName(fixture.SourceRoot);
        var changedCopy = Path.Combine(place.Path, folderName, "2024", "b.jpg");
        var olderBytes = File.ReadAllBytes(changedCopy);
        // A file the same in all but its date is not replaced (its copy matches): tested in the place check below.

        // In the original: one new, one changed, one deleted; the folder check sees it.
        TestImageFactory.CreateJpeg(Path.Combine(fixture.SourceRoot, "new.jpg"), 70, 50);
        // Edited (TestImageFactory writes one fixed JPEG): new bytes at the end, as an editor saving metadata would.
        File.AppendAllText(Path.Combine(fixture.SourceRoot, "2024", "b.jpg"), "edited");
        File.SetLastWriteTimeUtc(Path.Combine(fixture.SourceRoot, "2024", "b.jpg"), DateTime.UtcNow.AddMinutes(1));
        File.Delete(Path.Combine(fixture.SourceRoot, "a.jpg"));
        await fixture.ReconcileAsync();

        var day = new DateTimeOffset(2026, 11, 6, 10, 0, 0, TimeSpan.Zero);
        var status = await new PhotoBackupPass(service, new PhotoBackupPassOptions { Now = () => day })
            .RunAsync((await service.GetDestinationAsync(destination.Id))!);

        Assert.Equal(PhotoBackupState.AllCopied, status.State);
        Assert.Equal(2, status.FilesDone);
        Assert.True(File.Exists(Path.Combine(place.Path, folderName, "new.jpg")));
        Assert.Equal(File.ReadAllBytes(Path.Combine(fixture.SourceRoot, "2024", "b.jpg")), File.ReadAllBytes(changedCopy));
        // D37: the older copy under Previous versions\<date>\ with the same path.
        var aside = Path.Combine(place.Path, "Previous versions", "2026-11-06", folderName, "2024", "b.jpg");
        Assert.Equal(olderBytes, File.ReadAllBytes(aside));
        // D37: the deleted original's copy stays, listed, until the person removes it.
        var deletedCopy = Path.Combine(place.Path, folderName, "a.jpg");
        Assert.True(File.Exists(deletedCopy));
        var deleted = Assert.Single(await service.ListDeletedInOriginalAsync(destination.Id));
        Assert.Equal(Path.Combine(folderName, "a.jpg"), deleted.CopyPath);
        Assert.Equal(1, status.FilesDeletedInOriginal);

        Assert.Equal(1, await service.RemoveDeletedCopiesAsync(destination.Id, [deleted.SourceKey]));
        Assert.False(File.Exists(deletedCopy));
        Assert.Empty(await service.ListDeletedInOriginalAsync(destination.Id));
        // A key that is not a deleted original's is never removed.
        Assert.Equal(0, await service.RemoveDeletedCopiesAsync(destination.Id, ["internal-originals/../../x"]));
    }

    [Fact]
    public async Task After_a_power_cut_the_copies_of_the_unfinished_pass_are_checked_and_copied_again()
    {
        await using var fixture = await CreateFixtureAsync();
        using var place = new TempFolder();
        var service = new PhotoBackupService(fixture.Paths);
        var destination = await service.AddDestinationAsync(place.Path);
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);
        await new PhotoBackupPass(service).RunAsync(destination);

        // As a power cut leaves it: the pass never ended, and one copy never reached the disk whole.
        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = fixture.Paths.DatabaseFile, Pooling = false }.ToString()))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE backup_destinations SET pass_started_at_utc = $at;";
            command.Parameters.AddWithValue("$at", before.UtcDateTime.ToString("O"));
            await command.ExecuteNonQueryAsync();
        }

        var copy = Path.Combine(place.Path, Path.GetFileName(fixture.SourceRoot), "2025", "Trip", "d.png");
        File.WriteAllBytes(copy, new byte[new FileInfo(copy).Length]);

        var status = await new PhotoBackupPass(service).RunAsync((await service.GetDestinationAsync(destination.Id))!);

        Assert.Equal(PhotoBackupState.AllCopied, status.State);
        Assert.Equal(1, status.FilesDone);
        Assert.Equal(File.ReadAllBytes(Path.Combine(fixture.SourceRoot, "2025", "Trip", "d.png")), File.ReadAllBytes(copy));
        Assert.False(Directory.Exists(Path.Combine(place.Path, "Previous versions")), "a broken copy is not a previous version");
    }

    [Fact]
    public async Task Of_two_places_the_unplugged_one_waits_and_catches_up_when_it_comes_back()
    {
        await using var fixture = await CreateFixtureAsync();
        using var first = new TempFolder();
        using var second = new TempFolder();
        var service = new PhotoBackupService(fixture.Paths);
        var one = await service.AddDestinationAsync(first.Path);
        var two = await service.AddDestinationAsync(second.Path);
        var away = second.Path + "-unplugged";
        Directory.Move(second.Path, away);
        try
        {
            Assert.Equal(PhotoBackupState.AllCopied, (await new PhotoBackupPass(service).RunAsync(one)).State);
            var waiting = await new PhotoBackupPass(service).RunAsync(two);
            Assert.Equal(PhotoBackupState.Waiting, waiting.State);
            Assert.Equal(5, waiting.FilesWaiting);
        }
        finally
        {
            Directory.Move(away, second.Path);
        }

        var caught = await new PhotoBackupPass(service).RunAsync((await service.GetDestinationAsync(two.Id))!);
        Assert.Equal((PhotoBackupState.AllCopied, 5), (caught.State, caught.FilesDone));
        Assert.Equal(Snapshot(Path.Combine(first.Path, Path.GetFileName(fixture.SourceRoot))), Snapshot(Path.Combine(second.Path, Path.GetFileName(fixture.SourceRoot))));
    }

    [Fact]
    public async Task Low_space_stops_the_copy_before_the_drive_fills_up()
    {
        await using var fixture = await CreateFixtureAsync();
        using var place = new TempFolder();
        var service = new PhotoBackupService(fixture.Paths);
        var destination = await service.AddDestinationAsync(place.Path);
        const long gb = 1024L * 1024 * 1024;
        var low = await new PhotoBackupPass(service, new PhotoBackupPassOptions { DiskSpace = _ => (1 * gb, 100 * gb) }).RunAsync(destination);
        Assert.Equal(PhotoBackupState.LowSpace, low.State);
        Assert.Equal(0, low.FilesDone);
        Assert.Equal(5, low.FilesWaiting);
        Assert.Equal(1 * gb, low.FreeBytes);
        // 2 % of the drive kept free, at least 2 GB, at most 20 GB.
        Assert.Equal(20 * gb, PhotoBackupPass.ReserveFor(2 * 1024 * gb));
        Assert.Equal(10 * gb, PhotoBackupPass.ReserveFor(500 * gb));
        Assert.Equal(2 * gb, PhotoBackupPass.ReserveFor(32 * gb));

        var room = await new PhotoBackupPass(service, new PhotoBackupPassOptions { DiskSpace = _ => (500 * gb, 1000 * gb) }).RunAsync(destination);
        Assert.Equal(PhotoBackupState.AllCopied, room.State);
    }

    [Fact]
    public async Task Only_an_empty_folder_or_this_librarys_copy_may_be_a_place()
    {
        await using var fixture = await CreateFixtureAsync();
        var service = new PhotoBackupService(fixture.Paths);
        Assert.Equal(PhotoBackupPlaceKind.InsideLibraryOrPhotos, (await service.CheckPlaceAsync(Path.Combine(fixture.Paths.Root, "Copies"))).Kind);
        Assert.Equal(PhotoBackupPlaceKind.InsideLibraryOrPhotos, (await service.CheckPlaceAsync(Path.Combine(fixture.SourceRoot, "Copies"))).Kind);
        Assert.Equal(PhotoBackupPlaceKind.InsideLibraryOrPhotos, (await service.CheckPlaceAsync(Path.GetDirectoryName(fixture.SourceRoot)!)).Kind);
        Assert.Equal(PhotoBackupPlaceKind.Invalid, (await service.CheckPlaceAsync(Path.GetPathRoot(fixture.SourceRoot)!)).Kind);

        using var busy = new TempFolder();
        File.WriteAllText(Path.Combine(busy.Path, "notes.txt"), "someone's");
        var refused = await service.CheckPlaceAsync(busy.Path);
        Assert.Equal(PhotoBackupPlaceKind.NotEmpty, refused.Kind);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AddDestinationAsync(busy.Path));

        // This library's copy: forgotten, then added again, it goes on without copying what is there.
        using var place = new TempFolder();
        var destination = await service.AddDestinationAsync(place.Path);
        Assert.Equal(PhotoBackupPlaceKind.AlreadyAdded, (await service.CheckPlaceAsync(place.Path)).Kind);
        await new PhotoBackupPass(service).RunAsync(destination);
        await service.RemoveDestinationAsync(destination.Id);
        Assert.Equal(PhotoBackupPlaceKind.ThisLibrarysCopy, (await service.CheckPlaceAsync(place.Path)).Kind);
        var again = await service.AddDestinationAsync(place.Path);
        Assert.Equal(destination.Id, again.Id);
        var replaced = 0;
        var status = await new PhotoBackupPass(service, new PhotoBackupPassOptions { AfterBlock = (_, _) => replaced++ }).RunAsync(again);
        Assert.Equal(PhotoBackupState.AllCopied, status.State);
        Assert.False(Directory.Exists(Path.Combine(place.Path, "Previous versions")), "nothing was replaced: the copies matched");

        // Another library's copy is refused.
        await using var other = await CreateFixtureAsync();
        Assert.Equal(PhotoBackupPlaceKind.OtherLibrarysCopy, (await new PhotoBackupService(other.Paths).CheckPlaceAsync(place.Path)).Kind);
    }

    private static async Task<IndexedRootFixture> CreateFixtureAsync()
        => await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreateJpeg(Path.Combine(root, "a.jpg"), 40, 30);
            Directory.CreateDirectory(Path.Combine(root, "2024"));
            TestImageFactory.CreateJpeg(Path.Combine(root, "2024", "b.jpg"), 41, 31);
            TestImageFactory.CreateJpeg(Path.Combine(root, "2024", "c.jpg"), 42, 32);
            Directory.CreateDirectory(Path.Combine(root, "2025", "Trip"));
            TestImageFactory.CreatePng(Path.Combine(root, "2025", "Trip", "d.png"), 43, 33);
            TestImageFactory.CreateJpeg(Path.Combine(root, "2025", "Trip", "e.jpg"), 44, 34);
        });

    private sealed class TempFolder : IDisposable
    {
        public TempFolder()
        {
            Directory.CreateDirectory(Path);
        }

        public string Path { get; } = TestLibraryFactory.CreateTempLibraryPath();

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }

    /// <summary>Every file under a folder by its path: its SHA-256 and size (the dates of copies are the originals').</summary>
    private static SortedDictionary<string, string> Snapshot(string root)
    {
        var snapshot = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var info = new FileInfo(file);
            snapshot[Path.GetRelativePath(root, file)] = $"{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        }

        return snapshot;
    }
}
