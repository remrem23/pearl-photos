using System.Buffers.Binary;
using System.Text;
using PearlPhotos.Media;

namespace PearlPhotos.Tests;

public sealed class VideoRotationTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void Track_header_matrix_gives_the_display_rotation(int degrees)
    {
        var path = Path.Combine(Path.GetTempPath(), $"pearl-rotation-{Guid.NewGuid():N}.mov");
        try
        {
            File.WriteAllBytes(path, WithRotation(File.ReadAllBytes(LivePhotoFixtures.Fixture("live-motion.mov")), degrees));

            Assert.Equal(degrees, QuickTimeVideoRotation.ReadRotationDegrees(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Unreadable_or_missing_movie_reports_no_rotation()
    {
        var path = Path.Combine(Path.GetTempPath(), $"pearl-rotation-{Guid.NewGuid():N}.mov");
        Assert.Equal(0, QuickTimeVideoRotation.ReadRotationDegrees(path));
        try
        {
            File.WriteAllBytes(path, Encoding.ASCII.GetBytes("not a movie at all"));
            Assert.Equal(0, QuickTimeVideoRotation.ReadRotationDegrees(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Writes an iPhone-style rotation matrix into every track header, as a portrait iPhone movie has.</summary>
    internal static byte[] WithRotation(byte[] movie, int degrees)
    {
        var radians = degrees * Math.PI / 180;
        var cos = (int)Math.Round(Math.Cos(radians)) * 65536;
        var sin = (int)Math.Round(Math.Sin(radians)) * 65536;
        var copy = (byte[])movie.Clone();
        var tag = Encoding.ASCII.GetBytes("tkhd");
        var found = 0;
        for (var index = copy.AsSpan().IndexOf(tag); index >= 0;)
        {
            var body = index + 4;
            var matrix = body + (copy[body] == 1 ? 52 : 40);
            BinaryPrimitives.WriteInt32BigEndian(copy.AsSpan(matrix), cos);
            BinaryPrimitives.WriteInt32BigEndian(copy.AsSpan(matrix + 4), sin);
            BinaryPrimitives.WriteInt32BigEndian(copy.AsSpan(matrix + 12), -sin);
            BinaryPrimitives.WriteInt32BigEndian(copy.AsSpan(matrix + 16), cos);
            found++;
            var next = copy.AsSpan(index + 4).IndexOf(tag);
            index = next < 0 ? -1 : index + 4 + next;
        }

        Assert.True(found > 0, "fixture has no track header");
        return copy;
    }
}
