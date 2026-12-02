using System.Collections.Concurrent;
using PearlPhotos.Core;

namespace PearlPhotos.Media.Faces;

/// <summary>T205: the thresholds of putting faces together (SFace cosine similarity; T192 measured them on LFW and FG-NET).</summary>
/// <param name="Join">From this a face joins the person of its closest face, if it is also this close to the group's average face.</param>
/// <param name="Hint">From this (below <paramref name="Join"/>) "maybe the same person": a question, never a join.</param>
/// <param name="Centroid">How close to the group's average face a joining face must be (T192: the same as Join halves the wrong joins).</param>
/// <param name="SmallFaceJoin">A small or unclear face joins a group only this close to its average face.</param>
/// <param name="MinPhotos">D60: a person needs faces on this many photos (<see cref="PeopleRules.MinPhotos"/>): faces seen less often (crowds, passers-by) are kept, but make nobody until they reach it.</param>
/// <param name="CoreFaces">T192: a new group starts from this many faces close to each other, on as many photos.</param>
/// <param name="MergeYears">"Same person?" for two groups only when their photos are this close in time (or closer than Join): no toddler of 2012 with a toddler of 2024.</param>
public sealed record FaceThresholds(
    float Join = 0.53f,
    float Hint = 0.43f,
    float Centroid = 0.53f,
    float SmallFaceJoin = 0.60f,
    int MinPhotos = PeopleRules.MinPhotos,
    int CoreFaces = 3,
    double MergeYears = 2,
    int Neighbours = 64,
    int MaxQuestions = 5_000)
{
    public static FaceThresholds Default { get; } = new();
}

/// <summary>T205: one face for <see cref="FaceClusterer"/>.</summary>
/// <param name="Good">Large and clear enough to be compared (T192's gate: detector 0.8, 48 px).</param>
/// <param name="PreviousPerson">Its person before this rebuild: groups keep their people (and names) by majority.</param>
/// <param name="Quality">Which faces go first (the detector's confidence by size): clear faces start the groups.</param>
public sealed record ClusterFace(string FaceId, string AssetId, float[] Vector, bool Good, DateTimeOffset? Taken, string? PreviousPerson, float Quality = 1f);

/// <summary>T205: what the person decided, as <see cref="FaceClusterer"/> needs it (merged people already resolved).</summary>
/// <param name="Confirmed">Face → person: "yes", "this is…", the cover. Never moved.</param>
/// <param name="Refused">(face, person): "no". Never put there again.</param>
/// <param name="Different">Pairs of people the person said are different (never asked again).</param>
/// <param name="Hidden">Hidden people: kept, but not asked about.</param>
/// <param name="Named">People with a name (questions about them come first).</param>
/// <param name="Kept">People the person touched (made, renamed, marked): kept whatever their number of photos.</param>
public sealed record ClusterAnswers(
    IReadOnlyDictionary<string, string> Confirmed,
    IReadOnlySet<(string FaceId, string PersonId)> Refused,
    IReadOnlySet<(string A, string B)> Different,
    IReadOnlySet<string> Hidden,
    IReadOnlySet<string> Named,
    IReadOnlySet<string> Favorites,
    IReadOnlySet<string>? Kept = null)
{
    /// <summary>A person who stays a person with fewer than <see cref="FaceThresholds.MinPhotos"/> photos.</summary>
    public bool IsKept(string person)
        => Kept?.Contains(person) == true || Named.Contains(person) || Favorites.Contains(person) || Hidden.Contains(person)
           || (confirmedPeople ??= Confirmed.Values.ToHashSet(StringComparer.Ordinal)).Contains(person);

    private HashSet<string>? confirmedPeople;

    public static ClusterAnswers None { get; } = new(
        new Dictionary<string, string>(), new HashSet<(string, string)>(), new HashSet<(string, string)>(),
        new HashSet<string>(), new HashSet<string>(), new HashSet<string>());

    public static (string, string) Pair(string a, string b) => string.CompareOrdinal(a, b) <= 0 ? (a, b) : (b, a);
}

/// <summary>T205: a question for the Review page before it has its faces and names.</summary>
public sealed record QuestionDraft(PeopleQuestionKind Kind, string? FaceId, string PersonId, string? OtherPersonId, float Similarity, double Weight);

/// <summary>T205: the outcome of putting faces together: each face's person (or none), and the questions.</summary>
public sealed record ClusterResult(
    string?[] PersonOf,
    bool[] Confirmed,
    int[] GroupOf,
    IReadOnlyList<string> NewPeople,
    IReadOnlyList<QuestionDraft> Questions,
    int Moved);

/// <summary>
/// T205: puts faces together into people (T192 §4, as measured: RetinaFace + SFace at 0.53 with the average-face check:
/// 3 wrong groups and 2 split people among 610 on LFW). From the fingerprints only: no file is read.
/// <list type="number">
/// <item>Neighbours: for every clear face, the faces at least <see cref="FaceThresholds.Hint"/> close (all pairs, in blocks).</item>
/// <item>Confirmed faces start their people's groups (a person in different ages: several groups).</item>
/// <item>Clear faces, best first: a face joins the group of its closest grouped face from <see cref="FaceThresholds.Join"/> when it is
/// also that close to the group's average face; three faces close to each other on three photos start a new group; the
/// others wait and are tried again.</item>
/// <item>Never: a face with a person it was refused for; two faces of one photo in one group (siblings, T192 §6).</item>
/// <item>A group's person: the one confirmed in it, else the one most of its faces had before (names stay), else a new
/// person when the group is on <see cref="FaceThresholds.MinPhotos"/> photos (D60: 5; a person Pearl found and nobody touched
/// with fewer photos is dropped, their faces kept).</item>
/// <item>Small faces join only very close (<see cref="FaceThresholds.SmallFaceJoin"/>).</item>
/// <item>Questions: faces between Hint and Join of a person, and groups of two people that may be one (close in years).</item>
/// </list>
/// The same input gives the same output.
/// </summary>
public static class FaceClusterer
{
    public static ClusterResult Run(IReadOnlyList<ClusterFace> faces, ClusterAnswers answers, FaceThresholds? thresholds = null, CancellationToken ct = default)
    {
        thresholds ??= FaceThresholds.Default;
        var n = faces.Count;
        var assetIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        var assetOf = new int[n];
        for (var index = 0; index < n; index++)
        {
            if (!assetIndex.TryGetValue(faces[index].AssetId, out var asset))
            {
                asset = assetIndex.Count;
                assetIndex[faces[index].AssetId] = asset;
            }

            assetOf[index] = asset;
        }

        var confirmedPerson = new string?[n];
        for (var index = 0; index < n; index++)
        {
            confirmedPerson[index] = answers.Confirmed.TryGetValue(faces[index].FaceId, out var person) ? person : null;
        }

        // Clear faces (and confirmed ones, whatever their size) take part; small ones come at the end.
        var members = Enumerable.Range(0, n).Where(index => faces[index].Good || confirmedPerson[index] is not null).ToArray();
        var vectors = new float[members.Length * FaceVectors.Length];
        for (var row = 0; row < members.Length; row++)
        {
            faces[members[row]].Vector.AsSpan(0, FaceVectors.Length).CopyTo(vectors.AsSpan(row * FaceVectors.Length));
        }

        var neighbours = FaceNeighbours.Find(vectors, members.Length, thresholds.Hint, thresholds.Neighbours, ct);
        var groups = new GroupSet(faces, assetOf, n);
        var rowOf = new int[n];
        Array.Fill(rowOf, -1);
        for (var row = 0; row < members.Length; row++)
        {
            rowOf[members[row]] = row;
        }

        bool Refused(int face, int group)
            => groups.Owner[group] is { } owner && answers.Refused.Contains((faces[face].FaceId, owner));

        // 1. Confirmed faces start their people's groups: with a close confirmed face of the same person, else a group of their own.
        foreach (var face in members.Where(index => confirmedPerson[index] is not null)
                     .OrderBy(index => confirmedPerson[index], StringComparer.Ordinal)
                     .ThenBy(index => faces[index].FaceId, StringComparer.Ordinal))
        {
            var person = confirmedPerson[face]!;
            var best = -1;
            var bestSimilarity = thresholds.Join;
            foreach (var group in groups.OwnedBy(person))
            {
                foreach (var other in groups.Members[group])
                {
                    var similarity = FaceVectors.Similarity(faces[face].Vector, faces[other].Vector);
                    if (similarity >= bestSimilarity)
                    {
                        bestSimilarity = similarity;
                        best = group;
                    }
                }
            }

            if (best < 0)
            {
                best = groups.Create(person);
            }

            groups.Add(best, face);
        }

        // 2. Clear faces, best first: join, start a group of three, or wait. As in T192, a face first meets only the faces
        // before it (so a person's group starts from their best faces and the rest join it); the waiting ones then meet all.
        var arrived = new bool[n];
        foreach (var face in members.Where(index => confirmedPerson[index] is not null))
        {
            arrived[face] = true;
        }

        var order = members.Where(index => confirmedPerson[index] is null)
            .OrderByDescending(index => Quality(faces[index]))
            .ThenBy(index => faces[index].FaceId, StringComparer.Ordinal)
            .ToList();

        bool TryJoin(int face)
        {
            foreach (var (row, similarity) in neighbours[rowOf[face]])
            {
                if (similarity < thresholds.Join)
                {
                    break;
                }

                var other = members[row];
                var group = groups.GroupOf[other];
                if (!arrived[other] || group < 0 || groups.HasAsset(group, assetOf[face]) || Refused(face, group))
                {
                    continue;
                }

                // The closest grouped face decides; the face must also be close to that group's average face.
                if (FaceVectors.Similarity(faces[face].Vector, groups.Centroid(group)) >= thresholds.Centroid)
                {
                    groups.Add(group, face);
                    return true;
                }

                return false;
            }

            return false;
        }

        bool TryStart(int face)
        {
            var core = new List<int> { face };
            var assets = new HashSet<int> { assetOf[face] };
            foreach (var (row, similarity) in neighbours[rowOf[face]])
            {
                if (similarity < thresholds.Join)
                {
                    break;
                }

                var other = members[row];
                if (!arrived[other] || groups.GroupOf[other] >= 0 || confirmedPerson[other] is not null || assets.Contains(assetOf[other]))
                {
                    continue;
                }

                if (core.All(member => FaceVectors.Similarity(faces[member].Vector, faces[other].Vector) >= thresholds.Join))
                {
                    core.Add(other);
                    assets.Add(assetOf[other]);
                }
            }

            if (core.Count < thresholds.CoreFaces)
            {
                return false;
            }

            var group = groups.Create(owner: null);
            foreach (var member in core)
            {
                groups.Add(group, member);
            }

            return true;
        }

        var waiting = new List<int>();
        foreach (var face in order)
        {
            ct.ThrowIfCancellationRequested();
            arrived[face] = true;
            if (groups.GroupOf[face] >= 0)
            {
                continue;
            }

            if (!TryJoin(face) && !TryStart(face))
            {
                waiting.Add(face);
            }
        }

        for (var pass = 0; pass < 8 && waiting.Count > 0; pass++)
        {
            var still = new List<int>();
            foreach (var face in waiting)
            {
                if (groups.GroupOf[face] >= 0)
                {
                    continue;
                }

                if (!TryJoin(face) && !TryStart(face))
                {
                    still.Add(face);
                }
            }

            if (still.Count == waiting.Count)
            {
                break;
            }

            waiting = still;
        }

        // 3. Each group's person.
        var personOfGroup = new string?[groups.Count];
        var newPeople = new List<string>();
        for (var group = 0; group < groups.Count; group++)
        {
            if (groups.Owner[group] is { } owner)
            {
                personOfGroup[group] = owner;
                continue;
            }

            var votes = groups.Members[group]
                .Select(face => faces[face].PreviousPerson)
                .Where(person => person is not null)
                .GroupBy(person => person!, StringComparer.Ordinal)
                .Select(vote => (Person: vote.Key, Count: vote.Count()))
                .OrderByDescending(vote => vote.Count)
                .ThenBy(vote => vote.Person, StringComparer.Ordinal)
                .FirstOrDefault();
            if (votes.Person is not null && votes.Count * 2 > groups.Members[group].Count)
            {
                personOfGroup[group] = votes.Person;
            }
        }

        // D60: a person Pearl found stays a person while their groups are on MinPhotos photos together; one the person
        // touched (named, confirmed, marked) stays whatever the number.
        var photosOf = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        for (var group = 0; group < groups.Count; group++)
        {
            if (personOfGroup[group] is { } person)
            {
                if (!photosOf.TryGetValue(person, out var photos))
                {
                    photosOf[person] = photos = [];
                }

                photos.UnionWith(groups.Members[group].Select(face => assetOf[face]));
            }
        }

        for (var group = 0; group < groups.Count; group++)
        {
            if (personOfGroup[group] is { } person && groups.Owner[group] is null
                && !answers.IsKept(person) && photosOf[person].Count < thresholds.MinPhotos)
            {
                personOfGroup[group] = null;
            }

            if (personOfGroup[group] is null && groups.Owner[group] is null && groups.AssetCount(group) >= thresholds.MinPhotos)
            {
                var made = NewPersonId(groups.Members[group].Select(face => faces[face].FaceId));
                personOfGroup[group] = made;
                newPeople.Add(made);
            }
        }

        var personOf = new string?[n];
        var confirmed = new bool[n];
        var groupOf = new int[n];
        Array.Fill(groupOf, -1);
        for (var face = 0; face < n; face++)
        {
            var group = groups.GroupOf[face];
            if (group < 0 || personOfGroup[group] is not { } person)
            {
                continue;
            }

            if (confirmedPerson[face] is null && answers.Refused.Contains((faces[face].FaceId, person)))
            {
                continue;
            }

            personOf[face] = person;
            groupOf[face] = group;
            confirmed[face] = confirmedPerson[face] == person;
        }

        // A confirmed face is its person's even when its group went elsewhere.
        for (var face = 0; face < n; face++)
        {
            if (confirmedPerson[face] is { } person)
            {
                personOf[face] = person;
                confirmed[face] = true;
            }
        }

        // 4. Small faces: only very close to a group's average face, never twice from one photo.
        var centroids = Enumerable.Range(0, groups.Count).Select(group => personOfGroup[group] is null ? null : groups.Centroid(group)).ToArray();
        var small = Enumerable.Range(0, n).Where(face => !faces[face].Good && confirmedPerson[face] is null).ToList();
        var smallJoin = new ConcurrentDictionary<int, int>();
        Parallel.ForEach(small, new ParallelOptions { CancellationToken = ct }, face =>
        {
            var best = -1;
            var bestSimilarity = thresholds.SmallFaceJoin;
            for (var group = 0; group < centroids.Length; group++)
            {
                if (centroids[group] is not { } centroid)
                {
                    continue;
                }

                var similarity = FaceVectors.Similarity(faces[face].Vector, centroid);
                if (similarity >= bestSimilarity)
                {
                    bestSimilarity = similarity;
                    best = group;
                }
            }

            if (best >= 0)
            {
                smallJoin[face] = best;
            }
        });
        foreach (var (face, group) in smallJoin.OrderBy(pair => pair.Key))
        {
            var person = personOfGroup[group]!;
            if (groups.HasAsset(group, assetOf[face]) || answers.Refused.Contains((faces[face].FaceId, person)))
            {
                continue;
            }

            personOf[face] = person;
            groupOf[face] = group;
        }

        var questions = Questions(faces, members, personOf, confirmed, groupOf, groups, centroids, personOfGroup, answers, thresholds, ct);
        var moved = 0;
        for (var face = 0; face < n; face++)
        {
            if (!string.Equals(personOf[face], faces[face].PreviousPerson, StringComparison.Ordinal))
            {
                moved++;
            }
        }

        return new ClusterResult(personOf, confirmed, groupOf, newPeople, questions, moved);
    }

    /// <summary>Which face goes first: confident and large faces start the groups.</summary>
    private static float Quality(ClusterFace face) => face.Quality;

    /// <summary>A new person's id, the same for the same faces (so the same input gives the same output).</summary>
    private static string NewPersonId(IEnumerable<string> faceIds)
    {
        var first = faceIds.Min(StringComparer.Ordinal) ?? Guid.NewGuid().ToString("N");
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("person:" + first));
        return Convert.ToHexString(hash, 0, 16).ToLowerInvariant();
    }

    // Questions ------------------------------------------------------------------------------------------------------------

    private static List<QuestionDraft> Questions(
        IReadOnlyList<ClusterFace> faces,
        int[] members,
        string?[] personOf,
        bool[] confirmed,
        int[] groupOf,
        GroupSet groups,
        float[]?[] centroids,
        string?[] personOfGroup,
        ClusterAnswers answers,
        FaceThresholds thresholds,
        CancellationToken ct)
    {
        double PersonWeight(string person)
            => (answers.Named.Contains(person) ? 1_000 : 0) + (answers.Favorites.Contains(person) ? 500 : 0);

        var drafts = new ConcurrentBag<QuestionDraft>();

        // "Is this Anna?": clear faces without a person, close (Hint..Join) to a person's group, or close enough but kept
        // out by the average-face check. A refused person is never asked again.
        var asking = members.Where(face => personOf[face] is null).ToList();
        Parallel.ForEach(asking, new ParallelOptions { CancellationToken = ct }, face =>
        {
            string? bestPerson = null;
            var best = thresholds.Hint;
            for (var group = 0; group < centroids.Length; group++)
            {
                if (centroids[group] is not { } centroid || personOfGroup[group] is not { } person
                    || answers.Hidden.Contains(person) || answers.Refused.Contains((faces[face].FaceId, person)))
                {
                    continue;
                }

                var similarity = FaceVectors.Similarity(faces[face].Vector, centroid);
                if (similarity >= best)
                {
                    best = similarity;
                    bestPerson = person;
                }
            }

            if (bestPerson is not null)
            {
                drafts.Add(new QuestionDraft(PeopleQuestionKind.IsThisPerson, faces[face].FaceId, bestPerson, null, best, 100 + PersonWeight(bestPerson) + best * 100));
            }
        });

        // "Is this Anna?" about Pearl's own weakest joins to named people: their answers become samples.
        for (var face = 0; face < faces.Count; face++)
        {
            if (personOf[face] is not { } person || confirmed[face] || !answers.Named.Contains(person) || groupOf[face] < 0
                || centroids[groupOf[face]] is not { } centroid)
            {
                continue;
            }

            var similarity = FaceVectors.Similarity(faces[face].Vector, centroid);
            if (similarity < thresholds.Join + 0.05f)
            {
                drafts.Add(new QuestionDraft(PeopleQuestionKind.IsThisPerson, faces[face].FaceId, person, null, similarity, PersonWeight(person) + similarity * 50));
            }
        }

        // "One person?": groups of two people whose average faces are close and whose photos are close in years.
        var span = new (DateTimeOffset? First, DateTimeOffset? Last)[groups.Count];
        for (var group = 0; group < groups.Count; group++)
        {
            var times = groups.Members[group].Select(face => faces[face].Taken).OfType<DateTimeOffset>().ToList();
            span[group] = times.Count == 0 ? (null, null) : (times.Min(), times.Max());
        }

        var pairs = new ConcurrentDictionary<(string, string), (float Similarity, int Photos)>();
        var live = Enumerable.Range(0, groups.Count).Where(group => centroids[group] is not null && !answers.Hidden.Contains(personOfGroup[group]!)).ToArray();
        Parallel.For(0, live.Length, new ParallelOptions { CancellationToken = ct }, i =>
        {
            var a = live[i];
            for (var j = i + 1; j < live.Length; j++)
            {
                var b = live[j];
                var personA = personOfGroup[a]!;
                var personB = personOfGroup[b]!;
                if (personA == personB || answers.Different.Contains(ClusterAnswers.Pair(personA, personB)))
                {
                    continue;
                }

                var similarity = FaceVectors.Similarity(centroids[a]!, centroids[b]!);
                if (similarity < thresholds.Hint || (similarity < thresholds.Join && YearsApart(span[a], span[b]) > thresholds.MergeYears))
                {
                    continue;
                }

                var photos = Math.Min(groups.AssetCount(a), groups.AssetCount(b));
                pairs.AddOrUpdate(ClusterAnswers.Pair(personA, personB), (similarity, photos), (_, old) => similarity > old.Similarity ? (similarity, photos) : old);
            }
        });

        foreach (var ((a, b), (similarity, photos)) in pairs)
        {
            // The person asked about first is the named one (or the one with more photos).
            var (first, second) = answers.Named.Contains(b) && !answers.Named.Contains(a) ? (b, a) : (a, b);
            drafts.Add(new QuestionDraft(PeopleQuestionKind.SamePerson, null, first, second, similarity,
                200 + Math.Max(PersonWeight(a), PersonWeight(b)) + similarity * 100 + Math.Log2(1 + photos) * 10));
        }

        return drafts
            .OrderByDescending(draft => draft.Weight)
            .ThenBy(draft => draft.FaceId ?? draft.OtherPersonId, StringComparer.Ordinal)
            .ThenBy(draft => draft.PersonId, StringComparer.Ordinal)
            .Take(thresholds.MaxQuestions)
            .ToList();
    }

    private static double YearsApart((DateTimeOffset? First, DateTimeOffset? Last) a, (DateTimeOffset? First, DateTimeOffset? Last) b)
    {
        if (a.First is null || b.First is null)
        {
            return 0;
        }

        var gap = a.Last < b.First ? b.First.Value - a.Last!.Value : b.Last < a.First ? a.First.Value - b.Last!.Value : TimeSpan.Zero;
        return gap.TotalDays / 365.25;
    }

    /// <summary>The groups as they are being made: members, photos, the sum of fingerprints (for the average face).</summary>
    private sealed class GroupSet(IReadOnlyList<ClusterFace> faces, int[] assetOf, int n)
    {
        public List<List<int>> Members { get; } = [];

        public List<string?> Owner { get; } = [];

        public int[] GroupOf { get; } = Enumerable.Repeat(-1, n).ToArray();

        private readonly List<float[]> sums = [];
        private readonly List<HashSet<int>> assets = [];
        private readonly Dictionary<string, List<int>> owned = new(StringComparer.Ordinal);

        public int Count => Members.Count;

        public int Create(string? owner)
        {
            Members.Add([]);
            Owner.Add(owner);
            sums.Add(new float[FaceVectors.Length]);
            assets.Add([]);
            if (owner is not null)
            {
                if (!owned.TryGetValue(owner, out var list))
                {
                    owned[owner] = list = [];
                }

                list.Add(Members.Count - 1);
            }

            return Members.Count - 1;
        }

        public IEnumerable<int> OwnedBy(string person) => owned.TryGetValue(person, out var list) ? list : [];

        public void Add(int group, int face)
        {
            Members[group].Add(face);
            GroupOf[face] = group;
            assets[group].Add(assetOf[face]);
            var sum = sums[group];
            var vector = faces[face].Vector;
            for (var index = 0; index < FaceVectors.Length; index++)
            {
                sum[index] += vector[index];
            }
        }

        public bool HasAsset(int group, int asset) => assets[group].Contains(asset);

        public int AssetCount(int group) => assets[group].Count;

        public float[] Centroid(int group) => FaceVectors.Normalized(sums[group]);
    }
}
