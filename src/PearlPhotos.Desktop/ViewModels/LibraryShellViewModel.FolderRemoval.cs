using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// T126, the owner's decision D38: a folder removed from the library goes completely (its records, previews and
/// background jobs; the files on disk stay). Folders removed before this left their records behind, hidden: they are
/// cleaned once, in the background, when the library opens.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    /// <summary>The cleanup of records of folders removed earlier (started when the library opens): awaited by tests.</summary>
    public Task RemovedFolderCleanup { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// "12 items of this folder will leave the library. 3 of them will leave albums and Favorites. The files on disk
    /// stay." The album sentence only when some are in an album or Favorites.
    /// </summary>
    internal static string RemoveFolderMessage(PearlPhotos.Storage.LibraryFolderRemovalPreview preview)
    {
        var sentences = new List<string> { PearlText.Plural(Strings.Library_RemoveFolderMessage, preview.Items) };
        if (preview.InAlbumsOrFavorites > 0)
        {
            sentences.Add(PearlText.Plural(Strings.Library_RemoveFolderAlbums, preview.InAlbumsOrFavorites));
        }

        sentences.Add(Strings.Library_RemoveFolderFilesKept);
        return string.Join(" ", sentences);
    }

    /// <summary>The folder "Add folder" is reading now, and how to stop it (T137).</summary>
    private sealed class FolderBeingAdded(string path, CancellationTokenSource stop)
    {
        public string Path { get; } = path;

        public CancellationTokenSource Stop { get; } = stop;

        /// <summary>Stopped because the same folder is being removed: the add says nothing of its own.</summary>
        public bool StoppedForRemoval { get; set; }

        /// <summary>Set when the add has ended, however it ended.</summary>
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private FolderBeingAdded? folderBeingAdded;

    /// <summary>T172: the folder being removed now (its row says so, also when the list is read again meanwhile).</summary>
    private sealed class RemovingFolder(string id, int items, string text)
    {
        public string Id { get; } = id;

        public int Items { get; } = items;

        public string Text { get; } = text;

        public double? Fraction { get; set; }
    }

    private RemovingFolder? removingFolder;

    /// <summary>Tests: a folder is being removed now.</summary>
    internal bool IsRemovingFolder => removingFolder is not null;

    /// <summary>Tests: awaited after "Remove" is confirmed and the row says so, before the folder is removed (or fails).</summary>
    internal Func<Task>? FolderRemovalHold { get; set; }

    /// <summary>
    /// T137: "Remove" pressed while the same folder is still being added. Its walk stops first, and the removal waits for
    /// it to end: before, both wrote the catalog at once, the removal failed with "database is locked", the walk went on,
    /// then the add failed the same way, and the folder left a minute later as if Pearl had hung.
    /// </summary>
    private async Task StopAddingFolderAsync(string folderPath)
    {
        if (folderBeingAdded is not { } adding || !SameFolderPath(adding.Path, folderPath))
        {
            return;
        }

        PearlLog.Info("folders", $"Remove pressed while {folderPath} was being added: its walk stops first.");
        adding.StoppedForRemoval = true;
        LibraryIndexingStatus = PearlText.Format(Strings.Folders_StoppingForRemoval, System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(folderPath)));
        try
        {
            adding.Stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Ended just now.
        }

        await adding.Done.Task.ConfigureAwait(true);
        LibraryIndexingStatus = "";
    }

    private static bool SameFolderPath(string first, string second)
    {
        try
        {
            return string.Equals(
                System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(first)),
                System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(second)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or System.IO.PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// The folder's walk stops first if it is still being added (T137), the background work too (its queues hold the
    /// folder's records), the folder's records go, then the work starts again over what the library holds now.
    /// </summary>
    private async Task RemoveFolderCompletelyAsync(LibraryPaths paths, LibraryFolderRowViewModel folder, IProgress<double>? progress = null)
    {
        await StopAddingFolderAsync(folder.RootPath).ConfigureAwait(true);
        await StopLibraryServicesAsync().ConfigureAwait(true);
        try
        {
            await coordinator.RemoveLibraryFolderAsync(paths, folder.Id, CancellationToken.None, progress).ConfigureAwait(true);
        }
        finally
        {
            await StartLibraryServicesAsync(paths, CancellationToken.None).ConfigureAwait(true);
        }
    }

    private async Task CleanRemovedFolderLeftoversAsync(LibraryPaths paths)
    {
        try
        {
            ReportActivity(BackgroundActivityFeed.Kinds.FolderCleanup, true, 0, 0);
            if (await coordinator.RemoveRemovedFolderLeftoversAsync(paths).ConfigureAwait(false) is { } cleaned)
            {
                // The size, the counts and the background line follow at once (the cleanup is logged by the service).
                PostToUi(() =>
                {
                    StatusMessage = PearlText.Format(Strings.Library_RemovedFolderLeftovers, cleaned.Records);
                    RequestHealthBackgroundRefresh();
                });
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Nothing removed (no backup, the library closing): tried again at the next opening.
            PearlLog.Warning("folders", "Records of removed folders were not cleaned up this time.", ex);
        }
        finally
        {
            ReportActivity(BackgroundActivityFeed.Kinds.FolderCleanup, false, 0, 0);
        }
    }
}
