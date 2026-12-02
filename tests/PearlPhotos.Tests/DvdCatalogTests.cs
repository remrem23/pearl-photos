using System.Buffers.Binary;
using System.Text;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// T100 stage C (D27, D29): a DVD recording is one video in the catalog: one tile with the whole length and no date of
/// its own, its other VOBs hidden behind it, menus never shown; a part gone from the disk makes it incomplete; the person
/// may give it a date. The disc is made here from the test fixture dvd-pal.vob (4 s, cut in two at sector 40) and IFO
/// files written by the DVD-Video layout. Files are only read.
/// </summary>
public sealed class DvdCatalogTests
{
    [Fact]
    public async Task A_disc_is_one_movie_with_its_parts_hidden_and_its_length_from_the_ifo()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            WriteDisc(Path.Combine(root, "Tape 1", "VIDEO_TS"));
            File.Copy(Fixture, Path.Combine(root, "Holiday.VOB"));
        });

        // Before the pass (as Beta 3 left a library): every title VOB is a video of its own.
        Assert.Contains("VTS_01_2.VOB", (await fixture.ListCatalogAsync()).Select(asset => asset.OriginalFilename));

        await new LivePhotoLinker().LinkAsync(fixture.Paths);

        var catalog = (await fixture.ListCatalogAsync()).Select(asset => asset.OriginalFilename).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["Holiday.VOB", "VTS_01_1.VOB"], catalog);
        var movieId = await fixture.AssetIdAsync("VTS_01_1.VOB");
        var movie = (await new DvdMovieStore(fixture.Paths).FindAsync(movieId))!;
        Assert.True(movie.IsComplete);
        Assert.Equal("Ifo", movie.Source);
        Assert.Equal(4_000, movie.DurationMs);
        Assert.Equal("Pal", movie.Standard);
        Assert.Equal([await fixture.AssetIdAsync("VTS_01_2.VOB")], movie.PartAssetIds);
        Assert.Equal(4_000, (await new AssetRepository(fixture.Paths).GetByIdAsync(movieId))!.DurationMs);
        // No date of its own (D29): the disc says nothing of when the tape was filmed.
        Assert.Null((await new AssetRepository(fixture.Paths).GetByIdAsync(movieId))!.TakenAtUtc);

        // The details pass reaching the first VOB afterwards keeps the whole movie's length.
        await new MetadataBatchRunner(fixture.Paths).RunBatchAsync();
        Assert.Equal(4_000, (await new AssetRepository(fixture.Paths).GetByIdAsync(movieId))!.DurationMs);

        // Run again: nothing changes.
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        Assert.Equal(catalog, (await fixture.ListCatalogAsync()).Select(asset => asset.OriginalFilename).Order(StringComparer.Ordinal).ToList());
    }

    [Fact]
    public async Task A_part_gone_from_the_disk_makes_the_movie_incomplete()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => WriteDisc(Path.Combine(root, "Tape 1", "VIDEO_TS")));
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        var movieId = await fixture.AssetIdAsync("VTS_01_1.VOB");

        File.Delete(Path.Combine(fixture.SourceRoot, "Tape 1", "VIDEO_TS", "VTS_01_2.VOB"));
        await fixture.ReconcileAsync();
        await new LivePhotoLinker().LinkAsync(fixture.Paths);

        var movie = (await new DvdMovieStore(fixture.Paths).FindAsync(movieId))!;
        Assert.False(movie.IsComplete);
        Assert.Equal(1, movie.PartsMissing);
        Assert.Equal([movieId], await new DvdMovieStore(fixture.Paths).ListIncompleteAsync());
        Assert.DoesNotContain("VTS_01_2.VOB", (await fixture.ListCatalogAsync()).Select(asset => asset.OriginalFilename));
    }

    [Fact]
    public async Task Without_an_ifo_the_names_make_the_movie_and_a_lone_vob_stays_a_video()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            var disc = Path.Combine(root, "Copied", "VIDEO_TS");
            Directory.CreateDirectory(disc);
            var bytes = File.ReadAllBytes(Fixture);
            File.WriteAllBytes(Path.Combine(disc, "VTS_02_1.VOB"), bytes[..(40 * 2048)]);
            File.WriteAllBytes(Path.Combine(disc, "VTS_02_2.VOB"), bytes[(40 * 2048)..]);
            var lone = Path.Combine(root, "Lone");
            Directory.CreateDirectory(lone);
            File.Copy(Fixture, Path.Combine(lone, "VTS_05_1.VOB"));
        });

        await new LivePhotoLinker().LinkAsync(fixture.Paths);

        var movie = (await new DvdMovieStore(fixture.Paths).FindAsync(await fixture.AssetIdAsync("VTS_02_1.VOB")))!;
        Assert.Equal("Names", movie.Source);
        Assert.Null(movie.DurationMs);
        Assert.True(movie.IsComplete);
        Assert.Null(await new DvdMovieStore(fixture.Paths).FindAsync(await fixture.AssetIdAsync("VTS_05_1.VOB")));
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task The_person_gives_a_movie_its_date_in_the_catalog_only()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => WriteDisc(Path.Combine(root, "Tape 1", "VIDEO_TS")));
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        var movieId = await fixture.AssetIdAsync("VTS_01_1.VOB");
        var vob = Path.Combine(fixture.SourceRoot, "Tape 1", "VIDEO_TS", "VTS_01_1.VOB");
        var before = File.ReadAllBytes(vob);
        var date = new DateTimeOffset(1996, 7, 14, 12, 0, 0, TimeSpan.Zero);

        Assert.True(await new DvdMovieStore(fixture.Paths).SetUserDateAsync(movieId, date));

        Assert.Equal(date, (await new AssetRepository(fixture.Paths).GetByIdAsync(movieId))!.TakenAtUtc);
        Assert.Equal(date, (await new DvdMovieStore(fixture.Paths).FindAsync(movieId))!.UserDateUtc);
        Assert.Equal(before, File.ReadAllBytes(vob));
        // The pass keeps it.
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        Assert.Equal(date, (await new AssetRepository(fixture.Paths).GetByIdAsync(movieId))!.TakenAtUtc);
        // Not for an ordinary video.
        File.Copy(Fixture, Path.Combine(fixture.SourceRoot, "Holiday.VOB"));
        Assert.False(await new DvdMovieStore(fixture.Paths).SetUserDateAsync("no-such-movie", date));
    }

    [Fact]
    public async Task A_movie_goes_to_Trash_and_back_with_all_its_parts()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => WriteDisc(Path.Combine(root, "Tape 1", "VIDEO_TS")));
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        var movieId = await fixture.AssetIdAsync("VTS_01_1.VOB");
        var partId = await fixture.AssetIdAsync("VTS_01_2.VOB");
        var assets = new AssetRepository(fixture.Paths);

        await new TrashService().MoveToTrashAsync(fixture.Paths, movieId);
        Assert.True((await assets.GetByIdAsync(movieId))!.IsDeleted);
        Assert.True((await assets.GetByIdAsync(partId))!.IsDeleted);

        await new TrashService().RestoreAsync(fixture.Paths, movieId);
        Assert.False((await assets.GetByIdAsync(movieId))!.IsDeleted);
        Assert.False((await assets.GetByIdAsync(partId))!.IsDeleted);
        // The files were never touched.
        Assert.True(File.Exists(Path.Combine(fixture.SourceRoot, "Tape 1", "VIDEO_TS", "VTS_01_2.VOB")));
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task The_tile_says_DVD_the_viewer_plays_the_whole_movie_and_health_names_an_incomplete_one()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => WriteDisc(Path.Combine(root, "Tape 1", "VIDEO_TS")));
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        var movieId = await fixture.AssetIdAsync("VTS_01_1.VOB");

        var view = Assert.Single(await fixture.ListCatalogAsync(), asset => asset.AssetId == movieId);
        Assert.True(view.IsDvdMovie);
        Assert.False(view.IsDvdIncomplete);
        Assert.Equal("DVD", new PearlPhotos.Desktop.LibraryAssetTileViewModel(view, fixture.Paths).MediaTypeText);

        var viewer = new PearlPhotos.Desktop.ViewerViewModel(new PearlPhotos.Desktop.DesktopLibraryCoordinator(), fixture.Paths, new LibraryCatalogQuery());
        await viewer.LoadAsync(movieId);
        Assert.True(viewer.IsDvdMovie);
        Assert.Equal(2, viewer.EngineDvdMovie!.Parts.Count);
        Assert.Null(viewer.EngineVideoPath);

        File.Delete(Path.Combine(fixture.SourceRoot, "Tape 1", "VIDEO_TS", "VTS_01_2.VOB"));
        await fixture.ReconcileAsync();
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        Assert.True(Assert.Single(await fixture.ListCatalogAsync(), asset => asset.AssetId == movieId).IsDvdIncomplete);
        var health = await new LibraryHealthReportService().RunAsync(fixture.Paths, LibraryHealthOptions.Quick);
        var folders = Assert.Single(health.Categories, category => category.Key == LibraryHealthReportService.FoldersKey);
        Assert.Contains(folders.Details, line => line.Contains("DVD", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_library_with_disc_vobs_asks_for_the_pass_that_makes_them_movies_when_it_is_updated()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => WriteDisc(Path.Combine(root, "Tape 1", "VIDEO_TS")));
        var links = new PearlPhotos.Storage.LivePhotoLinkStore(fixture.Paths);
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        // What the update does to a library of Beta 3 (no pass waiting): the migration runs on its catalog.
        await using (var connection = new SqliteConnectionFactory().CreateConnection(fixture.Paths))
        {
            await connection.OpenAsync();
            await using (var done = connection.CreateCommand())
            {
                done.CommandText = "UPDATE jobs SET status = 'Completed' WHERE job_type = 'PairLivePhoto';";
                await done.ExecuteNonQueryAsync();
            }

            Assert.Equal(0, await links.CountPendingLinkRequestsAsync());
            await using var transaction = (Microsoft.Data.Sqlite.SqliteTransaction)await connection.BeginTransactionAsync();
            await new Migration022DvdMovies().ApplyAsync(connection, transaction);
            await transaction.CommitAsync();
        }

        Assert.Equal(1, await links.CountPendingLinkRequestsAsync());
    }

    private static string Fixture => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Video", "dvd-pal.vob");

    /// <summary>A disc of one recording: menus, IFO and BUP, the movie cut into VTS_01_1 and VTS_01_2 at sector 40.</summary>
    internal static void WriteDisc(string folder)
    {
        Directory.CreateDirectory(folder);
        var bytes = File.ReadAllBytes(Fixture);
        File.WriteAllBytes(Path.Combine(folder, "VTS_01_1.VOB"), bytes[..(40 * 2048)]);
        File.WriteAllBytes(Path.Combine(folder, "VTS_01_2.VOB"), bytes[(40 * 2048)..]);
        File.WriteAllBytes(Path.Combine(folder, "VTS_01_0.VOB"), bytes[..(4 * 2048)]);
        File.WriteAllBytes(Path.Combine(folder, "VIDEO_TS.VOB"), bytes[..(2 * 2048)]);
        var ifo = TitleSetIfo(lastSector: bytes.Length / 2048 - 1, seconds: 4);
        File.WriteAllBytes(Path.Combine(folder, "VTS_01_0.IFO"), ifo);
        File.WriteAllBytes(Path.Combine(folder, "VTS_01_0.BUP"), ifo);
        var vmg = new byte[2 * 2048];
        Encoding.ASCII.GetBytes("DVDVIDEO-VMG").CopyTo(vmg, 0);
        File.WriteAllBytes(Path.Combine(folder, "VIDEO_TS.IFO"), vmg);
        File.WriteAllBytes(Path.Combine(folder, "VIDEO_TS.BUP"), vmg);
    }

    /// <summary>VTS_NN_0.IFO with one title, one program chain and one cell over sectors 0..lastSector, PAL 4:3, AC-3.</summary>
    private static byte[] TitleSetIfo(int lastSector, int seconds)
    {
        const int sector = 2048;
        var ifo = new byte[4 * sector];
        Encoding.ASCII.GetBytes("DVDVIDEO-VTS").CopyTo(ifo, 0);
        BinaryPrimitives.WriteUInt32BigEndian(ifo.AsSpan(0xC8), 1);
        BinaryPrimitives.WriteUInt32BigEndian(ifo.AsSpan(0xCC), 2);
        BinaryPrimitives.WriteUInt16BigEndian(ifo.AsSpan(0x200), 0x4000 | 0x1000);
        BinaryPrimitives.WriteUInt16BigEndian(ifo.AsSpan(0x202), 1);
        var ptt = sector;
        BinaryPrimitives.WriteUInt16BigEndian(ifo.AsSpan(ptt), 1);
        BinaryPrimitives.WriteUInt32BigEndian(ifo.AsSpan(ptt + 4), 15);
        BinaryPrimitives.WriteUInt32BigEndian(ifo.AsSpan(ptt + 8), 12);
        BinaryPrimitives.WriteUInt16BigEndian(ifo.AsSpan(ptt + 12), 1);
        BinaryPrimitives.WriteUInt16BigEndian(ifo.AsSpan(ptt + 14), 1);
        var pgci = 2 * sector;
        BinaryPrimitives.WriteUInt16BigEndian(ifo.AsSpan(pgci), 1);
        ifo[pgci + 8] = 0x81;
        BinaryPrimitives.WriteUInt32BigEndian(ifo.AsSpan(pgci + 12), 16);
        var pgc = pgci + 16;
        ifo[pgc + 2] = 1;
        ifo[pgc + 3] = 1;
        ifo[pgc + 6] = (byte)(((seconds / 10) << 4) | (seconds % 10));
        ifo[pgc + 7] = 0x40;
        BinaryPrimitives.WriteUInt16BigEndian(ifo.AsSpan(pgc + 0xE8), 0xEC);
        BinaryPrimitives.WriteUInt16BigEndian(ifo.AsSpan(pgc + 0xEA), 0xEC + 24);
        BinaryPrimitives.WriteUInt32BigEndian(ifo.AsSpan(pgc + 0xEC + 8), 0);
        BinaryPrimitives.WriteUInt32BigEndian(ifo.AsSpan(pgc + 0xEC + 16), (uint)lastSector);
        BinaryPrimitives.WriteUInt32BigEndian(ifo.AsSpan(pgc + 0xEC + 20), (uint)lastSector);
        return ifo;
    }
}
