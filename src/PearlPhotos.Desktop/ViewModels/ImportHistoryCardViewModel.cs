using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>The colour of an import's status chip: green (done), amber (partly done, stopped), red (failed), grey.</summary>
public enum ImportHistoryTone
{
    Good,
    Wait,
    Bad,
    Off
}

/// <summary>A month heading of Import history ("October 2026").</summary>
public sealed record ImportHistoryMonth(string Title);

/// <summary>
/// One import in Import history (T33): where it came from (the iPhone or folder, with its icon), how it went (a status
/// chip), where the items went, the counts, when, and the first pictures it added. The pictures are asked for when the
/// card first shows (one query for the card); the failures when Details opens.
/// </summary>
public sealed class ImportHistoryCardViewModel : ObservableObject
{
    public const int PreviewCount = 8;

    private bool arePreviewsRequested;
    private bool isDetailsOpen;
    private bool areDetailsLoaded;
    private string detailsTitle = "";

    public ImportHistoryCardViewModel(RecentImportView session, DateTimeOffset now)
    {
        Session = session;
        IsIPhone = string.Equals(session.SourceType, PearlPhotos.Import.ImportSourceType.IPhone.ToString(), StringComparison.Ordinal);
        Name = IsIPhone
            ? string.IsNullOrWhiteSpace(session.SourceName) ? "iPhone" : session.SourceName!
            : !string.IsNullOrWhiteSpace(session.SourceName)
                ? session.SourceName!
                : FolderName(session.SourcePath) ?? Strings.History_FolderFallbackName;
        (StatusText, StatusTone) = DescribeStatus(session);
        PlaceText = IsIPhone
            ? session.DestinationPath is { Length: > 0 } destination ? PearlText.Format(Strings.History_PlaceTo, LibraryShellViewModel.ShortenPathMiddle(destination, 56)) : ""
            : session.SourcePath is { Length: > 0 } source ? PearlText.Format(Strings.History_PlaceFrom, LibraryShellViewModel.ShortenPathMiddle(source, 56)) : "";
        // Duplicates skipped are said only when there were some, like failures (T35).
        CountsText = session.SkippedDuplicates > 0
            ? PearlText.Plural(Strings.History_CountsAddedAndDuplicates, session.SkippedDuplicates, session.ImportedCount)
            : PearlText.Format(Strings.History_CountsAdded, session.ImportedCount);
        FailedText = session.ErrorCount > 0 ? PearlText.Format(Strings.History_CountsFailed, session.ErrorCount) : null;
        WhenText = FormatWhen(session.FinishedAtUtc ?? session.StartedAtUtc, now);
    }

    public RecentImportView Session { get; }

    public string SessionId => Session.SessionId;

    public bool IsIPhone { get; }

    public PearlIconKind Icon => IsIPhone ? PearlIconKind.Phone : PearlIconKind.Folder;

    /// <summary>The iPhone's name, or the folder's.</summary>
    public string Name { get; }

    public string StatusText { get; }

    public ImportHistoryTone StatusTone { get; }

    /// <summary>"to D:\Photos\iPhone" (an iPhone import's folder) or "from K:\…\Summer 2024" (a folder copy).</summary>
    public string PlaceText { get; }

    public bool HasPlace => PlaceText.Length > 0;

    /// <summary>"840 added · 2 duplicates skipped" ("840 added" when no duplicate was skipped).</summary>
    public string CountsText { get; }

    /// <summary>"3 failed", only when something failed (in the warning colour).</summary>
    public string? FailedText { get; }

    public bool HasFailed => FailedText is not null;

    /// <summary>" · 3 failed" after the counts, or nothing.</summary>
    public string FailedSuffix => FailedText is null ? "" : $" · {FailedText}";

    /// <summary>"Today 15:33", "Yesterday 09:10", "13 Oct 15:33", "13 Oct 2025".</summary>
    public string WhenText { get; }

    public bool CanShowPhotos => Session.ImportedCount > 0;

    /// <summary>The first pictures the import added, then "+N" for the rest.</summary>
    public ObservableCollection<object> Previews { get; } = [];

    public bool HasPreviews => Previews.Count > 0;

    /// <summary>The card asks for its pictures once, when it first shows.</summary>
    internal bool TryRequestPreviews()
    {
        if (arePreviewsRequested || !CanShowPhotos)
        {
            return false;
        }

        arePreviewsRequested = true;
        return true;
    }

    internal void SetPreviews(IReadOnlyList<ImportHistoryThumbnail> thumbnails)
    {
        Previews.Clear();
        var more = Session.ImportedCount - thumbnails.Count;
        var shown = more > 0 && thumbnails.Count == PreviewCount ? thumbnails.Take(PreviewCount - 1).ToArray() : [.. thumbnails];
        foreach (var thumbnail in shown)
        {
            Previews.Add(thumbnail);
        }

        var rest = Session.ImportedCount - shown.Length;
        if (rest > 0 && shown.Length > 0)
        {
            Previews.Add(new ImportMoreTile($"+{PearlFormat.Number(rest)}"));
        }

        OnPropertyChanged(nameof(HasPreviews));
    }

    /// <summary>Details: each item that wasn't imported, and why; then what to do about it.</summary>
    public ObservableCollection<string> DetailLines { get; } = [];

    public ObservableCollection<string> DetailSteps { get; } = [];

    public bool HasDetailSteps => DetailSteps.Count > 0;

    public string DetailsTitle
    {
        get => detailsTitle;
        private set => SetProperty(ref detailsTitle, value);
    }

    public bool IsDetailsOpen
    {
        get => isDetailsOpen;
        set => SetProperty(ref isDetailsOpen, value);
    }

    internal bool AreDetailsLoaded => areDetailsLoaded;

    internal void SetDetails(IReadOnlyList<ImportFailureView> failures)
    {
        areDetailsLoaded = true;
        DetailLines.Clear();
        DetailSteps.Clear();
        foreach (var failure in failures)
        {
            DetailLines.Add($"{failure.Filename}: {DescribeFailure(failure)}");
        }

        if (IsIPhone)
        {
            foreach (var step in failures
                         .SelectMany(failure => PearlPhotos.Import.IPhoneImportErrorAdvisor.GetRecoveryActions(failure.ErrorCode))
                         .GroupBy(action => action.Code)
                         .Select(group => group.First())
                         .OrderBy(action => action.Priority)
                         .Select(LibraryShellViewModel.DescribeIPhoneRecovery))
            {
                DetailSteps.Add(step);
            }
        }

        var count = Math.Max(Session.ErrorCount, failures.Count);
        DetailsTitle = count switch
        {
            0 => Strings.History_DetailsNothingFailed,
            _ => PearlText.Plural(Strings.History_DetailsItemsFailed, count)
        };
        OnPropertyChanged(nameof(HasDetailSteps));
    }

    private string DescribeFailure(ImportFailureView failure)
        => IsIPhone
            ? LibraryShellViewModel.DescribeIPhoneFailure(failure.ErrorCode)
            : LibraryShellViewModel.DescribeImportFailure(failure.ErrorCode, failure.ErrorMessage);

    /// <summary>
    /// The status chip: Completed (green); Partly done when some items failed, Stopped when the person stopped it,
    /// Interrupted when Pearl closed during it, Importing while it runs (amber); Failed when nothing could be imported
    /// (red); Cancelled when it ended before any item (grey).
    /// </summary>
    internal static (string Text, ImportHistoryTone Tone) DescribeStatus(RecentImportView session)
    {
        var done = session.ImportedCount + session.SkippedDuplicates;
        return session.Status switch
        {
            ImportSessionStatus.Running => (Strings.History_StatusImporting, ImportHistoryTone.Wait),
            ImportSessionStatus.Interrupted => (Strings.History_StatusInterrupted, ImportHistoryTone.Wait),
            ImportSessionStatus.Failed => (Strings.History_StatusFailed, ImportHistoryTone.Bad),
            ImportSessionStatus.Cancelled when done + session.ErrorCount > 0 => (Strings.History_StatusStopped, ImportHistoryTone.Wait),
            ImportSessionStatus.Cancelled => (Strings.History_StatusCancelled, ImportHistoryTone.Off),
            ImportSessionStatus.Pending => (Strings.History_StatusNotImported, ImportHistoryTone.Off),
            _ when session.ErrorCount == 0 => (Strings.History_StatusCompleted, ImportHistoryTone.Good),
            _ when done > 0 => (Strings.History_StatusPartlyDone, ImportHistoryTone.Wait),
            _ => (Strings.History_StatusFailed, ImportHistoryTone.Bad)
        };
    }

    /// <summary>D20: "Today · 14:03", "15 October 2026 · 14:03".</summary>
    internal static string FormatWhen(DateTimeOffset moment, DateTimeOffset now)
        => DesktopMetadataFormatter.FormatDayAndTime(moment, now);

    private static string? FolderName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return string.IsNullOrWhiteSpace(name) ? path : name;
    }
}

/// <summary>A picture of Import history: the item's small grid thumbnail (from the thumbnail cache), or a placeholder.</summary>
public sealed class ImportHistoryThumbnail : ObservableObject, IThumbnailImageConsumer
{
    public ImportHistoryThumbnail(string assetId, string name, bool isVideo, string? thumbnailPath)
    {
        AssetId = assetId;
        Name = name;
        IsVideo = isVideo;
        ThumbnailPath = thumbnailPath;
    }

    public string AssetId { get; }

    public string Name { get; }

    public bool IsVideo { get; }

    public string? ThumbnailPath { get; }

    /// <summary>Decoded off the UI thread by the shared cache; the tile shows a placeholder until then.</summary>
    public ImageSource? Image => ThumbnailPath is { } path ? ThumbnailImageCache.Shared.Get(path, this) : null;

    public bool HasImage => ThumbnailPath is not null;

    void IThumbnailImageConsumer.OnThumbnailImageReady() => OnPropertyChanged(nameof(Image));

    void IThumbnailImageConsumer.OnThumbnailImageFailed()
    {
    }
}
