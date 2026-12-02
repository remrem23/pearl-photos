using System.Numerics;
using ImageMagick;

namespace PearlPhotos.Media.Similar;

/// <summary>A picture's two 64-bit fingerprints (T158): dHash (brightness steps) and pHash (low frequencies).</summary>
public readonly record struct PerceptualFingerprint(ulong DHash, ulong PHash)
{
    public int DDistance(PerceptualFingerprint other) => BitOperations.PopCount(DHash ^ other.DHash);

    public int PDistance(PerceptualFingerprint other) => BitOperations.PopCount(PHash ^ other.PHash);
}

/// <summary>
/// T158: fingerprints of a photo from its small thumbnail (256 px JPEG on the SSD; the original is never read). Both come
/// from one 64 × 64 grey picture: dHash compares each of 8 × 9 area-averaged cells with its right neighbour; pHash takes
/// the 32 × 32 picture's DCT and marks which of the 8 × 8 lowest frequencies (DC left out of the median) are above their
/// median. Pearl's own code: no library, nothing to license. <see cref="Algorithm"/> names it, to recompute when it changes.
/// </summary>
public static class PhotoFingerprints
{
    /// <summary>Stored with every fingerprint: a new version makes the search compute them again.</summary>
    public const string Algorithm = "dhash64+phash64/grey64/v1";

    private const int Side = 64;
    private static readonly double[,] Dct = BuildDct(32);

    /// <summary>The fingerprints of an image file (a thumbnail). Throws <see cref="MagickException"/> for one it can't read.</summary>
    public static PerceptualFingerprint FromFile(string path)
    {
        var settings = new MagickReadSettings();
        // A JPEG is decoded straight at a small size (the decoder's own scaling): about a quarter of the work.
        settings.SetDefine(MagickFormat.Jpeg, "size", "64x64");
        using var image = new MagickImage(path, settings);
        image.AutoOrient();
        image.ColorSpace = ColorSpace.Gray;
        image.FilterType = FilterType.Box;
        image.Resize(new MagickGeometry(Side, Side) { IgnoreAspectRatio = true });
        using var pixels = image.GetPixels();
        var values = pixels.ToByteArray(0, 0, Side, Side, "R") ?? throw new MagickCorruptImageErrorException("No pixels.");
        return FromGrey(values);
    }

    /// <summary>The fingerprints of a 64 × 64 grey picture, row by row (0 black, 255 white).</summary>
    public static PerceptualFingerprint FromGrey(ReadOnlySpan<byte> grey)
    {
        if (grey.Length < Side * Side)
        {
            throw new ArgumentException("A 64 × 64 grey picture is needed.", nameof(grey));
        }

        return new PerceptualFingerprint(DHash(grey), PHash(grey));
    }

    private static ulong DHash(ReadOnlySpan<byte> grey)
    {
        // 9 columns × 8 rows of area averages; each row's 8 steps give 8 bits.
        Span<double> cells = stackalloc double[9 * 8];
        for (var row = 0; row < 8; row++)
        {
            var y0 = row * Side / 8;
            var y1 = (row + 1) * Side / 8;
            for (var column = 0; column < 9; column++)
            {
                var x0 = column * Side / 9;
                var x1 = (column + 1) * Side / 9;
                double sum = 0;
                for (var y = y0; y < y1; y++)
                {
                    for (var x = x0; x < x1; x++)
                    {
                        sum += grey[y * Side + x];
                    }
                }

                cells[row * 9 + column] = sum / ((y1 - y0) * (x1 - x0));
            }
        }

        ulong hash = 0;
        for (var row = 0; row < 8; row++)
        {
            for (var column = 0; column < 8; column++)
            {
                hash <<= 1;
                if (cells[row * 9 + column] < cells[row * 9 + column + 1])
                {
                    hash |= 1;
                }
            }
        }

        return hash;
    }

    private static ulong PHash(ReadOnlySpan<byte> grey)
    {
        // 32 × 32 by 2 × 2 averages, then the DCT's 8 × 8 lowest frequencies.
        var small = new double[32, 32];
        for (var y = 0; y < 32; y++)
        {
            for (var x = 0; x < 32; x++)
            {
                small[y, x] = (grey[(2 * y) * Side + 2 * x] + grey[(2 * y) * Side + 2 * x + 1]
                               + grey[(2 * y + 1) * Side + 2 * x] + grey[(2 * y + 1) * Side + 2 * x + 1]) / 4.0;
            }
        }

        // Rows first (only 8 output frequencies are needed), then columns.
        var rows = new double[32, 8];
        for (var y = 0; y < 32; y++)
        {
            for (var u = 0; u < 8; u++)
            {
                double sum = 0;
                for (var x = 0; x < 32; x++)
                {
                    sum += Dct[u, x] * small[y, x];
                }

                rows[y, u] = sum;
            }
        }

        Span<double> coefficients = stackalloc double[64];
        for (var v = 0; v < 8; v++)
        {
            for (var u = 0; u < 8; u++)
            {
                double sum = 0;
                for (var y = 0; y < 32; y++)
                {
                    sum += Dct[v, y] * rows[y, u];
                }

                coefficients[v * 8 + u] = sum;
            }
        }

        Span<double> sorted = stackalloc double[63];
        coefficients[1..].CopyTo(sorted);
        sorted.Sort();
        var median = sorted[31];
        ulong hash = 0;
        for (var index = 0; index < 64; index++)
        {
            hash <<= 1;
            if (coefficients[index] > median)
            {
                hash |= 1;
            }
        }

        return hash;
    }

    private static double[,] BuildDct(int n)
    {
        var table = new double[n, n];
        for (var u = 0; u < n; u++)
        {
            var scale = u == 0 ? Math.Sqrt(1.0 / n) : Math.Sqrt(2.0 / n);
            for (var x = 0; x < n; x++)
            {
                table[u, x] = scale * Math.Cos((2 * x + 1) * u * Math.PI / (2 * n));
            }
        }

        return table;
    }
}
