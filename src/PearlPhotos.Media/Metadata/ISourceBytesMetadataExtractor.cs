using PearlPhotos.Core;

namespace PearlPhotos.Media;

/// <summary>An extractor that can read a still's details from bytes already in memory (the import pass, T88).</summary>
public interface ISourceBytesMetadataExtractor
{
    MetadataExtractionResult ExtractFromBytes(Asset asset, byte[] sourceBytes);

    /// <summary>A movie's details from its header (moov body), already read; null header: the details its name gives.</summary>
    MetadataExtractionResult ExtractMovie(Asset asset, byte[]? moov);
}
