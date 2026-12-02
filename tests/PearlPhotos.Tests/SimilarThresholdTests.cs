using ImageMagick;
using PearlPhotos.Media.Similar;
using Xunit.Abstractions;

namespace PearlPhotos.Tests;

/// <summary>
/// T158: where the limits come from. Synthetic scenes (made here) as 256 px thumbnails: the distance between a scene and
/// its copies, the frames of a series, and unrelated scenes. The limits in <see cref="SimilarThresholds"/> must keep them apart.
/// </summary>
public sealed class SimilarThresholdTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "Slow")]
    public void Copies_series_frames_and_unrelated_scenes_fall_on_their_sides_of_the_limits()
    {
        const int scenes = 24;
        var folder = Path.Combine(Path.GetTempPath(), $"pearl-t158-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var copies = new List<(int D, int P)>();
            var frames = new Dictionary<double, List<(int D, int P)>>();
            var originals = new List<PerceptualFingerprint>();
            for (var seed = 0; seed < scenes; seed++)
            {
                using var scene = SimilarScenes.Scene(seed);
                var original = SimilarScenes.Fingerprint(scene, folder, $"s{seed}");
                originals.Add(original);
                foreach (var (side, quality) in new[] { (640, 40u), (1080, 60u), (1600, 75u) })
                {
                    using var copy = SimilarScenes.Copy(scene, side, quality);
                    var print = SimilarScenes.Fingerprint(copy, folder, $"s{seed}c{side}");
                    copies.Add((original.DDistance(print), original.PDistance(print)));
                }

                foreach (var shift in new[] { 0.005, 0.01, 0.02, 0.04, 0.08 })
                {
                    using var frame = SimilarScenes.Frame(scene, seed * 31 + (int)(shift * 1000), shift);
                    var print = SimilarScenes.Fingerprint(frame, folder, $"s{seed}f{shift}");
                    (frames.TryGetValue(shift, out var list) ? list : frames[shift] = []).Add((original.DDistance(print), original.PDistance(print)));
                }
            }

            var unrelated = new List<(int D, int P)>();
            for (var a = 0; a < scenes; a++)
            {
                for (var b = a + 1; b < scenes; b++)
                {
                    unrelated.Add((originals[a].DDistance(originals[b]), originals[a].PDistance(originals[b])));
                }
            }

            Report("copies", copies);
            foreach (var (shift, list) in frames)
            {
                Report($"series frame moved {shift:P1}", list);
            }

            Report("unrelated scenes", unrelated);

            var limits = SimilarThresholds.Default;
            // Every copy is a copy.
            Assert.All(copies, pair => Assert.True(pair.D <= limits.CopyMaxD && pair.P <= limits.CopyMaxP, $"copy at {pair}"));
            // No unrelated scene passes as a copy, as a close frame a minute later, nor as a burst frame.
            Assert.All(unrelated, pair => Assert.False((pair.D <= limits.CopyMaxD && pair.P <= limits.CopyMaxP) || (pair.D <= limits.CopyCloseMaxD && pair.P <= limits.CopyCloseMaxP), $"unrelated as a copy at {pair}"));
            Assert.All(unrelated, pair => Assert.False(pair.D <= limits.SeriesCloseMaxD && pair.P <= limits.SeriesCloseMaxP, $"unrelated as close at {pair}"));
            Assert.True(unrelated.Count(pair => pair.P <= limits.SeriesLooseMaxP) <= unrelated.Count / 20, "too many unrelated scenes pass the burst limit");
            // Frames of a burst (the camera moved up to 2 %) are close enough for a series within 3 s.
            foreach (var shift in new[] { 0.005, 0.01, 0.02 })
            {
                Assert.All(frames[shift], pair => Assert.True(pair.P <= limits.SeriesLooseMaxP, $"burst frame moved {shift:P1} at {pair}"));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private void Report(string name, List<(int D, int P)> pairs)
    {
        static string Spread(IEnumerable<int> values)
        {
            var sorted = values.Order().ToList();
            return $"min {sorted[0]}, median {sorted[sorted.Count / 2]}, 95% {sorted[(int)(sorted.Count * 0.95)]}, max {sorted[^1]}";
        }

        output.WriteLine($"{name} ({pairs.Count}): dHash {Spread(pairs.Select(pair => pair.D))}; pHash {Spread(pairs.Select(pair => pair.P))}");
    }
}
