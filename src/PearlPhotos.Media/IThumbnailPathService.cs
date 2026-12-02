using PearlPhotos.Core;

namespace PearlPhotos.Media;

public interface IThumbnailPathService
{
    string GetSmallThumbnailPath(LibraryPaths paths, string assetId);

    string GetMediumThumbnailPath(LibraryPaths paths, string assetId);

    string GetRelativeSmallThumbnailPath(string assetId);

    string GetRelativeMediumThumbnailPath(string assetId);
}
