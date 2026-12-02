namespace PearlPhotos.Core;

/// <summary>
/// Date-grouped catalog assets for the Library grid: a day's, or (<paramref name="IsHeaderless"/>, T190) every photo of
/// the page in one group without a header (Favorites and an open album; the date is that of its first photo).
/// </summary>
public sealed record LibraryTimelineGroup(
    string DateKey,
    int Year,
    int Month,
    int Day,
    string DisplayLabel,
    IReadOnlyList<LibraryAssetView> Items,
    bool IsHeaderless = false);
