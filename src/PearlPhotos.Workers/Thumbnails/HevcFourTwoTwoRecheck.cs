using PearlPhotos.Core;
using PearlPhotos.Media;
using PearlPhotos.Storage;

namespace PearlPhotos.Workers;

/// <summary>
/// T106: thumbnails of HEVC 4:2:2 movies made before the fix (Log from camera apps on the iPhone 15/16 Pro) are coloured
/// noise. Once per library, each movie with a made thumbnail has its header read (only the header; on a hard disk in the
/// order the files lie) and the HEVC 4:2:2 ones go back to the queue, so they are made again by themselves. A file
/// written in the library's cache marks the check as done; until every movie could be read it is tried again at the next
/// opening (a folder on a disk that is not plugged in, for instance).
/// </summary>
public static class HevcFourTwoTwoRecheck
{
    /// <summary>The mark in the library's thumbnail cache: the check is done.</summary>
    public const string DoneFileName = "hevc-422-rechecked.txt";

    private static readonly string[] Extensions = [".mov", ".mp4", ".m4v", ".3gp", ".3g2"];

    /// <summary>Checks the library's movies if it was not done yet; returns how many thumbnails went back to the queue.</summary>
    public static async Task<int> RunAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var done = Path.Combine(paths.ThumbnailCache, DoneFileName);
        if (File.Exists(done))
        {
            return 0;
        }

        var ids = await new ThumbnailStateStore(paths).ListMadeThumbnailsAsync(Extensions, cancellationToken).ConfigureAwait(false);
        var assets = ids.Count == 0 ? [] : await new AssetRepository(paths).GetByIdsAsync(ids, cancellationToken).ConfigureAwait(false);
        var movies = assets.Select(asset => (Asset: asset, Path: TryResolve(paths, asset))).ToList();
        var unread = 0;
        var fourTwoTwo = new List<string>();
        foreach (var (asset, path) in DiskReadOrder.Order(movies, movie => movie.Path, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (path is null)
            {
                unread++;
                continue;
            }

            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
                if (QuickTimeKeyFrames.HevcFormatOf(stream) is { ChromaFormat: 2 })
                {
                    fourTwoTwo.Add(asset.Id);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                unread++;
            }
        }

        var requeued = await new CatalogHealthQueries(paths).RequeueThumbnailsAsync(fourTwoTwo, cancellationToken).ConfigureAwait(false);
        if (unread == 0)
        {
            Directory.CreateDirectory(paths.ThumbnailCache);
            await File.WriteAllTextAsync(
                done,
                $"T106: {movies.Count} movies checked, {fourTwoTwo.Count} HEVC 4:2:2 thumbnails queued again, {DateTimeOffset.UtcNow:O}{Environment.NewLine}",
                CancellationToken.None).ConfigureAwait(false);
        }

        return requeued;
    }

    private static string? TryResolve(LibraryPaths paths, Asset asset)
    {
        try
        {
            return AssetOriginalPathResolver.ResolveAbsolutePath(paths, asset);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
