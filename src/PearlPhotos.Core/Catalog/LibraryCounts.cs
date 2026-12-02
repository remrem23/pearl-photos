namespace PearlPhotos.Core;

/// <summary>
/// T121: the numbers a person sees about the library, from one place, so they add up wherever they are shown (Home, the
/// end of an import, the sidebar). Always <c>Photos + Videos + Other == ItemsInFeed</c>; Other is 0 unless an old
/// library holds items of no known kind.
/// </summary>
/// <param name="ItemsInFeed">The tiles of All photos: not in Trash, not hidden, a Live Photo's movie inside its photo.</param>
/// <param name="Photos">Of them, photos: RAW and Live Photos included.</param>
/// <param name="Videos">Of them, videos.</param>
/// <param name="Other">Of them, neither (0 in a library made by this Pearl).</param>
/// <param name="LivePhotos">Of the photos, Live Photos (their movie is in the library and inside the photo's tile).</param>
/// <param name="Raw">Of the photos, RAW files (ARW, DNG).</param>
/// <param name="FilesInLibrary">The files the library holds outside Trash and Hidden: the tiles plus the Live Photo movies inside them.</param>
/// <param name="DetailsWaiting">Files whose date and details Pearl has not read yet (they show by their file date meanwhile).</param>
public sealed record LibraryCounts(
    int ItemsInFeed,
    int Photos,
    int Videos,
    int Other,
    int LivePhotos,
    int Raw,
    int FilesInLibrary,
    int DetailsWaiting)
{
    /// <summary>Live Photo movies inside their photo's tile (they are files of the library, not tiles).</summary>
    public int LivePhotoMoviesInsidePhotos => FilesInLibrary - ItemsInFeed;
}
