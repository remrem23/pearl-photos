namespace PearlPhotos.Media.Mpeg2;

/// <summary>
/// The 8 x 8 inverse DCT of MPEG-2, separable, in double precision (well within IEEE 1180), rounded and saturated to
/// -256..255. Rows that are all zero are skipped; a block with only its DC term is filled at once.
/// </summary>
internal static class Mpeg2Idct
{
    private static readonly double[] Basis = BuildBasis();

    [ThreadStatic]
    private static double[]? temporary;

    private static double[] BuildBasis()
    {
        // Basis[u * 8 + x] = c(u) / 2 * cos((2x + 1) u pi / 16)
        var basis = new double[64];
        for (var u = 0; u < 8; u++)
        {
            var c = u == 0 ? Math.Sqrt(0.5) : 1.0;
            for (var x = 0; x < 8; x++)
            {
                basis[(u * 8) + x] = c / 2 * Math.Cos((((2 * x) + 1) * u * Math.PI) / 16);
            }
        }

        return basis;
    }

    public static void Transform(short[] block)
    {
        var onlyDc = true;
        for (var index = 1; index < 64; index++)
        {
            if (block[index] != 0)
            {
                onlyDc = false;
                break;
            }
        }

        if (onlyDc)
        {
            // f = F[0][0] * c(0)^2 / 4 = F / 8
            var value = Saturate(block[0] / 8.0);
            Array.Fill(block, (short)value);
            return;
        }

        var tmp = temporary ??= new double[64];
        // Rows: tmp[v][x] = sum_u F[v][u] * Basis[u][x]
        for (var v = 0; v < 8; v++)
        {
            var row = v * 8;
            var any = false;
            for (var u = 0; u < 8; u++)
            {
                if (block[row + u] != 0)
                {
                    any = true;
                    break;
                }
            }

            if (!any)
            {
                Array.Clear(tmp, row, 8);
                continue;
            }

            for (var x = 0; x < 8; x++)
            {
                double sum = 0;
                for (var u = 0; u < 8; u++)
                {
                    sum += block[row + u] * Basis[(u * 8) + x];
                }

                tmp[row + x] = sum;
            }
        }

        // Columns: f[y][x] = sum_v Basis[v][y] * tmp[v][x]
        for (var x = 0; x < 8; x++)
        {
            for (var y = 0; y < 8; y++)
            {
                double sum = 0;
                for (var v = 0; v < 8; v++)
                {
                    sum += Basis[(v * 8) + y] * tmp[(v * 8) + x];
                }

                block[(y * 8) + x] = (short)Saturate(sum);
            }
        }
    }

    private static int Saturate(double value) => Math.Clamp((int)Math.Round(value, MidpointRounding.AwayFromZero), -256, 255);
}
