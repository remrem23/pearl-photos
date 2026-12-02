using System.Buffers.Binary;
using System.Text;
using PearlPhotos.Media;
using PearlPhotos.Media.Dvd;
using PearlPhotos.Media.Mpeg2;

namespace PearlPhotos.Tests;

/// <summary>
/// T100 stage B (D27, D28): a DVD's movie as one video, decoded by Pearl's own MPEG-2 decoder. The fixtures are made with
/// ffmpeg: mpeg2-interlaced.m2v (128 x 96, 9 pictures: interlaced, field motion and field DCT, alternate scan, the other
/// coefficient table, non-linear quantiser, own intra matrix) with ffmpeg's own decoding of it (.yuv); dvd-pal.vob (a DVD
/// program stream: PAL 720 x 576 4:3 interlaced, AC-3 sound, 4 s: 1.5 s of black, then colour bars). The IFO files are
/// written here, by the DVD-Video layout.
/// </summary>
public sealed class DvdMovieTests
{
    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(7)]
    public void Pearls_decoder_gives_the_pictures_ffmpeg_gives(int piece)
    {
        var stream = File.ReadAllBytes(VideoFixture("mpeg2-interlaced.m2v"));
        var reference = File.ReadAllBytes(VideoFixture("mpeg2-interlaced.yuv"));
        const int width = 128;
        const int height = 96;
        const int frameBytes = width * height * 3 / 2;

        var decoder = new Mpeg2VideoDecoder();
        var frames = new List<byte[]>();
        for (var at = 0; at < stream.Length; at += piece)
        {
            decoder.Push(stream.AsSpan(at, Math.Min(piece, stream.Length - at)));
            Collect();
        }

        decoder.Drain();
        Collect();

        Assert.Equal(reference.Length / frameBytes, frames.Count);
        Assert.Equal(0, decoder.DamagedPictures);
        Assert.Equal(new Mpeg2Sequence(128, 96, 128, 96, 2, 25, 1, false), decoder.Sequence);
        for (var index = 0; index < frames.Count; index++)
        {
            // The inverse DCT may round a level differently from ffmpeg's (both within IEEE 1180): no pixel is off by more.
            var maxDifference = 0;
            for (var at = 0; at < frameBytes; at++)
            {
                maxDifference = Math.Max(maxDifference, Math.Abs(frames[index][at] - reference[(index * frameBytes) + at]));
            }

            Assert.True(maxDifference <= 4, $"picture {index}: off by {maxDifference}");
        }

        void Collect()
        {
            while (decoder.TryGetFrame(out var frame))
            {
                var planar = new byte[frameBytes];
                frame.Y.AsSpan(0, width * height).CopyTo(planar);
                frame.Cb.AsSpan(0, width * height / 4).CopyTo(planar.AsSpan(width * height));
                frame.Cr.AsSpan(0, width * height / 4).CopyTo(planar.AsSpan(width * height * 5 / 4));
                frames.Add(planar);
            }
        }
    }

    [Fact]
    public void Damaged_or_foreign_bytes_never_stop_the_decoder()
    {
        var stream = File.ReadAllBytes(VideoFixture("mpeg2-interlaced.m2v"));
        var random = new Random(100);
        var damaged = (byte[])stream.Clone();
        for (var index = 0; index < 400; index++)
        {
            damaged[random.Next(200, damaged.Length)] = (byte)random.Next(256);
        }

        var noise = new byte[50_000];
        random.NextBytes(noise);

        foreach (var bytes in new[] { damaged, noise, stream[..(stream.Length / 2)], (byte[])[0, 0, 1, 0xB3] })
        {
            var decoder = new Mpeg2VideoDecoder();
            decoder.Push(bytes);
            decoder.Drain();
            while (decoder.TryGetFrame(out _))
            {
            }
        }
    }

    [Fact]
    public void A_vob_thumbnail_is_decoded_by_pearls_decoder_and_is_not_black()
    {
        var frames = DefaultVideoFrameSource.Create();
        if (frames is null || !frames.IsAvailable)
        {
            return; // no Media Foundation on this machine
        }

        var before = Mpeg2DecoderRegistration.FramesDecoded;
        var result = frames.GrabFrame(VideoFixture("dvd-pal.vob"), 320, CancellationToken.None);

        Assert.True(Mpeg2DecoderRegistration.EnsureRegistered());
        Assert.NotNull(result.Frame);
        Assert.Equal((720, 576), (result.Frame!.Width, result.Frame.Height));
        Assert.InRange(result.DurationMs ?? 0, 3_900, 4_100);
        Assert.True(Mpeg2DecoderRegistration.FramesDecoded > before, "the frame came from another decoder");
        Assert.True(AverageLuma(result.Frame) > 40, "the thumbnail is black");
    }

    [Fact]
    public void A_disc_reads_as_its_movies_in_disc_order_without_menus()
    {
        using var disc = new DiscFixture();
        disc.WriteVobs(splitAtSector: 40);
        disc.WriteTitleSetIfo(".IFO", [[(0, 44), (45, 90)], [(45, 90)]], [Bcd(0, 0, 4, 0), Bcd(0, 0, 2, 12)]);
        // The disc's title table lists the shorter movie first.
        disc.WriteDiscIfo([(1, 2), (1, 1)]);

        var movies = DvdDisc.ReadMovies(disc.Folder);

        Assert.Equal(2, movies.Count);
        var (first, second) = (movies[0], movies[1]);
        Assert.Equal((1, 2, TimeSpan.FromSeconds(2.48)), (first.Title, first.TitleSet + 1, first.Duration));
        Assert.Equal((2, TimeSpan.FromSeconds(4)), (second.Title, second.Duration));
        Assert.All(movies, movie =>
        {
            Assert.True(movie.FromIfo);
            Assert.True(movie.Complete);
            Assert.Equal(DvdVideoStandard.Pal, movie.Standard);
            Assert.False(movie.Widescreen);
            Assert.Equal(["AC-3"], movie.AudioFormats);
            Assert.DoesNotContain(movie.Files, file => file.EndsWith("_0.VOB", StringComparison.OrdinalIgnoreCase));
        });

        // The whole movie crosses from VTS_01_1 into VTS_01_2: two parts, read as the original stream.
        Assert.Equal(2, second.Parts.Count);
        Assert.Equal(new DvdMoviePart(disc.Vob(1), 0, 40 * 2048), second.Parts[0]);
        Assert.Equal(new DvdMoviePart(disc.Vob(2), 0, 51 * 2048), second.Parts[1]);
        Assert.Equal([new DvdMoviePart(disc.Vob(2), 5 * 2048, 46 * 2048)], first.Parts);
        using (var stream = new DvdMovieStream(second))
        {
            Assert.Equal(disc.Original, ReadAll(stream));
            stream.Position = 39 * 2048;
            var across = new byte[4096];
            Assert.Equal(4096, stream.Read(across));
            Assert.Equal(disc.Original.AsSpan(39 * 2048, 4096).ToArray(), across);
        }

        Assert.Equal(second.Parts, DvdDisc.MovieContaining(disc.Vob(1))!.Parts);
        Assert.Null(DvdDisc.MovieContaining(Path.Combine(disc.Folder, "VTS_01_0.VOB")));
    }

    [Fact]
    public void A_damaged_ifo_is_read_from_its_copy_and_without_both_the_names_make_the_movie()
    {
        using var disc = new DiscFixture();
        disc.WriteVobs(splitAtSector: 40);
        disc.WriteTitleSetIfo(".BUP", [[(0, 90)]], [Bcd(0, 0, 4, 0)]);
        File.WriteAllBytes(Path.Combine(disc.Folder, "VTS_01_0.IFO"), new byte[100]);

        var fromCopy = Assert.Single(DvdDisc.ReadMovies(disc.Folder));
        Assert.True(fromCopy.FromIfo);
        Assert.Equal(TimeSpan.FromSeconds(4), fromCopy.Duration);

        var bup = Path.Combine(disc.Folder, "VTS_01_0.BUP");
        var broken = File.ReadAllBytes(bup);
        BinaryPrimitives.WriteUInt32BigEndian(broken.AsSpan(0xCC), 0x00FF_FFFF); // the chain table points far away
        File.WriteAllBytes(bup, broken);

        var byNames = Assert.Single(DvdDisc.ReadMovies(disc.Folder));
        Assert.False(byNames.FromIfo);
        Assert.Null(byNames.Duration);
        Assert.Equal([disc.Vob(1), disc.Vob(2)], byNames.Files);
        Assert.Equal(disc.Original.Length, byNames.Length);
    }

    [Fact]
    public void A_movie_whose_vob_is_missing_is_incomplete()
    {
        using var disc = new DiscFixture();
        disc.WriteVobs(splitAtSector: 40);
        disc.WriteTitleSetIfo(".IFO", [[(0, 90)]], [Bcd(0, 0, 4, 0)]);
        File.Delete(disc.Vob(2));

        var movie = Assert.Single(DvdDisc.ReadMovies(disc.Folder));

        Assert.False(movie.Complete);
        Assert.Equal([new DvdMoviePart(disc.Vob(1), 0, 40 * 2048)], movie.Parts);
    }

    [Fact]
    public void A_dvd_movie_thumbnail_is_an_early_frame_that_is_not_black()
    {
        var frames = DefaultVideoFrameSource.Create() as MediaFoundationVideoFrameSource;
        if (frames is null || !frames.IsAvailable)
        {
            return; // no Media Foundation on this machine
        }

        using var disc = new DiscFixture();
        disc.WriteVobs(splitAtSector: 40);
        disc.WriteTitleSetIfo(".IFO", [[(0, 90)]], [Bcd(0, 0, 4, 0)]);
        var movie = Assert.Single(DvdDisc.ReadMovies(disc.Folder));

        using var stream = new DvdMovieStream(movie);
        var result = frames.GrabStreamFrame(stream, "movie.vob", 320, CancellationToken.None);

        Assert.NotNull(result.Frame);
        Assert.InRange(result.DurationMs ?? 0, 3_900, 4_100);
        Assert.True(AverageLuma(result.Frame!) > 40, "the thumbnail is black");
    }

    [Trait("Category", "Slow")]
    [Fact]
    public void The_player_plays_a_dvd_movie_from_its_parts_with_pearls_decoder()
    {
        using var player = PearlPhotos.Media.Video.MediaEnginePlayer.TryCreate(out _);
        if (player is null)
        {
            return; // no Media Foundation or Direct3D 11 on this machine
        }

        using var disc = new DiscFixture();
        disc.WriteVobs(splitAtSector: 40);
        disc.WriteTitleSetIfo(".IFO", [[(0, 90)]], [Bcd(0, 0, 4, 0)]);
        var movie = Assert.Single(DvdDisc.ReadMovies(disc.Folder));
        var before = Mpeg2DecoderRegistration.FramesDecoded;

        player.OpenStream(new DvdMovieStream(movie), "movie.vob");

        Assert.True(RenderFor(player, 5000, untilFirstFrame: true), "no first frame");
        Assert.Equal((768, 576), player.DisplaySize); // PAL 4:3: the pixels widened
        Assert.InRange(player.Duration, 3.5, 4.2);
        Assert.InRange(player.Position, 0, 0.1); // the stream's own clock starts at 0.5 s: counted from the first frame

        // Paused, to the bars (after 1.5 s of black): the picture there, not black, at about that time.
        player.Position = 2.5;
        Assert.True(RenderFor(player, 1500, untilFirstFrame: false), "no frame after the seek");
        // Windows' MPEG program stream source lands on the next group of pictures: up to about a second later.
        Assert.InRange(player.Position, 2.4, 3.6);
        Assert.True(AverageLuma(player.ReadFrame()!) > 40, "the frame after the seek is black");

        player.Play();
        RenderFor(player, 700, untilFirstFrame: false);
        Assert.True(player.Position > 2.8, $"it did not play on ({player.Position:0.00} s)");
        Assert.True(Mpeg2DecoderRegistration.FramesDecoded > before, "the frames came from another decoder");
    }

    private static bool RenderFor(PearlPhotos.Media.Video.MediaEnginePlayer player, int milliseconds, bool untilFirstFrame)
    {
        var any = false;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < milliseconds)
        {
            any |= player.RenderFrame(out _);
            if (any && untilFirstFrame)
            {
                return true;
            }

            Thread.Sleep(5);
        }

        return any;
    }

    private static double AverageLuma(byte[] bgra)
    {
        long total = 0;
        for (var index = 0; index < bgra.Length; index += 4)
        {
            total += (bgra[index] + bgra[index + 1] + bgra[index + 2]) / 3;
        }

        return total / (double)(bgra.Length / 4);
    }

    [Theory]
    [InlineData(new byte[] { 0x01, 0x02, 0x03, 0x40 | 0x12 }, 3_723_480)]
    [InlineData(new byte[] { 0x00, 0x00, 0x10, 0xC0 | 0x15 }, 10_500)]
    public void An_ifo_time_is_read_with_its_frame_rate(byte[] bcd, long milliseconds)
        => Assert.Equal(milliseconds, DvdDisc.PlaybackTicks(bcd, 0) / TimeSpan.TicksPerMillisecond);

    private static byte[] Bcd(int hours, int minutes, int seconds, int frames)
    {
        static byte Two(int value) => (byte)(((value / 10) << 4) | (value % 10));
        return [Two(hours), Two(minutes), Two(seconds), (byte)(0x40 | Two(frames))];
    }

    private static byte[] ReadAll(Stream stream)
    {
        using var copy = new MemoryStream();
        stream.CopyTo(copy, 1000);
        return copy.ToArray();
    }

    private static double AverageLuma(DecodedFrame frame)
    {
        long total = 0;
        for (var index = 0; index < frame.Bgra.Length; index += 4)
        {
            total += (frame.Bgra[index] + frame.Bgra[index + 1] + frame.Bgra[index + 2]) / 3;
        }

        return total / (double)(frame.Bgra.Length / 4);
    }

    private static string VideoFixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Video", name);

    /// <summary>A VIDEO_TS folder made from dvd-pal.vob (91 sectors), with IFO files written by the DVD-Video layout.</summary>
    private sealed class DiscFixture : IDisposable
    {
        private const int Sector = 2048;

        public DiscFixture()
        {
            Folder = Path.Combine(Directory.CreateTempSubdirectory("pearl-dvd-").FullName, "VIDEO_TS");
            Directory.CreateDirectory(Folder);
            Original = File.ReadAllBytes(VideoFixture("dvd-pal.vob"));
        }

        public string Folder { get; }

        public byte[] Original { get; }

        public string Vob(int number) => Path.Combine(Folder, $"VTS_01_{number}.VOB");

        public void WriteVobs(int splitAtSector)
        {
            File.WriteAllBytes(Vob(1), Original[..(splitAtSector * Sector)]);
            File.WriteAllBytes(Vob(2), Original[(splitAtSector * Sector)..]);
            File.WriteAllBytes(Path.Combine(Folder, "VTS_01_0.VOB"), Original[..(4 * Sector)]); // the menu
            File.WriteAllBytes(Path.Combine(Folder, "VIDEO_TS.VOB"), Original[..(2 * Sector)]);
        }

        /// <summary>VTS_01_0 (VTSI): one program chain per title, its cells as (first sector, last sector).</summary>
        public void WriteTitleSetIfo(string extension, (int First, int Last)[][] titles, byte[][] times)
        {
            var ifo = new byte[8 * Sector];
            Encoding.ASCII.GetBytes("DVDVIDEO-VTS").CopyTo(ifo, 0);
            BinaryPrimitives.WriteUInt32BigEndian(ifo.AsSpan(0xC8), 1); // PTT_SRPT, sector 1
            BinaryPrimitives.WriteUInt32BigEndian(ifo.AsSpan(0xCC), 2); // PGCI, sector 2
            BinaryPrimitives.WriteUInt16BigEndian(ifo.AsSpan(0x200), 0x4000 | 0x1000); // MPEG-2, PAL, 4:3
            BinaryPrimitives.WriteUInt16BigEndian(ifo.AsSpan(0x202), 1);
            ifo[0x204] = 0x00; // AC-3

            // Chapters: one per title, at the start of its own chain.
            var ptt = Sector;
            BinaryPrimitives.WriteUInt16BigEndian(ifo.AsSpan(ptt), (ushort)titles.Length);
            var entries = 8 + (4 * titles.Length);
            for (var title = 0; title < titles.Length; title++)
            {
                BinaryPrimitives.WriteUInt32BigEndian(ifo.AsSpan(ptt + 8 + (4 * title)), (uint)(entries + (4 * title)));
                BinaryPrimitives.WriteUInt16BigEndian(ifo.AsSpan(ptt + entries + (4 * title)), (ushort)(title + 1));
                BinaryPrimitives.WriteUInt16BigEndian(ifo.AsSpan(ptt + entries + (4 * title) + 2), 1);
            }

            BinaryPrimitives.WriteUInt32BigEndian(ifo.AsSpan(ptt + 4), (uint)(entries + (4 * titles.Length) - 1));

            var pgci = 2 * Sector;
            BinaryPrimitives.WriteUInt16BigEndian(ifo.AsSpan(pgci), (ushort)titles.Length);
            var pgcAt = 8 + (8 * titles.Length);
            for (var title = 0; title < titles.Length; title++)
            {
                ifo[pgci + 8 + (8 * title)] = (byte)(0x80 | (title + 1));
                BinaryPrimitives.WriteUInt32BigEndian(ifo.AsSpan(pgci + 8 + (8 * title) + 4), (uint)pgcAt);
                var pgc = pgci + pgcAt;
                var cells = titles[title];
                ifo[pgc + 2] = 1;
                ifo[pgc + 3] = (byte)cells.Length;
                times[title].CopyTo(ifo, pgc + 4);
                BinaryPrimitives.WriteUInt16BigEndian(ifo.AsSpan(pgc + 0xE8), 0xEC);
                BinaryPrimitives.WriteUInt16BigEndian(ifo.AsSpan(pgc + 0xEA), (ushort)(0xEC + (24 * cells.Length)));
                for (var cell = 0; cell < cells.Length; cell++)
                {
                    var at = pgc + 0xEC + (24 * cell);
                    BinaryPrimitives.WriteUInt32BigEndian(ifo.AsSpan(at + 8), (uint)cells[cell].First);
                    BinaryPrimitives.WriteUInt32BigEndian(ifo.AsSpan(at + 16), (uint)cells[cell].Last);
                    BinaryPrimitives.WriteUInt32BigEndian(ifo.AsSpan(at + 20), (uint)cells[cell].Last);
                }

                pgcAt += 0xEC + (28 * cells.Length);
            }

            File.WriteAllBytes(Path.Combine(Folder, "VTS_01_0" + extension), ifo);
        }

        /// <summary>VIDEO_TS.IFO (VMGI): the disc's title table, as (title set, title in the set).</summary>
        public void WriteDiscIfo((int Set, int Title)[] titles)
        {
            var ifo = new byte[2 * Sector];
            Encoding.ASCII.GetBytes("DVDVIDEO-VMG").CopyTo(ifo, 0);
            BinaryPrimitives.WriteUInt32BigEndian(ifo.AsSpan(0xC4), 1);
            BinaryPrimitives.WriteUInt16BigEndian(ifo.AsSpan(Sector), (ushort)titles.Length);
            for (var index = 0; index < titles.Length; index++)
            {
                var entry = Sector + 8 + (12 * index);
                ifo[entry + 1] = 1;
                BinaryPrimitives.WriteUInt16BigEndian(ifo.AsSpan(entry + 2), 1);
                ifo[entry + 6] = (byte)titles[index].Set;
                ifo[entry + 7] = (byte)titles[index].Title;
            }

            File.WriteAllBytes(Path.Combine(Folder, "VIDEO_TS.IFO"), ifo);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path.GetDirectoryName(Folder)!, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
