using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface ILibraryCatalogService
{
    Task<IReadOnlyList<LibraryAssetView>> ListAssetsAsync(
        LibraryPaths paths,
        LibraryCatalogQuery query,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LibraryTimelineGroup>> GetTimelineAsync(
        LibraryPaths paths,
        LibraryCatalogQuery query,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LibraryDateTimelineEntry>> GetDateTimelineAsync(
        LibraryPaths paths,
        LibraryCatalogQuery query,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RecentImportView>> ListRecentImportsAsync(
        LibraryPaths paths,
        int limit = 20,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Import history: sessions that imported, skipped or failed at least one item, newest first. iPhone scans that
    /// were never imported (status Pending) are left out, as are sessions that processed nothing.
    /// </summary>
    Task<IReadOnlyList<RecentImportView>> ListImportHistoryAsync(
        LibraryPaths paths,
        int limit = 500,
        CancellationToken cancellationToken = default);

    /// <summary>The first items a session imported (visible ones), with their small thumbnails: one indexed query.</summary>
    Task<IReadOnlyList<ImportPreviewView>> ListImportPreviewsAsync(
        LibraryPaths paths,
        string importSessionId,
        int limit = 8,
        CancellationToken cancellationToken = default);

    /// <summary>Small thumbnails of the given assets (the Duplicates screen's copies), whatever their state: one query.</summary>
    Task<IReadOnlyList<ImportPreviewView>> ListAssetPreviewsAsync(
        LibraryPaths paths,
        IReadOnlyCollection<string> assetIds,
        CancellationToken cancellationToken = default);

    /// <summary>The items a session could not import, with their error codes and messages.</summary>
    Task<IReadOnlyList<ImportFailureView>> ListImportFailuresAsync(
        LibraryPaths paths,
        string importSessionId,
        int limit = 200,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LibraryAssetView>> ListAssetsByImportSessionAsync(
        LibraryPaths paths,
        string importSessionId,
        int limit = 200,
        int offset = 0,
        CancellationToken cancellationToken = default);

    Task<LibraryAssetView?> GetAssetViewByIdAsync(
        LibraryPaths paths,
        string assetId,
        CancellationToken cancellationToken = default);

    Task<AssetDetailsView?> GetAssetDetailsAsync(
        LibraryPaths paths,
        string assetId,
        CancellationToken cancellationToken = default);

    Task<ViewerAssetView?> GetViewerAssetAsync(
        LibraryPaths paths,
        string assetId,
        CancellationToken cancellationToken = default);

    /// <summary>Where the photo is in the query's order now (0 is the first); null when it is not in the catalog (T95).</summary>
    Task<long?> GetPositionAsync(
        LibraryPaths paths,
        LibraryCatalogQuery query,
        string assetId,
        CancellationToken cancellationToken = default);

    /// <summary>Every photo of the query, in its order (Select all, T91): ids only, however many there are.</summary>
    Task<IReadOnlyList<string>> ListAssetIdsAsync(
        LibraryPaths paths,
        LibraryCatalogQuery query,
        CancellationToken cancellationToken = default);

    Task<ViewerNavigationContext> GetNavigationContextAsync(
        LibraryPaths paths,
        LibraryCatalogQuery query,
        string currentAssetId,
        CancellationToken cancellationToken = default);

    Task<LibraryCatalogSummary> GetSummaryAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default);
}
