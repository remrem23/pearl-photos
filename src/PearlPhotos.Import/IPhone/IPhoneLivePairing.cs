using PearlPhotos.Core;

namespace PearlPhotos.Import;

/// <summary>
/// Which photo and movie of an iPhone scan are the two halves of one Live Photo, for the preview (T32b, T58). Only a
/// photo and a movie pair: an .AAE edit file or anything else with the same name doesn't break a pair (LIV/EDT). Where
/// the scan knows each item's folder, one photo and one movie of the same name in a folder are a Live Photo. Scans
/// through the isolated helper don't carry the folder, and iPhone numbering starts over in 101APPLE after IMG_9999, so
/// there a photo pairs with the movie of its name that the iPhone dates to the same moment; without dates, only a lone
/// photo and movie of a name pair.
/// </summary>
public static class IPhoneLivePairing
{
    /// <summary>The two halves of a Live Photo carry the same WPD date (B0: equal to the second).</summary>
    public static readonly TimeSpan SameMoment = TimeSpan.FromSeconds(2);

    public static IReadOnlyList<(T Still, T Motion)> Pair<T>(IEnumerable<T> items, Func<T, IPhoneMediaCandidate> candidateOf)
    {
        var pairs = new List<(T, T)>();
        var media = items
            .Select(item => (Item: item, Candidate: candidateOf(item)))
            .Where(entry => entry.Candidate.MediaTypeGuess is MediaType.Photo or MediaType.Video);
        foreach (var group in media.GroupBy(
                     entry => (Folder: entry.Candidate.ParentPath ?? "", Name: Path.GetFileNameWithoutExtension(entry.Candidate.OriginalFilename).ToUpperInvariant())))
        {
            var stills = group.Where(entry => entry.Candidate.MediaTypeGuess == MediaType.Photo).ToList();
            var motions = group.Where(entry => entry.Candidate.MediaTypeGuess == MediaType.Video).ToList();
            var lone = stills.Count == 1 && motions.Count == 1;
            if (group.Key.Folder.Length > 0)
            {
                if (lone)
                {
                    pairs.Add((stills[0].Item, motions[0].Item));
                }

                continue;
            }

            foreach (var still in stills)
            {
                var stillDate = DateOf(still.Candidate);
                var motion = motions
                    .Where(entry => stillDate is { } a && DateOf(entry.Candidate) is { } b ? (a - b).Duration() <= SameMoment : lone)
                    .OrderBy(entry => stillDate is { } a && DateOf(entry.Candidate) is { } b ? (a - b).Duration() : TimeSpan.Zero)
                    .Select(entry => (Found: true, Entry: entry))
                    .FirstOrDefault();
                if (!motion.Found)
                {
                    continue;
                }

                motions.Remove(motion.Entry);
                pairs.Add((still.Item, motion.Entry.Item));
            }
        }

        return pairs;
    }

    private static DateTimeOffset? DateOf(IPhoneMediaCandidate candidate) => candidate.CreatedAtUtc ?? candidate.ModifiedAtUtc;
}
