using ImageMagick;
using ImageMagick.Drawing;
using PearlPhotos.Core;
using PearlPhotos.Media.Similar;
using PearlPhotos.Workers;
using Xunit.Abstractions;

namespace PearlPhotos.Tests;

/// <summary>
/// T187: a photo sent through a messenger (smaller, compressed harder, the camera's details sometimes kept, the time zone
/// lost) is found as a copy of its original. The six pairs of T184's synthetic library, as Pearl fingerprinted them, and a
/// real original + resized recompressed copy made here.
/// </summary>
public sealed class SimilarMessengerCopyTests(ITestOutputHelper output)
{
    /// <summary>T184's "Telegram Desktop" copies and their originals: camera, time, size and fingerprints as in its catalog.</summary>
    private static readonly (string Camera, string Taken, int W, int H, ulong D, ulong P, string CopyTaken, int CW, int CH, ulong CD, ulong CP)[] T184Pairs =
    [
        ("SONY ILCE-6000", "2014-01-20T18:10:15Z", 1200, 1600, 0xCB8F0FCC75674717UL, 0xA7B3A8899BABA838UL, "2014-01-20T20:10:15Z", 720, 960, 0xCF8F8FCC26674317UL, 0xA7B3A8899BABA838UL),
        ("Canon Canon EOS 600D", "2014-01-10T23:16:07Z", 1200, 1600, 0x4CF8783131719688UL, 0x9AB5C5A95AA546CAUL, "2014-01-11T01:16:07Z", 720, 960, 0x59587835317946D0UL, 0x9AB5C5A95AA546CAUL),
        ("NIKON CORPORATION NIKON D5300", "2014-02-18T14:54:37Z", 1600, 1200, 0x84938A8787E3E7E2UL, 0xE4B08E279CE79964UL, "2014-02-18T20:54:37Z", 960, 720, 0x2D959B86876BE7E2UL, 0xE6B08E279CE79960UL),
        ("samsung SM-G960F", "2014-03-20T00:38:00Z", 1200, 1600, 0x1331F3F3F3A50B43UL, 0xC91877366E4E6991UL, "2014-03-20T01:38:00Z", 720, 960, 0x0371F3F3F3A63243UL, 0xC91877366E4E6991UL),
        ("Xiaomi Redmi Note 8 Pro", "2014-03-29T14:32:07Z", 1200, 1600, 0x0E964E090E830B9EUL, 0xF12734E38A0AC3F6UL, "2014-03-29T16:32:07Z", 720, 960, 0x8E96CE290409099AUL, 0xF12734E38A0AC776UL),
        ("NIKON CORPORATION NIKON D5300", "2014-04-18T00:21:22Z", 1600, 1200, 0x271F8336724E0E9EUL, 0xB78D278F1C72C868UL, "2014-04-18T01:21:22Z", 960, 720, 0x271F8336614D8D9EUL, 0xB78D278F9C72C068UL),
    ];

    private static SimilarCandidate Candidate(string id, string camera, DateTimeOffset taken, int w, int h, ulong d, ulong p)
        => new(id, taken, taken.ToString("yyyy-MM"), camera, w, h, new PerceptualFingerprint(d, p), id);

    [Fact]
    public void The_six_Telegram_copies_of_T184_are_copies_of_their_originals()
    {
        var candidates = new List<SimilarCandidate>();
        for (var index = 0; index < T184Pairs.Length; index++)
        {
            var pair = T184Pairs[index];
            var original = Candidate($"original-{index}", pair.Camera, DateTimeOffset.Parse(pair.Taken), pair.W, pair.H, pair.D, pair.P);
            var copy = Candidate($"telegram-{index}", pair.Camera, DateTimeOffset.Parse(pair.CopyTaken), pair.CW, pair.CH, pair.CD, pair.CP);
            output.WriteLine($"{pair.Camera}: dHash {original.Fingerprint.DDistance(copy.Fingerprint)}, pHash {original.Fingerprint.PDistance(copy.Fingerprint)}, {(copy.TakenUtc - original.TakenUtc)!.Value.TotalHours:0} h apart");
            candidates.Add(original);
            candidates.Add(copy);
        }

        var groups = SimilarGrouper.Find(candidates);
        Assert.Equal(6, groups.Count);
        Assert.All(groups, group =>
        {
            Assert.Equal(SimilarGroupKind.Copy, group.Kind);
            Assert.Equal(2, group.AssetIds.Count);
            Assert.Equal(group.AssetIds[0].Replace("original", "telegram"), group.AssetIds[1]);
        });
    }

    private static readonly DateTimeOffset Noon = new(2026, 6, 6, 12, 0, 0, TimeSpan.Zero);
    private static readonly PerceptualFingerprint Base = new(0x0F0F_3355_AAAA_5A5AUL, 0x1234_5678_9ABC_DEF0UL);

    private static PerceptualFingerprint Off(int d, int p) => new(Base.DHash ^ ((1UL << d) - 1), Base.PHash ^ ((1UL << p) - 1));

    [Fact]
    public void Only_the_same_moment_counts_for_one_camera_and_a_burst_s_frames_stay_frames()
    {
        const string camera = "Apple iPhone 15 Pro";
        // Its time zone lost: whole hours (or 30 or 45 minutes) apart is the same moment.
        Assert.True(SimilarGrouper.IsSameMoment(Noon, Noon.AddHours(3)));
        Assert.True(SimilarGrouper.IsSameMoment(Noon, Noon.AddHours(-5).AddMinutes(-30).AddSeconds(1)));
        Assert.False(SimilarGrouper.IsSameMoment(Noon, Noon.AddHours(3).AddMinutes(7)));
        Assert.False(SimilarGrouper.IsSameMoment(Noon, Noon.AddHours(15)));

        var groups = SimilarGrouper.Find(
        [
            // A burst: same camera, same size, a second apart, nearly the same picture: frames of a series.
            Candidate("a", camera, Noon, 4032, 3024, Base.DHash, Base.PHash),
            Candidate("b", camera, Noon.AddSeconds(1), 4032, 3024, Off(3, 2).DHash, Off(3, 2).PHash),
            // A re-save of b made the same second, smaller (the camera's details kept): b's copy, not a frame.
            Candidate("b-resaved", camera, Noon.AddSeconds(1), 1600, 1200, Off(9, 3).DHash, Off(9, 3).PHash),
            // The same view three hours and seven minutes later: another shot, not a copy.
            Candidate("later", camera, Noon.AddHours(3).AddMinutes(7), 4032, 3024, Base.DHash, Base.PHash),
            // Another camera at the same second: another photo.
            Candidate("friend", "Samsung SM-S918B", Noon, 4000, 3000, Base.DHash, Base.PHash),
        ]);

        var series = Assert.Single(groups);
        Assert.Equal(SimilarGroupKind.Series, series.Kind);
        Assert.Equal(["a", "b", "b-resaved"], series.AssetIds);
        Assert.Equal("b", series.CopyOfFrame("b-resaved"));
    }

    [Fact]
    public void Unrelated_pictures_never_pass_as_copies_with_the_close_pHash_rule()
    {
        var limits = SimilarThresholds.Default;
        // pHash 22 bits apart is the closest two unrelated scenes came (SimilarThresholdTests); dHash doesn't help them.
        Assert.True(SimilarGrouper.HashesSayCopy(Base, Off(13, 2), limits));
        Assert.False(SimilarGrouper.HashesSayCopy(Base, Off(15, 2), limits));
        Assert.False(SimilarGrouper.HashesSayCopy(Base, Off(8, 4), limits));
        Assert.True(SimilarGrouper.HashesSayCopy(Base, Off(6, 6), limits));
    }

    /// <summary>A soft picture: a gradient and faint large shapes, blurred (a sky, a wall): what flips dHash's bits.</summary>
    private static MagickImage SoftScene(int seed)
    {
        var random = new Random(seed);
        var image = new MagickImage($"gradient:#{random.Next(0x1000000):X6}-#{random.Next(0x1000000):X6}", 1600, 1200);
        var drawables = new Drawables();
        for (var shape = 0; shape < 6; shape++)
        {
            drawables.FillColor(new MagickColor($"#{random.Next(0x1000000):X6}40")).StrokeColor(MagickColors.Transparent)
                .Ellipse(random.Next(1600), random.Next(1200), random.Next(200, 600), random.Next(200, 600), 0, 360);
        }

        drawables.Draw(image);
        image.Blur(0, 12);
        return image;
    }

    [Fact]
    public async Task A_resized_recompressed_copy_keeping_the_camera_and_losing_the_time_zone_is_found_by_the_search()
    {
        await using var library = await SimilarPhotosServiceTests.Library.CreateAsync();
        var taken = new DateTimeOffset(2014, 1, 20, 18, 10, 15, TimeSpan.Zero);
        var pairs = new List<(string Original, string Copy)>();
        for (var seed = 0; seed < 4; seed++)
        {
            using var scene = seed % 2 == 0 ? SoftScene(seed) : SimilarScenes.Scene(100 + seed, 1600, 1200);
            using var telegram = SimilarScenes.Copy(scene, 960, 55);
            var when = taken.AddDays(seed * 3);
            var original = await library.AddAsync(scene, when, camera: "SONY|ILCE-6000", width: 1600, height: 1200);
            // Telegram kept the camera and the time as the clock read it, but not the zone: two hours off.
            var copy = await library.AddAsync(telegram, when.AddHours(2), camera: "SONY|ILCE-6000", width: 960, height: 720);
            pairs.Add((original, copy));
        }

        var service = new SimilarPhotosService(cacheFor: TimeSpan.Zero) { TimeZone = TimeZoneInfo.Utc };
        await service.StartSearchAsync(library.Paths);
        await service.CurrentPass;
        var groups = await service.GetMonthGroupsAsync(library.Paths, "2014-01");
        foreach (var (original, copy) in pairs)
        {
            var group = Assert.Single(groups, group => group.Frames.Any(frame => frame.AssetId == original));
            Assert.Equal(SimilarGroupKind.Copy, group.Kind);
            Assert.Equal([original, copy], group.Frames.Select(frame => frame.AssetId));
        }
    }
}
