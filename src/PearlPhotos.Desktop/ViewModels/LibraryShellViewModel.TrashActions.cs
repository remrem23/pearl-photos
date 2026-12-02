using System.Windows.Input;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// Trash's two buttons at the top (T52): Restore all and Empty trash, for the whole of Trash. One item is restored or
/// deleted from its own row or from its details; the buttons never depend on which row is selected. Both are off while
/// Trash is empty.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    private const int TrashBatch = 500;
    private AsyncRelayCommand? restoreAllTrashCommand;
    private AsyncRelayCommand? emptyTrashCommand;

    public ICommand RestoreAllTrashCommand => restoreAllTrashCommand ??= new AsyncRelayCommand(RestoreAllTrashAsync, CanActOnWholeTrash);

    public ICommand EmptyTrashCommand => emptyTrashCommand ??= new AsyncRelayCommand(EmptyTrashAsync, CanActOnWholeTrash);

    private bool CanActOnWholeTrash() => HasLibrary && TrashCount > 0 && !IsBusy;

    private void RaiseTrashActions()
    {
        restoreAllTrashCommand?.RaiseCanExecuteChanged();
        emptyTrashCommand?.RaiseCanExecuteChanged();
    }

    /// <summary>Every item in Trash, read first (page by page), so the work below never loops on an item that stays.</summary>
    private async Task<IReadOnlyList<string>> ListAllTrashAssetIdsAsync(PearlPhotos.Core.LibraryPaths paths)
    {
        var ids = new List<string>();
        for (var offset = 0; ; offset += TrashBatch)
        {
            var batch = await coordinator.GetTrashAsync(paths, TrashBatch, offset).ConfigureAwait(true);
            ids.AddRange(batch.Select(item => item.AssetId));
            if (batch.Count < TrashBatch)
            {
                return ids;
            }
        }
    }

    /// <summary>Every item back in the library (nothing is lost, so it does not ask first).</summary>
    public Task RestoreAllTrashAsync()
        => RunGuardedAsync(async () =>
        {
            var paths = RequirePaths();
            var restored = 0;
            foreach (var assetId in await ListAllTrashAssetIdsAsync(paths).ConfigureAwait(true))
            {
                await coordinator.RestoreFromTrashAsync(paths, assetId).ConfigureAwait(true);
                restored++;
            }

            SelectedTrashItem = null;
            await RefreshAllCoreAsync(CancellationToken.None).ConfigureAwait(true);
            ShowResult(PearlText.Plural(Strings.Trash_RestoredAll, restored));
        }, Strings.Trash_RestoreAllFailed);

    /// <summary>Every item deleted for good, after a question that says what happens to the files.</summary>
    public Task EmptyTrashAsync()
        => RunGuardedAsync(async () =>
        {
            var paths = RequirePaths();
            // The question counts exactly what is deleted (T91): read first, then asked, then only those go. Something
            // moved to Trash after the question stays there.
            var assetIds = await ListAllTrashAssetIdsAsync(paths).ConfigureAwait(true);
            if (assetIds.Count == 0)
            {
                await RefreshTrashCoreAsync(CancellationToken.None).ConfigureAwait(true);
                ShowResult(Strings.Trash_AlreadyEmpty);
                return;
            }

            var confirmed = confirmationService.Confirm(
                PearlText.Plural(Strings.Trash_EmptyConfirmTitle, assetIds.Count),
                Strings.Trash_EmptyConfirmMessage,
                Strings.Trash_EmptyTrash,
                ConfirmationKind.Destructive);
            if (!confirmed)
            {
                StatusMessage = Strings.Trash_EmptyCancelled;
                return;
            }

            var deleted = 0;
            try
            {
                foreach (var assetId in assetIds)
                {
                    await coordinator.PermanentlyDeleteAsync(paths, assetId).ConfigureAwait(true);
                    deleted++;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // One failed midway: the page shows what is left, and the bar says what was already deleted.
                SelectedTrashItem = null;
                await RefreshAllCoreAsync(CancellationToken.None).ConfigureAwait(true);
                throw new InvalidOperationException($"{DescribeItems(deleted)} of {assetIds.Count:N0} were deleted, then it stopped: {Reason(ex)}", ex);
            }

            SelectedTrashItem = null;
            await RefreshAllCoreAsync(CancellationToken.None).ConfigureAwait(true);

            ShowResult(PearlText.Plural(TrashCount == 0 ? Strings.Trash_DeletedAllEmpty : Strings.Trash_Deleted, deleted));
        }, Strings.Trash_EmptyFailed);
}
