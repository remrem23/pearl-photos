using System.Windows.Media;
using PearlPhotos.Core;
using PearlPhotos.Storage;
using PearlPhotos.Desktop.QuickView;

namespace PearlPhotos.Desktop;

/// <summary>
/// T160: Similar photos in the left menu (Manage, after Duplicates, apart from them), tagged "new" until it is first
/// opened. Its screen is <see cref="SimilarPhotosViewModel"/>; the search (T158) and "Put N in Pearl Trash" (T159) are
/// the coordinator's.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    public const string SimilarPage = "Similar";

    private SimilarPhotosViewModel? similarPhotos;

    public bool IsSimilarPage => CurrentPage == SimilarPage;

    /// <summary>Tests and the design capture: the search to show instead of the library's own.</summary>
    internal ISimilarPhotosService? SimilarServiceOverride { get; set; }

    /// <summary>Tests and the design capture: "Put N in Pearl Trash" and its undo, with the search above.</summary>
    internal (Func<LibraryPaths, IReadOnlyList<KeepAndTrashGroup>, Task<KeepAndTrashAction>> Apply,
        Func<LibraryPaths, KeepAndTrashAction, Task<KeepAndTrashUndoResult>> Undo)? SimilarMovesOverride { get; set; }

    public SimilarPhotosViewModel SimilarPhotos => similarPhotos ??= new SimilarPhotosViewModel(
        SimilarServiceOverride ?? coordinator.SimilarPhotos,
        () => currentPaths,
        (paths, groups) => SimilarMovesOverride is { } moves ? moves.Apply(paths, groups) : coordinator.KeepAndTrashAsync(paths, groups),
        (paths, action) => SimilarMovesOverride is { } moves ? moves.Undo(paths, action) : coordinator.UndoKeepAndTrashAsync(paths, action),
        LoadSimilarLargeImageAsync,
        SimilarThumbnailsOverride);

    /// <summary>Tests: the section's thumbnails from a cache of their own (one that never answers, or fails).</summary>
    internal ThumbnailImageCache? SimilarThumbnailsOverride { get; set; }

    /// <summary>The "new" tag beside Similar photos until it is first opened.</summary>
    public bool IsSimilarNew => !appSettings.SimilarPhotosOpened;

    public Task SimilarPageLoad { get; private set; } = Task.CompletedTask;

    private async Task OpenSimilarPageAsync()
    {
        if (!appSettings.SimilarPhotosOpened)
        {
            await SaveUpdateSettingsAsync(settings => settings with { SimilarPhotosOpened = true }).ConfigureAwait(true);
            OnPropertyChanged(nameof(IsSimilarNew));
        }

        await SimilarPhotos.OpenAsync().ConfigureAwait(true);
    }

    /// <summary>A shot at screen size from its original (the 256 px thumbnail is shown until then).</summary>
    private async Task<ImageSource?> LoadSimilarLargeImageAsync(LibraryPaths paths, SimilarFrame frame, CancellationToken cancellationToken)
    {
        var details = await coordinator.GetAssetDetailsAsync(paths, frame.AssetId, cancellationToken).ConfigureAwait(true);
        if (details?.AbsoluteLibraryPath is not { Length: > 0 } path || !System.IO.File.Exists(path))
        {
            return null;
        }

        var image = await Task.Run(() => QuickViewImageLoader.Load(path, 2400), cancellationToken).ConfigureAwait(true);
        return image.Image;
    }

    /// <summary>The library closes: the search stops (what it found is saved).</summary>
    private Task StopSimilarSearchAsync()
        => SimilarServiceOverride is null && SimilarStarted ? coordinator.SimilarPhotos.StopSearchAsync() : Task.CompletedTask;

    private bool SimilarStarted => similarPhotos is not null;
}
