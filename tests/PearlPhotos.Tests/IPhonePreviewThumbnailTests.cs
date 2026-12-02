using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// iPhone Import's thumbnails (T34): only tiles on screen ask for one, newest first; a batch whose tiles scrolled away
/// stops; nothing is asked while an import copies (and the import waits for a running batch); a timeout or an error
/// keeps the placeholder; the temporary cache keeps to its size and goes with a new scan and when Pearl closes; a
/// thumbnail stored on its side is shown upright, once. The helper's reader only reads the session's items into Pearl's
/// temporary folder. A Live Photo is one tile and one item in every count.
/// </summary>
[Trait("Category", "Slow")]
public sealed class IPhonePreviewThumbnailTests
{
    [Fact]
    public async Task Only_tiles_on_screen_ask_for_a_thumbnail_newest_first()
    {
        using var cache = new CacheRoot();
        var fetch = new FakeFetch();
        using var loader = cache.Loader(fetch);
        var rows = Rows(100);
        loader.Begin("session-a");

        // Five tiles come on screen; the other 95 never do.
        foreach (var row in rows.Take(5))
        {
            loader.Want(row);
        }

        loader.IsPaused = false;
        await WaitUntilAsync(() => rows.Take(5).All(row => row.HasThumbnail));

        Assert.Equal(rows.Take(5).Select(row => row.CandidateId).Reverse(), loader.RequestedIds);
        Assert.All(rows.Skip(5), row => Assert.False(row.HasThumbnail));
        Assert.DoesNotContain(fetch.Asked, id => rows.Skip(5).Any(row => row.CandidateId == id));

        // Scrolled back to a tile already read: shown at once, not asked again.
        loader.Unwant(rows[0]);
        rows[0].Thumbnail = null;
        loader.Want(rows[0]);
        Assert.True(rows[0].HasThumbnail);
        Assert.Equal(5, loader.RequestedIds.Count);
    }

    [Fact]
    public async Task A_batch_whose_tiles_scrolled_away_stops()
    {
        using var cache = new CacheRoot();
        var fetch = new FakeFetch { Hold = new TaskCompletionSource() };
        using var loader = cache.Loader(fetch, batchSize: 4);
        var rows = Rows(8);
        loader.Begin("session-a");
        // T40: the four tiles are on screen before the loader may ask, so they are one batch however slow the machine.
        foreach (var row in rows.Take(4))
        {
            loader.Want(row);
        }

        loader.IsPaused = false;
        await WaitUntilAsync(() => fetch.Started == 1);

        // The four tiles scroll away while their batch waits on the iPhone: the batch is stopped.
        foreach (var row in rows.Take(4))
        {
            loader.Unwant(row);
        }

        await WaitUntilAsync(() => fetch.Stopped == 1);
        await loader.WhenIdleAsync();
        Assert.All(rows, row => Assert.False(row.HasThumbnail));

        // The tiles now on screen are asked next; the scrolled-away ones are not asked again. These four too are on
        // screen before the loader may ask: added one by one while it runs, a test thread that stalls past the 40 ms
        // gather (a loaded -Full run) would split them into two batches and change the order asked.
        fetch.Hold = null;
        loader.IsPaused = true;
        foreach (var row in rows.Skip(4))
        {
            loader.Want(row);
        }

        loader.IsPaused = false;
        await WaitUntilAsync(() => rows.Skip(4).All(row => row.HasThumbnail));
        Assert.All(rows.Take(4), row => Assert.False(row.HasThumbnail));
        Assert.Equal(rows.Take(4).Select(row => row.CandidateId).Reverse().Concat(rows.Skip(4).Select(row => row.CandidateId).Reverse()), loader.RequestedIds);
        Assert.Equal(2, fetch.Started);
    }

    [Fact]
    public async Task Tiles_that_come_on_screen_one_after_another_are_read_in_one_batch()
    {
        // T40: before, the first tile started a batch of its own and the others waited for the next helper run.
        using var cache = new CacheRoot();
        var fetch = new FakeFetch();
        using var loader = cache.Loader(fetch, batchSize: 12, gatherDelay: TimeSpan.FromMilliseconds(400));
        var rows = Rows(6);
        loader.Begin("session-a");
        loader.IsPaused = false;
        foreach (var row in rows)
        {
            loader.Want(row);
            await Task.Delay(5);
        }

        await WaitUntilAsync(() => rows.All(row => row.HasThumbnail));

        Assert.Equal(1, fetch.Started);
    }

    [Fact]
    public async Task A_tile_scrolled_away_while_its_batch_ends_never_throws()
    {
        // T40: Unwant took the batch's stop under the lock and cancelled it after the batch had ended and disposed it.
        using var cache = new CacheRoot();
        var fetch = new FakeFetch();
        using var loader = cache.Loader(fetch, batchSize: 1, gatherDelay: TimeSpan.Zero);
        var rows = Rows(200);
        loader.Begin("session-a");
        loader.IsPaused = false;
        foreach (var row in rows)
        {
            loader.Want(row);
            loader.Unwant(row);
            loader.Want(row);
            loader.Unwant(row);
        }

        await loader.WhenIdleAsync();
    }

    [Fact]
    public async Task The_turn_between_two_reading_steps_lasts_until_the_tiles_on_screen_have_their_pictures()
    {
        using var cache = new CacheRoot();
        var fetch = new FakeFetch { Bytes = _ => SmallJpeg };
        using var loader = cache.Loader(fetch, batchSize: 2);
        var rows = Rows(6);
        loader.Begin("session-a");
        foreach (var row in rows)
        {
            loader.Want(row);
        }

        // Nothing has started yet, so the loader is idle; the turn must not end for that (T73b).
        Assert.True(loader.WhenIdleAsync().IsCompleted);
        loader.IsPaused = false;
        await loader.WhenWantedReadAsync(TimeSpan.FromSeconds(20));

        Assert.All(rows, row => Assert.True(row.HasThumbnail));
    }

    [Fact]
    public async Task Nothing_is_asked_while_paused_and_pausing_waits_for_the_running_batch()
    {
        using var cache = new CacheRoot();
        var fetch = new FakeFetch();
        using var loader = cache.Loader(fetch);
        var rows = Rows(6);
        loader.Begin("session-a");

        // Paused (an import copies, a scan looks, another page): tiles on screen ask nothing.
        foreach (var row in rows.Take(3))
        {
            loader.Want(row);
        }

        await Task.Delay(300);
        Assert.Empty(loader.RequestedIds);

        loader.IsPaused = false;
        await WaitUntilAsync(() => rows.Take(3).All(row => row.HasThumbnail));

        // A batch is running when an import starts: pausing stops it, and the import waits until it has ended.
        fetch.Hold = new TaskCompletionSource();
        foreach (var row in rows.Skip(3))
        {
            loader.Want(row);
        }

        await WaitUntilAsync(() => fetch.Started == 2);
        loader.IsPaused = true;
        await loader.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, fetch.Stopped);
        var asked = loader.RequestedIds.Count;
        fetch.Hold = null;
        loader.Want(rows[5]);
        await Task.Delay(300);
        Assert.Equal(asked, loader.RequestedIds.Count);
    }

    [Fact]
    public async Task A_timeout_or_an_error_keeps_the_placeholder_and_is_not_asked_again()
    {
        using var cache = new CacheRoot();
        var fetch = new FakeFetch
        {
            Result = new IPhoneThumbnailBatchResult(false, IPhoneThumbnailBatchStatuses.Failed, [], 0, "TimedOut", "The helper took too long.")
        };
        using var loader = cache.Loader(fetch);
        var rows = Rows(3);
        loader.Begin("session-a");
        loader.IsPaused = false;
        foreach (var row in rows)
        {
            loader.Want(row);
        }

        await WaitUntilAsync(() => fetch.Started == 1);
        await loader.WhenIdleAsync();
        await Task.Delay(200);
        Assert.All(rows, row => Assert.False(row.HasThumbnail));

        // No thumbnail on the iPhone, or one that isn't a picture: the placeholder too.
        fetch.Result = null;
        fetch.Bytes = id => id.EndsWith('4') ? null : "not a picture"u8.ToArray();
        var more = Rows(5).Skip(3).ToList();
        foreach (var row in more)
        {
            loader.Want(row);
        }

        await WaitUntilAsync(() => fetch.Started == 2);
        await loader.WhenIdleAsync();
        await Task.Delay(300);
        Assert.All(more, row => Assert.False(row.HasThumbnail));

        // Shown again later: none of them is asked again in this session.
        var asked = loader.RequestedIds.Count;
        foreach (var row in rows.Concat(more))
        {
            loader.Unwant(row);
            loader.Want(row);
        }

        await Task.Delay(300);
        Assert.Equal(asked, loader.RequestedIds.Count);
    }

    [Fact]
    public async Task The_cache_keeps_to_its_size_and_goes_with_a_new_scan_and_when_Pearl_closes()
    {
        using var cache = new CacheRoot();
        var fetch = new FakeFetch { Bytes = _ => SmallJpeg };
        var limit = SmallJpeg.Length * 3L + 10;
        var loader = cache.Loader(fetch, maxCacheBytes: limit);
        var rows = Rows(10);
        loader.Begin("session-a");
        var first = loader.CacheDirectory!;
        loader.IsPaused = false;

        // Ten tiles pass the screen one after another.
        foreach (var row in rows)
        {
            loader.Want(row);
            await WaitUntilAsync(() => row.HasThumbnail);
            loader.Unwant(row);
        }

        Assert.InRange(loader.CachedBytes, 1, limit);
        Assert.InRange(Directory.EnumerateFiles(first).Sum(file => new FileInfo(file).Length), 1, limit);
        Assert.StartsWith(Path.GetFullPath(IPhoneThumbnailCache.Root), Path.GetFullPath(first), StringComparison.OrdinalIgnoreCase);

        // A new scan: the previous scan's folder is gone.
        loader.Begin("session-b");
        Assert.False(Directory.Exists(first));
        loader.Want(rows[0]);
        await WaitUntilAsync(() => Directory.Exists(loader.CacheDirectory!) && Directory.EnumerateFiles(loader.CacheDirectory!).Any());
        var second = loader.CacheDirectory!;

        // Pearl closes: nothing of it is left.
        loader.Dispose();
        Assert.False(Directory.Exists(second));
        Assert.Empty(Directory.EnumerateDirectories(cache.Path, IPhoneThumbnailCache.SessionPrefix + "*"));
    }

    [Theory]
    [InlineData(3, 6)]
    [InlineData(1, 8)]
    [InlineData(2, 3)]
    [InlineData(0, 1)]
    public void A_heic_says_its_turn_at_its_start(int irot, int orientation)
    {
        var turn = IPhoneThumbnailOrientation.FromFileHead(Heic(irot, width: 4032, height: 3024));

        Assert.Equal(orientation, turn?.Orientation);
        Assert.Equal((4032, 3024), (turn?.StoredWidth, turn?.StoredHeight));
    }

    [Fact]
    public void A_file_that_says_nothing_or_is_cut_short_leaves_the_thumbnail_as_it_came()
    {
        Assert.Null(IPhoneThumbnailOrientation.FromFileHead([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14]));
        Assert.Null(IPhoneThumbnailOrientation.FromFileHead(Heic(3, 4032, 3024).AsSpan(0, 40)));
        Assert.Null(IPhoneThumbnailOrientation.FromFileHead([]));
        Assert.Same(SmallJpeg, IPhoneThumbnailOrientation.Apply(SmallJpeg, null));
        byte[] notJpeg = [1, 2, 3, 4, 5];
        Assert.Same(notJpeg, IPhoneThumbnailOrientation.Apply(notJpeg, new IPhoneFileOrientation(6)));
    }

    [Fact]
    public void A_thumbnail_on_its_side_gets_the_turn_of_its_file_and_one_already_upright_does_not()
    {
        using var cache = new CacheRoot();
        var sideways = Path.Combine(cache.Path, "thumbnail.jpg");
        LivePhotoFixtures.CreateStill(sideways, null);
        var thumbnail = File.ReadAllBytes(sideways);
        var size = IPhoneThumbnailOrientation.JpegSize(thumbnail)!.Value;

        // The same shape as the stored file: not turned yet, so it gets the turn, and the display turns it once.
        var turned = IPhoneThumbnailOrientation.Apply(thumbnail, new IPhoneFileOrientation(6, size.Width * 10, size.Height * 10));
        Assert.NotSame(thumbnail, turned);

        // A file that says 8: its thumbnail needs the same, or it comes out upside down.
        Assert.Equal(turned, IPhoneThumbnailOrientation.Apply(thumbnail, new IPhoneFileOrientation(8, size.Width * 10, size.Height * 10)));
        var written = Path.Combine(cache.Path, "turned.jpg");
        File.WriteAllBytes(written, turned);
        var image = OrientedImageLoader.LoadForDisplay(written, 2000).Image;
        Assert.Equal((size.Height, size.Width), ((int)image.PixelHeight == size.Width ? size.Height : -1, image.PixelHeight));

        // The other shape than the stored file: the iPhone has turned it already.
        Assert.Same(thumbnail, IPhoneThumbnailOrientation.Apply(thumbnail, new IPhoneFileOrientation(6, size.Height * 10, size.Width * 10)));
        // No turn to give.
        Assert.Same(thumbnail, IPhoneThumbnailOrientation.Apply(thumbnail, new IPhoneFileOrientation(1)));
    }

    /// <summary>The start of a HEIC: its meta box with the primary item, a size and a turn linked to it.</summary>
    private static byte[] Heic(int irot, int width, int height)
    {
        static byte[] Box(string type, params byte[][] parts)
        {
            var body = parts.SelectMany(part => part).ToArray();
            var size = System.Net.IPAddress.HostToNetworkOrder(body.Length + 8);
            return [.. BitConverter.GetBytes(size), .. System.Text.Encoding.ASCII.GetBytes(type), .. body];
        }

        static byte[] Int(int value) => BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder(value));

        var pitm = Box("pitm", [0, 0, 0, 0], [0, 7]);
        var ipco = Box("ipco", Box("ispe", [0, 0, 0, 0], Int(width), Int(height)), Box("irot", [(byte)irot]));
        var ipma = Box("ipma", [0, 0, 0, 0], Int(1), [0, 7, 2, 1, 2]);
        var meta = Box("meta", [0, 0, 0, 0], pitm, Box("iprp", ipco, ipma));
        return [.. Box("ftyp", System.Text.Encoding.ASCII.GetBytes("heic"), [0, 0, 0, 0]), .. meta, .. new byte[64]];
    }

    [Fact]
    public async Task A_thumbnail_stored_on_its_side_is_shown_upright_once()
    {
        using var cache = new CacheRoot();
        var source = Path.Combine(cache.Path, "sources");
        // Stored landscape with EXIF Orientation 6 (turn right), and stored upright without the tag.
        LivePhotoFixtures.CreateStill(Path.Combine(source, "sideways.jpg"), null, orientation: 6);
        LivePhotoFixtures.CreateStill(Path.Combine(source, "upright.jpg"), null);
        var fetch = new FakeFetch
        {
            Bytes = id => File.ReadAllBytes(Path.Combine(source, id.EndsWith('0') ? "sideways.jpg" : "upright.jpg"))
        };
        using var loader = cache.Loader(fetch);
        var rows = Rows(2);
        loader.Begin("session-a");
        loader.IsPaused = false;
        loader.Want(rows[0]);
        loader.Want(rows[1]);
        await WaitUntilAsync(() => rows.All(row => row.HasThumbnail));

        var sideways = (BitmapSource)rows[0].Thumbnail!;
        var upright = (BitmapSource)rows[1].Thumbnail!;
        Assert.True(sideways.PixelHeight > sideways.PixelWidth, $"{sideways.PixelWidth}x{sideways.PixelHeight}");
        Assert.True(upright.PixelWidth > upright.PixelHeight, $"{upright.PixelWidth}x{upright.PixelHeight}");
        Assert.True(Math.Max(sideways.PixelWidth, sideways.PixelHeight) <= 264);
    }

    [Fact]
    public async Task The_helper_reads_only_the_sessions_items_into_the_temporary_folder()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        using var cache = new CacheRoot();
        try
        {
            var sessionId = await CreateIPhoneSessionAsync(paths, ["IMG_0001.JPG", "IMG_0002.HEIC", "IMG_0003.MOV"]);
            var reader = new FakeReader { Missing = { "\\DCIM\\IMG_0003.MOV" } };
            var output = IPhoneThumbnailCache.SessionDirectory(sessionId, cache.Path);
            var fetcher = new IPhonePreviewThumbnailFetcher(reader);
            var ready = new List<string>();

            var result = await fetcher.FetchAsync(paths, Request(sessionId, ["item-1", "item-3", "not-in-session"], output), ready.Add);

            Assert.True(result.Ok);
            Assert.Equal(IPhoneThumbnailBatchStatuses.Completed, result.Status);
            Assert.Equal(["\\DCIM\\IMG_0001.JPG", "\\DCIM\\IMG_0003.MOV"], reader.Read);
            Assert.Equal(["item-1"], ready);
            Assert.Equal(
                [IPhoneThumbnailStatuses.Ready, IPhoneThumbnailStatuses.NoThumbnail, IPhoneThumbnailStatuses.Failed],
                result.Items.Select(item => item.Status));
            Assert.Equal([IPhoneThumbnailCache.FileFor(output, "item-1")], Directory.EnumerateFiles(output));
            Assert.Equal("session", reader.OpenedWith);

            // The stop file stops it before the next item.
            var stop = Path.Combine(cache.Path, "stop");
            File.WriteAllText(stop, "stop");
            var stopped = await fetcher.FetchAsync(paths, Request(sessionId, ["item-2"], output) with { StopFilePath = stop });
            Assert.Equal(IPhoneThumbnailBatchStatuses.Stopped, stopped.Status);
            Assert.Equal([IPhoneThumbnailStatuses.NotStarted], stopped.Items.Select(item => item.Status));

            // No iPhone: nothing is read.
            reader.Connected = false;
            var gone = await fetcher.FetchAsync(paths, Request(sessionId, ["item-2"], output));
            Assert.Equal(IPhoneThumbnailBatchStatuses.DeviceNotConnected, gone.Status);

            // Never outside Pearl's temporary thumbnail folder.
            await Assert.ThrowsAsync<InvalidDataException>(() => fetcher.FetchAsync(paths, Request(sessionId, ["item-1"], Path.Combine(paths.Root, "Originals"))));
            Assert.Equal(2, reader.Read.Count);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task The_helper_request_is_refused_outside_the_temporary_folder_or_with_a_stop_file_elsewhere()
    {
        using var cache = new CacheRoot();
        var requests = Path.Combine(cache.Path, "requests");
        var output = IPhoneThumbnailCache.SessionDirectory("s", cache.Path);

        var good = Path.Combine(requests, "good.json");
        await IPhoneHelperThumbnailRequestFile.WriteAsync(good, Request("s", ["a"], output) with { StopFilePath = Path.Combine(requests, "good.stop") });
        Assert.Equal("s", (await IPhoneHelperThumbnailRequestFile.ReadAsync(good)).SessionId);

        var outside = Path.Combine(requests, "outside.json");
        await IPhoneHelperThumbnailRequestFile.WriteAsync(outside, Request("s", ["a"], Path.Combine(Path.GetTempPath(), "elsewhere")));
        await Assert.ThrowsAsync<InvalidDataException>(() => IPhoneHelperThumbnailRequestFile.ReadAsync(outside));

        var stopElsewhere = Path.Combine(requests, "stop-elsewhere.json");
        await IPhoneHelperThumbnailRequestFile.WriteAsync(stopElsewhere, Request("s", ["a"], output) with { StopFilePath = Path.Combine(cache.Path, "other", "x.stop") });
        await Assert.ThrowsAsync<InvalidDataException>(() => IPhoneHelperThumbnailRequestFile.ReadAsync(stopElsewhere));
    }

    [Fact]
    public async Task The_helper_command_refuses_a_bad_request_and_gives_way_to_a_scan_without_touching_the_device()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        using var cache = new CacheRoot();
        try
        {
            var requests = Path.Combine(cache.Path, "requests");
            var bad = Path.Combine(requests, "bad.json");
            await IPhoneHelperThumbnailRequestFile.WriteAsync(bad, Request("s", ["a"], Path.Combine(paths.Root, "Originals")));
            var refused = await RunHelperAsync(paths, bad);
            Assert.Equal(1, refused.ExitCode);
            Assert.Contains("\"error_code\": \"InvalidArguments\"", refused.Output, StringComparison.Ordinal);

            // A scan holds the iPhone: thumbnails wait their turn (Busy) instead of reading alongside it.
            var good = Path.Combine(requests, "good.json");
            await IPhoneHelperThumbnailRequestFile.WriteAsync(good, Request("s", ["a"], IPhoneThumbnailCache.SessionDirectory("s", cache.Path)));
            using (await IPhoneScanSingleFlight.AcquireAsync())
            {
                var busy = await RunHelperAsync(paths, good);
                Assert.Equal(0, busy.ExitCode);
                Assert.Contains("\"status\": \"Busy\"", busy.Output, StringComparison.Ordinal);
            }

            Assert.False(Directory.Exists(IPhoneThumbnailCache.SessionDirectory("s", cache.Path)));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    private static async Task<(int ExitCode, string Output)> RunHelperAsync(LibraryPaths paths, string requestPath)
    {
        var original = Console.Out;
        using var output = new StringWriter();
        Console.SetOut(output);
        try
        {
            var exitCode = await PearlPhotos.App.Program.Main(["--iphone-thumbnails-json", paths.Root, "--request-file", requestPath]);
            return (exitCode, output.ToString());
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    [Fact]
    public async Task A_helper_that_takes_too_long_or_answers_nonsense_leaves_the_placeholders()
    {
        using var cache = new CacheRoot();
        Directory.CreateDirectory(cache.Path);
        var cli = Path.Combine(cache.Path, "PearlPhotos.App.exe");
        File.WriteAllText(cli, "");
        var output = IPhoneThumbnailCache.SessionDirectory("s", cache.Path);

        var timedOut = new IPhoneWpdHelperProcessService(cli, new FixedRunner(new IPhoneWpdHelperRawProcessResult(null, "", "", TimedOut: true, Killed: true)));
        var late = await timedOut.ThumbnailsAsync(cache.Path, "s", ["a", "b"], output, onReady: null);
        Assert.False(late.Ok);
        Assert.Equal("TimedOut", late.ErrorCode);

        var nonsense = new IPhoneWpdHelperProcessService(cli, new FixedRunner(new IPhoneWpdHelperRawProcessResult(0, "not json", "", false, false)));
        Assert.Equal("InvalidJson", (await nonsense.ThumbnailsAsync(cache.Path, "s", ["a"], output, onReady: null)).ErrorCode);

        // The runner gets a limit that grows with the batch and is capped.
        var runner = new FixedRunner(new IPhoneWpdHelperRawProcessResult(0, "{\"ok\":true,\"status\":\"Completed\",\"items\":[]}", "", false, false));
        await new IPhoneWpdHelperProcessService(cli, runner).ThumbnailsAsync(cache.Path, "s", Enumerable.Range(0, 100).Select(i => $"i{i}").ToArray(), output, onReady: null);
        Assert.Equal(TimeSpan.FromSeconds(62), runner.Timeout);
        Assert.Equal("--iphone-thumbnails-json", runner.Arguments![0]);
    }

    [Fact]
    public async Task On_the_page_a_Live_Photo_is_one_tile_and_one_item_in_every_count()
    {
        await using var page = await Page.CreateAsync();
        var viewModel = page.ViewModel;
        var still = viewModel.IPhoneMediaCandidates.Single(row => row.OriginalFilename == "IMG_0002.HEIC");
        var motion = viewModel.IPhoneMediaCandidates.Single(row => row.OriginalFilename == "IMG_0002.MOV");

        // Ten files, nine items: the Live Photo's tile is its photo, with LIVE and the photo's thumbnail.
        Assert.Equal(10, viewModel.IPhoneMediaCandidates.Count);
        Assert.Equal(9, viewModel.IPhoneFoundCount);
        Assert.Equal(8, viewModel.IPhoneNewCount);
        Assert.Equal(1, viewModel.IPhoneCantImportCount);
        viewModel.SetIPhoneFilter(IPhonePickerFilter.All, IPhonePickerKind.Videos);
        Assert.Single(viewModel.IPhonePicker.Shown);
        viewModel.SetIPhoneFilter(IPhonePickerFilter.All, IPhonePickerKind.PhotosAndVideos);
        Assert.Equal(still.CandidateId, motion.ThumbnailCandidateId);
        Assert.False(still.ShowsVideoPlaceholder);
        Assert.False(motion.ShowsVideoPlaceholder);
        Assert.True(viewModel.IPhoneMediaCandidates.Single(row => row.OriginalFilename == "IMG_0003.MOV").ShowsVideoPlaceholder);

        // Selected and the confirmation: eight items, nine files.
        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems);
        viewModel.IPhoneDestinationFolderPath = page.Destination;
        Assert.Equal(8, viewModel.IPhoneSelectedCount);
        Assert.Equal("Import 8 items", viewModel.IPhoneImportButtonText);
        page.Confirmations.Answer = false;
        await viewModel.ImportIPhoneAsync();
        var (title, message) = page.Confirmations.Asked.Single();
        Assert.Equal("Import 8 items from Test iPhone?", title);
        Assert.StartsWith("8 items · 9 files · ", message, StringComparison.Ordinal);

        // The result counts items: seven imported (the Live Photo once), one failed; its pictures leave the motion out.
        page.Confirmations.Answer = true;
        var progress = new List<string>();
        page.Phone.OnTransfer = _ => progress.Add(viewModel.IPhoneImportProgressTitle);
        await viewModel.ImportIPhoneAsync();
        Assert.Equal(9, page.Phone.Transferred.Count);
        Assert.Equal("7 copied · 1 couldn't be copied", viewModel.IPhoneResultTitle);
        Assert.Contains(new ImportResultStat("7", "Copied"), viewModel.IPhoneResultStats);
        Assert.Contains(new ImportResultStat("1", "Couldn't copy", IsWarning: true, HasDetails: true), viewModel.IPhoneResultStats);
        Assert.Equal(7, viewModel.IPhoneResultSamples.Count);
        Assert.DoesNotContain(viewModel.IPhoneResultSamples.Cast<ImportPreviewItem>(), item => item.Path.EndsWith(".MOV", StringComparison.OrdinalIgnoreCase) && item.Path.Contains("IMG_0002", StringComparison.Ordinal));
        Assert.All(progress.Where(text => text.StartsWith("Copying", StringComparison.Ordinal)), text => Assert.EndsWith(" of 8", text.Split(" · ")[0], StringComparison.Ordinal));
    }

    [Fact]
    public async Task On_the_page_thumbnails_are_read_only_while_choosing_never_while_copying()
    {
        await using var page = await Page.CreateAsync();
        var viewModel = page.ViewModel;
        var thumbnails = viewModel.IPhoneThumbnails;
        var tiles = viewModel.IPhonePicker.Shown.Take(4).ToList();

        // Choosing: the tiles on screen get the iPhone's thumbnails; a Live Photo's tile asks for its photo's.
        foreach (var tile in tiles)
        {
            viewModel.ShowIPhoneTile(tile);
        }

        await WaitUntilAsync(() => tiles.All(tile => tile.HasThumbnail));
        Assert.Equal(tiles.Select(tile => tile.ThumbnailCandidateId).Order(), thumbnails.RequestedIds.Order());
        Assert.DoesNotContain(viewModel.IPhoneMediaCandidates.Single(row => row.OriginalFilename == "IMG_0002.MOV").CandidateId, thumbnails.RequestedIds);

        // Copying: paused for the whole import; tiles coming on screen ask nothing.
        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems);
        viewModel.IPhoneDestinationFolderPath = page.Destination;
        var duringImport = new List<(bool Paused, int Asked)>();
        var others = viewModel.IPhonePicker.Shown.Skip(4).ToList();
        page.Phone.OnTransfer = _ =>
        {
            viewModel.ShowIPhoneTile(others[0]);
            duringImport.Add((thumbnails.IsPaused, thumbnails.RequestedIds.Count));
        };
        await viewModel.ImportIPhoneAsync();
        Assert.NotEmpty(duringImport);
        Assert.All(duringImport, state => Assert.Equal((true, tiles.Count), state));
        Assert.False(others[0].HasThumbnail);

        // Leaving the page pauses too.
        viewModel.IPhoneImportMoreCommand.Execute(null);
        await WaitUntilAsync(() => viewModel.IPhoneImportState == IPhoneImportState.Reviewed && !viewModel.IsBusy);
        Assert.False(thumbnails.IsPaused);
        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        Assert.True(thumbnails.IsPaused);
    }

    [Fact]
    public void The_tiles_say_when_they_are_on_screen_and_a_result_s_mark_says_how_it_ended()
    {
        var view = SourceText.Read(Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop", "Views", "IPhoneImportView.xaml"));
        Assert.Contains("<EventSetter Event=\"Loaded\" Handler=\"IPhoneTile_Loaded\" />", view, StringComparison.Ordinal);
        Assert.Contains("<EventSetter Event=\"Unloaded\" Handler=\"IPhoneTile_Unloaded\" />", view, StringComparison.Ordinal);
        Assert.Contains("<ImageBrush ImageSource=\"{Binding Thumbnail}\" Stretch=\"UniformToFill\" />", view, StringComparison.Ordinal);
        Assert.Contains("Binding=\"{Binding ShowsVideoPlaceholder}\"", view, StringComparison.Ordinal);

        // How it ended (T55): the green check only when everything is in; a neutral pause mark for a stop; an amber
        // warning (never a green check) when items couldn't be copied.
        var result = view[view.IndexOf("x:Name=\"IPhoneResult\"", StringComparison.Ordinal)..];
        Assert.Contains("x:Name=\"IPhoneResultSuccessMark\" Kind=\"CheckCircle\" Variant=\"Fill\"", result, StringComparison.Ordinal);
        Assert.Contains("Visibility=\"{Binding IsIPhoneResultSuccess, Converter={StaticResource BoolToVisibility}}\"", result, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"IPhoneResultStoppedMark\" CornerRadius=\"20\" Background=\"{DynamicResource PearlNeutralChipBrush}\"", result, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"IPhoneResultProblemMark\" CornerRadius=\"20\" Background=\"{DynamicResource PearlWarningChipBrush}\"", result, StringComparison.Ordinal);
        Assert.DoesNotContain("IPhoneResultPartialMark", result, StringComparison.Ordinal);
        var mark = result[result.IndexOf("x:Name=\"IPhoneResultProblemMark\"", StringComparison.Ordinal)..];
        mark = mark[..mark.IndexOf("</Border>", StringComparison.Ordinal)];
        Assert.Contains("Kind=\"Warning\"", mark, StringComparison.Ordinal);
        Assert.Contains("PearlWarningTextBrush", mark, StringComparison.Ordinal);
        // PearlIcon draws only its own sizes (16, 20, 24, 32, 40).
        Assert.Contains("Size=\"20\"", mark, StringComparison.Ordinal);
    }

    private static readonly byte[] SmallJpeg = CreateSmallJpeg();

    // A JPEG past the size a stub has; what follows its end is ignored.
    private static readonly byte[] WholeThumbnail = [.. SmallJpeg, .. new byte[2048]];

    private static byte[] CreateSmallJpeg()
    {
        var path = Path.Combine(Path.GetTempPath(), $"pearl-small-{Guid.NewGuid():N}.jpg");
        TestImageFactory.CreateJpeg(path);
        var bytes = File.ReadAllBytes(path);
        File.Delete(path);
        return bytes;
    }

    private static List<IPhoneMediaCandidateRowViewModel> Rows(int count)
        => Enumerable.Range(0, count)
            .Select(index => new IPhoneMediaCandidateRowViewModel(new IPhoneMediaCandidate(
                $"item-{index}",
                "device",
                "iPhone",
                $"IMG_{index:0000}.JPG",
                ".JPG",
                MediaType.Photo,
                "",
                IPhoneMediaPlanningStatus.New,
                IPhoneMediaAccessStatus.Readable)))
            .ToList();

    private static IPhoneHelperThumbnailRequest Request(string sessionId, IReadOnlyList<string> ids, string output)
        => new(IPhoneHelperThumbnailRequest.CurrentSchemaVersion, sessionId, ids, output, null, IPhonePreviewThumbnailFetcher.DefaultMaxBytesPerItem, 30);

    private static async Task<string> CreateIPhoneSessionAsync(LibraryPaths paths, IReadOnlyList<string> names)
    {
        var sessionId = "session";
        await new ImportSessionRepository(paths).AddAsync(new ImportSession(
            sessionId,
            nameof(ImportSourceType.IPhone),
            ImportSessionStatus.Pending,
            DateTimeOffset.UtcNow,
            SourceName: "Test iPhone",
            SourcePath: "session",
            TotalFound: names.Count));
        var items = new ImportSessionItemRepository(paths);
        for (var index = 0; index < names.Count; index++)
        {
            await items.AddAsync(new ImportSessionItem($"item-{index + 1}", sessionId, names[index], ImportItemStatus.Pending, SourcePath: $"\\DCIM\\{names[index]}"));
        }

        return sessionId;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(25);
        }

        Assert.True(condition());
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PearlPhotos.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    /// <summary>A folder of this test's own inside Pearl's temporary thumbnail folder (other tests' and Pearl's are left alone).</summary>
    private sealed class CacheRoot : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(IPhoneThumbnailCache.Root, $"tests-{Guid.NewGuid():N}");

        public IPhonePreviewThumbnailLoader Loader(FakeFetch fetch, int batchSize = 12, long maxCacheBytes = 64L * 1024 * 1024, IReadOnlyList<TimeSpan>? askAgainAfter = null, TimeSpan? gatherDelay = null)
            => new(fetch.FetchAsync, options: new IPhoneThumbnailLoaderOptions
            {
                CacheRoot = Path,
                GatherDelay = gatherDelay ?? new IPhoneThumbnailLoaderOptions().GatherDelay,
                BatchSize = batchSize,
                MaxCacheBytes = maxCacheBytes,
                RetryDelay = TimeSpan.FromMilliseconds(50),
                AskAgainAfter = askAgainAfter ?? []
            });

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (DirectoryNotFoundException)
            {
            }
        }
    }

    /// <summary>A stand-in for the helper: writes each item's thumbnail into the folder, or waits while held.</summary>
    private sealed class FakeFetch
    {
        private int started;
        private int stopped;

        public TaskCompletionSource? Hold { get; set; }

        public IPhoneThumbnailBatchResult? Result { get; set; }

        public Func<IReadOnlyList<string>, IPhoneThumbnailBatchResult>? ResultFor { get; set; }

        /// <summary>Ids that don't answer, among others that do.</summary>
        public HashSet<string> Silent { get; } = [];

        public Func<string, byte[]?> Bytes { get; set; } = _ => SmallJpeg;

        public List<string> Asked { get; } = [];

        public int Started => Volatile.Read(ref started);

        public int Stopped => Volatile.Read(ref stopped);

        public async Task<IPhoneThumbnailBatchResult> FetchAsync(string sessionId, IReadOnlyList<string> ids, string directory, Action<string> onReady, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref started);
            lock (Asked)
            {
                Asked.AddRange(ids);
            }

            if (Result is { } forced)
            {
                return forced;
            }

            if (ResultFor is { } result)
            {
                return result(ids);
            }

            Directory.CreateDirectory(directory);
            var items = new List<IPhoneThumbnailItemResult>();
            foreach (var id in ids)
            {
                if (Silent.Contains(id))
                {
                    items.Add(new IPhoneThumbnailItemResult(id, IPhoneThumbnailStatuses.Failed, "Stub"));
                    continue;
                }

                if (Hold is { } hold)
                {
                    try
                    {
                        await hold.Task.WaitAsync(cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        Interlocked.Increment(ref stopped);
                        return new IPhoneThumbnailBatchResult(true, IPhoneThumbnailBatchStatuses.Stopped, ids.Select(item => new IPhoneThumbnailItemResult(item, IPhoneThumbnailStatuses.NotStarted)).ToArray());
                    }
                }

                var bytes = Bytes(id);
                if (bytes is null)
                {
                    items.Add(new IPhoneThumbnailItemResult(id, IPhoneThumbnailStatuses.NoThumbnail));
                    continue;
                }

                await File.WriteAllBytesAsync(IPhoneThumbnailCache.FileFor(directory, id), bytes, CancellationToken.None);
                items.Add(new IPhoneThumbnailItemResult(id, IPhoneThumbnailStatuses.Ready));
                onReady(id);
            }

            return new IPhoneThumbnailBatchResult(true, IPhoneThumbnailBatchStatuses.Completed, items);
        }
    }

    /// <summary>A pretend iPhone's thumbnails, read by object.</summary>
    [Fact]
    public async Task A_tile_that_did_not_answer_is_asked_again_while_on_screen_a_few_times_then_left()
    {
        using var cache = new CacheRoot();
        var rows = Rows(4);
        var silent = rows[0].ThumbnailCandidateId;
        var fetch = new FakeFetch { Silent = { silent } };
        int Asked(string id)
        {
            lock (fetch.Asked)
            {
                return fetch.Asked.Count(asked => asked == id);
            }
        }

        using var loader = cache.Loader(fetch, askAgainAfter: [TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(250)]);
        loader.Begin("session-a");
        loader.IsPaused = false;
        foreach (var row in rows)
        {
            loader.Want(row);
        }

        await WaitUntilAsync(() => Asked(silent) == 3);
        await Task.Delay(400);
        await loader.WhenIdleAsync();
        Assert.Equal(3, Asked(silent));
        Assert.False(rows[0].HasThumbnail);

        // Back on screen, and it answers now: the tile gets its picture.
        fetch.Silent.Clear();
        loader.Unwant(rows[0]);
        loader.Want(rows[0]);
        await WaitUntilAsync(() => rows[0].HasThumbnail);
    }

    [Fact]
    public async Task A_file_that_does_not_answer_costs_only_its_own_tile_and_a_stub_is_never_kept()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        using var cache = new CacheRoot();
        try
        {
        var sessionId = await CreateIPhoneSessionAsync(paths, ["IMG_0001.JPG", "IMG_0002.HEIC", "IMG_0003.JPG", "IMG_0004.JPG"]);
        var reader = new FakeReader
        {
            FirstAsks =
            {
                ["\\DCIM\\IMG_0002.HEIC"] = new(["stub"]),
            },
            Faulty = { "\\DCIM\\IMG_0003.JPG" },
        };
        var output = IPhoneThumbnailCache.SessionDirectory(sessionId, cache.Path);

        var result = await new IPhonePreviewThumbnailFetcher(reader).FetchAsync(paths, Request(sessionId, ["item-1", "item-2", "item-3", "item-4"], output));

        // The batch goes on past the files that don't answer, and a stub is never kept as the picture.
        Assert.Equal(IPhoneThumbnailBatchStatuses.Completed, result.Status);
        Assert.Equal(
            [IPhoneThumbnailStatuses.Ready, IPhoneThumbnailStatuses.Failed, IPhoneThumbnailStatuses.Failed, IPhoneThumbnailStatuses.Ready],
            result.Items.Select(item => item.Status));
        Assert.Equal(
            [IPhoneThumbnailCache.FileFor(output, "item-1"), IPhoneThumbnailCache.FileFor(output, "item-4")],
            Directory.EnumerateFiles(output).OrderBy(file => file == IPhoneThumbnailCache.FileFor(output, "item-1") ? 0 : 1));

        // Gone in the middle: that stops the batch at once.
        reader.Faulty.Clear();
        reader.DisconnectOn = "\\DCIM\\IMG_0002.HEIC";
        var gone = await new IPhonePreviewThumbnailFetcher(reader).FetchAsync(paths, Request(sessionId, ["item-2", "item-3"], output));
        Assert.Equal(IPhoneThumbnailBatchStatuses.DeviceNotConnected, gone.Status);
        Assert.Equal([IPhoneThumbnailStatuses.Failed, IPhoneThumbnailStatuses.NotStarted], gone.Items.Select(item => item.Status));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    private sealed class FakeReader : IIPhoneThumbnailReader, IIPhoneThumbnailSession
    {
        public bool Connected { get; set; } = true;

        /// <summary>How the first asks of each object answer before the real thumbnail: "fault", "stub" (T73c).</summary>
        public Dictionary<string, Queue<string>> FirstAsks { get; } = [];

        /// <summary>Objects that never answer.</summary>
        public HashSet<string> Faulty { get; } = [];

        public string? DisconnectOn { get; set; }

        public HashSet<string> Missing { get; } = [];

        public List<string> Read { get; } = [];

        public string? OpenedWith { get; private set; }

        public Task<IIPhoneThumbnailSession?> OpenAsync(string? deviceKey, string? deviceName, CancellationToken cancellationToken = default)
        {
            OpenedWith = deviceKey;
            return Task.FromResult<IIPhoneThumbnailSession?>(Connected ? this : null);
        }

        byte[]? IIPhoneThumbnailSession.Read(string objectId, int maxBytes, CancellationToken cancellationToken)
        {
            Read.Add(objectId);
            if (objectId == DisconnectOn)
            {
                throw new WpdPortableDeviceException(DiagnosticEventCodes.IPhoneWpdDeviceDisconnected, "The device is gone.");
            }

            if (Faulty.Contains(objectId))
            {
                throw new WpdPortableDeviceException(DiagnosticEventCodes.IPhoneWpdEnumerationFailed, "The system cannot read from the specified device. (0x8007001E)");
            }

            if (FirstAsks.TryGetValue(objectId, out var asks) && asks.TryDequeue(out var answer))
            {
                return answer == "fault"
                    ? throw new WpdPortableDeviceException(DiagnosticEventCodes.IPhoneWpdEnumerationFailed, "The system cannot read from the specified device. (0x8007001E)")
                    : new byte[500];
            }

            return Missing.Contains(objectId) ? null : WholeThumbnail;
        }

        public void Dispose()
        {
        }
    }

    private sealed class FixedRunner(IPhoneWpdHelperRawProcessResult result) : IIPhoneWpdHelperProcessRunner
    {
        public TimeSpan? Timeout { get; private set; }

        public IReadOnlyList<string>? Arguments { get; private set; }

        public Task<IPhoneWpdHelperRawProcessResult> RunAsync(string executablePath, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            Timeout = timeout;
            Arguments = arguments;
            return Task.FromResult(result);
        }
    }

    /// <summary>The iPhone Import page over the pretend iPhone of the page tests, with its thumbnails, scanned.</summary>
    private sealed class Page : IAsyncDisposable
    {
        private readonly string root;

        private Page(string root, LibraryShellViewModel viewModel, IPhoneImportPageTests.FakePhone phone, Confirmations confirmations)
        {
            this.root = root;
            ViewModel = viewModel;
            Phone = phone;
            Confirmations = confirmations;
        }

        public LibraryShellViewModel ViewModel { get; }

        public IPhoneImportPageTests.FakePhone Phone { get; }

        public Confirmations Confirmations { get; }

        public string Destination => Path.Combine(root, "Photos from iPhone");

        public static async Task<Page> CreateAsync()
        {
            var root = TestLibraryFactory.CreateTempLibraryPath();
            Directory.CreateDirectory(Path.Combine(root, "Photos from iPhone"));
            var phone = new IPhoneImportPageTests.FakePhone();
            var scanner = new WindowsIPhoneMediaScanner(phone, phone);
            var coordinator = new DesktopLibraryCoordinator(
                iphoneDeviceDetector: phone,
                iphoneMediaScanner: scanner,
                iphoneImportExecutor: new IPhoneImportExecutor(scanner, phone),
                iphoneThumbnailReader: new ThumbnailsOf(phone));
            var confirmations = new Confirmations();
            var viewModel = new LibraryShellViewModel(coordinator: coordinator, confirmationService: confirmations);
            await viewModel.OpenLibraryAsync(Path.Combine(root, "Library"));
            viewModel.NavigateToPage(LibraryShellViewModel.ImportIPhonePage);
            phone.State = IPhoneImportPageTests.FakePhone.Connection.Ready;
            await viewModel.RefreshIPhoneDevicesAsync();
            await viewModel.ScanIPhoneAsync();
            Assert.Equal(IPhoneImportState.Reviewed, viewModel.IPhoneImportState);
            return new Page(root, viewModel, phone, confirmations);
        }

        public async ValueTask DisposeAsync()
        {
            await ViewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    /// <summary>Thumbnails of the pretend iPhone: a small JPEG for each of its items while it is connected.</summary>
    private sealed class ThumbnailsOf(IPhoneImportPageTests.FakePhone phone) : IIPhoneThumbnailReader, IIPhoneThumbnailSession
    {
        public Task<IIPhoneThumbnailSession?> OpenAsync(string? deviceKey, string? deviceName, CancellationToken cancellationToken = default)
            => Task.FromResult<IIPhoneThumbnailSession?>(phone.State == IPhoneImportPageTests.FakePhone.Connection.Ready ? this : null);

        public byte[]? Read(string objectId, int maxBytes, CancellationToken cancellationToken = default) => WholeThumbnail;

        public void Dispose()
        {
        }
    }

    private sealed class Confirmations : IUserConfirmationService
    {
        public bool Answer { get; set; } = true;

        public List<(string Title, string Message)> Asked { get; } = [];

        public List<(string Text, ConfirmationKind Kind)> Verbs { get; } = [];

        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null)
        {
            message = TestConfirmation.Text(message, lines);
            Verbs.Add((confirmText, kind));
            Asked.Add((title, message));
            return Answer;
        }
    }
}
