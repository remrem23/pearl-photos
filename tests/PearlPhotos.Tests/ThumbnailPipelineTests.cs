using System.Collections.Concurrent;
using ImageMagick;
using PearlPhotos.Core;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>Regression tests for the thumbnail service (tests 11-24 of the thumbnail checklist).</summary>
[Trait("Category", "Slow")]
public sealed class ThumbnailPipelineTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task Jpeg_thumbnail_becomes_ready_in_the_versioned_cache()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => WriteImage(Path.Combine(root, "photo.jpg"), 1600, 1200, MagickFormat.Jpeg));
        await using var service = await StartAsync(fixture.Paths);

        var update = await service.RequestAsync(await fixture.AssetIdAsync("photo.jpg"), ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(Wait);

        Assert.Equal(ThumbnailStatus.Completed, update.Status);
        Assert.Contains($"{Path.DirectorySeparatorChar}v{ThumbnailRenderer.CacheVersion}{Path.DirectorySeparatorChar}small{Path.DirectorySeparatorChar}", update.AbsolutePath);
        Assert.StartsWith(Path.GetFullPath(Path.Combine(fixture.Paths.Root, "Cache", "Thumbnails")), update.AbsolutePath);
        var (width, height) = ReadSize(update.AbsolutePath!);
        Assert.Equal(ThumbnailDimensions.SmallMaxDimension, width);
        Assert.Equal(192, height);
        var state = await new ThumbnailStateStore(fixture.Paths).GetAsync(update.AssetId, ThumbnailVariant.Small);
        Assert.Equal(ThumbnailStatus.Completed, state!.Status);
        Assert.Equal(ThumbnailRenderer.CacheVersion, state.CacheVersion);
        Assert.NotNull(state.Fingerprint);
    }

    [Fact]
    public async Task Png_with_transparency_becomes_ready()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            using var image = new MagickImage(MagickColors.Transparent, 600, 400);
            new ImageMagick.Drawing.Drawables().FillColor(MagickColors.OrangeRed).Circle(300, 200, 300, 50).Draw(image);
            image.Write(Path.Combine(root, "logo.png"), MagickFormat.Png);
        });
        await using var service = await StartAsync(fixture.Paths);

        var update = await service.RequestAsync(await fixture.AssetIdAsync("logo.png"), ThumbnailVariant.Medium, ThumbnailPriority.Visible).WaitAsync(Wait);

        Assert.Equal(ThumbnailStatus.Completed, update.Status);
        using var thumbnail = new MagickImage(update.AbsolutePath!);
        Assert.Equal(MagickFormat.Jpeg, thumbnail.Format);
        Assert.Equal((600u, 400u), (thumbnail.Width, thumbnail.Height));
        // Transparent areas are flattened onto white, not black.
        var corner = thumbnail.GetPixels().GetPixel(2, 2).ToColor()!;
        Assert.True(corner.R > 240 && corner.G > 240 && corner.B > 240, $"corner was {corner}");
    }

    [Fact]
    public async Task Exif_orientation_is_applied_to_the_thumbnail()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            using var image = new MagickImage(MagickColors.SteelBlue, 800, 400);
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Orientation, (ushort)6); // stored landscape, displayed rotated 90° clockwise
            image.SetProfile(exif);
            image.Orientation = OrientationType.RightTop;
            image.Write(Path.Combine(root, "rotated.jpg"), MagickFormat.Jpeg);
        });
        await using var service = await StartAsync(fixture.Paths);

        var update = await service.RequestAsync(await fixture.AssetIdAsync("rotated.jpg"), ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(Wait);

        Assert.Equal(ThumbnailStatus.Completed, update.Status);
        var (width, height) = ReadSize(update.AbsolutePath!);
        Assert.Equal((128, 256), (width, height));
        using var thumbnail = new MagickImage(update.AbsolutePath!);
        Assert.Null(thumbnail.GetExifProfile());
    }

    [Fact]
    public async Task Corrupt_image_fails_once_with_a_short_category_and_no_stack_trace()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => File.WriteAllText(Path.Combine(root, "broken.jpg"), "this is not a jpeg"));
        await using var service = await StartAsync(fixture.Paths);
        var assetId = await fixture.AssetIdAsync("broken.jpg");

        var update = await service.RequestAsync(assetId, ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(Wait);
        var again = await service.RequestAsync(assetId, ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(Wait);

        Assert.Equal(ThumbnailStatus.Failed, update.Status);
        Assert.Equal(ThumbnailErrorCategories.DecodeFailed, update.ErrorCategory);
        Assert.Equal(ThumbnailStatus.Failed, again.Status);
        var state = await new ThumbnailStateStore(fixture.Paths).GetAsync(assetId, ThumbnailVariant.Small);
        Assert.Equal(ThumbnailStatus.Failed, state!.Status);
        Assert.Equal(1, state.Attempts);
        Assert.Equal(ThumbnailErrorCategories.DecodeFailed, state.ErrorCategory);
        Assert.DoesNotContain(" at ", ThumbnailErrorCategories.Describe(state.ErrorCategory));
    }

    [Fact]
    public async Task Unsupported_format_ends_in_unsupported_instead_of_generating_forever()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            // A legacy catalog row for a format the renderer has no decoder for.
            var relative = "Originals/Unknown/model.xyz";
            var original = Path.Combine(paths.Root, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(original)!);
            await File.WriteAllTextAsync(original, "binary");
            var asset = new Asset(AssetId.New().Value, MediaType.Unknown, relative, "model.xyz", "model.xyz", ".xyz", 6, DateTimeOffset.UtcNow);
            await new AssetRepository(paths).AddAsync(asset);
            await new ThumbnailRepository(paths).UpsertPendingAsync(asset.Id);
            await using var service = await StartAsync(paths);

            var update = await service.RequestAsync(asset.Id, ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(Wait);

            Assert.Equal(ThumbnailStatus.Unsupported, update.Status);
            Assert.Equal(ThumbnailErrorCategories.UnsupportedFormat, update.ErrorCategory);
            Assert.Equal(ThumbnailStatus.Unsupported, (await new ThumbnailStateStore(paths).GetAsync(asset.Id, ThumbnailVariant.Small))!.Status);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Duplicate_requests_share_one_job()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => WriteImage(Path.Combine(root, "dup.jpg"), 2000, 1500, MagickFormat.Jpeg));
        var assetId = await fixture.AssetIdAsync("dup.jpg");
        await using var service = new ThumbnailService(fixture.Paths, options: new ThumbnailServiceOptions { EnableBacklog = false, WorkerCount = 2 });

        // Queue before the workers start so every request lands while the job is still pending.
        var requests = Enumerable.Range(0, 25)
            .Select(index => service.RequestAsync(assetId, ThumbnailVariant.Small, (ThumbnailPriority)(index % 4)))
            .ToList();
        await service.StartAsync();
        var updates = await Task.WhenAll(requests).WaitAsync(Wait);

        Assert.All(requests, request => Assert.Same(requests[0], request));
        Assert.All(updates, update => Assert.Equal(ThumbnailStatus.Completed, update.Status));
        Assert.Equal(1, service.GetStats().Generated);
        Assert.Equal(1, (await new ThumbnailStateStore(fixture.Paths).GetAsync(assetId, ThumbnailVariant.Small))!.Attempts);
    }

    [Fact]
    public async Task Thumbnail_cache_survives_a_restart()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => WriteImage(Path.Combine(root, "keep.jpg"), 1200, 900, MagickFormat.Jpeg));
        var assetId = await fixture.AssetIdAsync("keep.jpg");
        string cached;
        await using (var first = await StartAsync(fixture.Paths))
        {
            cached = (await first.RequestAsync(assetId, ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(Wait)).AbsolutePath!;
        }

        var writtenAt = File.GetLastWriteTimeUtc(cached);
        await using var second = await StartAsync(fixture.Paths);
        var update = await second.RequestAsync(assetId, ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(Wait);

        Assert.Equal(ThumbnailStatus.Completed, update.Status);
        Assert.Equal(cached, update.AbsolutePath);
        Assert.Equal(0, second.GetStats().Generated);
        Assert.Equal(1, second.GetStats().CacheHits);
        Assert.Equal(writtenAt, File.GetLastWriteTimeUtc(cached));
    }

    [Fact]
    public async Task Modified_original_invalidates_only_its_own_cache_entry()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            WriteImage(Path.Combine(root, "edit.jpg"), 1200, 900, MagickFormat.Jpeg);
            WriteImage(Path.Combine(root, "other.jpg"), 1200, 900, MagickFormat.Jpeg);
        });
        var edited = await fixture.AssetIdAsync("edit.jpg");
        var other = await fixture.AssetIdAsync("other.jpg");
        string before;
        string otherPath;
        await using (var service = await StartAsync(fixture.Paths))
        {
            before = (await service.RequestAsync(edited, ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(Wait)).AbsolutePath!;
            otherPath = (await service.RequestAsync(other, ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(Wait)).AbsolutePath!;
        }

        var editPath = Path.Combine(fixture.SourceRoot, "edit.jpg");
        WriteImage(editPath, 900, 1200, MagickFormat.Jpeg);
        File.SetLastWriteTimeUtc(editPath, DateTime.UtcNow.AddMinutes(5));
        var reconcile = await fixture.ReconcileAsync();
        Assert.Equal(1, reconcile.Changed);

        await using var restarted = await StartAsync(fixture.Paths);
        var after = await restarted.RequestAsync(edited, ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(Wait);
        var otherAfter = await restarted.RequestAsync(other, ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(Wait);

        Assert.Equal(ThumbnailStatus.Completed, after.Status);
        Assert.NotEqual(before, after.AbsolutePath);
        Assert.Equal((192, 256), ReadSize(after.AbsolutePath!));
        Assert.False(File.Exists(before));
        Assert.Equal(otherPath, otherAfter.AbsolutePath);
        Assert.Equal(1, restarted.GetStats().Generated);

        // Even without a reconciliation pass the fingerprint check catches a changed file.
        WriteImage(editPath, 1200, 1200, MagickFormat.Jpeg);
        File.SetLastWriteTimeUtc(editPath, DateTime.UtcNow.AddMinutes(10));
        var unnoticed = await restarted.RequestAsync(edited, ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(Wait);
        Assert.Equal((256, 256), ReadSize(unnoticed.AbsolutePath!));
    }

    [Fact]
    public async Task Video_thumbnail_uses_a_decoded_frame_with_rotation_and_duration()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => File.WriteAllBytes(Path.Combine(root, "clip.mp4"), [0, 0, 0, 24]));
        var assetId = await fixture.AssetIdAsync("clip.mp4");
        var frames = new FakeVideoFrameSource(_ => new VideoFrameResult(SolidFrame(320, 180, 200, 60, 40, rotation: 90), null, 2400));
        await using var service = await StartAsync(fixture.Paths, new ThumbnailRenderer(frames));

        var update = await service.RequestAsync(assetId, ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(Wait);

        Assert.Equal(ThumbnailStatus.Completed, update.Status);
        Assert.Equal((144, 256), ReadSize(update.AbsolutePath!));
        var asset = await new AssetRepository(fixture.Paths).GetByIdAsync(assetId);
        Assert.Equal(2400, asset!.DurationMs);
        Assert.Equal(1, frames.Calls);
    }

    [Fact]
    public async Task Real_video_files_get_a_non_black_frame_when_the_platform_decoder_is_present()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            File.Copy(VideoFixture("black-start-h264.mp4"), Path.Combine(root, "black-start.mp4"));
            File.Copy(VideoFixture("rotated-h264.mov"), Path.Combine(root, "rotated.mov"));
        });
        var renderer = new ThumbnailRenderer();
        await using var service = await StartAsync(fixture.Paths, renderer);

        var blackStart = await service.RequestAsync(await fixture.AssetIdAsync("black-start.mp4"), ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(Wait);
        var rotated = await service.RequestAsync(await fixture.AssetIdAsync("rotated.mov"), ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(Wait);

        if (!renderer.CanRenderVideo)
        {
            // No Media Foundation on this machine (for example Linux or Windows Server without the feature).
            Assert.Equal(ThumbnailStatus.Unsupported, blackStart.Status);
            Assert.Equal(ThumbnailErrorCategories.DecoderUnavailable, blackStart.ErrorCategory);
            Assert.Equal(ThumbnailStatus.Unsupported, rotated.Status);
            return;
        }

        Assert.Equal(ThumbnailStatus.Completed, blackStart.Status);
        Assert.Equal((256, 192), ReadSize(blackStart.AbsolutePath!));
        Assert.True(AverageLuma(blackStart.AbsolutePath!) > 40, "the thumbnail must skip the black intro");
        var asset = await new AssetRepository(fixture.Paths).GetByIdAsync(blackStart.AssetId);
        Assert.InRange(asset!.DurationMs ?? 0, 2000, 2800);

        Assert.Equal(ThumbnailStatus.Completed, rotated.Status);
        var (width, height) = ReadSize(rotated.AbsolutePath!);
        Assert.True(height > width, $"rotated video thumbnail should be portrait, was {width}x{height}");
    }

    [Fact]
    public async Task Unsupported_video_codec_ends_gracefully()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            File.Copy(VideoFixture("prores-unsupported.mov"), Path.Combine(root, "prores.mov"));
            File.WriteAllText(Path.Combine(root, "garbage.mp4"), "not a video at all");
        });
        await using var service = await StartAsync(fixture.Paths);

        foreach (var name in new[] { "prores.mov", "garbage.mp4" })
        {
            var update = await service.RequestAsync(await fixture.AssetIdAsync(name), ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(Wait);
            Assert.True(
                update.Status is ThumbnailStatus.Unsupported or ThumbnailStatus.Failed or ThumbnailStatus.Completed,
                $"{name} ended in {update.Status}");
            var state = await new ThumbnailStateStore(fixture.Paths).GetAsync(update.AssetId, ThumbnailVariant.Small);
            Assert.NotEqual(ThumbnailStatus.Running, state!.Status);
            Assert.NotEqual(ThumbnailStatus.Pending, state.Status);
        }

        // Codec missing on this PC: the placeholder says unsupported instead of "generating".
        var missingCodec = new FakeVideoFrameSource(_ => new VideoFrameResult(null, ThumbnailErrorCategories.DecoderUnavailable, 5000));
        await using var withoutCodec = await StartAsync(fixture.Paths, new ThumbnailRenderer(missingCodec));
        var prores = await fixture.AssetIdAsync("prores.mov");
        await new ThumbnailStateStore(fixture.Paths).ResetAsync(prores);
        var result = await withoutCodec.RequestAsync(prores, ThumbnailVariant.Medium, ThumbnailPriority.Visible).WaitAsync(Wait);
        Assert.Equal(ThumbnailStatus.Unsupported, result.Status);
        Assert.Equal(ThumbnailErrorCategories.DecoderUnavailable, result.ErrorCategory);
    }

    [Fact]
    public async Task Transient_failures_are_retried_a_bounded_number_of_times()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => File.WriteAllBytes(Path.Combine(root, "slow.mp4"), [1, 2, 3]));
        var assetId = await fixture.AssetIdAsync("slow.mp4");
        using var release = new ManualResetEventSlim(false);
        var hanging = new FakeVideoFrameSource(_ =>
        {
            release.Wait(TimeSpan.FromSeconds(20));
            return new VideoFrameResult(null, ThumbnailErrorCategories.DecodeFailed);
        });
        var options = new ThumbnailServiceOptions { EnableBacklog = false, VideoTimeout = TimeSpan.FromMilliseconds(200), MaxAttempts = 3, MaxVideoWorkers = 4 };
        await using var service = new ThumbnailService(fixture.Paths, new ThumbnailRenderer(hanging), options);
        await service.StartAsync();
        var store = new ThumbnailStateStore(fixture.Paths);

        var statuses = new List<ThumbnailStatus>();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            statuses.Add((await service.RequestAsync(assetId, ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(Wait)).Status);
        }

        release.Set();
        Assert.Equal([ThumbnailStatus.Pending, ThumbnailStatus.Pending, ThumbnailStatus.Failed, ThumbnailStatus.Failed, ThumbnailStatus.Failed], statuses);
        var state = await store.GetAsync(assetId, ThumbnailVariant.Small);
        Assert.Equal(ThumbnailStatus.Failed, state!.Status);
        Assert.Equal(3, state.Attempts);
        Assert.Equal(ThumbnailErrorCategories.Timeout, state.ErrorCategory);
        // T88: a decoder call that ran out of time cannot be stopped; while it is still busy with the file, the next
        // attempts time out without starting another copy (before, three copies of the hung decode ran at once).
        Assert.Equal(1, hanging.Calls);

        // Manual retry starts a fresh, again bounded, round.
        await store.ResetAsync(assetId);
        Assert.Equal(0, (await store.GetAsync(assetId, ThumbnailVariant.Small))!.Attempts);
    }

    [Fact]
    public async Task Interrupted_work_is_recovered_and_nothing_stays_processing()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            WriteImage(Path.Combine(root, "a.jpg"), 640, 480, MagickFormat.Jpeg);
            WriteImage(Path.Combine(root, "b.jpg"), 640, 480, MagickFormat.Jpeg);
        });
        var store = new ThumbnailStateStore(fixture.Paths);
        var ids = (await fixture.ListCatalogAsync()).Select(asset => asset.AssetId).ToList();
        foreach (var id in ids)
        {
            // Simulates a crash in the middle of an attempt.
            await store.MarkProcessingAsync(id, ThumbnailVariant.Small, DateTimeOffset.UtcNow.AddMinutes(-30));
        }

        var jobs = new JobRepository(fixture.Paths);
        var stuck = new Job("stuck-job", CancellingHandler.TestJobType, JobStatus.Running, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(-1), ids[0]);
        await jobs.AddAsync(stuck);
        Assert.Equal(ids.Count, (await store.CountSmallAsync()).Processing);

        Assert.Equal(1, await jobs.RecoverInterruptedAsync(TimeSpan.FromMinutes(10)));
        await using var service = new ThumbnailService(fixture.Paths, options: new ThumbnailServiceOptions { EnableBacklog = true });
        await service.StartAsync();

        await WaitUntilAsync(async () => (await store.CountSmallAsync()).Ready == ids.Count);
        var counts = await store.CountSmallAsync();
        Assert.Equal(0, counts.Processing);
        Assert.Equal(0, counts.Pending);
        Assert.Equal(JobStatus.Pending, (await jobs.GetByIdAsync("stuck-job"))!.Status);

        // A job cancelled mid-run is handed back instead of staying Running.
        using var cancellation = new CancellationTokenSource();
        var runner = new JobRunner(fixture.Paths, [new CancellingHandler(cancellation)], skipUnhandledJobs: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunPendingAsync(10, cancellation.Token));
        Assert.Equal(0, await jobs.CountByStatusAsync(JobStatus.Running));
        Assert.Equal(JobStatus.Pending, (await jobs.GetByIdAsync("stuck-job"))!.Status);
    }

    [Fact]
    public async Task Visible_requests_jump_ahead_of_the_backlog()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            for (var index = 0; index < 30; index++)
            {
                File.WriteAllBytes(Path.Combine(root, $"clip{index:D2}.mp4"), [(byte)index]);
            }
        });
        var ids = (await fixture.ListCatalogAsync()).Select(asset => asset.AssetId).ToList();
        using var gate = new ManualResetEventSlim(false);
        var frames = new FakeVideoFrameSource(_ =>
        {
            gate.Wait(TimeSpan.FromSeconds(30));
            return new VideoFrameResult(SolidFrame(64, 48, 90, 120, 200), null, 1000);
        });
        var order = new ConcurrentQueue<string>();
        await using var service = new ThumbnailService(
            fixture.Paths,
            new ThumbnailRenderer(frames),
            new ThumbnailServiceOptions { EnableBacklog = false, WorkerCount = 1 });
        service.ThumbnailUpdated += (_, update) => order.Enqueue(update.AssetId);

        var backlog = ids.Take(25).Select(id => service.RequestAsync(id, ThumbnailVariant.Small, ThumbnailPriority.Backlog)).ToList();
        await service.StartAsync();
        await WaitUntilAsync(() => Task.FromResult(frames.Calls == 1));

        // The user scrolls to five other tiles while the backlog is busy.
        var visible = ids.Skip(25).ToList();
        service.Prioritize(visible, []);
        gate.Set();
        await Task.WhenAll(backlog.Concat(visible.Select(id => service.RequestAsync(id, ThumbnailVariant.Small, ThumbnailPriority.Visible)))).WaitAsync(Wait);

        var completed = order.ToList();
        Assert.Equal(30, completed.Count);
        // Only the job already running when the user scrolled may finish before the visible tiles.
        Assert.Equal(visible.OrderBy(id => id), completed.Skip(1).Take(5).OrderBy(id => id));
    }

    [Fact]
    public async Task Large_backlog_stays_bounded_in_memory_and_still_completes()
    {
        const int fileCount = 1200;
        var template = CreateImageBytes(48, 32);
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            for (var index = 0; index < fileCount; index++)
            {
                var directory = Path.Combine(root, $"dir{index / 100:D2}");
                Directory.CreateDirectory(directory);
                File.WriteAllBytes(Path.Combine(directory, $"IMG_{index:D5}.jpg"), template);
            }
        });
        // Freshly written files can be briefly locked on Windows (antivirus scan); retry those quickly here.
        var options = new ThumbnailServiceOptions { BacklogWindow = 40, MaxQueued = 120, WorkerCount = 2, RetryDelay = TimeSpan.FromSeconds(2) };
        await using var service = new ThumbnailService(fixture.Paths, options: options);
        var store = new ThumbnailStateStore(fixture.Paths);
        var peakQueued = 0;

        await service.StartAsync();
        var overflow = Enumerable.Range(0, 500)
            .Select(_ => service.RequestAsync(AssetId.New().Value, ThumbnailVariant.Small, ThumbnailPriority.Backlog))
            .ToList();
        var deadline = DateTime.UtcNow.AddMinutes(3);
        while (DateTime.UtcNow < deadline)
        {
            peakQueued = Math.Max(peakQueued, service.GetStats().Queued);
            if ((await store.CountSmallAsync()).Ready == fileCount)
            {
                break;
            }

            await Task.Delay(20);
        }

        var final = await store.CountSmallAsync();
        Assert.True(final.Ready == fileCount, $"ready {final.Ready}, pending {final.Pending}, processing {final.Processing}, failed {final.Failed}, unsupported {final.Unsupported}");
        Assert.InRange(peakQueued, 1, options.MaxQueued);
        Assert.Contains(overflow, request => request.IsCanceled);
    }

    private static async Task<ThumbnailService> StartAsync(LibraryPaths paths, ThumbnailRenderer? renderer = null)
    {
        var service = new ThumbnailService(paths, renderer, new ThumbnailServiceOptions { EnableBacklog = false });
        await service.StartAsync();
        return service;
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "condition was not met in time");
            await Task.Delay(20);
        }
    }

    private static void WriteImage(string path, int width, int height, MagickFormat format)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var image = new MagickImage($"gradient:#3a6ea5-#f2c14e", (uint)width, (uint)height);
        image.Write(path, format);
    }

    private static byte[] CreateImageBytes(int width, int height)
    {
        using var image = new MagickImage(MagickColors.SeaGreen, (uint)width, (uint)height);
        image.Format = MagickFormat.Jpeg;
        return image.ToByteArray();
    }

    private static (int Width, int Height) ReadSize(string path)
    {
        var info = new MagickImageInfo(path);
        return ((int)info.Width, (int)info.Height);
    }

    private static double AverageLuma(string path)
    {
        using var image = new MagickImage(path);
        image.Grayscale();
        return image.Statistics().GetChannel(PixelChannel.Red)!.Mean / Quantum.Max * 255;
    }

    private static DecodedFrame SolidFrame(int width, int height, byte red, byte green, byte blue, int rotation = 0)
    {
        var pixels = new byte[width * height * 4];
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            pixels[offset] = blue;
            pixels[offset + 1] = green;
            pixels[offset + 2] = red;
            pixels[offset + 3] = 255;
        }

        return new DecodedFrame(pixels, width, height, RotationDegrees: rotation);
    }

    private static string VideoFixture(string name)
        => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Video", name);

    private sealed class FakeVideoFrameSource : IVideoFrameSource
    {
        private readonly Func<string, VideoFrameResult> grab;
        private int calls;

        public FakeVideoFrameSource(Func<string, VideoFrameResult> grab)
        {
            this.grab = grab;
        }

        public int Calls => Volatile.Read(ref calls);

        public bool IsAvailable => true;

        public VideoFrameResult GrabFrame(string sourcePath, int maxDimension, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            return grab(sourcePath);
        }
    }

    private sealed class CancellingHandler : IJobHandler
    {
        private readonly CancellationTokenSource cancellation;

        public CancellingHandler(CancellationTokenSource cancellation)
        {
            this.cancellation = cancellation;
        }

        public const string TestJobType = "TestInterruptedJob";

        public string JobType => TestJobType;

        public Task HandleAsync(Job job, CancellationToken cancellationToken = default)
        {
            cancellation.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }
}
