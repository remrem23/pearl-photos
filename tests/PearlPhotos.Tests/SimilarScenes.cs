using ImageMagick;
using ImageMagick.Drawing;
using PearlPhotos.Media.Similar;

namespace PearlPhotos.Tests;

/// <summary>
/// T158: synthetic photos for the similar-photos search (never the owner's): a "scene" of soft gradients and shapes,
/// its copies (resized, recompressed) and the frames of a series (moved a little, light changed, noise), turned into
/// 256 px thumbnails as Pearl makes them.
/// </summary>
internal static class SimilarScenes
{
    public static MagickImage Scene(int seed, int width = 1200, int height = 900)
    {
        var random = new Random(seed);
        var image = new MagickImage($"gradient:{Color(random)}-{Color(random)}", (uint)width, (uint)height);
        var drawables = new Drawables();
        for (var shape = 0; shape < 26; shape++)
        {
            var x = random.Next(width);
            var y = random.Next(height);
            var size = random.Next(width / 20, width / 4);
            drawables.FillColor(new MagickColor(Color(random))).StrokeColor(MagickColors.Transparent);
            if (random.Next(2) == 0)
            {
                drawables.Ellipse(x, y, size, size * (0.5 + random.NextDouble()), 0, 360);
            }
            else
            {
                drawables.Rectangle(x, y, x + size, y + size * (0.4 + random.NextDouble()));
            }
        }

        drawables.Draw(image);
        image.Blur(0, 1.5);
        return image;
    }

    /// <summary>The scene saved again: another size and JPEG quality (a messenger's copy, a re-save).</summary>
    public static MagickImage Copy(MagickImage scene, int longSide, uint quality)
    {
        var copy = (MagickImage)scene.Clone();
        copy.Resize(new MagickGeometry((uint)longSide, (uint)longSide));
        copy.Quality = quality;
        var bytes = copy.ToByteArray(MagickFormat.Jpeg);
        copy.Dispose();
        return new MagickImage(bytes);
    }

    /// <summary>The next frame of a series: the camera moved by <paramref name="shift"/> of the width, light a little different, noise.</summary>
    public static MagickImage Frame(MagickImage scene, int seed, double shift, double light = 0.04)
    {
        var random = new Random(seed);
        var frame = (MagickImage)scene.Clone();
        var dx = (int)Math.Round(scene.Width * shift * (random.Next(2) == 0 ? -1 : 1));
        var dy = (int)Math.Round(scene.Height * shift * 0.5 * (random.Next(2) == 0 ? -1 : 1));
        frame.Roll(dx, dy);
        frame.BrightnessContrast(new Percentage((random.NextDouble() * 2 - 1) * light * 100), new Percentage(0));
        frame.AddNoise(NoiseType.Gaussian, 0.3);
        return frame;
    }

    /// <summary>Pearl's small thumbnail of a picture (256 px long side, JPEG), and its fingerprints.</summary>
    public static PerceptualFingerprint Fingerprint(MagickImage picture, string folder, string name)
    {
        var path = Thumbnail(picture, folder, name);
        return PhotoFingerprints.FromFile(path);
    }

    public static string Thumbnail(MagickImage picture, string folder, string name)
    {
        using var thumbnail = (MagickImage)picture.Clone();
        thumbnail.Resize(new MagickGeometry(256, 256));
        thumbnail.Quality = 82;
        var path = Path.Combine(folder, name + ".jpg");
        thumbnail.Write(path, MagickFormat.Jpeg);
        return path;
    }

    private static string Color(Random random) => $"#{random.Next(0x1000000):X6}";
}
