using PearlPhotos.Core;
using PearlPhotos.Media.Similar;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>T158: series and copies from fingerprints, the limits that keep groups from chaining, and what is left out.</summary>
public sealed class SimilarGrouperTests
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);

    /// <summary>A fingerprint <paramref name="bits"/> bits away from <paramref name="from"/> (the lowest bits flipped).</summary>
    private static PerceptualFingerprint Near(PerceptualFingerprint from, int dBits, int pBits)
        => new(from.DHash ^ Mask(dBits), from.PHash ^ Mask(pBits));

    private static ulong Mask(int bits) => bits >= 64 ? ulong.MaxValue : (1UL << bits) - 1;

    private static readonly PerceptualFingerprint Base = new(0x0F0F_3355_AAAA_5A5AUL, 0x1234_5678_9ABC_DEF0UL);

    private static readonly PerceptualFingerprint Other = new(~0x0F0F_3355_AAAA_5A5AUL, ~0x1234_5678_9ABC_DEF0UL);

    private static SimilarCandidate Photo(string id, double seconds, PerceptualFingerprint print, string? camera = "Apple iPhone 15 Pro", string? sha = null, int width = 4032, int height = 3024, DateTimeOffset? at = null)
    {
        var taken = (at ?? Noon).AddSeconds(seconds);
        return new SimilarCandidate(id, taken, taken.ToString("yyyy-MM"), camera, width, height, print, sha ?? id);
    }

    [Fact]
    public void Frames_of_one_camera_seconds_apart_make_a_series_and_a_gap_or_a_new_scene_ends_it()
    {
        var groups = SimilarGrouper.Find(
        [
            Photo("a", 0, Base),
            Photo("b", 1.5, Near(Base, 10, 12)),
            Photo("c", 3.5, Near(Base, 14, 18)),
            // 10 s later and not close: a new picture.
            Photo("d", 13.5, Near(Base, 30, 30)),
            // Another camera at the same second: never in its series.
            Photo("e", 1, Near(Base, 2, 2), camera: "Canon EOS R6"),
        ]);

        var series = Assert.Single(groups);
        Assert.Equal(SimilarGroupKind.Series, series.Kind);
        Assert.Equal(["a", "b", "c"], series.AssetIds);
        Assert.Equal("series:a", series.GroupId);
        Assert.Equal("2026-11", series.MonthKey);
    }

    [Fact]
    public void Up_to_a_minute_apart_only_when_both_hashes_are_close()
    {
        var groups = SimilarGrouper.Find(
        [
            Photo("a", 0, Base),
            Photo("b", 40, Near(Base, 8, 8)),
            Photo("c", 90, Near(Base, 8, 8)),
            Photo("x", 300, Base),
            Photo("y", 340, Near(Base, 16, 8)),
        ]);

        Assert.Equal(["a", "b", "c"], Assert.Single(groups).AssetIds);
    }

    [Fact]
    public void A_series_is_held_to_its_anchor_so_a_slow_pan_never_chains_into_one_long_group()
    {
        // Each frame 2 s after the one before, each a little further from the first: close to its neighbour, far from the anchor.
        var frames = Enumerable.Range(0, 12).Select(index => Photo($"f{index:00}", index * 2, Near(Base, index * 3, index * 3))).ToList();
        var groups = SimilarGrouper.Find(frames);
        Assert.True(groups.Count >= 2);
        Assert.All(groups, group => Assert.True(group.AssetIds.Count <= 7));

        // Nor longer than its span: a burst every 2 s for 10 minutes is cut every 3 minutes.
        var lengthy = Enumerable.Range(0, 300).Select(index => Photo($"l{index:000}", index * 2, Base)).ToList();
        Assert.All(SimilarGrouper.Find(lengthy), group => Assert.True(group.AssetIds.Count <= SimilarThresholds.Default.MaxGroupSize));
    }

    [Fact]
    public void Copies_are_found_across_the_library_and_belong_to_the_month_of_the_earliest()
    {
        var march = new DateTimeOffset(2025, 3, 2, 9, 0, 0, TimeSpan.Zero);
        var groups = SimilarGrouper.Find(
        [
            Photo("original", 0, Base, at: march),
            // A messenger's copy two months later, its camera gone, smaller.
            Photo("whatsapp", 0, Near(Base, 3, 2), camera: null, width: 1600, height: 1200, at: march.AddMonths(2)),
            // A copy cut to another shape is not the same picture here.
            Photo("square", 0, Near(Base, 1, 1), camera: null, width: 1200, height: 1200, at: march.AddMonths(3)),
            // Only one hash agrees: not a copy.
            Photo("half", 0, new PerceptualFingerprint(Base.DHash ^ Mask(20), Base.PHash ^ Mask(1)), camera: null, at: march.AddMonths(4)),
            // The same file byte for byte: Duplicates', not here.
            Photo("same-file", 0, Base, camera: null, sha: "original", at: march.AddMonths(5)),
            Photo("unrelated", 0, Other, camera: null, at: march.AddMonths(1)),
        ]);

        var copy = Assert.Single(groups);
        Assert.Equal(SimilarGroupKind.Copy, copy.Kind);
        Assert.Equal(["original", "whatsapp"], copy.AssetIds);
        Assert.Equal("2025-03", copy.MonthKey);
    }

    [Fact]
    public void Frames_kept_apart_never_meet_in_a_group_again()
    {
        var frames = new[] { Photo("a", 0, Base), Photo("b", 1, Near(Base, 4, 4)), Photo("c", 2, Near(Base, 6, 6)) };
        // "These are different" for the whole group: every pair apart.
        var different = new HashSet<string> { SimilarPhotoStore.PairKey("a", "b"), SimilarPhotoStore.PairKey("a", "c"), SimilarPhotoStore.PairKey("b", "c") };
        Assert.Empty(SimilarGrouper.Find(frames, (x, y) => different.Contains(SimilarPhotoStore.PairKey(x, y))));

        // "Remove this frame": b apart from the others; a and c stay a series.
        var removed = new HashSet<string> { SimilarPhotoStore.PairKey("b", "a"), SimilarPhotoStore.PairKey("b", "c") };
        Assert.Equal(["a", "c"], Assert.Single(SimilarGrouper.Find(frames, (x, y) => removed.Contains(SimilarPhotoStore.PairKey(x, y)))).AssetIds);
    }

    [Fact]
    public void A_copy_of_a_series_frame_goes_into_the_series_right_after_its_frame_every_copy_of_it()
    {
        // T162: b's copies (a messenger's a month later, one saved again) join a's series after b; c's copy too.
        var c = Near(Base, 12, 12);
        var groups = SimilarGrouper.Find(
        [
            Photo("a", 0, Base),
            Photo("b", 1, Near(Base, 6, 6)),
            Photo("c", 2, c),
            Photo("whatsapp-of-b", 0, Near(Base, 7, 7), camera: null, width: 1600, height: 1200, at: Noon.AddMonths(1)),
            Photo("resaved-of-b", 0, Near(Base, 6, 5), camera: null, at: Noon.AddMonths(2)),
            Photo("copy-of-c", 0, new PerceptualFingerprint(c.DHash ^ (1UL << 40), c.PHash), camera: null, at: Noon.AddDays(3)),
            // A copy cut to a square is not a copy, and a copy of a picture in no series makes its own copy group.
            Photo("square-of-b", 0, Near(Base, 6, 6), camera: null, width: 1200, height: 1200, at: Noon.AddMonths(3)),
            Photo("lone", 0, Other, camera: null, at: Noon.AddMonths(-2)),
            Photo("copy-of-lone", 0, Near(Other, 2, 2), camera: null, at: Noon.AddMonths(-1)),
        ]);

        Assert.Equal(2, groups.Count);
        var series = groups.Single(group => group.Kind == SimilarGroupKind.Series);
        Assert.Equal(["a", "b", "whatsapp-of-b", "resaved-of-b", "c", "copy-of-c"], series.AssetIds);
        Assert.Equal("b", series.CopyOfFrame("whatsapp-of-b"));
        Assert.Equal("b", series.CopyOfFrame("resaved-of-b"));
        Assert.Equal("c", series.CopyOfFrame("copy-of-c"));
        Assert.Null(series.CopyOfFrame("a"));
        Assert.Equal("2026-11", series.MonthKey);
        var copies = groups.Single(group => group.Kind == SimilarGroupKind.Copy);
        Assert.Equal(["lone", "copy-of-lone"], copies.AssetIds);
    }

    [Fact]
    public void A_copy_taken_out_of_a_series_does_not_come_back_into_it()
    {
        var frames = new[]
        {
            Photo("a", 0, Base),
            Photo("b", 1, Near(Base, 4, 4)),
            Photo("whatsapp-of-b", 0, Near(Base, 5, 5), camera: null, at: Noon.AddMonths(1)),
        };
        // "Remove this frame" on the copy: it is kept apart from every frame of that series.
        var removed = new HashSet<string> { SimilarPhotoStore.PairKey("whatsapp-of-b", "a"), SimilarPhotoStore.PairKey("whatsapp-of-b", "b") };
        var groups = SimilarGrouper.Find(frames, (x, y) => removed.Contains(SimilarPhotoStore.PairKey(x, y)));
        Assert.Equal(["a", "b"], Assert.Single(groups).AssetIds);
        Assert.Null(groups[0].CopyOf);
    }

    // What is left out ---------------------------------------------------------------------------------------------------

    private static SimilarSourceRow Row(string id, string ext = ".jpg", string type = "Photo", string? make = "Apple", int w = 4032, int h = 3024, string? name = null, DateTimeOffset? taken = null)
        => new(id, type, ext, name ?? id + ext, taken ?? Noon, taken ?? Noon, make, make is null ? null : "iPhone 15 Pro", w, h, null, "Completed", "Cache/x.jpg", "k", null);

    [Fact]
    public void Videos_screenshots_documents_panoramas_and_a_RAW_beside_its_JPEG_are_left_out()
    {
        Assert.Equal(SimilarExclusions.Video, SimilarExclusions.Reason(Row("v", ".mov", type: "Video")));
        Assert.Equal(SimilarExclusions.Screenshot, SimilarExclusions.Reason(Row("s", ".png", make: null, w: 1179, h: 2556)));
        Assert.Equal(SimilarExclusions.Screenshot, SimilarExclusions.Reason(Row("doc", ".png", make: null, w: 2480, h: 3508)));
        Assert.Equal(SimilarExclusions.Screenshot, SimilarExclusions.Reason(Row("jpeg-shot", ".jpg", make: null, w: 1290, h: 2796)));
        Assert.Equal(SimilarExclusions.Panorama, SimilarExclusions.Reason(Row("p", w: 16000, h: 4000)));

        // A messenger's copy has no camera either, but is neither a PNG nor a screen's size: it takes part.
        Assert.Null(SimilarExclusions.Reason(Row("whatsapp", make: null, w: 1600, h: 1200)));
        // A camera's PNG takes part.
        Assert.Null(SimilarExclusions.Reason(Row("camera-png", ".png")));

        var rows = new[]
        {
            Row("jpeg", name: "DSC_0001.JPG"),
            Row("raw", ".nef", name: "DSC_0001.NEF", taken: Noon.AddSeconds(1)),
            Row("lone-raw", ".nef", name: "DSC_0002.NEF"),
        };
        var raws = SimilarExclusions.FindRawBesideJpeg(rows);
        Assert.Equal(SimilarExclusions.RawBesideJpeg, SimilarExclusions.Reason(rows[1], raws));
        Assert.Null(SimilarExclusions.Reason(rows[0], raws));
        Assert.Null(SimilarExclusions.Reason(rows[2], raws));
    }
}
