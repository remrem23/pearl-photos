using PearlPhotos.Core;

namespace PearlPhotos.Media;

public interface IExifToolJsonParser
{
    ExtractedMetadata Parse(string assetId, string json);
}

