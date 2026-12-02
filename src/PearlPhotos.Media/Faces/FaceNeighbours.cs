using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace PearlPhotos.Media.Faces;

/// <summary>
/// T205: for every face, the faces at least so close, the closest first (at most a few dozen). All pairs are compared:
/// fingerprints are packed eight faces to a block, so one pass over a face's 128 numbers gives eight similarities at once
/// (AVX2 and FMA where the processor has them), on all cores. 150,000 faces: about 2·10^10 pairs.
/// </summary>
public static class FaceNeighbours
{
    private const int Dim = FaceVectors.Length;
    private const int Lanes = 8;

    /// <param name="vectors">The faces' fingerprints one after another (<paramref name="count"/> × 128).</param>
    /// <returns>For each face, (other face, similarity) at least <paramref name="threshold"/>, closest first, itself left out.</returns>
    public static (int Row, float Similarity)[][] Find(float[] vectors, int count, float threshold, int keep, CancellationToken ct = default)
    {
        var blocks = (count + Lanes - 1) / Lanes;
        // Block b, dimension d, lane l: face b*8+l's number d (zeros past the end).
        var packed = new float[blocks * Dim * Lanes];
        for (var face = 0; face < count; face++)
        {
            var block = face / Lanes;
            var lane = face % Lanes;
            for (var d = 0; d < Dim; d++)
            {
                packed[(block * Dim + d) * Lanes + lane] = vectors[face * Dim + d];
            }
        }

        var result = new (int, float)[count][];
        var rowGroups = (count + 3) / 4;
        Parallel.For(0, rowGroups, new ParallelOptions { CancellationToken = ct }, () => new Found(4, keep), (rowGroup, _, found) =>
        {
            var first = rowGroup * 4;
            var rows = Math.Min(4, count - first);
            found.Reset(rows);
            Span<float> scores = stackalloc float[4 * Lanes];
            for (var block = 0; block < blocks; block++)
            {
                Similarities(vectors, first, rows, packed, block, scores);
                var baseFace = block * Lanes;
                var lanes = Math.Min(Lanes, count - baseFace);
                for (var r = 0; r < rows; r++)
                {
                    for (var lane = 0; lane < lanes; lane++)
                    {
                        var similarity = scores[r * Lanes + lane];
                        if (similarity >= threshold && baseFace + lane != first + r)
                        {
                            found.Add(r, baseFace + lane, similarity);
                        }
                    }
                }
            }

            for (var r = 0; r < rows; r++)
            {
                result[first + r] = found.Take(r);
            }

            return found;
        }, _ => { });
        return result;
    }

    /// <summary>The similarities of up to four faces (rows) with the eight faces of one block.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe void Similarities(float[] vectors, int first, int rows, float[] packed, int block, Span<float> scores)
    {
        if (Fma.IsSupported && Avx.IsSupported)
        {
            fixed (float* a = vectors, b = packed)
            {
                var row0 = a + first * Dim;
                var row1 = a + (first + Math.Min(1, rows - 1)) * Dim;
                var row2 = a + (first + Math.Min(2, rows - 1)) * Dim;
                var row3 = a + (first + Math.Min(3, rows - 1)) * Dim;
                var column = b + block * Dim * Lanes;
                Vector256<float> s0 = Vector256<float>.Zero, s1 = s0, s2 = s0, s3 = s0;
                for (var d = 0; d < Dim; d++)
                {
                    var values = Avx.LoadVector256(column + d * Lanes);
                    s0 = Fma.MultiplyAdd(Vector256.Create(row0[d]), values, s0);
                    s1 = Fma.MultiplyAdd(Vector256.Create(row1[d]), values, s1);
                    s2 = Fma.MultiplyAdd(Vector256.Create(row2[d]), values, s2);
                    s3 = Fma.MultiplyAdd(Vector256.Create(row3[d]), values, s3);
                }

                fixed (float* output = scores)
                {
                    Avx.Store(output, s0);
                    Avx.Store(output + Lanes, s1);
                    Avx.Store(output + 2 * Lanes, s2);
                    Avx.Store(output + 3 * Lanes, s3);
                }
            }

            return;
        }

        for (var r = 0; r < rows; r++)
        {
            for (var lane = 0; lane < Lanes; lane++)
            {
                float sum = 0;
                for (var d = 0; d < Dim; d++)
                {
                    sum += vectors[(first + r) * Dim + d] * packed[(block * Dim + d) * Lanes + lane];
                }

                scores[r * Lanes + lane] = sum;
            }
        }
    }

    /// <summary>The closest faces of up to four rows, kept short while the rows are compared.</summary>
    private sealed class Found(int rows, int keep)
    {
        private readonly List<(int Row, float Similarity)>[] lists = Enumerable.Range(0, rows).Select(_ => new List<(int, float)>()).ToArray();
        private readonly float[] floor = new float[rows];

        public void Reset(int count)
        {
            for (var r = 0; r < lists.Length; r++)
            {
                lists[r].Clear();
                floor[r] = float.MinValue;
            }
        }

        public void Add(int r, int row, float similarity)
        {
            if (similarity < floor[r])
            {
                return;
            }

            var list = lists[r];
            list.Add((row, similarity));
            if (list.Count >= keep * 4)
            {
                Trim(list);
                floor[r] = list[^1].Similarity;
            }
        }

        public (int, float)[] Take(int r)
        {
            var list = lists[r];
            Trim(list);
            return list.ToArray();
        }

        private void Trim(List<(int Row, float Similarity)> list)
        {
            list.Sort((x, y) => y.Similarity != x.Similarity ? y.Similarity.CompareTo(x.Similarity) : x.Row.CompareTo(y.Row));
            if (list.Count > keep)
            {
                list.RemoveRange(keep, list.Count - keep);
            }
        }
    }
}
