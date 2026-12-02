using PearlPhotos.Core;
using PearlPhotos.Media;
using PearlPhotos.Storage;

namespace PearlPhotos.Import;

public enum RelinkConfidence
{
    /// <summary>The candidate cannot be this folder (missing, empty, overlapping, nothing matches).</summary>
    None,
    /// <summary>Some files match; the user has to confirm explicitly.</summary>
    Low,
    /// <summary>Sampled files are at the same relative paths with the same sizes (and hashes, where known).</summary>
    High
}

public sealed record RelinkAssessment(
    RelinkConfidence Confidence,
    int Sampled,
    int PathMatches,
    int SizeMatches,
    int HashChecked,
    int HashMatches,
    string Reason)
{
    public bool RequiresConfirmation => Confidence == RelinkConfidence.Low;
}

/// <summary>
/// Decides whether a folder the user picked is the same library folder at a new location. Never binds automatically:
/// an empty folder, a folder where catalogued files are not found, or a folder overlapping the library or another
/// root is rejected; a partial match needs explicit confirmation. Only reads files; nothing is moved or changed.
/// </summary>
public sealed class LibraryRootRelinkValidator
{
    public const int DefaultSample = 200;
    public const int HashSample = 5;
    public const double HighConfidenceRatio = 0.9;
    public const double LowConfidenceRatio = 0.5;

    private readonly IFileHashService hashService;

    public LibraryRootRelinkValidator(IFileHashService? hashService = null)
    {
        this.hashService = hashService ?? new FileHashService();
    }

    public async Task<RelinkAssessment> AssessAsync(
        LibraryPaths paths,
        string folderId,
        string candidatePath,
        int sample = DefaultSample,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var folder = await new LibraryFolderRepository(paths).GetByIdAsync(folderId, cancellationToken).ConfigureAwait(false);
        if (folder is null || folder.Kind == LibraryFolderKind.InternalOriginals)
        {
            return None("This library folder cannot be relinked.");
        }

        string candidate;
        try
        {
            candidate = LibraryPathKeys.NormalizeRoot(candidatePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return None("The chosen path is not valid.");
        }

        if (!Directory.Exists(candidate))
        {
            return None("The chosen folder does not exist.");
        }

        if (LibraryServiceFolders.IsLibraryRoot(paths, candidate) || LibraryServiceFolders.Containing(paths, candidate) is not null)
        {
            // T135 (D40): only Pearl's own folders; the person's folders inside the library's folder may be found.
            return None("The chosen folder is Pearl's own folder inside the library.");
        }

        if (!Directory.EnumerateFileSystemEntries(candidate).Any())
        {
            return None("The chosen folder is empty, so it cannot be the same library folder.");
        }

        var rows = (await new LibraryRootIndexStore(paths).LoadFolderAssetsAsync(folderId, cancellationToken).ConfigureAwait(false))
            .Where(row => !row.IsDeleted)
            .ToList();
        if (rows.Count == 0)
        {
            return None("The catalog has no files for this folder to compare with; add the folder again instead.");
        }

        // A deterministic spread across the folder, not just the first rows.
        var step = Math.Max(1, rows.Count / Math.Max(1, sample));
        var sampled = rows.Where((_, index) => index % step == 0).Take(sample).ToList();
        var hashes = await LoadHashesAsync(paths, sampled.Select(row => row.Id).ToList(), cancellationToken).ConfigureAwait(false);
        int pathMatches = 0, sizeMatches = 0, hashChecked = 0, hashMatches = 0;
        foreach (var row in sampled)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string full;
            try
            {
                full = AssetOriginalPathResolver.ResolveInsideDirectory(candidate, row.RelativePath);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                continue;
            }

            var info = new FileInfo(full);
            if (!info.Exists)
            {
                continue;
            }

            pathMatches++;
            var expected = row.SourceSize ?? row.FileSize;
            if (info.Length != expected)
            {
                continue;
            }

            sizeMatches++;
            if (hashChecked < HashSample && hashes.TryGetValue(row.Id, out var sha))
            {
                hashChecked++;
                if (string.Equals(await hashService.ComputeSha256Async(full, cancellationToken).ConfigureAwait(false), sha, StringComparison.OrdinalIgnoreCase))
                {
                    hashMatches++;
                }
            }
        }

        var ratio = (double)sizeMatches / sampled.Count;
        var hashesOk = hashChecked == hashMatches;
        var confidence = ratio >= HighConfidenceRatio && hashesOk ? RelinkConfidence.High
            : ratio >= LowConfidenceRatio || (sizeMatches > 0 && hashMatches > 0) ? RelinkConfidence.Low
            : RelinkConfidence.None;
        var reason = confidence switch
        {
            RelinkConfidence.High => $"{sizeMatches} of {sampled.Count} checked files were found with the same name and size.",
            RelinkConfidence.Low => $"Only {sizeMatches} of {sampled.Count} checked files match{(hashesOk ? string.Empty : " and some file contents differ")}. Confirm only if you are sure this is the same folder.",
            _ => $"{sizeMatches} of {sampled.Count} checked files match; this does not look like the same folder."
        };
        return new RelinkAssessment(confidence, sampled.Count, pathMatches, sizeMatches, hashChecked, hashMatches, reason);
    }

    /// <summary>Relinks after a fresh assessment. A low-confidence match needs <paramref name="confirmedByUser"/>.</summary>
    public async Task<(LibraryFolder Folder, RelinkAssessment Assessment)> RelinkAsync(
        LibraryPaths paths,
        string folderId,
        string candidatePath,
        bool confirmedByUser,
        CancellationToken cancellationToken = default)
    {
        var assessment = await AssessAsync(paths, folderId, candidatePath, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (assessment.Confidence == RelinkConfidence.None)
        {
            throw new InvalidOperationException(assessment.Reason);
        }

        if (assessment.Confidence == RelinkConfidence.Low && !confirmedByUser)
        {
            throw new InvalidOperationException("Confirmation needed: " + assessment.Reason);
        }

        var folder = await new LibraryFolderService().RelinkAsync(paths, folderId, candidatePath, cancellationToken).ConfigureAwait(false);
        return (folder, assessment);
    }

    private static async Task<Dictionary<string, string>> LoadHashesAsync(LibraryPaths paths, IReadOnlyList<string> assetIds, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in assetIds)
        {
            var hash = await new CatalogHealthQueries(paths).Sha256OfAsync(id, cancellationToken).ConfigureAwait(false);
            if (hash is not null)
            {
                result[id] = hash;
            }
        }

        return result;
    }

    private static RelinkAssessment None(string reason) => new(RelinkConfidence.None, 0, 0, 0, 0, 0, reason);
}
