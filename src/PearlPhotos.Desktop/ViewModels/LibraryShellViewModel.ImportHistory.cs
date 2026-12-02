using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// Import history (T33): the imports into this library as cards, by month, newest first; and the banner over the grid
/// that says when the grid shows one import (or other filters the Filters panel may hide), with Show all photos.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    private ImportSessionFilterOption? pendingImportSessionFilter;
    private RelayCommand? showImportSessionPhotosCommand;
    private RelayCommand? showImportInExplorerCommand;
    private RelayCommand? toggleImportDetailsCommand;
    private RelayCommand? copyImportSessionIdCommand;
    private RelayCommand? clearCatalogFilterBannerCommand;
    private bool hasImportHistory;

    /// <summary>Month headings and import cards, newest first (the list virtualizes them).</summary>
    public ObservableCollection<object> ImportHistoryItems { get; } = [];

    public bool HasImportHistory
    {
        get => hasImportHistory;
        private set
        {
            if (SetProperty(ref hasImportHistory, value))
            {
                OnPropertyChanged(nameof(HasNoImportHistory));
            }
        }
    }

    public bool HasNoImportHistory => !HasImportHistory;

    /// <summary>Copy session ID puts text on the clipboard (tests replace it).</summary>
    internal Action<string> CopyTextToClipboard { get; set; } = text => System.Windows.Clipboard.SetText(text);

    /// <summary>Show photos: the grid with this import's photos only (the banner says so).</summary>
    public ICommand ShowImportSessionPhotosCommand
        => showImportSessionPhotosCommand ??= new RelayCommand(parameter =>
        {
            if (parameter is ImportHistoryCardViewModel { CanShowPhotos: true } card)
            {
                ShowImportSessionPhotos(card.SessionId, FilterLabel(card.Session), DescribeImportForFilter(card.Session));
            }
        });

    /// <summary>⋯ › Show in Explorer: the folder the import's items went to, with the first item selected.</summary>
    public ICommand ShowImportInExplorerCommand
        => showImportInExplorerCommand ??= new RelayCommand(parameter =>
        {
            if (parameter is ImportHistoryCardViewModel card)
            {
                _ = RunQuietlyAsync(() => ShowImportInExplorerAsync(card), Strings.History_ShowInExplorerFailed);
            }
        });

    /// <summary>⋯ › Details: the items that weren't imported, why, and what to do (loaded the first time).</summary>
    public ICommand ToggleImportDetailsCommand
        => toggleImportDetailsCommand ??= new RelayCommand(parameter =>
        {
            if (parameter is ImportHistoryCardViewModel card)
            {
                _ = RunQuietlyAsync(() => ToggleImportDetailsAsync(card), Strings.History_DetailsFailed);
            }
        });

    /// <summary>⋯ › Copy session ID: for support (the card never shows the ID).</summary>
    public ICommand CopyImportSessionIdCommand
        => copyImportSessionIdCommand ??= new RelayCommand(parameter =>
        {
            if (parameter is ImportHistoryCardViewModel card)
            {
                CopyTextToClipboard(card.SessionId);
                ShowResult(Strings.History_SessionIdCopied);
            }
        });

    /// <summary>
    /// The months and cards of Import history, newest first: a heading for each month ("October 2026") and a card for
    /// each import in it.
    /// </summary>
    internal static IReadOnlyList<object> BuildImportHistoryItems(IEnumerable<RecentImportView> sessions, DateTimeOffset now)
    {
        var items = new List<object>();
        string? month = null;
        foreach (var session in sessions.OrderByDescending(session => session.StartedAtUtc).ThenByDescending(session => session.SessionId, StringComparer.Ordinal))
        {
            var started = session.StartedAtUtc.ToLocalTime();
            var title = DesktopMetadataFormatter.FormatMonth(started.Year, started.Month);
            if (title != month)
            {
                items.Add(new ImportHistoryMonth(title));
                month = title;
            }

            items.Add(new ImportHistoryCardViewModel(session, now));
        }

        return items;
    }

    /// <summary>How the grid's banner names an import: "iPhone 15 Pro, 15 Oct" or "the Summer 2024 import".</summary>
    internal static string DescribeImportForFilter(RecentImportView session)
    {
        var card = new ImportHistoryCardViewModel(session, DateTimeOffset.Now);
        return card.IsIPhone
            ? $"{card.Name}, {FormatImportDay(session.StartedAtUtc, DateTimeOffset.Now)}"
            : PearlText.Format(Strings.History_FilterNamedImport, card.Name);
    }

    /// <summary>"15 October", or "15 October 2025" when the import was not this year (local dates).</summary>
    internal static string FormatImportDay(DateTimeOffset startedAtUtc, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var local = TimeZoneInfo.ConvertTime(startedAtUtc, zone);
        return PearlText.Date(local, local.Year == TimeZoneInfo.ConvertTime(now, zone).Year ? "d MMMM" : "d MMMM yyyy");
    }

    /// <summary>"Summer 2024 · 15.10.2026": the import's name first, then when (T56, W9).</summary>
    private static string FilterLabel(RecentImportView session)
        => $"{new ImportHistoryCardViewModel(session, DateTimeOffset.Now).Name} · {DesktopMetadataFormatter.FormatDate(session.StartedAtUtc)}";

    /// <summary>Import history and the Filters panel's import list: one query, on opening the page and after imports.</summary>
    private async Task RefreshImportHistoryCoreAsync(CancellationToken cancellationToken)
    {
        var paths = RequirePaths();
        var sessions = await coordinator.GetImportHistoryAsync(paths, limit: 500, cancellationToken).ConfigureAwait(true);
        ImportHistoryItems.Clear();
        foreach (var item in BuildImportHistoryItems(sessions, DateTimeOffset.Now))
        {
            ImportHistoryItems.Add(item);
        }

        HasImportHistory = sessions.Count > 0;

        var selected = SelectedImportSessionFilter;
        // Updated in place: an item that stays (All imports, the import the grid shows) stays the Source list's choice; a
        // cleared list would leave the list showing nothing.
        var wanted = new List<ImportSessionFilterOption> { ImportSessionFilterOption.All };
        wanted.AddRange(sessions.Select(session => new ImportSessionFilterOption(FilterLabel(session), session.SessionId, DescribeImportForFilter(session))
        {
            Name = new ImportHistoryCardViewModel(session, DateTimeOffset.Now).Name,
            When = DesktopMetadataFormatter.FormatDate(session.StartedAtUtc)
        }));
        for (var index = 0; index < wanted.Count; index++)
        {
            if (index >= ImportSessionFilters.Count)
            {
                ImportSessionFilters.Add(wanted[index]);
            }
            else if (!Equals(ImportSessionFilters[index], wanted[index]))
            {
                ImportSessionFilters[index] = wanted[index];
            }
        }

        while (ImportSessionFilters.Count > wanted.Count)
        {
            ImportSessionFilters.RemoveAt(ImportSessionFilters.Count - 1);
        }

        // The grid keeps the import it shows, even one older than the list (replacing the list's items may have
        // cleared the panel's choice: it is set again, without reloading the grid).
        var option = ImportSessionFilterOption.All;
        if (selected.ImportSessionId is { } selectedId)
        {
            option = ImportSessionFilters.FirstOrDefault(filter => filter.ImportSessionId == selectedId) ?? selected;
            if (!ImportSessionFilters.Contains(option))
            {
                ImportSessionFilters.Add(option);
            }
        }

        var applying = isApplyingLibraryNavigation;
        isApplyingLibraryNavigation = true;
        try
        {
            SelectedImportSessionFilter = option;
        }
        finally
        {
            isApplyingLibraryNavigation = applying;
        }

        OnPropertyChanged(nameof(SelectedImportSessionFilter));
    }

    /// <summary>A card shows: its pictures, from the thumbnail cache, with one query (once per card).</summary>
    public async Task LoadImportPreviewsAsync(ImportHistoryCardViewModel card)
    {
        if (!HasLibrary || !card.TryRequestPreviews())
        {
            return;
        }

        try
        {
            var paths = RequirePaths();
            var previews = await coordinator.GetImportPreviewsAsync(paths, card.SessionId, ImportHistoryCardViewModel.PreviewCount).ConfigureAwait(true);
            card.SetPreviews(previews
                .Select(preview => new ImportHistoryThumbnail(
                    preview.AssetId,
                    preview.OriginalFilename,
                    preview.MediaType == MediaType.Video,
                    LibraryAssetTileViewModel.ResolveThumbnailPath(paths, preview.SmallThumbnailPath, preview.SmallThumbnailStatus)))
                .ToArray());
        }
        catch (Exception ex) when (ex is System.IO.IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            // The card stays without pictures; the rest of it is complete.
        }
    }

    private async Task ToggleImportDetailsAsync(ImportHistoryCardViewModel card)
    {
        if (!card.AreDetailsLoaded)
        {
            var failures = await coordinator.GetImportFailuresAsync(RequirePaths(), card.SessionId).ConfigureAwait(true);
            card.SetDetails(failures);
        }

        card.IsDetailsOpen = !card.IsDetailsOpen;
    }

    private async Task ShowImportInExplorerAsync(ImportHistoryCardViewModel card)
    {
        var paths = RequirePaths();
        var first = (await coordinator.GetImportPreviewsAsync(paths, card.SessionId, 1).ConfigureAwait(true)).FirstOrDefault();
        var asset = first is null ? null : await coordinator.GetAssetViewAsync(paths, first.AssetId).ConfigureAwait(true);
        if (asset?.AbsoluteLibraryPath is not { } path || !System.IO.File.Exists(path))
        {
            ShowError(Strings.History_FilesGone);
            return;
        }

        assetFileActionService.RevealInExplorer(path);
    }

    /// <summary>
    /// All Photos with one import's photos only: the other filters are cleared (Show photos shows exactly that import),
    /// in one catalog load. The import filter then stays while the grid is open, and goes when a library page is chosen
    /// again (Home, All Photos, Recently Added, Favorites) or with the banner's Show all photos.
    /// </summary>
    internal void ShowImportSessionPhotos(string sessionId, string label, string description)
    {
        var option = ImportSessionFilters.FirstOrDefault(filter => filter.ImportSessionId == sessionId);
        if (option is null || option.Description is null)
        {
            if (option is not null)
            {
                ImportSessionFilters.Remove(option);
            }

            option = new ImportSessionFilterOption(label, sessionId, description);
            ImportSessionFilters.Add(option);
        }

        pendingImportSessionFilter = option;
        NavigateToPage(AllPhotosNavigation);
        pendingImportSessionFilter = null;
    }

    /// <summary>On All Photos from Show photos: the import's filter, and nothing else hidden (inside the navigation, so one load).</summary>
    private void ApplyImportSessionNavigation()
    {
        if (pendingImportSessionFilter is { } pending)
        {
            SearchText = "";
            CameraFilterText = "";
            HasGpsOnly = false;
            SelectedMediaFilter = MediaFilterOption.Defaults[0];
            SelectedDateFilter = DateFilterOption.Defaults[0];
            SelectedImportSessionFilter = pending;
            return;
        }

        SelectedImportSessionFilter = ImportSessionFilterOption.All;
    }

    /// <summary>
    /// The grid's banner: shown while the grid is narrowed by something its toolbar doesn't show (an import, or the
    /// Filters panel's type, date, camera, location or favorites). The search box shows its own text, and the sort is
    /// not a filter.
    /// </summary>
    public bool IsCatalogFilterBannerVisible => IsCatalogFilterBarVisible && HiddenCatalogFilters().Count > 0;

    /// <summary>"Showing photos from iPhone 15 Pro, 15 Oct" or "Showing: Videos · Last 30 days".</summary>
    public string CatalogFilterBannerText
    {
        get
        {
            var parts = HiddenCatalogFilters();
            if (SelectedImportSessionFilter.ImportSessionId is not null)
            {
                var rest = parts.Skip(1).ToArray();
                var from = PearlText.Format(Strings.History_BannerFromImport, ImportFilterDescription);
                return rest.Length == 0 ? from : $"{from} · {string.Join(" · ", rest)}";
            }

            return PearlText.Format(Strings.History_BannerShowing, string.Join(" · ", parts));
        }
    }

    /// <summary>How many the narrowed grid holds ("36 items").</summary>
    public string CatalogFilterBannerCount => PearlText.Plural(Strings.Count_Items, PhotoTimelineTotalCount);

    /// <summary>Show all photos: every hidden filter off, in one catalog load (the grid keeps its view and thumbnails).</summary>
    public ICommand ClearCatalogFilterBannerCommand
        => clearCatalogFilterBannerCommand ??= new RelayCommand(_ => ClearHiddenCatalogFilters());

    private string ImportFilterDescription
        => SelectedImportSessionFilter.Description ?? SelectedImportSessionFilter.Label;

    /// <summary>The narrowing the grid's toolbar doesn't show, in plain words; the import first.</summary>
    private List<string> HiddenCatalogFilters()
    {
        var parts = new List<string>();
        if (SelectedImportSessionFilter.ImportSessionId is not null)
        {
            parts.Add($"from {ImportFilterDescription}");
        }

        if (IsFilterRowOpen)
        {
            // The open Filters row (T41) shows the rest itself.
            return parts;
        }

        if (SelectedMediaFilter != MediaFilterOption.Defaults[0])
        {
            parts.Add(SelectedMediaFilter.Label);
        }

        if (SelectedDateFilter != DateFilterOption.Defaults[0])
        {
            parts.Add(SelectedDateFilter.Label);
        }

        if (!string.IsNullOrWhiteSpace(CameraFilterText))
        {
            parts.Add(PearlText.Format(Strings.History_BannerCamera, CameraFilterText.Trim()));
        }

        if (HasGpsOnly)
        {
            parts.Add(Strings.History_BannerWithLocation);
        }

        if (FavoriteOnly && ActiveNavigation != FavoritesNavigation)
        {
            parts.Add(Strings.History_BannerFavorites);
        }

        return parts;
    }

    internal void ClearHiddenCatalogFilters()
    {
        if (HiddenCatalogFilters().Count == 0)
        {
            return;
        }

        isApplyingLibraryNavigation = true;
        try
        {
            SelectedImportSessionFilter = ImportSessionFilterOption.All;
            SelectedMediaFilter = MediaFilterOption.Defaults[0];
            SelectedDateFilter = DateFilterOption.Defaults[0];
            CameraFilterText = "";
            HasGpsOnly = false;
            if (ActiveNavigation != FavoritesNavigation)
            {
                FavoriteOnly = false;
            }
        }
        finally
        {
            isApplyingLibraryNavigation = false;
        }

        RaiseCatalogFilterBanner();
        RaiseGalleryFilterState();
        StatusMessage = Strings.History_ShowingAllPhotos;
        ScheduleFilterApply(0);
    }

    private void RaiseCatalogFilterBanner()
    {
        OnPropertyChanged(nameof(IsCatalogFilterBannerVisible));
        OnPropertyChanged(nameof(CatalogFilterBannerText));
        OnPropertyChanged(nameof(CatalogFilterBannerCount));
        OnPropertyChanged(nameof(LibraryGridSubtitle));
    }
}
