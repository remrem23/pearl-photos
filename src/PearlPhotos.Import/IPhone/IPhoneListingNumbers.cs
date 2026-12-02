using System.Globalization;

namespace PearlPhotos.Import;

/// <summary>
/// Catching a short listing by its object numbers (T73c). On the 15 Pro a whole listing has no holes: 2 to 20,329, every
/// number used. A short one (45 or 50 of 118 folders) has thousands, and the numbers in them answer as real files. So a few
/// numbers from the holes are asked, and only a photo, a video or a photo folder counts: a parent folder that isn't listed
/// (DCIM on an older iPhone) or anything else in a hole doesn't. Past the highest number nothing is asked: a photo taken
/// while the listing ran lands there. Seen on one iPhone: holes alone prove nothing, the answer does. Whole listings can have
/// dead numbers too (813 on the XS), so the numbers asked are spread evenly over all holes: a month left out is one run of
/// numbers, and a run of a twentieth of the holes always holds one of them. Numbers scattered among dead ones aren't certain.
/// </summary>
public static class IPhoneListingNumbers
{
    /// <summary>How many numbers from the holes are asked. Silently leaving a month off the screen rests on them (T77).</summary>
    public const int Sample = 20;

    /// <summary>Whether an object outside a listing shows the listing is short: a photo, a video, or a month or 1nnAPPLE folder.</summary>
    public static bool CountsAsMissing(WpdObjectInfo info, ISupportedMediaTypePolicy policy)
        => info.IsReadable
           && (WpdIPhoneMediaEnumerator.IsMediaCandidate(info, policy)
               || (WpdPortableDeviceApi.CanContainChildren(info) && IPhonePhotoFolders.IsLeafFolderName(info.Name)));

    /// <summary>Whether a listing can be checked at all: an id is a number ("o1A2"). Without one, nothing says it is whole.</summary>
    public static bool HasNumbers(IEnumerable<string> listedIds) => listedIds.Any(id => TryNumber(id, out _));

    private static bool TryNumber(string id, out long number)
    {
        number = 0;
        return id.Length > 1 && id[0] == 'o' && long.TryParse(id.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out number);
    }

    /// <summary>Numbers to ask: spread evenly over the holes. Empty when a listing has none, or no id is a number.</summary>
    public static IReadOnlyList<string> OutsideOf(IEnumerable<string> listedIds)
    {
        var numbers = new SortedSet<long>();
        foreach (var id in listedIds)
        {
            if (TryNumber(id, out var number))
            {
                numbers.Add(number);
            }
        }

        if (numbers.Count == 0)
        {
            return [];
        }

        var asked = new List<long>();
        var gaps = new List<(long First, long Last)>();
        long? previous = null;
        foreach (var number in numbers)
        {
            if (previous is { } last && number > last + 1)
            {
                gaps.Add((last + 1, number - 1));
            }

            previous = number;
        }

        var holes = gaps.Sum(gap => gap.Last - gap.First + 1);
        if (holes > 0)
        {
            // By place among all holes, not gap by gap: with hundreds of holes of one number, each gap would give its first.
            var count = Math.Min(holes, Sample);
            var pick = 0;
            var before = 0L;
            foreach (var (first, last) in gaps)
            {
                var size = last - first + 1;
                for (var place = ((2 * pick) + 1) * holes / (2 * count); pick < count && place < before + size; place = ((2 * pick) + 1) * holes / (2 * count))
                {
                    asked.Add(first + place - before);
                    pick++;
                }

                before += size;
            }
        }

        return asked.Select(number => "o" + number.ToString("X", CultureInfo.InvariantCulture)).ToList();
    }
}
