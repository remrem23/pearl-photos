using System.Collections.ObjectModel;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Import;

namespace PearlPhotos.Desktop;

/// <summary>
/// T120, T121: the end of "Show in place" as the owner asked for it. Right after the folder is listed it says what came
/// in, in снимки as the grid counts them (a Live Photo with its movie is one), then of them photos and videos, then the
/// files that were read and the other files that were skipped. The work that goes on afterwards (dates and previews) is
/// a separate calm line, here and in the sidebar, with its own numbers.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    private string folderImportKindsLine = "";
    private string folderImportFilesLine = "";
    private bool isFolderImportSkippedOpen;
    private ICommand? toggleFolderImportSkippedCommand;

    /// <summary>"39 496 фото · 5 285 видео · из них 17 488 Live Photo (фото и его видео — один снимок)".</summary>
    public string FolderImportKindsLine
    {
        get => folderImportKindsLine;
        private set
        {
            if (SetProperty(ref folderImportKindsLine, value))
            {
                OnPropertyChanged(nameof(HasFolderImportKindsLine));
            }
        }
    }

    public bool HasFolderImportKindsLine => FolderImportKindsLine.Length > 0;

    /// <summary>"Прочитано 62 608 файлов · 35 927 других файлов пропущено (XMP, AAE и т. п.)".</summary>
    public string FolderImportFilesLine
    {
        get => folderImportFilesLine;
        private set
        {
            if (SetProperty(ref folderImportFilesLine, value))
            {
                OnPropertyChanged(nameof(HasFolderImportFilesLine));
            }
        }
    }

    public bool HasFolderImportFilesLine => FolderImportFilesLine.Length > 0;

    /// <summary>"подробнее": the skipped files by kind, most first.</summary>
    public ObservableCollection<string> FolderImportSkippedDetails { get; } = [];

    public bool HasFolderImportSkippedDetails => FolderImportSkippedDetails.Count > 0;

    public bool IsFolderImportSkippedOpen
    {
        get => isFolderImportSkippedOpen;
        private set => SetProperty(ref isFolderImportSkippedOpen, value);
    }

    public ICommand ToggleFolderImportSkippedCommand
        => toggleFolderImportSkippedCommand ??= new RelayCommand(_ => IsFolderImportSkippedOpen = !IsFolderImportSkippedOpen);

    /// <summary>The import page's calm line while dates and previews are being made: "Pearl доделывает даты и превью: 12 400 из 62 544".</summary>
    public string FolderImportBackgroundLine => IsReadingPhotoDetails
        ? PearlText.Format(Strings.FolderImport_FinishingLine, photoDetailsTotal - photoDetailsRemaining, photoDetailsTotal)
        : "";

    public bool HasFolderImportBackgroundLine => FolderImportBackgroundLine.Length > 0;

    /// <summary>The result's button: a copy shows its own photos; a folder shown in place opens All photos (T120).</summary>
    public string FolderImportShowPhotosText => folderImportRunningMethod == FolderImportMethod.AddInPlace
        ? Strings.FolderImport_OpenAllPhotos
        : Strings.MainFolderImport_ShowThesePhotos;

    /// <summary>Home: the items not yet sorted into photos and videos ("ещё 12 разбираются"), so the two add up to All photos.</summary>
    public string HomeStillSortingText => AssetCount > PhotoCount + VideoCount
        ? PearlText.Plural(Strings.Home_StillSorting, AssetCount - PhotoCount - VideoCount)
        : "";

    public bool HasHomeStillSortingText => HomeStillSortingText.Length > 0;

    private void RaiseBackgroundLine()
    {
        OnPropertyChanged(nameof(FolderImportBackgroundLine));
        OnPropertyChanged(nameof(HasFolderImportBackgroundLine));
    }

    private void RaiseHomeCounts()
    {
        OnPropertyChanged(nameof(HomeStillSortingText));
        OnPropertyChanged(nameof(HasHomeStillSortingText));
    }

    private void ClearFolderAddSummary()
    {
        FolderImportKindsLine = "";
        FolderImportFilesLine = "";
        FolderImportSkippedDetails.Clear();
        IsFolderImportSkippedOpen = false;
        OnPropertyChanged(nameof(HasFolderImportSkippedDetails));
        OnPropertyChanged(nameof(FolderImportShowPhotosText));
    }

    /// <summary>The numbers of the library, or none when they cannot be read (the result then counts files, as before).</summary>
    private async Task<LibraryCounts?> TryGetLibraryCountsAsync(LibraryPaths paths)
    {
        try
        {
            return await coordinator.GetLibraryCountsAsync(paths).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PearlLog.Warning("import", "The library's counts could not be read for the result.", ex);
            return null;
        }
    }

    /// <summary>What the folder brought in, as the grid counts it: the library after the walk less the library before.</summary>
    internal static FolderAddCounts CountAdded(LibraryRootReconcileResult result, LibraryCounts? before, LibraryCounts? after)
    {
        if (before is null || after is null)
        {
            return new FolderAddCounts(result.Added, null, null, null, 0);
        }

        var items = Math.Max(0, after.ItemsInFeed - before.ItemsInFeed);
        var photos = Math.Max(0, after.Photos - before.Photos);
        var videos = Math.Max(0, after.Videos - before.Videos);
        var live = Math.Max(0, after.LivePhotos - before.LivePhotos);
        return new FolderAddCounts(items, photos, videos, live, Math.Max(0, items - photos - videos));
    }

    internal void ShowFolderAddSummary(LibraryRootReconcileResult result, FolderAddCounts added)
    {
        ClearFolderAddSummary();
        if (added.Photos is { } photos && added.Videos is { } videos && added.Items > 0)
        {
            var kinds = PearlText.Plural(Strings.Count_Photos, photos) + " · " + PearlText.Plural(Strings.Count_Videos, videos);
            if (added.LivePhotos is > 0 and var live)
            {
                kinds += " · " + PearlText.Plural(Strings.FolderImport_KindsLive, live);
            }

            if (added.StillSorting > 0)
            {
                kinds += " · " + PearlText.Format(Strings.FolderImport_StillSorting, added.StillSorting);
            }

            FolderImportKindsLine = kinds;
        }

        var files = PearlText.Plural(Strings.FolderImport_FilesRead, result.FilesSeen);
        if (result.UnsupportedFiles > 0)
        {
            var byCount = result.SkippedByType.Where(kind => kind.Value > 0).OrderByDescending(kind => kind.Value).ThenBy(kind => kind.Key, StringComparer.Ordinal).ToList();
            var named = byCount.Take(2).Select(kind => SkippedKindName(kind.Key)).ToList();
            files += " · " + (named.Count == 0
                ? PearlText.Plural(Strings.FolderImport_OtherSkipped, result.UnsupportedFiles)
                : PearlText.Plural(byCount.Count > named.Count ? Strings.FolderImport_OtherSkippedSome : Strings.FolderImport_OtherSkippedAll,
                    result.UnsupportedFiles, string.Join(", ", named)));
            foreach (var kind in byCount)
            {
                FolderImportSkippedDetails.Add(PearlText.Format(Strings.FolderImport_SkippedKindLine, SkippedKindName(kind.Key), kind.Value));
            }
        }

        FolderImportFilesLine = files;
        OnPropertyChanged(nameof(HasFolderImportSkippedDetails));
        OnPropertyChanged(nameof(FolderImportShowPhotosText));
    }

    /// <summary>"XMP", "AAE"; a file without an extension and a DVD's menus in words.</summary>
    private static string SkippedKindName(string kind) => kind switch
    {
        LibraryRootReconcileResult.NoExtension => Strings.FolderImport_SkippedNoExtension,
        LibraryRootReconcileResult.DvdMenu => Strings.FolderImport_SkippedDvdMenus,
        _ => kind.TrimStart('.').ToUpperInvariant()
    };

    /// <param name="Items">Снимки added: tiles of All photos (a Live Photo with its movie is one).</param>
    /// <param name="Photos">Of them photos (RAW and Live Photos included); null when the counts could not be read.</param>
    /// <param name="Videos">Of them videos.</param>
    /// <param name="LivePhotos">Of the photos, Live Photos.</param>
    /// <param name="StillSorting">Of them, neither photo nor video yet.</param>
    internal sealed record FolderAddCounts(int Items, int? Photos, int? Videos, int? LivePhotos, int StillSorting);
}
