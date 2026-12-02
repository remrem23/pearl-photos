using PearlPhotos.Core;

namespace PearlPhotos.Import;

/// <summary>
/// T167: how the photos and videos Pearl compares with Settings › General › About come from the iPhone's files. Each file
/// is counted once, in the first of: a Live Photo's video that goes with its photo; an edited version (IMG_E1234 beside
/// IMG_1234: the iPhone counts the two as one); a file in a folder the iPhone doesn't show now; otherwise a photo or a
/// video. Videos that look like a Live Photo's but have no photo stay videos here; they are named apart, as their photo
/// is most likely only in iCloud (the iPhone counts it as a photo).
/// </summary>
public sealed record IPhoneCountBreakdown<T>(
    int Files,
    int LiveVideos,
    int EditedVersions,
    int NotShown,
    int Photos,
    int Videos,
    IReadOnlyList<T> LiveVideosWithoutPhoto)
{
    public string ToLogText()
        => FormattableString.Invariant(
            $"files {Files}; Live Photo videos with their photo {LiveVideos}; edited versions {EditedVersions}; not shown on the iPhone {NotShown}; = photos {Photos}, videos {Videos}; Live Photo videos without their photo {LiveVideosWithoutPhoto.Count}");
}

public static class IPhoneCountBreakdown
{
    /// <summary>A Live Photo's video is about 3 s; with no length known, a small .MOV (they are 1–5 MB).</summary>
    public static readonly TimeSpan LiveVideoLength = TimeSpan.FromMilliseconds(3_500);

    public const long LiveVideoBytes = 6L * 1024 * 1024;

    /// <param name="isNotShown">The item is in a folder the iPhone doesn't show now.</param>
    public static IPhoneCountBreakdown<T> From<T>(IReadOnlyList<T> items, Func<T, IPhoneMediaCandidate> candidateOf, Func<T, bool> isNotShown)
        where T : notnull
    {
        var media = items.Where(item => candidateOf(item).MediaTypeGuess is MediaType.Photo or MediaType.Video).ToList();
        var pairs = IPhoneLivePairing.Pair(media, candidateOf);
        var paired = pairs.Select(pair => pair.Motion).ToHashSet();
        var withPhoto = pairs.Select(pair => pair.Still).Concat(paired).ToHashSet();
        var stems = media.Select(item => Stem(candidateOf(item))).ToHashSet(StringComparer.Ordinal);
        int live = 0, edited = 0, notShown = 0, photos = 0, videos = 0;
        var orphans = new List<T>();
        foreach (var item in media)
        {
            var candidate = candidateOf(item);
            if (paired.Contains(item))
            {
                live++;
            }
            else if (IsEditedVersion(Stem(candidate), stems))
            {
                edited++;
            }
            else if (isNotShown(item))
            {
                notShown++;
            }
            else if (candidate.MediaTypeGuess == MediaType.Video)
            {
                videos++;
                if (!withPhoto.Contains(item) && LooksLikeLiveVideo(candidate))
                {
                    orphans.Add(item);
                }
            }
            else
            {
                photos++;
            }
        }

        return new IPhoneCountBreakdown<T>(media.Count, live, edited, notShown, photos, videos, orphans);
    }

    /// <summary>An edit's copy is its original's name with an E after the first four letters (IMG_E1234, ABCDE1234).</summary>
    public static bool IsEditedVersion(string stem, IReadOnlySet<string> stems)
        => stem.Length > 5 && stem[4] == 'E' && stem[5..].All(char.IsAsciiDigit) && stems.Contains(stem[..4] + stem[5..]);

    /// <summary>A .MOV of a Live Photo's length (or, without one, of its size).</summary>
    public static bool LooksLikeLiveVideo(IPhoneMediaCandidate candidate)
        => string.Equals(candidate.Extension.TrimStart('.'), "mov", StringComparison.OrdinalIgnoreCase)
           && (candidate.DurationMs is { } length
               ? length > 0 && length <= LiveVideoLength.TotalMilliseconds
               : candidate.FileSize is { } bytes && bytes > 0 && bytes <= LiveVideoBytes);

    private static string Stem(IPhoneMediaCandidate candidate)
        => Path.GetFileNameWithoutExtension(candidate.OriginalFilename).ToUpperInvariant();
}
