using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

public sealed class LivePhotoPairingTests
{
    [Fact]
    public async Task LivePhotoRepository_upserts_lists_counts_and_blocks_complete_conflicts()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await AddAssetAsync(paths, "still-1", "IMG_0001.JPG", MediaType.Photo, "2026-05-20T12:00:00Z");
            await AddAssetAsync(paths, "motion-1", "IMG_0001.MOV", MediaType.Video, "2026-05-20T12:00:01Z");
            await AddAssetAsync(paths, "motion-2", "IMG_0002.MOV", MediaType.Video, "2026-05-20T12:00:02Z");

            var repository = new LivePhotoRepository(paths);
            var pair = new LivePhoto(
                Id: "pair-1",
                StillAssetId: "still-1",
                MotionAssetId: "motion-1",
                ContentIdentifier: "content-1",
                PairingMethod: LivePhotoPairingMethod.ContentIdentifier,
                PairingConfidenceScore: 98,
                Status: LivePhotoPairingStatus.Complete,
                CreatedAtUtc: DateTimeOffset.UtcNow,
                UpdatedAtUtc: DateTimeOffset.UtcNow);

            await repository.UpsertAsync(pair);
            await repository.UpsertAsync(pair with { PairingConfidenceScore = 99, UpdatedAtUtc = DateTimeOffset.UtcNow });

            Assert.Equal(1, await repository.CountByStatusAsync(LivePhotoPairingStatus.Complete));
            Assert.Equal(99, (await repository.GetByStillAssetIdAsync("still-1"))?.PairingConfidenceScore);
            Assert.Single(await repository.ListAsync());

            await Assert.ThrowsAsync<InvalidOperationException>(() => repository.UpsertAsync(pair with
            {
                Id = "pair-conflict",
                MotionAssetId = "motion-2"
            }));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Background_pairing_job_uses_the_canonical_linker_only()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            // Different names on purpose: only the Apple content identifier (read from the files by the linker)
            // can pair these two.
            var id = LivePhotoFixtures.NewIdentifier();
            LivePhotoFixtures.CreateStill(Path.Combine(source, "IMG_6001.JPG"), id);
            LivePhotoFixtures.CreateMotion(Path.Combine(source, "IMG_6002.MOV"), id);
            Assert.Equal(0, await PearlPhotos.App.Program.Main(["--import-folder", root, source]));
            var paths = LibraryPaths.FromRoot(root);

            var queued = (await new JobRepository(paths).ListRecentAsync()).Where(job => job.JobType == JobTypes.PairLivePhoto).ToList();
            Assert.NotEmpty(queued);
            await new JobRunner(paths, [new PairLivePhotoJobHandler(paths)], skipUnhandledJobs: true).RunPendingAsync();

            var pair = Assert.Single(await new LivePhotoRepository(paths).ListAsync());
            Assert.Equal(LivePhotoPairingStatus.Complete, pair.Status);
            Assert.Equal(LivePhotoPairingMethod.ContentIdentifier, pair.PairingMethod);
            // Evidence rows are written only by LivePhotoLinker.
            Assert.Equal(2, await CountRowsAsync(paths, "live_photo_evidence"));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task Legacy_filename_and_timestamp_pairing_can_no_longer_run()
    {
        // The retired LivePhotoPairingService paired same-name files a few seconds apart. The canonical linker
        // never pairs on a name match alone, and no other pairing implementation exists to run in parallel.
        Assert.Null(typeof(LivePhotoLinker).Assembly.GetType("PearlPhotos.Import.LivePhotoPairingService"));
        Assert.Null(typeof(LivePhotoLinker).Assembly.GetType("PearlPhotos.Import.ILivePhotoPairingService"));
        Assert.All(
            typeof(PairLivePhotoJobHandler).GetConstructors().SelectMany(constructor => constructor.GetParameters()),
            parameter => Assert.Contains(parameter.ParameterType, new[] { typeof(LibraryPaths), typeof(LivePhotoLinker) }));

        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await AddAssetAsync(paths, "still-1", "IMG_2001.JPG", MediaType.Photo, "2026-05-20T12:00:00Z");
            await AddAssetAsync(paths, "motion-1", "IMG_2001.MOV", MediaType.Video, "2026-05-20T12:00:02Z");
            await new JobRepository(paths).AddAsync(new Job(
                Id: "pair-job",
                JobType: JobTypes.PairLivePhoto,
                Status: JobStatus.Pending,
                CreatedAtUtc: DateTimeOffset.UtcNow,
                UpdatedAtUtc: DateTimeOffset.UtcNow));

            await new JobRunner(paths, [new PairLivePhotoJobHandler(paths)]).RunPendingAsync();

            Assert.Equal(JobStatus.Completed, (await new JobRepository(paths).GetByIdAsync("pair-job"))?.Status);
            Assert.Empty(await new LivePhotoRepository(paths).ListAsync());
            Assert.Equal(2, (await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery())).Count);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    private static async Task<long> CountRowsAsync(LibraryPaths paths, string table)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table};";
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task PairLivePhoto_job_and_cli_commands_pair_and_list_without_deleting_assets()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            // Real Apple Live Photo metadata: a name match alone no longer pairs files.
            var id = LivePhotoFixtures.NewIdentifier();
            LivePhotoFixtures.CreateStill(Path.Combine(source, "IMG_5001.JPG"), id);
            LivePhotoFixtures.CreateMotion(Path.Combine(source, "IMG_5001.MOV"), id);

            var import = await PearlPhotos.App.Program.Main(["--import-folder", root, source]);
            var pair = await PearlPhotos.App.Program.Main(["--pair-live-photos", root]);
            var list = await PearlPhotos.App.Program.Main(["--list-live-photos", root, "10"]);
            var paths = LibraryPaths.FromRoot(root);

            Assert.Equal(0, import);
            Assert.Equal(0, pair);
            Assert.Equal(0, list);
            Assert.Equal(2, await new AssetRepository(paths).CountAsync());
            Assert.Equal(2, Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories).Count());
            Assert.Single(await new LivePhotoRepository(paths).ListAsync());
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    private static async Task AddAssetAsync(
        LibraryPaths paths,
        string assetId,
        string filename,
        MediaType mediaType,
        string importedAtUtc)
    {
        var relativePath = $"Originals/Unknown/{filename}";
        var absolutePath = Path.Combine(paths.Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(absolutePath)!);
        await File.WriteAllBytesAsync(absolutePath, [1, 2, 3, 4]);
        await new AssetRepository(paths).AddAsync(new Asset(
            Id: assetId,
            MediaType: mediaType,
            LibraryPath: relativePath,
            OriginalFilename: filename,
            LibraryFilename: filename,
            Extension: Path.GetExtension(filename),
            FileSize: new FileInfo(absolutePath).Length,
            ImportedAtUtc: DateTimeOffset.Parse(importedAtUtc)));
    }
}
