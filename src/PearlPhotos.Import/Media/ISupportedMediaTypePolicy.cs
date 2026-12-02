using PearlPhotos.Core;

namespace PearlPhotos.Import;

public interface ISupportedMediaTypePolicy
{
    bool IsSupported(string filenameOrExtension);

    string NormalizeExtension(string filenameOrExtension);

    MediaType GetMediaTypeGuess(string filenameOrExtension);

    /// <summary>
    /// The media type of a file on disk: the extension decides, except that a file with a movie extension whose
    /// content is an image (some exports save a JPEG or HEIC as ".MOV") is a photo. Reads only the first bytes.
    /// </summary>
    MediaType GetMediaType(string filePath, string fileName);
}
