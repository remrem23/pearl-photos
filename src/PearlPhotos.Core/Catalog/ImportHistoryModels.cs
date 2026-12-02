namespace PearlPhotos.Core;

/// <summary>
/// A picture of an import session for Import history: an item the session imported, with its small thumbnail when the
/// thumbnail exists (paths are relative to the library root, as in the catalog).
/// </summary>
public sealed record ImportPreviewView(
    string AssetId,
    string OriginalFilename,
    MediaType MediaType,
    string? SmallThumbnailPath,
    ThumbnailStatus SmallThumbnailStatus);

/// <summary>An item an import session could not import, with the pipeline's error code and message.</summary>
public sealed record ImportFailureView(
    string Filename,
    string? ErrorCode,
    string? ErrorMessage);
