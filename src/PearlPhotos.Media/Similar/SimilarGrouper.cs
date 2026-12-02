using PearlPhotos.Core;

namespace PearlPhotos.Media.Similar;

/// <summary>A photo that takes part in the search: when, which camera, its shape and fingerprints.</summary>
/// <param name="TakenUtc">Capture time; null: no series for it (copies only).</param>
/// <param name="MonthKey">"2026-11": the month of its capture in local time (or of its file's date when there is none).</param>
public sealed record SimilarCandidate(
    string AssetId,
    DateTimeOffset? TakenUtc,
    string MonthKey,
    string? Camera,
    int? Width,
    int? Height,
    PerceptualFingerprint Fingerprint,
    string? Sha256);

/// <summary>A group found: its kind, its anchor (the frame the others were compared with, the earliest) and its frames by time.</summary>
/// <param name="CopyOf">
/// T162: in a series, the copies of its frames (a messenger's copy, a re-save) and the frame each is a copy of. A copy
/// stands right after its frame in <see cref="AssetIds"/>. Empty for anything else.
/// </param>
public sealed record SimilarFoundGroup(SimilarGroupKind Kind, string AnchorId, string MonthKey, IReadOnlyList<string> AssetIds, IReadOnlyDictionary<string, string>? CopyOf = null)
{
    /// <summary>The frame this asset is a copy of (T162), or null for a frame of its own.</summary>
    public string? CopyOfFrame(string assetId) => CopyOf is { } copies && copies.TryGetValue(assetId, out var frame) ? frame : null;

    /// <summary>Stable while the anchor stays: "series:…" or "copy:…".</summary>
    public string GroupId => $"{(Kind == SimilarGroupKind.Series ? "series" : "copy")}:{AnchorId}";
}

/// <summary>
/// T158's limits, measured on synthetic scenes (SimilarThresholdTests; the report says how). Distances are bits that differ
/// of 64: two unrelated photos differ in about 32 ± 4; the same picture saved again or resized, in 0–4.
/// </summary>
public sealed record SimilarThresholds
{
    /// <summary>A series: the next frame within this many seconds of the one before (a burst, presses in a row).</summary>
    public TimeSpan SeriesGap { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>…and its pHash within this of the anchor's: not an unrelated picture (a turn to another scene).</summary>
    public int SeriesLooseMaxP { get; init; } = 20;

    /// <summary>Up to a minute apart when the pictures are close: both hashes within these.</summary>
    public TimeSpan SeriesCloseGap { get; init; } = TimeSpan.FromSeconds(60);

    public int SeriesCloseMaxD { get; init; } = 12;

    public int SeriesCloseMaxP { get; init; } = 12;

    /// <summary>A series never spans more than this from its anchor, nor more frames than this: groups don't chain on.</summary>
    public TimeSpan SeriesMaxSpan { get; init; } = TimeSpan.FromMinutes(3);

    public int MaxGroupSize { get; init; } = 60;

    /// <summary>A copy: both hashes within these of the anchor (resized, recompressed, a messenger's copy).</summary>
    public int CopyMaxD { get; init; } = 6;

    public int CopyMaxP { get; init; } = 6;

    /// <summary>
    /// T187: or pHash all but the same (within this) and dHash within <see cref="CopyCloseMaxD"/>. Resizing and recompressing
    /// a picture with soft gradients (sky, a wall) flips dHash's bits where neighbouring cells are nearly equal: a messenger's
    /// copy measured 7–13 dHash bits from its original at 0–2 pHash bits. Unrelated pictures are 22 pHash bits apart or more.
    /// </summary>
    public int CopyCloseMaxP { get; init; } = 3;

    public int CopyCloseMaxD { get; init; } = 14;

    /// <summary>…and the same shape: long side over short side within this share.</summary>
    public double CopyShapeTolerance { get; init; } = 0.02;

    public static SimilarThresholds Default { get; } = new();
}

/// <summary>
/// T158: series and copies from the candidates. Every group is built around its anchor (its earliest frame): a frame joins
/// when it is close to the anchor, within the time and size limits, never because it is close to a neighbour that is
/// close to the anchor, so groups don't chain into one long string. A frame is in one group at most; series first. Frames
/// the person kept apart ("these are different", "remove this frame") never meet in a group again.
/// </summary>
public static class SimilarGrouper
{
    public static IReadOnlyList<SimilarFoundGroup> Find(
        IReadOnlyList<SimilarCandidate> candidates,
        Func<string, string, bool>? keptApart = null,
        SimilarThresholds? thresholds = null)
    {
        var limits = thresholds ?? SimilarThresholds.Default;
        var apart = keptApart ?? ((_, _) => false);
        var groups = new List<SimilarFoundGroup>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        // T187: a copy made the same moment (the camera's details kept) is not one of the series' frames: it is put with
        // its frame as a copy, or in a copy group.
        var momentCopies = SameMomentCopies(candidates, limits);
        FindSeries(candidates.Where(candidate => !momentCopies.Contains(candidate.AssetId)).ToList(), apart, limits, groups, used);
        AddCopiesToSeries(candidates, apart, limits, groups, used);
        FindCopies(candidates, apart, limits, groups, used);
        return groups
            .OrderBy(group => group.MonthKey, StringComparer.Ordinal)
            .ThenBy(group => group.AnchorId, StringComparer.Ordinal)
            .ToList();
    }

    private static void FindSeries(
        IReadOnlyList<SimilarCandidate> candidates,
        Func<string, string, bool> apart,
        SimilarThresholds limits,
        List<SimilarFoundGroup> groups,
        HashSet<string> used)
    {
        foreach (var camera in candidates
                     .Where(candidate => candidate.TakenUtc is not null && !string.IsNullOrWhiteSpace(candidate.Camera))
                     .GroupBy(candidate => candidate.Camera!, StringComparer.OrdinalIgnoreCase))
        {
            var frames = camera.OrderBy(candidate => candidate.TakenUtc).ThenBy(candidate => candidate.AssetId, StringComparer.Ordinal).ToList();
            var assigned = new bool[frames.Count];
            for (var start = 0; start < frames.Count; start++)
            {
                if (assigned[start])
                {
                    continue;
                }

                // From its anchor, the frames that follow: a frame that doesn't fit (another picture, or kept apart) is
                // passed over and may start a group of its own; the scan ends when the gap or the span is too long.
                var current = new List<SimilarCandidate> { frames[start] };
                var indices = new List<int> { start };
                for (var next = start + 1; next < frames.Count; next++)
                {
                    var frame = frames[next];
                    if (frame.TakenUtc!.Value - current[^1].TakenUtc!.Value > limits.SeriesCloseGap
                        || frame.TakenUtc.Value - current[0].TakenUtc!.Value > limits.SeriesMaxSpan
                        || current.Count >= limits.MaxGroupSize)
                    {
                        break;
                    }

                    if (!assigned[next] && Joins(current, frame, apart, limits))
                    {
                        current.Add(frame);
                        indices.Add(next);
                    }
                }

                if (current.Count >= 2)
                {
                    foreach (var index in indices)
                    {
                        assigned[index] = true;
                    }

                    Close(current);
                }
            }
        }

        void Close(List<SimilarCandidate> frames)
        {
            if (frames.Count < 2)
            {
                return;
            }

            groups.Add(new SimilarFoundGroup(SimilarGroupKind.Series, frames[0].AssetId, frames[0].MonthKey, frames.Select(frame => frame.AssetId).ToList()));
            used.UnionWith(frames.Select(frame => frame.AssetId));
        }
    }

    private static bool Joins(List<SimilarCandidate> group, SimilarCandidate frame, Func<string, string, bool> apart, SimilarThresholds limits)
    {
        var anchor = group[0];
        var last = group[^1];
        if (group.Count >= limits.MaxGroupSize || frame.TakenUtc!.Value - anchor.TakenUtc!.Value > limits.SeriesMaxSpan)
        {
            return false;
        }

        var gap = frame.TakenUtc.Value - last.TakenUtc!.Value;
        var p = anchor.Fingerprint.PDistance(frame.Fingerprint);
        var d = anchor.Fingerprint.DDistance(frame.Fingerprint);
        var near = (gap <= limits.SeriesGap && p <= limits.SeriesLooseMaxP)
                   || (gap <= limits.SeriesCloseGap && p <= limits.SeriesCloseMaxP && d <= limits.SeriesCloseMaxD);
        return near && !SameFile(anchor, frame) && group.All(member => !apart(member.AssetId, frame.AssetId));
    }

    /// <summary>
    /// T162: a copy of a frame of a series (WhatsApp, saved again) goes into that series, right after its frame, so the
    /// person sees it beside the frame and can take it out. Every copy of the frame does; with several frames alike, the
    /// copy goes with the closest. Copies whose original is in no series form copy groups (<see cref="FindCopies"/>).
    /// </summary>
    private static void AddCopiesToSeries(
        IReadOnlyList<SimilarCandidate> candidates,
        Func<string, string, bool> apart,
        SimilarThresholds limits,
        List<SimilarFoundGroup> groups,
        HashSet<string> used)
    {
        var series = groups.Select((group, index) => (Group: group, Index: index)).Where(pair => pair.Group.Kind == SimilarGroupKind.Series).ToList();
        if (series.Count == 0)
        {
            return;
        }

        var byId = candidates.ToDictionary(candidate => candidate.AssetId, StringComparer.Ordinal);
        var frames = new List<(SimilarCandidate Frame, int Group)>();
        var buckets = new Dictionary<int, List<int>>[8];
        for (var part = 0; part < 8; part++)
        {
            buckets[part] = [];
        }

        foreach (var (group, index) in series)
        {
            foreach (var id in group.AssetIds)
            {
                var position = frames.Count;
                frames.Add((byId[id], index));
                for (var part = 0; part < 8; part++)
                {
                    var key = (int)((byId[id].Fingerprint.PHash >> (part * 8)) & 0xFF);
                    if (!buckets[part].TryGetValue(key, out var list))
                    {
                        list = [];
                        buckets[part][key] = list;
                    }

                    list.Add(position);
                }
            }
        }

        var members = series.ToDictionary(pair => pair.Index, pair => pair.Group.AssetIds.ToList());
        var copies = series.ToDictionary(pair => pair.Index, _ => new Dictionary<string, string>(StringComparer.Ordinal));
        var seen = new HashSet<int>();
        foreach (var candidate in candidates
                     .Where(candidate => !used.Contains(candidate.AssetId))
                     .OrderBy(candidate => candidate.TakenUtc ?? DateTimeOffset.MaxValue)
                     .ThenBy(candidate => candidate.AssetId, StringComparer.Ordinal))
        {
            seen.Clear();
            (SimilarCandidate Frame, int Group, int Distance)? best = null;
            for (var part = 0; part < 8; part++)
            {
                var key = (int)((candidate.Fingerprint.PHash >> (part * 8)) & 0xFF);
                if (!buckets[part].TryGetValue(key, out var list))
                {
                    continue;
                }

                foreach (var position in list)
                {
                    if (!seen.Add(position))
                    {
                        continue;
                    }

                    var (frame, group) = frames[position];
                    if (!IsCopy(frame, candidate, limits) || members[group].Count >= limits.MaxGroupSize
                        || members[group].Any(member => apart(member, candidate.AssetId)))
                    {
                        continue;
                    }

                    var distance = frame.Fingerprint.PDistance(candidate.Fingerprint) + frame.Fingerprint.DDistance(candidate.Fingerprint);
                    if (best is null || distance < best.Value.Distance)
                    {
                        best = (frame, group, distance);
                    }
                }
            }

            if (best is { } found)
            {
                members[found.Group].Add(candidate.AssetId);
                copies[found.Group][candidate.AssetId] = found.Frame.AssetId;
                used.Add(candidate.AssetId);
            }
        }

        foreach (var (group, index) in series)
        {
            var copyOf = copies[index];
            if (copyOf.Count == 0)
            {
                continue;
            }

            // Each frame, then its copies (by time).
            var ordered = new List<string>(group.AssetIds.Count + copyOf.Count);
            foreach (var frame in group.AssetIds)
            {
                ordered.Add(frame);
                ordered.AddRange(copyOf.Where(pair => pair.Value == frame).Select(pair => byId[pair.Key])
                    .OrderBy(copy => copy.TakenUtc ?? DateTimeOffset.MaxValue).ThenBy(copy => copy.AssetId, StringComparer.Ordinal)
                    .Select(copy => copy.AssetId));
            }

            groups[index] = group with { AssetIds = ordered, CopyOf = copyOf };
        }
    }

    private static void FindCopies(
        IReadOnlyList<SimilarCandidate> candidates,
        Func<string, string, bool> apart,
        SimilarThresholds limits,
        List<SimilarFoundGroup> groups,
        HashSet<string> used)
    {
        var free = candidates
            .Where(candidate => !used.Contains(candidate.AssetId))
            .OrderBy(candidate => candidate.TakenUtc ?? DateTimeOffset.MaxValue)
            .ThenBy(candidate => candidate.MonthKey, StringComparer.Ordinal)
            .ThenBy(candidate => candidate.AssetId, StringComparer.Ordinal)
            .ToList();

        // Two pHashes within 7 bits agree in at least one of their 8 bytes: each byte's buckets hold every possible pair.
        var buckets = new Dictionary<int, List<int>>[8];
        for (var part = 0; part < 8; part++)
        {
            buckets[part] = [];
        }

        for (var index = 0; index < free.Count; index++)
        {
            for (var part = 0; part < 8; part++)
            {
                var key = (int)((free[index].Fingerprint.PHash >> (part * 8)) & 0xFF);
                if (!buckets[part].TryGetValue(key, out var list))
                {
                    list = [];
                    buckets[part][key] = list;
                }

                list.Add(index);
            }
        }

        var taken = new bool[free.Count];
        var seen = new HashSet<int>();
        for (var index = 0; index < free.Count; index++)
        {
            if (taken[index])
            {
                continue;
            }

            var anchor = free[index];
            seen.Clear();
            var members = new List<SimilarCandidate> { anchor };
            var memberIndices = new List<int> { index };
            for (var part = 0; part < 8; part++)
            {
                var key = (int)((anchor.Fingerprint.PHash >> (part * 8)) & 0xFF);
                foreach (var other in buckets[part][key])
                {
                    if (other <= index || taken[other] || !seen.Add(other))
                    {
                        continue;
                    }

                    var frame = free[other];
                    if (IsCopy(anchor, frame, limits) && members.Count < limits.MaxGroupSize && members.All(member => !apart(member.AssetId, frame.AssetId)))
                    {
                        members.Add(frame);
                        memberIndices.Add(other);
                    }
                }
            }

            if (members.Count < 2)
            {
                continue;
            }

            foreach (var member in memberIndices)
            {
                taken[member] = true;
            }

            var ordered = members.OrderBy(member => member.TakenUtc ?? DateTimeOffset.MaxValue).ThenBy(member => member.AssetId, StringComparer.Ordinal).ToList();
            groups.Add(new SimilarFoundGroup(SimilarGroupKind.Copy, anchor.AssetId, anchor.MonthKey, ordered.Select(member => member.AssetId).ToList()));
        }
    }

    /// <summary>The fingerprints say the same picture: both hashes close, or pHash all but the same (T187).</summary>
    public static bool HashesSayCopy(PerceptualFingerprint a, PerceptualFingerprint b, SimilarThresholds limits)
    {
        var p = a.PDistance(b);
        var d = a.DDistance(b);
        return (p <= limits.CopyMaxP && d <= limits.CopyMaxD) || (p <= limits.CopyCloseMaxP && d <= limits.CopyCloseMaxD);
    }

    /// <summary>
    /// T187: the smaller files of pairs one camera made the same moment that are the same picture in another size (a
    /// re-save or a messenger's copy that kept the camera's details): not frames of a series.
    /// </summary>
    private static HashSet<string> SameMomentCopies(IReadOnlyList<SimilarCandidate> candidates, SimilarThresholds limits)
    {
        var copies = new HashSet<string>(StringComparer.Ordinal);
        foreach (var camera in candidates
                     .Where(candidate => candidate.TakenUtc is not null && !string.IsNullOrWhiteSpace(candidate.Camera))
                     .GroupBy(candidate => candidate.Camera!, StringComparer.OrdinalIgnoreCase))
        {
            var frames = camera.OrderBy(candidate => candidate.TakenUtc).ToList();
            for (var i = 0; i < frames.Count; i++)
            {
                for (var j = i + 1; j < frames.Count && frames[j].TakenUtc!.Value - frames[i].TakenUtc!.Value <= SameMomentSlack; j++)
                {
                    if (IsCopy(frames[i], frames[j], limits))
                    {
                        copies.Add(Pixels(frames[i]) < Pixels(frames[j]) ? frames[i].AssetId : frames[j].AssetId);
                    }
                }
            }
        }

        return copies;
    }

    /// <summary>Two clocks reading the same moment: within 2 s, or apart by a whole time zone (a copy that lost its zone).</summary>
    private static readonly TimeSpan SameMomentSlack = TimeSpan.FromSeconds(2);

    internal static bool IsSameMoment(DateTimeOffset a, DateTimeOffset b)
    {
        var apart = (a - b).Duration();
        if (apart <= SameMomentSlack)
        {
            return true;
        }

        if (apart > TimeSpan.FromHours(14))
        {
            return false;
        }

        // Zones are whole hours, or 30 or 45 minutes past: a multiple of a quarter of an hour.
        var quarter = TimeSpan.FromMinutes(15).Ticks;
        var off = apart.Ticks % quarter;
        return off <= SameMomentSlack.Ticks || quarter - off <= SameMomentSlack.Ticks;
    }

    private static long Pixels(SimilarCandidate candidate) => (long)(candidate.Width ?? 0) * (candidate.Height ?? 0);

    private static bool SameSize(SimilarCandidate a, SimilarCandidate b)
        => a is { Width: > 0, Height: > 0 } && b is { Width: > 0, Height: > 0 }
           && ((a.Width == b.Width && a.Height == b.Height) || (a.Width == b.Height && a.Height == b.Width));

    /// <summary>
    /// The same picture in another file: the fingerprints agree, the files differ, the shape is the same, and it isn't
    /// another shot (another camera, or one camera at another moment; at the same moment and the same size, a burst's frame).
    /// </summary>
    internal static bool IsCopy(SimilarCandidate a, SimilarCandidate b, SimilarThresholds limits)
    {
        if (!HashesSayCopy(a.Fingerprint, b.Fingerprint, limits) || SameFile(a, b))
        {
            return false;
        }

        if (Shape(a) is { } one && Shape(b) is { } two && Math.Abs(one - two) / Math.Max(one, two) > limits.CopyShapeTolerance)
        {
            return false;
        }

        // Both say their camera: another camera took another photo (two phones at one scene). The same camera with both
        // times: a copy keeps the moment (to the second, or shifted by a time zone it lost, T187); another moment is another
        // shot (a series, or the same view later), and the same moment in the same size is a burst's frame.
        var cameraA = string.IsNullOrWhiteSpace(a.Camera) ? null : a.Camera;
        var cameraB = string.IsNullOrWhiteSpace(b.Camera) ? null : b.Camera;
        if (cameraA is not null && cameraB is not null)
        {
            if (!string.Equals(cameraA, cameraB, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (a.TakenUtc is { } ta && b.TakenUtc is { } tb
                && (!IsSameMoment(ta, tb) || ((ta - tb).Duration() <= SameMomentSlack && (SameSize(a, b) || Pixels(a) == 0 || Pixels(b) == 0))))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Byte for byte the same file: Duplicates' business, not this section's.</summary>
    private static bool SameFile(SimilarCandidate a, SimilarCandidate b)
        => a.Sha256 is { Length: > 0 } sha && string.Equals(sha, b.Sha256, StringComparison.OrdinalIgnoreCase);

    private static double? Shape(SimilarCandidate candidate)
        => candidate is { Width: > 0, Height: > 0 }
            ? Math.Max(candidate.Width.Value, candidate.Height.Value) / (double)Math.Min(candidate.Width.Value, candidate.Height.Value)
            : null;
}
