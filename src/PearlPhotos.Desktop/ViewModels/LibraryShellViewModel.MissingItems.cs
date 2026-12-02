using System.Windows.Input;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// Library Health → "Review missing items…" (T21): records whose file was deleted or moved outside Pearl while its
/// folder is there. Never part of "Fix safe issues": the person sees the list, chooses, and confirms; a catalog backup
/// is made first and only Pearl's records go.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    private ICommand? reviewMissingItemsCommand;

    public ICommand ReviewMissingItemsCommand
        => reviewMissingItemsCommand ??= new AsyncRelayCommand(ReviewMissingItemsAsync, () => HasLibrary && !IsBusy);

    /// <summary>The latest check found records of files that are gone.</summary>
    public bool HasMissingItems => LibraryHealth.HasMissingItems;

    /// <summary>What the last removal did (tests).</summary>
    internal MissingItemsRemoval? LastMissingItemsRemoval { get; private set; }

    public Task ReviewMissingItemsAsync()
        => RunGuardedAsync(async () =>
        {
            var paths = RequirePaths();
            // The files are looked at again now; an old mark is never enough.
            var items = await coordinator.FindMissingItemsAsync(paths).ConfigureAwait(true);
            if (items.Count == 0)
            {
                ShowResult(Strings.Missing_NothingToRemove);
                await RecheckHealthAsync().ConfigureAwait(true);
                return;
            }

            var dialog = new MissingItemsDialogViewModel(items);
            if (!missingItemsDialogService.Confirm(dialog) || dialog.SelectedAssetIds.Count == 0)
            {
                StatusMessage = "Nothing was removed.";
                if (dialog.OpenBackupsRequested)
                {
                    OpenBackups();
                }

                return;
            }

            var result = await coordinator.RemoveMissingItemsAsync(paths, dialog.SelectedAssetIds).ConfigureAwait(true);
            LastMissingItemsRemoval = result;
            thumbnailService?.NotifyCatalogChanged();
            await RefreshAllCoreAsync(CancellationToken.None).ConfigureAwait(true);
            await RecheckHealthAsync().ConfigureAwait(true);
            ShowResult(PearlText.Plural(Strings.Missing_Removed, result.Removed.Count)
                + (result.Skipped > 0 ? " " + PearlText.Format(Strings.Missing_Kept, result.Skipped) : ""));
        }, Strings.Missing_RemoveFailed);

    private async Task RecheckHealthAsync()
    {
        if (healthMonitor is { } monitor)
        {
            await monitor.CheckAsync(HealthCheckDepth.Quick).ConfigureAwait(true);
            ApplyLibraryHealth(monitor.Current);
        }
    }
}
