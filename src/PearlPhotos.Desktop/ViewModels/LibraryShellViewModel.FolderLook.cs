using System.IO;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

/// <summary>
/// T185: a library folder taken away (a flash drive unplugged, a share offline) reads "Not available now" on Import from
/// a folder, in Settings → Library and on Library health's card as soon as the folder list is read, not only after the
/// folder's next walk. Each folder is looked for off the window's thread; a drive that does not answer in time (a sleeping
/// network drive) keeps what the catalog knows.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    /// <summary>How long a folder may take to say whether it is there; longer is no answer.</summary>
    internal TimeSpan FolderLookTimeout { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>Whether a folder is there (tests: a folder that answers slowly).</summary>
    internal Func<string, bool> FolderExists { get; set; } = Directory.Exists;

    /// <summary>The look made when Import from a folder opened (tests wait for it).</summary>
    internal Task FolderLookLoad { get; private set; } = Task.CompletedTask;

    private async Task LookForLibraryFoldersAsync(IReadOnlyList<LibraryFolderRowViewModel> rows)
    {
        var exists = FolderExists;
        var timeout = FolderLookTimeout;
        var looks = rows
            .Where(row => row.IsActive && !row.IsPearlOriginals)
            .Select(async row =>
            {
                var path = row.AbsoluteRootPath;
                try
                {
                    var found = await Task.Run(() => exists(path)).WaitAsync(timeout).ConfigureAwait(true);
                    return (Row: row, Missing: (bool?)!found);
                }
                catch (TimeoutException)
                {
                    return (Row: row, Missing: null);
                }
            })
            .ToList();

        var changed = false;
        foreach (var (row, missing) in await Task.WhenAll(looks).ConfigureAwait(true))
        {
            if (missing is not { } gone)
            {
                continue;
            }

            changed |= row.IsMissingNow != gone;
            row.IsMissingNow = gone;
            if (gone && row.Folder.Availability != LibraryFolderAvailability.Unavailable)
            {
                // The catalog learns it too (Library health's rows, Duplicates): the folder is walked now.
                folderMonitor?.RequestReconcile(row.Id);
            }
        }

        if (changed)
        {
            RaiseLibraryHealthCards();
        }
    }
}
