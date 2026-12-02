using PearlPhotos.Core;

namespace PearlPhotos.Media;

/// <summary>
/// Minimal media boundary for future local metadata extraction.
/// </summary>
public interface IMediaMetadataReader
{
    ValueTask<MediaMetadata?> ReadAsync(string originalLibraryRelativePath, CancellationToken cancellationToken = default);
}
