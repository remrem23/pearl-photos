using System.Buffers.Binary;
using System.Text;
using ImageMagick;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>T96: a movie is opened once and only its header and two key frames are read.</summary>
public sealed class ImportVideoTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);

    [Fact]
    public void A_movie_is_cut_to_its_key_frames_without_reading_its_media_data()
    {
        // 20 MB of media data appended to the movie's own: its header and key frames are all that is read.
        var padded = WithPaddedMediaData(File.ReadAllBytes(VideoFixture("rotated-h264.mov")), 20 * 1024 * 1024);
        using var stream = new CountingStream(new MemoryStream(padded));

        var keyFrames = QuickTimeKeyFrames.TryRead(stream);

        Assert.NotNull(keyFrames);
        Assert.True(stream.BytesRead < 256 * 1024, $"read {stream.BytesRead} bytes of {padded.Length}");
        Assert.True(keyFrames!.Movie.Length < 256 * 1024);
        // The fixture is a portrait movie: its track turns it a quarter, and the key frame movie keeps that.
        Assert.Contains(keyFrames.RotationDegrees ?? 0, new[] { 90, 270 });
        Assert.Equal(keyFrames.RotationDegrees, QuickTimeKeyFrames.RotationOf(keyFrames.Movie));
    }

    [Fact]
    public void The_key_frame_movie_gives_the_same_frame_size_rotation_and_length_as_the_whole_file()
    {
        var frames = DefaultVideoFrameSource.Create();
        if (frames is null || !frames.IsAvailable)
        {
            return; // no Media Foundation on this machine
        }

        foreach (var name in new[] { "rotated-h264.mov", "black-start-h264.mp4", "live-motion.mov" })
        {
            var path = name.StartsWith("live", StringComparison.Ordinal) ? LivePhotoFixtures.Fixture(name) : VideoFixture(name);
            using var stream = File.OpenRead(path);
            var keyFrames = QuickTimeKeyFrames.TryRead(stream);
            Assert.NotNull(keyFrames);

            var fromFile = frames.GrabFrame(path, 256, CancellationToken.None);
            var fromKeyFrames = frames.GrabKeyFrames(keyFrames!.Movie, QuickTimeKeyFrames.RotationOf(keyFrames.Movie), CancellationToken.None);

            if (name.StartsWith("black-start", StringComparison.Ordinal))
            {
                // This movie opens in black and has one key frame: its key frames give no picture, so the thumbnail is
                // made from the file, where the frames after the black intro can be decoded (the renderer does that).
                Assert.Null(fromKeyFrames.Frame);
                continue;
            }

            Assert.NotNull(fromKeyFrames.Frame);
            Assert.Equal((fromFile.Frame!.Width, fromFile.Frame.Height, fromFile.Frame.RotationDegrees), (fromKeyFrames.Frame!.Width, fromKeyFrames.Frame.Height, fromKeyFrames.Frame.RotationDegrees));
            Assert.Equal(fromFile.DurationMs, fromKeyFrames.DurationMs);
        }
    }

    [Fact]
    public async Task The_import_pass_reads_a_movie_once_for_its_details_thumbnail_and_live_photo_evidence()
    {
        var id = LivePhotoFixtures.NewIdentifier();
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_0001.HEIC"), id);
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_0001.MOV"), id);
            File.Copy(VideoFixture("rotated-h264.mov"), Path.Combine(root, "clip.mov"));
        });
        var renderer = new ThumbnailRenderer();
        await using var service = new ThumbnailService(
            fixture.Paths,
            renderer,
            new ThumbnailServiceOptions { EnableBacklog = false, ImportPassFeedsThumbnails = true, SourceRenderSlots = 8 });
        await service.StartAsync();
        var locks = new List<FileStream>();
        try
        {
            var runner = new MetadataBatchRunner(fixture.Paths, thumbnailSink: async (assetId, bytes, token) =>
            {
                // From here on nobody may open the original: its thumbnail must come from what the pass read.
                var asset = (await new AssetRepository(fixture.Paths).GetByIdAsync(assetId, token))!;
                lock (locks)
                {
                    locks.Add(new FileStream(AssetOriginalPathResolver.ResolveAbsolutePath(fixture.Paths, asset), FileMode.Open, FileAccess.Read, FileShare.None));
                }

                await service.OfferSourceAsync(assetId, bytes, token);
            });

            Assert.Equal(3, await runner.RunBatchAsync());
            var clipId = await fixture.AssetIdAsync("clip.mov");
            var clip = await service.RequestAsync(clipId, ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(Wait);
            if (renderer.CanRenderVideo)
            {
                Assert.Equal(ThumbnailStatus.Completed, clip.Status);
                var (width, height) = (new MagickImageInfo(clip.AbsolutePath!).Width, new MagickImageInfo(clip.AbsolutePath!).Height);
                Assert.True(height > width, $"the rotated movie's thumbnail must be portrait, was {width}x{height}");
            }

            var catalog = await fixture.ListCatalogAsync();
            Assert.NotNull(catalog.Single(asset => asset.OriginalFilename == "clip.mov").DurationMs);
        }
        finally
        {
            foreach (var stream in locks)
            {
                stream.Dispose();
            }
        }

        // The Live Photo pass finds the evidence the import pass stored and opens no file to pair them.
        var linked = await new LivePhotoLinker().LinkAsync(fixture.Paths);
        Assert.Equal(0, linked.EvidenceRead);
        Assert.Equal(1, linked.PairsCompleted);
    }

    [Fact]
    public void A_movie_thumbnail_asked_for_by_path_is_made_from_its_key_frames_not_by_the_decoder_reading_the_file()
    {
        // A tile on screen asks before the import pass reached the movie: the renderer reads the key frames itself.
        var folder = Directory.CreateTempSubdirectory("pearl-t96").FullName;
        try
        {
            var movie = Path.Combine(folder, "clip.mov");
            File.Copy(VideoFixture("rotated-h264.mov"), movie);
            var source = new RecordingFrameSource();
            var result = new ThumbnailRenderer(source).Render(new ThumbnailRenderRequest(movie, MediaType.Video, ".mov", ThumbnailSize.Small, Path.Combine(folder, "t.jpg")));

            Assert.Equal(ThumbnailRenderStatus.Ready, result.Status);
            Assert.Equal((1, 0), (source.KeyFrameCalls, source.FileCalls));
            Assert.Contains(source.Rotation ?? 0, new[] { 90, 270 });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("stsz")]
    [InlineData("co64")]
    public void A_damaged_table_count_gives_no_key_frames_and_sets_aside_no_memory_for_it(string table)
    {
        // T99: a few bytes of table that claim two billion entries. Before, the count went straight into an array.
        var moov = Box("moov", Box("trak", [
            .. Box("tkhd", new byte[84]),
            .. Box("mdia", [
                .. Box("mdhd", [0, 0, 0, 0, .. U32(0), .. U32(0), .. U32(600), .. U32(6000), 0, 0, 0, 0]),
                .. Box("hdlr", [0, 0, 0, 0, .. U32(0), .. "vide"u8, .. new byte[12]]),
                .. Box("minf", Box("stbl", [
                    .. Box("stsd", [0, 0, 0, 0, .. U32(0)]),
                    .. Box("stts", [0, 0, 0, 0, .. U32(1), .. U32(10), .. U32(600)]),
                    .. Box("stsz", table == "stsz" ? [0, 0, 0, 0, .. U32(0), .. U32(0x7FFF_FFF0), .. U32(100)] : [0, 0, 0, 0, .. U32(100), .. U32(10)]),
                    .. Box("stsc", [0, 0, 0, 0, .. U32(1), .. U32(1), .. U32(10), .. U32(1)]),
                    .. (table == "co64" ? Box("co64", [0, 0, 0, 0, .. U32(0x7FFF_FFF0), .. U32(0), .. U32(64)]) : Box("stco", [0, 0, 0, 0, .. U32(1), .. U32(64)])),
                ])),
            ]),
        ]));
        var body = moov.AsSpan(8).ToArray();
        var before = GC.GetAllocatedBytesForCurrentThread();

        var built = QuickTimeKeyFrames.TryBuildPreviewMovie(new MemoryStream(new byte[4096]), body);

        Assert.Null(built);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 4 * 1024 * 1024, "a damaged count must not make Pearl set aside memory for it");
    }

    [Fact]
    public void Only_the_key_frame_near_a_tenth_is_read_unless_asked_for_more()
    {
        var movie = File.ReadAllBytes(VideoFixture("rotated-h264.mov"));
        var one = QuickTimeKeyFrames.TryRead(new MemoryStream(movie));
        var two = QuickTimeKeyFrames.TryRead(new MemoryStream(movie), QuickTimeKeyFrames.FirstLook, QuickTimeKeyFrames.SecondLook);

        Assert.NotNull(one);
        Assert.NotNull(two);
        Assert.True(one!.Movie.Length <= two!.Movie.Length);
    }

    private static byte[] U32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Box(string type, byte[] body) => [.. U32((uint)(8 + body.Length)), .. Encoding.ASCII.GetBytes(type), .. body];

    [Fact]
    public async Task Only_movies_whose_size_matches_another_file_are_hashed_for_duplicates()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            File.Copy(VideoFixture("rotated-h264.mov"), Path.Combine(root, "a.mov"));
            File.Copy(VideoFixture("rotated-h264.mov"), Path.Combine(root, "a copy.mov"));
            File.Copy(VideoFixture("black-start-h264.mp4"), Path.Combine(root, "b.mp4"));
            File.Copy(VideoFixture("orientation-marker.mov"), Path.Combine(root, "c.mov"));
        });

        var (candidates, _) = await new HashBackfillStore(fixture.Paths).CountAsync();

        // Only the two copies share a size; the other movies are never read for the duplicate check.
        Assert.Equal(2, candidates);
    }

    private static string VideoFixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Video", name);

    /// <summary>The same movie with <paramref name="extra"/> bytes appended to its media data (offsets stay valid).</summary>
    private static byte[] WithPaddedMediaData(byte[] movie, int extra)
    {
        var position = 0;
        while (position + 8 <= movie.Length)
        {
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(movie.AsSpan(position));
            if (Encoding.ASCII.GetString(movie, position + 4, 4) == "mdat")
            {
                var result = new byte[movie.Length + extra];
                movie.AsSpan(0, position + size).CopyTo(result);
                BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(position), (uint)(size + extra));
                movie.AsSpan(position + size).CopyTo(result.AsSpan(position + size + extra));
                return result;
            }

            position += size;
        }

        throw new InvalidOperationException("The fixture has no media data atom.");
    }

    private sealed class RecordingFrameSource : IVideoFrameSource
    {
        public int KeyFrameCalls { get; private set; }

        public int FileCalls { get; private set; }

        public int? Rotation { get; private set; }

        public bool IsAvailable => true;

        public VideoFrameResult GrabFrame(string sourcePath, int maxDimension, CancellationToken cancellationToken)
        {
            FileCalls++;
            return new VideoFrameResult(null, ThumbnailErrorCategories.DecodeFailed);
        }

        public VideoFrameResult GrabKeyFrames(byte[] keyFrameMovie, int? rotationDegrees, CancellationToken cancellationToken)
        {
            KeyFrameCalls++;
            Rotation = rotationDegrees;
            var pixels = Enumerable.Repeat((byte)200, 32 * 16 * 4).ToArray();
            return new VideoFrameResult(new DecodedFrame(pixels, 32, 16, 1000), null, 1000);
        }
    }

    private sealed class CountingStream(Stream inner) : Stream
    {
        public long BytesRead { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            BytesRead += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
