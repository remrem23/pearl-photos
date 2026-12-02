using PearlPhotos.Core;
using PearlPhotos.Media.Dvd;
using PearlPhotos.Storage;

namespace PearlPhotos.Import;

/// <summary>What one pass of <see cref="DvdMovieCatalog"/> found.</summary>
public sealed record DvdMovieCatalogResult(int Movies, int PartsHidden, int Incomplete);

/// <summary>
/// T100 stage C (D27): makes each DVD recording one video in the catalog. The folder walk catalogs every title VOB as a
/// video (it opens no file, T94); this pass, run with the Live Photo pass when a library opens and after every folder
/// change, groups them by folder and title set (VIDEO_TS\VTS_NN_1..9.VOB): the first present part is the movie's tile, the
/// others hide behind it. The disc's IFO (or BUP), a few kilobytes, gives the length and the picture; without it the
/// names alone make the movie. A part gone from the disk makes the movie incomplete (it plays up to the gap). Libraries
/// cataloged before this put themselves right on the next open. Files are only read; only catalog rows change.
/// </summary>
public sealed class DvdMovieCatalog
{
    private readonly Func<Func<Task>, CancellationToken, Task> writeGate;

    /// <param name="writeGate">Wraps the catalog write, for example in the library write lock.</param>
    public DvdMovieCatalog(Func<Func<Task>, CancellationToken, Task>? writeGate = null)
    {
        this.writeGate = writeGate ?? ((write, _) => write());
    }

    public async Task<DvdMovieCatalogResult> GroupAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var store = new DvdMovieStore(paths);
        var vobs = await store.ListTitleVobsAsync(cancellationToken).ConfigureAwait(false);
        var existing = (await store.ListMoviesAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(movie => (Folder: movie.FolderPath.ToUpperInvariant(), movie.TitleSet), movie => movie);
        if (vobs.Count == 0 && existing.Count == 0)
        {
            return new DvdMovieCatalogResult(0, 0, 0);
        }

        var movies = new List<DvdMovieRow>();
        foreach (var group in vobs
                     .Where(vob => vob.AbsolutePath is not null && !vob.IsDeleted)
                     .GroupBy(vob => (Folder: Path.GetDirectoryName(vob.AbsolutePath!)!, vob.TitleSet), new FolderSetComparer()))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var parts = group.OrderBy(vob => vob.Part).ToList();
            if (parts.Count < 2 && !HasDiscFile(group.Key.Folder, group.Key.TitleSet))
            {
                continue; // a single VOB with no disc around it is just a video
            }

            // The tile: the movie's tile so far when it is still there (its favourite and albums stay), else the first part.
            var present = parts.Where(vob => !vob.IsMissing).ToList();
            if (present.Count == 0)
            {
                continue;
            }

            var tile = existing.TryGetValue((group.Key.Folder.ToUpperInvariant(), group.Key.TitleSet), out var before)
                       && present.FirstOrDefault(vob => vob.AssetId == before.AssetId) is { } kept
                ? kept
                : present[0];
            var disc = ReadTitleSet(group.Key.Folder, group.Key.TitleSet);
            var gaps = MissingParts(parts);
            movies.Add(new DvdMovieRow(
                tile.AssetId,
                group.Key.Folder,
                group.Key.TitleSet,
                Titles: Math.Max(1, disc.Count(movie => movie.FromIfo)),
                DurationMs: disc.Any(movie => movie.Duration is null) || disc.Count == 0 ? null : (long)disc.Sum(movie => movie.Duration!.Value.TotalMilliseconds),
                Widescreen: disc.Any(movie => movie.Widescreen),
                Standard: disc.Select(movie => movie.Standard).FirstOrDefault(standard => standard != DvdVideoStandard.Unknown) is var standard && standard != DvdVideoStandard.Unknown ? standard.ToString() : null,
                IsComplete: gaps == 0 && disc.All(movie => movie.Complete),
                PartsMissing: gaps,
                Source: disc.Any(movie => movie.FromIfo) ? "Ifo" : "Names",
                UserDateUtc: null,
                PartAssetIds: parts.Where(vob => vob.AssetId != tile.AssetId).Select(vob => vob.AssetId).ToList()));
        }

        await writeGate(() => store.SaveAsync(movies, cancellationToken), cancellationToken).ConfigureAwait(false);
        return new DvdMovieCatalogResult(movies.Count, movies.Sum(movie => movie.PartAssetIds.Count), movies.Count(movie => !movie.IsComplete));
    }

    /// <summary>The disc's movies of one title set; empty when the folder can't be read.</summary>
    private static IReadOnlyList<DvdMovie> ReadTitleSet(string folder, int titleSet)
    {
        try
        {
            return DvdDisc.ReadMovies(folder).Where(movie => movie.TitleSet == titleSet).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Parts the catalog knows that are gone from the disk, and holes in the numbering (VTS_01_1, VTS_01_3).</summary>
    private static int MissingParts(IReadOnlyList<DvdTitleVobRow> parts)
    {
        var missing = parts.Count(vob => vob.IsMissing || (vob.AbsolutePath is { } path && !File.Exists(path)));
        var highest = parts.Max(vob => vob.Part);
        var holes = Enumerable.Range(1, highest).Count(number => parts.All(vob => vob.Part != number));
        return missing + holes;
    }

    /// <summary>The disc's own files beside the VOB: its IFO or BUP (a lone VOB without them is just a video).</summary>
    private static bool HasDiscFile(string folder, int titleSet)
    {
        var stem = $"VTS_{titleSet:00}_0";
        return File.Exists(Path.Combine(folder, stem + ".IFO")) || File.Exists(Path.Combine(folder, stem + ".BUP"));
    }

    private sealed class FolderSetComparer : IEqualityComparer<(string Folder, int TitleSet)>
    {
        public bool Equals((string Folder, int TitleSet) x, (string Folder, int TitleSet) y)
            => x.TitleSet == y.TitleSet && string.Equals(x.Folder, y.Folder, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Folder, int TitleSet) obj)
            => HashCode.Combine(obj.Folder.ToUpperInvariant(), obj.TitleSet);
    }
}
