using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Import;

/// <summary>
/// The finalization item was moved to its destination but the catalog commit failed and the file could not be moved
/// back. The item keeps its plan and stays Pending; startup recovery completes it from the plan.
/// </summary>
public sealed class ImportFinalizationPendingException : IOException
{
    public ImportFinalizationPendingException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// Moves a verified staged file into its managed destination and commits it to the catalog, in an order that can be
/// recovered after a crash at any point:
/// 1. the plan (asset id, destination, staged SHA-256 and size) is written to the import item;
/// 2. the staged file is renamed to the destination (never over an existing file);
/// 3. asset, hash, pending thumbnail state, metadata job and item status are committed in one transaction.
/// If step 3 fails, the file is moved back to Staging so no uncatalogued file is left in the destination.
/// </summary>
public sealed class ManagedImportFinalizer
{
    private readonly ImportFinalizationStore store;
    private readonly Func<string, Task>? faultHook;

    public ManagedImportFinalizer(LibraryPaths paths, ImportFinalizationStore? store = null, Func<string, Task>? faultHook = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        this.store = store ?? new ImportFinalizationStore(paths);
        this.faultHook = faultHook;
    }

    public async Task FinalizeAsync(
        ImportFinalizationPlan plan,
        Asset asset,
        string stagingPath,
        string destinationPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(asset);
        await store.RecordPlanAsync(plan, cancellationToken).ConfigureAwait(false);
        await InvokeAsync("planned").ConfigureAwait(false);

        // Never over an existing file; on another disk never a partial file under the photo's name (T92).
        await MoveIntoPlaceAsync(stagingPath, destinationPath).ConfigureAwait(false);
        try
        {
            await InvokeAsync("moved").ConfigureAwait(false);
            await store.CommitAsync(asset, plan.StagedSha256, plan.ItemId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (TryMoveBack(destinationPath, stagingPath))
            {
                throw;
            }

            throw new ImportFinalizationPendingException(
                "The file reached its destination but could not be recorded in the catalog. It will be completed the next time the library opens.",
                ex);
        }
    }

    /// <summary>The name a file has while it is copied to another disk: <c>IMG_0001.JPG.pearl-partial</c>.</summary>
    internal const string PartialSuffix = ".pearl-partial";

    /// <summary>
    /// T92 (T85 review, 7): moves the staged file to its destination, never over an existing file. On the same disk
    /// that is one rename. On another disk Windows' move is a copy and a delete, and a crash or power cut in the middle
    /// left a partial file under the photo's name that recovery then took for a different file. Here the copy goes to
    /// <see cref="PartialSuffix"/> next to the destination (a name no walk takes for a photo), is flushed to the disk,
    /// then renamed; the staged file is removed last, so recovery always finds a whole copy in Staging until then.
    /// </summary>
    internal static async Task MoveIntoPlaceAsync(string stagingPath, string destinationPath, bool? copy = null)
    {
        if (File.Exists(destinationPath))
        {
            throw new IOException($"The file '{destinationPath}' already exists.");
        }

        if (!(copy ?? !OnSameDisk(stagingPath, destinationPath)))
        {
            File.Move(stagingPath, destinationPath);
            return;
        }

        var partialPath = destinationPath + PartialSuffix;
        try
        {
            await using (var source = new FileStream(stagingPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true))
            await using (var target = new FileStream(partialPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true))
            {
                // Not cancellable once started, like the move it replaces: the file is either whole or not there.
                await source.CopyToAsync(target, CancellationToken.None).ConfigureAwait(false);
                target.Flush(flushToDisk: true);
            }

            File.SetLastWriteTimeUtc(partialPath, File.GetLastWriteTimeUtc(stagingPath));
            File.Move(partialPath, destinationPath);
        }
        catch
        {
            TryDelete(partialPath);
            throw;
        }

        // The photo is whole in its place; the staged copy is no longer needed (a failure here only leaves Staging).
        TryDelete(stagingPath);
    }

    /// <summary>Removes a partial copy a crash left next to the destination.</summary>
    internal static void DeletePartial(string destinationPath) => TryDelete(destinationPath + PartialSuffix);

    private static bool OnSameDisk(string first, string second)
        => string.Equals(Path.GetPathRoot(Path.GetFullPath(first)), Path.GetPathRoot(Path.GetFullPath(second)), StringComparison.OrdinalIgnoreCase);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool TryMoveBack(string destinationPath, string stagingPath)
    {
        try
        {
            if (File.Exists(destinationPath) && !File.Exists(stagingPath))
            {
                File.Move(destinationPath, stagingPath);
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return false;
    }

    private Task InvokeAsync(string stage) => faultHook?.Invoke(stage) ?? Task.CompletedTask;
}
