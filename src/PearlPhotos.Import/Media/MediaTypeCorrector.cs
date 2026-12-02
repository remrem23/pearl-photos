using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Import;

/// <summary>
/// Corrects catalog rows that an earlier build typed by extension alone: a video whose file is really an image
/// (some exports save a JPEG or HEIC as ".MOV") becomes a photo, and (T130) a photo whose file is really a QuickTime
/// movie (a Live Photo's movie saved as ".HEIC" or ".JPG") becomes a video. Only videos without a finished preview and
/// photos whose preview or details failed are checked, and only the first bytes of each file are read; files are
/// never changed.
/// </summary>
public sealed class MediaTypeCorrector
{
    private readonly Func<Func<Task>, CancellationToken, Task> writeGate;

    /// <param name="writeGate">Wraps the catalog write, for example in the library write lock.</param>
    public MediaTypeCorrector(Func<Func<Task>, CancellationToken, Task>? writeGate = null)
    {
        this.writeGate = writeGate ?? ((write, _) => write());
    }

    /// <summary>Returns how many assets changed type (videos that became photos and, T130, photos that became videos).</summary>
    public async Task<int> CorrectAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var store = new MediaTypeCorrectionStore(paths);
        var movies = new List<string>();
        foreach (var row in await store.LoadFailedPhotosAsync(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            // T130: a Live Photo's movie saved as ".HEIC" or ".JPG" whose preview failed as a photo.
            if (row.AbsolutePath is not null
                && MediaContentSniffer.IsMovieDisguiseExtension(row.Extension)
                && MediaContentSniffer.SniffFile(row.AbsolutePath) == SniffedContent.Movie)
            {
                movies.Add(row.AssetId);
            }
        }

        var changed = 0;
        if (movies.Count > 0)
        {
            await writeGate(async () => changed += await store.ReclassifyAsVideosAsync(movies, cancellationToken).ConfigureAwait(false), cancellationToken)
                .ConfigureAwait(false);
        }

        var images = new List<string>();
        foreach (var row in await store.LoadUnconfirmedVideosAsync(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (row.AbsolutePath is not null
                && MediaContentSniffer.IsVideoExtension(row.Extension)
                && MediaContentSniffer.IsImage(MediaContentSniffer.SniffFile(row.AbsolutePath)))
            {
                images.Add(row.AssetId);
            }
        }

        if (images.Count == 0)
        {
            return changed;
        }

        await writeGate(async () => changed += await store.ReclassifyAsPhotosAsync(images, cancellationToken).ConfigureAwait(false), cancellationToken)
            .ConfigureAwait(false);
        return changed;
    }
}
