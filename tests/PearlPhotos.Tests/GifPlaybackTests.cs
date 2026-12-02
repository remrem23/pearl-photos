using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PearlPhotos.Desktop;
using PearlPhotos.Desktop.QuickView;

namespace PearlPhotos.Tests;

/// <summary>
/// T103 on screen: a GIF plays with its delays as many times as it says and stays on its last frame; with Windows'
/// animations off it waits on its first frame for Play; leaving it lets go of the file. On a dispatcher, as in the app.
/// </summary>
public sealed class GifPlaybackTests
{
    private const uint Red = 0xFFFF0000;
    private const uint Green = 0xFF00FF00;
    private const uint Blue = 0xFF0000FF;

    private static string Folder()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"pearl-t103-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>Red, green, blue, each a full 8×8 frame.</summary>
    private static string WriteGif(string folder, string name, int delay, int? loop, int frames = 3)
    {
        var gif = new TestGif(8, 8, TestGif.Red, TestGif.Green, TestGif.Blue) { Loop = loop };
        for (var index = 0; index < frames; index++)
        {
            gif.Add(0, 0, 8, 8, (byte)index, delay);
        }

        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, gif.ToBytes());
        return path;
    }

    private static uint Pixel(WriteableBitmap bitmap)
    {
        var pixels = new int[bitmap.PixelWidth * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        return (uint)pixels[0];
    }

    [Trait("Category", "Slow")]
    [Fact]
    public Task It_plays_as_many_times_as_the_GIF_says_with_its_delays_then_stays_on_its_last_frame() => OnDispatcherAsync(async () =>
    {
        var folder = Folder();
        try
        {
            // Loop 1: twice. 3 frames of 60 ms: a play is 180 ms.
            var path = WriteGif(folder, "twice.gif", delay: 6, loop: 1);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            using var playback = await GifPlayback.OpenAsync(path);
            Assert.NotNull(playback);
            Assert.True(playback.IsPlaying);
            Assert.Equal(Red, Pixel(playback.Bitmap));

            await WaitUntilAsync(() => !playback.IsPlaying);
            Assert.True(clock.Elapsed >= TimeSpan.FromMilliseconds(5 * 60 - 30), $"played in {clock.ElapsedMilliseconds} ms");
            Assert.Equal(2, playback.PlaysDone);
            Assert.Equal(2, playback.FrameIndex);
            Assert.Equal(Blue, Pixel(playback.Bitmap));

            // Play again: from its first frame, twice more.
            playback.Play();
            await WaitUntilAsync(() => playback.FrameIndex == 0);
            await WaitUntilAsync(() => !playback.IsPlaying);
            Assert.Equal(Blue, Pixel(playback.Bitmap));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    [Trait("Category", "Slow")]
    [Fact]
    public Task A_frame_stays_its_delay_and_loop_0_goes_on_for_ever() => OnDispatcherAsync(async () =>
    {
        var folder = Folder();
        try
        {
            var path = WriteGif(folder, "slow.gif", delay: 40, loop: 0, frames: 2);
            using var playback = await GifPlayback.OpenAsync(path);
            await Task.Delay(150);
            Assert.Equal(0, playback!.FrameIndex);
            await WaitUntilAsync(() => playback.FrameIndex == 1);
            await WaitUntilAsync(() => playback.FrameIndex == 0);
            Assert.True(playback.IsPlaying);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    [Fact]
    public Task With_Windows_animations_off_it_shows_the_first_frame_and_waits_for_Play() => OnDispatcherAsync(async () =>
    {
        var folder = Folder();
        var on = GifPlayback.AnimationsOn;
        GifPlayback.AnimationsOn = () => false;
        try
        {
            var path = WriteGif(folder, "still.gif", delay: 2, loop: 0);
            using var playback = await GifPlayback.OpenAsync(path);
            Assert.False(playback!.IsPlaying);
            await Task.Delay(150);
            Assert.Equal(0, playback.FrameIndex);
            Assert.Equal(Red, Pixel(playback.Bitmap));

            playback.Toggle();
            await WaitUntilAsync(() => playback.FrameIndex == 2);
        }
        finally
        {
            GifPlayback.AnimationsOn = on;
            Directory.Delete(folder, recursive: true);
        }
    });

    [Fact]
    public Task One_frame_or_no_GIF_is_left_to_the_still_picture_and_a_cut_file_plays_what_it_has() => OnDispatcherAsync(async () =>
    {
        var folder = Folder();
        try
        {
            Assert.Null(await GifPlayback.OpenAsync(WriteGif(folder, "one.gif", delay: 5, loop: null, frames: 1)));
            var notGif = Path.Combine(folder, "png.gif");
            File.WriteAllBytes(notGif, [0x89, 0x50, 0x4E, 0x47, 1, 2, 3]);
            Assert.Null(await GifPlayback.OpenAsync(notGif));
            Assert.Null(await GifPlayback.OpenAsync(Path.Combine(folder, "gone.gif")));

            var whole = File.ReadAllBytes(WriteGif(folder, "whole.gif", delay: 2, loop: 0));
            var cut = Path.Combine(folder, "cut.gif");
            File.WriteAllBytes(cut, whole[..(whole.Length - 30)]);
            using var playback = await GifPlayback.OpenAsync(cut);
            Assert.NotNull(playback);
            Assert.Equal(3, playback.FrameCount);
            await WaitUntilAsync(() => playback.FrameIndex == 2);
            await WaitUntilAsync(() => playback.FrameIndex == 0);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    [Fact]
    public Task Leaving_the_GIF_stops_it_and_lets_go_of_its_file() => OnDispatcherAsync(async () =>
    {
        var folder = Folder();
        try
        {
            var path = WriteGif(folder, "loop.gif", delay: 2, loop: 0);
            var playback = await GifPlayback.OpenAsync(path);
            await WaitUntilAsync(() => playback!.FrameIndex == 2);
            playback!.Dispose();
            var frame = playback.FrameIndex;
            await Task.Delay(100);
            Assert.False(playback.IsPlaying);
            Assert.Equal(frame, playback.FrameIndex);
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                // Nobody holds it.
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    [Fact]
    public Task The_quick_viewer_plays_a_GIF_and_walking_past_it_stops_it_at_once() => OnDispatcherAsync(async () =>
    {
        var folder = Folder();
        try
        {
            var gifPath = WriteGif(folder, "a.gif", delay: 2, loop: 0);
            TestImageFactory.CreatePng(Path.Combine(folder, "b.png"), 40, 30);
            var viewModel = new QuickViewViewModel(_ => { });
            viewModel.Open(gifPath);
            await WaitUntilAsync(() => viewModel.Gif is { IsPlaying: true } && viewModel.IsFolderListed);
            var playing = viewModel.Gif!;
            Assert.Same(playing.Bitmap, viewModel.ImageSource);
            Assert.False(viewModel.IsGifPlayButtonVisible);
            Assert.True(viewModel.HandleKey(System.Windows.Input.Key.Space, System.Windows.Input.ModifierKeys.None));
            Assert.False(playing.IsPlaying);
            Assert.True(viewModel.IsGifPlayButtonVisible);

            viewModel.NextCommand.Execute(null);
            Assert.Null(viewModel.Gif);
            Assert.False(playing.IsPlaying);
            using (File.Open(gifPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
            }

            await WaitUntilAsync(() => viewModel.ImageSource is not null && viewModel.Current?.Path.EndsWith("b.png") == true);
            Assert.Null(viewModel.Gif);

            viewModel.PreviousCommand.Execute(null);
            await WaitUntilAsync(() => viewModel.Gif is { IsPlaying: true });
            viewModel.StopGif();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    [Fact]
    public Task The_viewer_plays_a_GIF_from_the_library_and_the_next_photo_stops_it() => OnDispatcherAsync(async () =>
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(source);
        WriteGif(source, "anim.gif", delay: 2, loop: 0);
        TestImageFactory.CreatePng(Path.Combine(source, "photo.png"), 64, 48);
        await new PearlPhotos.Import.FolderImportExecutor().PlanAndExecuteAsync(paths, source);
        var assets = await new PearlPhotos.Storage.LibraryCatalogService().ListAssetsAsync(paths, new PearlPhotos.Core.LibraryCatalogQuery());
        var gifAsset = assets.Single(asset => asset.OriginalFilename.EndsWith(".gif", StringComparison.OrdinalIgnoreCase));
        var pngAsset = assets.Single(asset => asset.OriginalFilename.EndsWith(".png", StringComparison.OrdinalIgnoreCase));
        var viewer = new ViewerViewModel(new DesktopLibraryCoordinator(), paths, new PearlPhotos.Core.LibraryCatalogQuery());

        await viewer.LoadAsync(gifAsset.AssetId);
        await WaitUntilAsync(() => viewer.Gif is { IsPlaying: true });
        var playing = viewer.Gif!;
        Assert.Same(playing.Bitmap, viewer.DisplayImageSource);
        await WaitUntilAsync(() => playing.FrameIndex == 2);
        Assert.False(viewer.IsGifPlayButtonVisible);

        await viewer.LoadAsync(pngAsset.AssetId);
        Assert.Null(viewer.Gif);
        Assert.False(playing.IsPlaying);
        Assert.NotSame(playing.Bitmap, viewer.DisplayImageSource);
        viewer.StopGif();
    });

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            await Task.Delay(10);
        }
    }

    /// <summary>Runs on its own UI thread with a dispatcher, as the windows do.</summary>
    private static Task OnDispatcherAsync(Func<Task> test)
    {
        var done = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var frame = new DispatcherFrame();
            _ = RunAsync();
            Dispatcher.PushFrame(frame);
            dispatcher.InvokeShutdown();

            async Task RunAsync()
            {
                try
                {
                    await test();
                    done.TrySetResult();
                }
                catch (Exception ex)
                {
                    done.TrySetException(ex);
                }
                finally
                {
                    frame.Continue = false;
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
