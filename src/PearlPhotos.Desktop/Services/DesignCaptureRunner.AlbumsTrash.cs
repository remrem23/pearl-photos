using System.IO;
using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

public static partial class DesignCaptureRunner
{
    /// <summary>An album name of 78 letters: the open album's header and the card must keep the count and ⋯ in view.</summary>
    internal const string LongAlbumName = "Summer at the sea with the whole family, our friends and their dogs, July 2024";

    /// <summary>
    /// Albums and Trash (T52), on the capture's own temporary library only: the Albums page without albums and with them
    /// (one with a long name), an open album with that long name, an empty album, both album dialogs in both of their
    /// ways, then Trash and Trash emptied (the capture's confirmation accepts; only its own synthetic library changes).
    /// </summary>
    private static async Task CaptureAlbumsAndTrashAsync(MainWindow window, LibraryShellViewModel viewModel, DesktopLibraryCoordinator coordinator, string libraryPath, string outputDirectory)
    {
        if (DesignCaptureLibrary.TryGetWorkRoot(libraryPath) is null)
        {
            Console.WriteLine($"Albums capture skipped: not a capture library ({libraryPath}).");
            return;
        }

        async Task SaveAsync(string name)
        {
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            await Task.Delay(400).ConfigureAwait(true);
            ParkPointerOutside(window);
            SaveLiveWindow(window, null, 1.0, Path.Combine(outputDirectory, $"albums-{name}.png"));
            Console.WriteLine($"Design capture saved: albums-{name}.png");
        }

        var paths = LibraryPaths.FromRoot(libraryPath);
        viewModel.NavigateToPage(LibraryShellViewModel.AlbumsNavigation);
        await viewModel.RefreshAlbumsAsync().ConfigureAwait(true);
        if (viewModel.HasNoAlbums)
        {
            await SaveAsync("page-empty").ConfigureAwait(true);
        }

        var photos = (await new AssetRepository(paths).ListAsync().ConfigureAwait(true))
            .Where(asset => asset.MediaType == MediaType.Photo && !asset.IsDeleted)
            .OrderBy(asset => asset.OriginalFilename, StringComparer.OrdinalIgnoreCase)
            .ToList();
        async Task<AlbumSummary> AlbumAsync(string name, int count)
        {
            var album = await coordinator.CreateAlbumAsync(paths, name).ConfigureAwait(true);
            foreach (var photo in photos.Take(count))
            {
                await coordinator.AddAssetToAlbumAsync(paths, album.AlbumId, photo.Id).ConfigureAwait(true);
            }

            return album;
        }

        await AlbumAsync("Summer 2024", 8).ConfigureAwait(true);
        var longAlbum = await AlbumAsync(LongAlbumName, 3).ConfigureAwait(true);
        var trip = await AlbumAsync("Trip", 0).ConfigureAwait(true);
        await viewModel.RefreshAlbumsAsync().ConfigureAwait(true);
        await SaveAsync("page").ConfigureAwait(true);

        if (viewModel.Albums.FirstOrDefault(card => card.AlbumId == longAlbum.AlbumId) is { } longCard)
        {
            await viewModel.OpenAlbumAsync(longCard).ConfigureAwait(true);
            await SaveAsync("open-long-name").ConfigureAwait(true);
        }

        if (viewModel.Albums.FirstOrDefault(card => card.AlbumId == trip.AlbumId) is { } tripCard)
        {
            await viewModel.OpenAlbumAsync(tripCard).ConfigureAwait(true);
            await SaveAsync("open-empty").ConfigureAwait(true);
        }

        // The dialogs: Add to album in each way, Rename with the album's own name, New album.
        var summaries = viewModel.Albums.Select(card => card.Album).ToArray();
        SaveDialog(new AlbumPickerWindow(summaries), Path.Combine(outputDirectory, "albums-dialog-add-existing.png"));
        var picker = new AlbumPickerWindow(summaries);
        if (picker.DataContext is AlbumPickerViewModel pickerModel)
        {
            pickerModel.IsCreateMode = true;
            pickerModel.NewAlbumName = "Holidays";
        }

        SaveDialog(picker, Path.Combine(outputDirectory, "albums-dialog-add-new.png"));
        var names = summaries.Select(album => album.Name).ToArray();
        SaveDialog(
            new AlbumRenameWindow(new AlbumRenameViewModel("Summer 2024", names.Where(name => name != "Summer 2024").ToArray()), _ => Task.FromResult<string?>(null)),
            Path.Combine(outputDirectory, "albums-dialog-rename.png"));
        SaveDialog(
            new AlbumRenameWindow(new AlbumRenameViewModel("", names, isNew: true) { Name = "Holidays" }, _ => Task.FromResult<string?>(null)),
            Path.Combine(outputDirectory, "albums-dialog-new.png"));
        Console.WriteLine("Design capture saved: albums-dialog-*.png");

        // Trash, then emptied.
        viewModel.NavigateToPage(LibraryShellViewModel.TrashPage);
        await viewModel.RefreshTrashAsync().ConfigureAwait(true);
        viewModel.SelectedTrashItem ??= viewModel.TrashItems.FirstOrDefault(item => item.MediaKind == "Video") ?? viewModel.TrashItems.FirstOrDefault();
        await SaveAsync("trash").ConfigureAwait(true);
        await viewModel.EmptyTrashAsync().ConfigureAwait(true);
        Console.WriteLine($"Design capture: Empty trash: {viewModel.StatusMessage} ({viewModel.TrashCount} left)");
        viewModel.DismissNotice();
        await SaveAsync("trash-empty").ConfigureAwait(true);
        viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
    }
}
