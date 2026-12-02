namespace PearlPhotos.Core;

public enum LibraryCatalogSortMode
{
    NewestFirst,
    OldestFirst,
    ImportedNewestFirst,
    ImportedOldestFirst,
    FilenameAscending,
    FilenameDescending
}

/// <summary>
/// How the grid's photos are gathered under headers (T185, T190). By day ("24 October 2026"; sorted by import date, the
/// days of import: "Today", "Yesterday", "12 November"), or not at all where photos are few and far between (Favorites,
/// an open album: one grid in the chosen order, as Apple Photos and Google Photos show them; by month or by year a
/// scattered favorite still had a header of its own).
/// </summary>
public enum LibraryTimelineGrouping
{
    Day,
    None
}

/// <summary>
/// Basic local catalog query. Search is local metadata search, not OCR, faces, semantic search, or online lookup.
/// </summary>
public sealed record LibraryCatalogQuery(
    MediaType? MediaType = null,
    bool IncludeDeleted = false,
    bool IncludeHidden = false,
    string? ImportSessionId = null,
    string? SearchText = null,
    int Limit = 100,
    int Offset = 0,
    bool OrderDescending = true,
    bool IncludeLivePhotoComponents = false,
    DateTimeOffset? DateFromUtc = null,
    DateTimeOffset? DateToUtc = null,
    DateTimeOffset? ImportedFromUtc = null,
    DateTimeOffset? ImportedToUtc = null,
    string? CameraMake = null,
    string? CameraModel = null,
    bool? HasGps = null,
    bool? IsFavorite = null,
    bool? IsLivePhoto = null,
    LibraryCatalogSortMode SortMode = LibraryCatalogSortMode.NewestFirst,
    string? AlbumId = null,
    TimeZoneInfo? TimeZone = null,
    LibraryTimelineGrouping Grouping = LibraryTimelineGrouping.Day,
    IReadOnlyList<string>? AssetIds = null)
{
    /// <summary>The time zone whose calendar days and months the timeline uses (the computer's own unless a test sets one).</summary>
    public TimeZoneInfo Zone => TimeZone ?? TimeZoneInfo.Local;
}

public sealed record LibraryFilterPreset(
    string Key,
    string Label,
    LibraryCatalogQuery Query,
    bool IsActive = false)
{
    public static IReadOnlyList<LibraryFilterPreset> Defaults { get; } =
    [
        new("all", "All Photos", new LibraryCatalogQuery()),
        new("photos", "Photos", new LibraryCatalogQuery(MediaType: MediaType.Photo)),
        new("videos", "Videos", new LibraryCatalogQuery(MediaType: MediaType.Video)),
        new("live", "Live Photos", new LibraryCatalogQuery(IsLivePhoto: true)),
        new("favorites", "Favorites", new LibraryCatalogQuery(IsFavorite: true)),
        new("recent", "Recently Added", new LibraryCatalogQuery(SortMode: LibraryCatalogSortMode.ImportedNewestFirst)),
        new("gps", "With GPS", new LibraryCatalogQuery(HasGps: true))
    ];
}
