using PearlPhotos.Core;

namespace PearlPhotos.Media;

public interface IThumbnailGenerator
{
    Task<ThumbnailGenerationResult> GenerateAsync(
        LibraryPaths paths,
        Asset asset,
        ThumbnailSize size,
        CancellationToken cancellationToken = default);
}
