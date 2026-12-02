using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

public sealed record AlbumSelection(string? ExistingAlbumId, string? NewAlbumName);

public interface IAlbumPickerService
{
    AlbumSelection? ChooseAlbum(IReadOnlyList<AlbumSummary> albums);

    /// <summary>
    /// Asks for a new album name. <paramref name="save"/> is called with the name when the user saves; it returns
    /// null when the rename is done, or a message that is shown next to the name field (the dialog then stays open).
    /// Returns true when the album was renamed.
    /// </summary>
    Task<bool> RenameAlbumAsync(
        string currentName,
        IReadOnlyCollection<string> otherAlbumNames,
        Func<string, Task<string?>> save);

    /// <summary>
    /// Asks for the name of a new album (New album, T52). <paramref name="save"/> creates it and returns null, or a message
    /// shown next to the name field. Returns true when the album was created.
    /// </summary>
    Task<bool> NameNewAlbumAsync(IReadOnlyCollection<string> albumNames, Func<string, Task<string?>> save)
        => Task.FromResult(false);
}
