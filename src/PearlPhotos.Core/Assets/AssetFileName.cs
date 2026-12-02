namespace PearlPhotos.Core;

/// <summary>
/// Original and normalized file-name facts used before an import candidate becomes an asset.
/// </summary>
public sealed record AssetFileName(
    string OriginalFilename,
    string Extension,
    string SanitizedBaseName);
