using System.Diagnostics;
using ImageMagick;
using PearlPhotos.Media.Gif;
using Xunit.Abstractions;

namespace PearlPhotos.Tests;

/// <summary>
/// T103: animated GIFs frame by frame — delays, the three disposals, transparency, loops, interlacing, a file cut short,
/// and a large GIF that never sits in memory whole. All GIFs are made here.
/// </summary>
public sealed class GifAnimationTests(ITestOutputHelper output)
{
    private const uint Red = 0xFFFF0000;
    private const uint Green = 0xFF00FF00;
    private const uint Blue = 0xFF0000FF;
    private const uint Clear = 0;

    private static GifFile Open(TestGif gif) => GifFile.Open(new MemoryStream(gif.ToBytes()), ownsStream: true);

    [Fact]
    public void Delays_are_in_hundredths_and_0_or_1_plays_at_100_ms_as_in_browsers()
    {
        var gif = new TestGif(2, 2, TestGif.Red)
            .Add(0, 0, 2, 2, 0, delay: 0)
            .Add(0, 0, 2, 2, 0, delay: 1)
            .Add(0, 0, 2, 2, 0, delay: 2)
            .Add(0, 0, 2, 2, 0, delay: 50);
        using var file = Open(gif);
        Assert.Equal([100, 100, 20, 500], file.Frames.Select(frame => frame.DelayMilliseconds));
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(0, null)]
    [InlineData(1, 2)]
    [InlineData(3, 4)]
    public void The_loop_block_says_how_many_times_it_plays(int? loop, int? plays)
    {
        var gif = new TestGif(1, 1, TestGif.Red) { Loop = loop }.Add(0, 0, 1, 1, 0).Add(0, 0, 1, 1, 0);
        using var file = Open(gif);
        Assert.Equal(loop, file.LoopCount);
        Assert.Equal(plays, file.PlayCount);
    }

    /// <summary>A 4×4 red frame, then a 2×2 blue one at (1,1) with its top-left pixel transparent, then a green dot at (0,0).</summary>
    private static TestGif ThreeFrames(int secondDisposal, int firstTransparent = -1)
    {
        var gif = new TestGif(4, 4, TestGif.Red, TestGif.Green, TestGif.Blue, 0x777777);
        gif.Add(0, 0, 4, 4, 0, transparent: firstTransparent);
        gif.Add(new TestGif.Frame(1, 1, 2, 2, [3, 2, 2, 2], Disposal: secondDisposal, Transparent: 3));
        gif.Add(0, 0, 1, 1, 1);
        return gif;
    }

    private static uint At(GifCompositor compositor, int x, int y) => compositor.Canvas[y * compositor.Width + x];

    [Fact]
    public void Disposal_none_leaves_the_frame_and_transparent_pixels_show_what_is_under_them()
    {
        using var file = Open(ThreeFrames(secondDisposal: 1));
        var compositor = new GifCompositor(file);
        compositor.Render(1);
        Assert.Equal(Red, At(compositor, 1, 1));
        Assert.Equal(Blue, At(compositor, 2, 1));
        Assert.Equal(Blue, At(compositor, 2, 2));
        Assert.Equal(Red, At(compositor, 3, 3));

        compositor.Render(2);
        Assert.Equal(Green, At(compositor, 0, 0));
        Assert.Equal(Blue, At(compositor, 2, 2));
    }

    [Fact]
    public void Disposal_background_clears_the_frame_s_area_to_transparent()
    {
        using var file = Open(ThreeFrames(secondDisposal: 2));
        var compositor = new GifCompositor(file);
        compositor.Render(2);
        Assert.Equal(Green, At(compositor, 0, 0));
        Assert.Equal(Clear, At(compositor, 1, 1));
        Assert.Equal(Clear, At(compositor, 2, 2));
        Assert.Equal(Red, At(compositor, 3, 3));
        Assert.Equal(Red, At(compositor, 0, 3));
    }

    [Fact]
    public void Disposal_previous_puts_back_what_was_there_before_the_frame()
    {
        using var file = Open(ThreeFrames(secondDisposal: 3));
        var compositor = new GifCompositor(file);
        compositor.Render(1);
        Assert.Equal(Blue, At(compositor, 2, 2));
        compositor.Render(2);
        Assert.Equal(Red, At(compositor, 2, 2));
        Assert.Equal(Red, At(compositor, 1, 1));
        Assert.Equal(Green, At(compositor, 0, 0));
    }

    [Fact]
    public void The_canvas_starts_transparent_and_a_transparent_index_stays_see_through()
    {
        var gif = new TestGif(2, 1, TestGif.Red, TestGif.Green).Add(new TestGif.Frame(0, 0, 2, 1, [0, 1], Transparent: 1));
        using var file = Open(gif);
        var compositor = new GifCompositor(file);
        compositor.Render(0);
        Assert.Equal([Red, Clear], compositor.Canvas);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void The_frames_are_what_ImageMagick_draws(int disposal)
    {
        var bytes = ThreeFrames(disposal).ToBytes();
        using var file = GifFile.Open(new MemoryStream(bytes), ownsStream: true);
        var compositor = new GifCompositor(file);
        using var frames = new MagickImageCollection(bytes);
        frames.Coalesce();
        for (var index = 0; index < 3; index++)
        {
            compositor.Render(index);
            using var pixels = frames[index].GetPixels();
            for (var y = 0; y < 4; y++)
            {
                for (var x = 0; x < 4; x++)
                {
                    var magick = pixels.GetPixel(x, y).ToColor()!;
                    var ours = At(compositor, x, y);
                    var alpha = (uint)magick.A;
                    Assert.True(
                        alpha == ours >> 24 && (alpha == 0 || (((uint)magick.R << 16) | ((uint)magick.G << 8) | magick.B) == (ours & 0xFFFFFF)),
                        $"frame {index}, pixel {x},{y}: ImageMagick {magick}, Pearl {ours:X8}");
                }
            }
        }
    }

    [Fact]
    public void An_interlaced_frame_comes_out_as_the_same_picture()
    {
        var indices = Enumerable.Range(0, 7 * 11).Select(index => (byte)(index % 3)).ToArray();
        var plain = new TestGif(7, 11, TestGif.Red, TestGif.Green, TestGif.Blue).Add(new TestGif.Frame(0, 0, 7, 11, indices));
        var interlaced = new TestGif(7, 11, TestGif.Red, TestGif.Green, TestGif.Blue).Add(new TestGif.Frame(0, 0, 7, 11, indices, Interlaced: true));
        using var a = Open(plain);
        using var b = Open(interlaced);
        var one = new GifCompositor(a);
        var two = new GifCompositor(b);
        one.Render(0);
        two.Render(0);
        Assert.Equal(one.Canvas, two.Canvas);
    }

    [Fact]
    public void A_file_cut_short_shows_what_it_has_and_never_throws()
    {
        var gif = new TestGif(20, 20, TestGif.Red, TestGif.Green, TestGif.Blue);
        gif.Add(0, 0, 20, 20, 0).Add(0, 0, 20, 20, 1).Add(0, 0, 20, 20, 2);
        var bytes = gif.ToBytes();
        // Cut in the middle of the last frame's picture data.
        var cut = bytes[..(bytes.Length - 250)];
        using var file = GifFile.Open(new MemoryStream(cut), ownsStream: true);
        Assert.True(file.IsCutShort);
        Assert.Equal(3, file.Frames.Count);
        Assert.True(file.Frames[2].IsCutShort);

        var compositor = new GifCompositor(file);
        compositor.Render(2);
        // The top of the last frame is drawn, its missing end shows the frame before it.
        Assert.Equal(Blue, At(compositor, 0, 0));
        Assert.Equal(Green, At(compositor, 19, 19));
        // And round again without trouble.
        Assert.Equal(0, compositor.RenderNext());
        Assert.Equal(Red, At(compositor, 19, 19));

        // Cut in the header, or not a GIF: a clear "can't", which the viewer takes as a picture it can't animate.
        Assert.Throws<InvalidDataException>(() => GifFile.Open(new MemoryStream(bytes[..9]), ownsStream: true));
        Assert.Throws<InvalidDataException>(() => GifFile.Open(new MemoryStream("PNG..."u8.ToArray()), ownsStream: true));
    }

    [Fact]
    public void Garbage_in_the_picture_data_ends_that_frame_not_the_viewer()
    {
        var bytes = new TestGif(20, 20, TestGif.Red, TestGif.Green).Add(0, 0, 20, 20, 1).Add(0, 0, 20, 20, 0).ToBytes();
        using var clean = GifFile.Open(new MemoryStream(bytes), ownsStream: true);
        var second = clean.Frames[1];
        // Overwrite the middle of the second frame's data with codes the table can't have.
        var damaged = (byte[])bytes.Clone();
        for (var offset = (int)second.DataOffset + 40; offset < second.DataOffset + 120; offset++)
        {
            if (damaged[offset] != 0)
            {
                damaged[offset] = 0xFF;
            }
        }

        using var file = GifFile.Open(new MemoryStream(damaged), ownsStream: true);
        var compositor = new GifCompositor(file);
        compositor.Render(1);
        Assert.Equal(Red, At(compositor, 0, 0));
    }

    [Fact]
    public void A_GIF_too_large_to_animate_says_so()
    {
        var gif = new TestGif(5000, 4000, TestGif.Red).Add(0, 0, 1, 1, 0);
        using var file = Open(gif);
        Assert.Throws<InvalidDataException>(() => new GifCompositor(file));
    }

    [Trait("Category", "Slow")]
    [Fact]
    public void A_large_GIF_of_hundreds_of_frames_is_drawn_frame_by_frame_with_little_memory()
    {
        const int width = 1600, height = 1200, frames = 300;
        var folder = Path.Combine(Path.GetTempPath(), $"pearl-t103-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "large.gif");
        try
        {
            var palette = Enumerable.Range(0, 256).Select(index => (index * 0x010203) & 0xFFFFFF).ToArray();
            var gif = new TestGif(width, height, palette);
            gif.Add(new TestGif.Frame(0, 0, width, height, Enumerable.Range(0, width * height).Select(index => (byte)(index % 251)).ToArray()));
            var patch = Enumerable.Range(0, 400 * 300).Select(index => (byte)(index % 13)).ToArray();
            for (var index = 1; index < frames; index++)
            {
                gif.Add(new TestGif.Frame(index * 37 % (width - 400), index * 23 % (height - 300), 400, 300, patch, 4, Disposal: index % 3 + 1, Transparent: 5));
            }

            using (var stream = File.Create(path))
            {
                gif.Write(stream);
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            var before = GC.GetTotalMemory(forceFullCollection: true);
            var clock = Stopwatch.StartNew();
            using var file = GifFile.Open(path);
            var indexed = clock.Elapsed;
            var compositor = new GifCompositor(file);
            clock.Restart();
            compositor.Render(0);
            var first = clock.Elapsed;
            var slowest = TimeSpan.Zero;
            clock.Restart();
            for (var index = 1; index < frames; index++)
            {
                var one = Stopwatch.StartNew();
                compositor.Render(index);
                slowest = one.Elapsed > slowest ? one.Elapsed : slowest;
            }

            var all = clock.Elapsed;
            var held = GC.GetTotalMemory(forceFullCollection: true) - before;
            output.WriteLine($"{width}×{height}, {frames} frames, file {new FileInfo(path).Length / 1048576.0:0.0} MB");
            output.WriteLine($"index {indexed.TotalMilliseconds:0} ms; first frame {first.TotalMilliseconds:0} ms; next frames {all.TotalMilliseconds / (frames - 1):0.0} ms each, slowest {slowest.TotalMilliseconds:0} ms");
            output.WriteLine($"held while playing: {held / 1048576.0:0.0} MB (compositor {compositor.BytesHeld / 1048576.0:0.0} MB)");

            Assert.Equal(frames, file.Frames.Count);
            // Canvas 7.7 MB + one frame's indices + the "previous" area; never the frames themselves (300 × 7.7 MB).
            Assert.True(held < 40L * 1024 * 1024, $"held {held / 1048576.0:0.0} MB");
            Assert.True(indexed < TimeSpan.FromSeconds(3), $"index {indexed}");
            GC.KeepAlive(compositor);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
