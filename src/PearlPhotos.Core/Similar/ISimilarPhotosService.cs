namespace PearlPhotos.Core;

/// <summary>
/// T158 (D47, D48): "Similar photos", a section of its own beside Duplicates. Pearl finds series (frames of one camera
/// seconds apart) and copies (the same picture in another size or compression, anywhere in the library) from the small
/// thumbnails' fingerprints, month by month. The person marks what to keep; nothing is chosen in advance and nothing is
/// moved by this service (moving to Pearl's trash with albums carried over is T159's).
/// </summary>
public interface ISimilarPhotosService
{
    /// <summary>The months that have groups, newest first, with the search's progress. Months without groups are left out.</summary>
    Task<SimilarOverview> GetOverviewAsync(LibraryPaths paths, CancellationToken ct = default);

    /// <summary>One month's groups in the order they were taken. A copy belongs to the month of its earliest frame.</summary>
    Task<IReadOnlyList<SimilarGroup>> GetMonthGroupsAsync(LibraryPaths paths, string monthKey, CancellationToken ct = default);

    /// <summary>Where the search stands for this library now (fingerprints made, of how many).</summary>
    Task<SimilarSearchProgress> GetProgressAsync(LibraryPaths paths, CancellationToken ct = default);

    /// <summary>The search's progress while it runs (on any thread): done, of how many, months ready.</summary>
    event EventHandler<SimilarSearchProgress>? ProgressChanged;

    /// <summary>
    /// Starts (or goes on with) the search in the background, at low priority: fingerprints of photos that have none,
    /// then the groups. New and changed photos join by themselves; a photo without its small thumbnail waits for it.
    /// </summary>
    Task StartSearchAsync(LibraryPaths paths, CancellationToken ct = default);

    /// <summary>Pause: what was found stays; Resume goes on from there.</summary>
    void PauseSearch();

    void ResumeSearch();

    /// <summary>"These are different — don't show again": the group never comes back, also after the search runs again.</summary>
    Task MarkDifferentAsync(LibraryPaths paths, string groupId, CancellationToken ct = default);

    /// <summary>"Remove this frame from the group": the frame isn't put with the group's other frames again.</summary>
    Task RemoveFrameFromGroupAsync(LibraryPaths paths, string groupId, string assetId, CancellationToken ct = default);

    /// <summary>What was marked different or taken out of a group, newest first, so it can be given back.</summary>
    Task<IReadOnlyList<SimilarDismissal>> ListDismissalsAsync(LibraryPaths paths, CancellationToken ct = default);

    /// <summary>Gives back one dismissal: those frames may be grouped again.</summary>
    Task RestoreDismissalAsync(LibraryPaths paths, string dismissalId, CancellationToken ct = default);

    /// <summary>The month's portion is done: how many were kept and how many went to Pearl's trash (counted by T159).</summary>
    Task MarkMonthReviewedAsync(LibraryPaths paths, string monthKey, int kept, int trashed, CancellationToken ct = default);

    /// <summary>
    /// T163: the month is not gone through any more (the whole portion was undone, Ctrl+Z): its mark goes, and its kept and
    /// trashed counts with it. Nothing when it wasn't marked.
    /// </summary>
    Task UnmarkMonthReviewedAsync(LibraryPaths paths, string monthKey, CancellationToken ct = default)
        => throw new NotSupportedException("This similar-photos service can't take a month's mark back.");
}

public enum SimilarGroupKind
{
    /// <summary>Frames of one camera taken seconds apart (a burst, several presses).</summary>
    Series,

    /// <summary>The same picture in other files: another size, compression, a messenger's copy, saved again.</summary>
    Copy
}

/// <summary>A month with similar photos: its portion to go through.</summary>
/// <param name="MonthKey">"2026-11": the month of the frames' capture (local time).</param>
/// <param name="EstimatedMinutes">About how long going through it takes (about 15 s a group, at least 1).</param>
/// <param name="IsReviewed">The portion was finished (<see cref="ISimilarPhotosService.MarkMonthReviewedAsync"/>).</param>
/// <param name="HasNewSinceReview">Reviewed, but groups came since (new photos): worth opening again.</param>
/// <param name="DifferentCount">Groups of this month marked "these are different".</param>
public sealed record SimilarMonth(
    string MonthKey,
    int Year,
    int Month,
    int GroupCount,
    int SeriesCount,
    int CopyCount,
    int FrameCount,
    int EstimatedMinutes,
    bool IsReviewed,
    DateTimeOffset? ReviewedAtUtc,
    int KeptCount,
    int TrashedCount,
    int DifferentCount,
    bool HasNewSinceReview);

/// <summary>The section's first page: the months (newest first), the totals and the search.</summary>
public sealed record SimilarOverview(
    IReadOnlyList<SimilarMonth> Months,
    int MonthsReviewed,
    int TotalTrashed,
    SimilarSearchProgress Progress);

/// <summary>One group to go through.</summary>
/// <param name="GroupId">Stable while the search doesn't change the group; pass it back to the decisions.</param>
/// <param name="CameraName">The camera, when all frames say the same (a series always does).</param>
/// <param name="FolderName">
/// T163: the name of the folder its frames are in, for the group's title ("Dacha 2026 · 14 November, 18:42:05–18:42:11");
/// the first frame's when they are in several. Null when unknown.
/// </param>
public sealed record SimilarGroup(
    string GroupId,
    SimilarGroupKind Kind,
    string MonthKey,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    string? CameraName,
    IReadOnlyList<SimilarFrame> Frames,
    string? FolderName = null);

/// <summary>One frame of a group, with what helps to choose (nothing is chosen for the person).</summary>
/// <param name="TakenAt">Capture time (local time of the camera, as the catalog has it); null when unknown.</param>
/// <param name="Format">"HEIC", "JPEG", "PNG"…</param>
/// <param name="SourceFolder">Where the file came from (the original's folder, relative to the library or the added folder).</param>
/// <param name="AlbumNames">The albums it is in (empty: none).</param>
/// <param name="ThumbnailPath">Its small thumbnail (256 px), when made.</param>
/// <param name="CopyOfAssetId">
/// T162: in a series, this file is a copy of that frame of the series (a messenger's copy, saved again): it stands right
/// after it. Null for a frame of its own, and in a copy group.
/// </param>
/// <param name="CopyOfFrameNumber">T162: "copy of frame N": that frame's place among the series' own frames, from 1.</param>
/// <param name="RawPairAssetId">
/// T163: the RAW file shot together with this JPEG (or HEIC): same name, within 2 s. The pair is one photo here; keeping
/// or trashing it (T159) takes both files.
/// </param>
public sealed record SimilarFrame(
    string AssetId,
    DateTimeOffset? TakenAt,
    long FileSizeBytes,
    int? Width,
    int? Height,
    string Format,
    string OriginalFilename,
    string? SourceFolder,
    string? CameraName,
    bool IsFavorite,
    IReadOnlyList<string> AlbumNames,
    bool IsLivePhoto,
    string? ThumbnailPath,
    string? CopyOfAssetId = null,
    int? CopyOfFrameNumber = null,
    string? RawPairAssetId = null);

public enum SimilarSearchState
{
    /// <summary>Not started in this library yet.</summary>
    NotStarted,

    Running,

    Paused,

    /// <summary>All fingerprints made; only photos still waiting for a thumbnail are left.</summary>
    WaitingForThumbnails,

    Done
}

/// <summary>"34 120 of 98 536 photos · about a minute left · November, October and September are ready".</summary>
/// <param name="Done">Photos with a fingerprint (or left out: videos, screenshots, panoramas).</param>
/// <param name="Total">Photos in the library.</param>
/// <param name="WaitingForThumbnails">Photos whose small thumbnail isn't made yet: they join when it is.</param>
/// <param name="ReadyMonths">Months whose groups are final ("2026-11"), newest first: they can be gone through now.</param>
/// <param name="GroupsFound">T187: the groups found so far; when it grows, the page reads the months again (groups show while the search goes on).</param>
public sealed record SimilarSearchProgress(
    SimilarSearchState State,
    int Done,
    int Total,
    int WaitingForThumbnails,
    TimeSpan? Remaining,
    IReadOnlyList<string> ReadyMonths,
    int GroupsFound = 0);

public enum SimilarDismissalKind
{
    /// <summary>"These are different — don't show again" for a whole group.</summary>
    Different,

    /// <summary>"Remove this frame from the group".</summary>
    FrameRemoved
}

/// <summary>A decision that keeps frames apart; it can be given back.</summary>
public sealed record SimilarDismissal(
    string DismissalId,
    SimilarDismissalKind Kind,
    IReadOnlyList<string> AssetIds,
    string? RemovedAssetId,
    DateTimeOffset CreatedAtUtc);
