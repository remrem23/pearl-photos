using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// T106: HEVC 4:2:2 movies (Log from camera apps on the iPhone 15/16 Pro is HEVC 4:2:2 10-bit) got a thumbnail of coloured
/// noise with stripes: Windows' decoder hands them out packed 4:2:2 whatever is asked for, and the converter read that as
/// 4:2:0. The fixtures are made with ffmpeg: left half red, right half blue, 128 x 96, 1 s.
/// </summary>
public sealed class VideoChromaTests
{
    [Theory]
    [InlineData("hevc-422-10bit.mov", 10, 9)]
    [InlineData("hevc-422-8bit.mov", 8, 1)]
    public void The_header_says_a_movie_is_HEVC_4_2_2_and_its_bit_depth(string name, int bitDepth, int matrix)
    {
        using var stream = File.OpenRead(VideoFixture(name));

        var format = QuickTimeKeyFrames.HevcFormatOf(stream);

        Assert.Equal(new QuickTimeKeyFrames.HevcFormat(2, bitDepth, matrix), format);
    }

    [Fact]
    public void Movies_that_are_not_HEVC_have_no_HEVC_format()
    {
        using var stream = File.OpenRead(VideoFixture("rotated-h264.mov"));

        Assert.Null(QuickTimeKeyFrames.HevcFormatOf(stream));
    }

    [Theory]
    [InlineData("hevc-422-10bit.mov")]
    [InlineData("hevc-422-8bit.mov")]
    public void A_4_2_2_movie_gives_its_real_picture_from_the_file_and_from_its_key_frames(string name)
    {
        var frames = DefaultVideoFrameSource.Create();
        if (frames is null || !frames.IsAvailable)
        {
            return; // no Media Foundation on this machine
        }

        var path = VideoFixture(name);
        var fromFile = frames.GrabFrame(path, 256, CancellationToken.None);
        if (fromFile.ErrorCategory == ThumbnailErrorCategories.DecoderUnavailable)
        {
            return; // no HEVC decoder (the HEVC Video Extensions) on this machine
        }

        using var stream = File.OpenRead(path);
        var keyFrames = QuickTimeKeyFrames.TryRead(stream);
        Assert.NotNull(keyFrames);
        var fromKeyFrames = frames.GrabKeyFrames(keyFrames!.Movie, keyFrames.RotationDegrees, CancellationToken.None);

        foreach (var frame in new[] { fromFile.Frame, fromKeyFrames.Frame })
        {
            Assert.NotNull(frame);
            Assert.Equal((128, 96), (frame!.Width, frame.Height));
            var (leftRed, leftGreen, leftBlue) = Pixel(frame, 24, 48);
            var (rightRed, rightGreen, rightBlue) = Pixel(frame, 104, 48);
            // 0xD02010 and 0x1030D0, give or take the encoder: clearly red and clearly blue, not noise.
            Assert.InRange(leftRed, 170, 240);
            Assert.InRange(leftGreen, 0, 70);
            Assert.InRange(leftBlue, 0, 60);
            Assert.InRange(rightRed, 0, 60);
            Assert.InRange(rightGreen, 10, 90);
            Assert.InRange(rightBlue, 170, 240);
            Assert.True(Roughness(frame) < 3, $"the picture is noise: {Roughness(frame):0.0}");
        }
    }

    [Fact]
    public async Task Thumbnails_made_before_the_fix_for_HEVC_4_2_2_movies_are_made_again_once_and_the_others_kept()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            File.Copy(VideoFixture("hevc-422-10bit.mov"), Path.Combine(root, "LOG_0001.MOV"));
            File.Copy(VideoFixture("rotated-h264.mov"), Path.Combine(root, "IMG_0002.MOV"));
        });
        var log = await fixture.AssetIdAsync("LOG_0001.MOV");
        var plain = await fixture.AssetIdAsync("IMG_0002.MOV");
        foreach (var id in new[] { log, plain })
        {
            // As a build before T106 left them: both thumbnails made.
            await ExecuteAsync(fixture.Paths, $"INSERT OR IGNORE INTO thumbnail_status (asset_id, updated_at_utc) VALUES ('{id}', '2026-11-04T00:00:00Z');");
            await ExecuteAsync(fixture.Paths, $"UPDATE thumbnail_status SET small_status = 'Completed', medium_status = 'Completed', small_path = 'x', small_fingerprint = 'f' WHERE asset_id = '{id}';");
        }

        Assert.Equal(1, await HevcFourTwoTwoRecheck.RunAsync(fixture.Paths));

        Assert.Equal("Pending", await TextAsync(fixture.Paths, $"SELECT small_status FROM thumbnail_status WHERE asset_id = '{log}';"));
        Assert.Equal("Pending", await TextAsync(fixture.Paths, $"SELECT medium_status FROM thumbnail_status WHERE asset_id = '{log}';"));
        Assert.Equal("Completed", await TextAsync(fixture.Paths, $"SELECT small_status FROM thumbnail_status WHERE asset_id = '{plain}';"));
        Assert.True(File.Exists(Path.Combine(fixture.Paths.ThumbnailCache, HevcFourTwoTwoRecheck.DoneFileName)));

        // Done once: made again with the fix, the thumbnail is not sent back at the next opening.
        await ExecuteAsync(fixture.Paths, $"UPDATE thumbnail_status SET small_status = 'Completed', medium_status = 'Completed' WHERE asset_id = '{log}';");
        Assert.Equal(0, await HevcFourTwoTwoRecheck.RunAsync(fixture.Paths));
        Assert.Equal("Completed", await TextAsync(fixture.Paths, $"SELECT small_status FROM thumbnail_status WHERE asset_id = '{log}';"));
    }

    [Fact]
    public async Task The_check_is_tried_again_at_the_next_opening_while_a_movie_cannot_be_read()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => File.Copy(VideoFixture("hevc-422-10bit.mov"), Path.Combine(root, "LOG_0001.MOV")));
        var log = await fixture.AssetIdAsync("LOG_0001.MOV");
        await ExecuteAsync(fixture.Paths, $"INSERT OR IGNORE INTO thumbnail_status (asset_id, updated_at_utc) VALUES ('{log}', '2026-11-04T00:00:00Z');");
        await ExecuteAsync(fixture.Paths, $"UPDATE thumbnail_status SET small_status = 'Completed' WHERE asset_id = '{log}';");
        var movie = Path.Combine(fixture.SourceRoot, "LOG_0001.MOV");
        using (new FileStream(movie, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(0, await HevcFourTwoTwoRecheck.RunAsync(fixture.Paths));
        }

        Assert.False(File.Exists(Path.Combine(fixture.Paths.ThumbnailCache, HevcFourTwoTwoRecheck.DoneFileName)));
        Assert.Equal(1, await HevcFourTwoTwoRecheck.RunAsync(fixture.Paths));
    }

    private static async Task<string> TextAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }

    private static async Task ExecuteAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static (int Red, int Green, int Blue) Pixel(DecodedFrame frame, int x, int y)
    {
        var index = ((y * frame.Width) + x) * 4;
        return (frame.Bgra[index + 2], frame.Bgra[index + 1], frame.Bgra[index]);
    }

    /// <summary>The mean difference in green between neighbours: two flat halves give almost 0, noise tens.</summary>
    private static double Roughness(DecodedFrame frame)
    {
        long total = 0;
        var count = 0;
        for (var y = 0; y < frame.Height; y++)
        {
            for (var x = 0; x + 1 < frame.Width; x++)
            {
                var index = ((y * frame.Width) + x) * 4;
                total += Math.Abs(frame.Bgra[index + 1] - frame.Bgra[index + 5]);
                count++;
            }
        }

        return total / (double)count;
    }

    private static string VideoFixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Video", name);
}
