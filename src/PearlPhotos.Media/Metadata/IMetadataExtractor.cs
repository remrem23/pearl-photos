using PearlPhotos.Core;

namespace PearlPhotos.Media;

public interface IMetadataExtractor
{
    Task<MetadataExtractionResult> ExtractAsync(
        LibraryPaths paths,
        Asset asset,
        CancellationToken cancellationToken = default);
}

