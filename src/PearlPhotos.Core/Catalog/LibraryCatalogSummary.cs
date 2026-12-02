namespace PearlPhotos.Core;

/// <summary>
/// Lightweight catalog totals for diagnostics and smoke/debug output.
/// </summary>
/// <param name="PhotosCount">Photos, RAW included (T121); <paramref name="RawCount"/> says how many of them are RAW.</param>
public sealed record LibraryCatalogSummary(
    int TotalAssets,
    int PhotosCount,
    int VideosCount,
    int RawCount,
    int DeletedCount,
    int HiddenCount,
    int CompletedSmallThumbnailsCount,
    int CompletedMediumThumbnailsCount,
    int RecentImportSessionsCount);
