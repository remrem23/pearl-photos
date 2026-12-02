using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

/// <summary>
/// Synthetic Library Health states for the design capture and the tests (T27): each of the five states, with the cards'
/// cases (a folder that can't be reached, no catalog backup, background work running). Built with the real status
/// builder from made-up check results, so the words are the ones the page really shows.
/// </summary>
internal static class LibraryHealthSamples
{
    public static LibraryHealthSnapshot NotChecked(BackgroundWorkCounts? work = null)
        => LibraryHealthStatusBuilder.Build(null, isChecking: false, work ?? BackgroundWorkCounts.None, DateTimeOffset.UtcNow);

    public static LibraryHealthSnapshot Checking(BackgroundWorkCounts? work = null)
        => LibraryHealthStatusBuilder.Build(Report(), isChecking: true, work ?? Done, DateTimeOffset.UtcNow);

    public static LibraryHealthSnapshot Healthy(BackgroundWorkCounts? work = null)
        => LibraryHealthStatusBuilder.Build(Report(), isChecking: false, work ?? Done, DateTimeOffset.UtcNow);

    /// <summary>Two things the safe repair can fix: thumbnails to make again, leftover copies of an unfinished import.</summary>
    public static LibraryHealthSnapshot NeedsAttention(BackgroundWorkCounts? work = null)
        => LibraryHealthStatusBuilder.Build(Report(staging: LeftoverCopies, cache: ThumbnailsToRemake), isChecking: false, work ?? Done, DateTimeOffset.UtcNow);

    /// <summary>
    /// The same two fixes, and 12 files in the library folders that were not found: three amber rows, two of them fixed
    /// safely (the missing files are reviewed on their own, never "fixed").
    /// </summary>
    public static LibraryHealthSnapshot NeedsAttentionWithMissingFiles(BackgroundWorkCounts? work = null)
        => LibraryHealthStatusBuilder.Build(Report(
            staging: LeftoverCopies,
            cache: ThumbnailsToRemake,
            folders: Category(LibraryHealthReportService.FoldersKey, HealthStatus.Attention, details: ["Holidays: 12 files not found (hidden, kept in the catalog with their albums and favorites)."])
                with { Counts = new Dictionary<string, int> { [HealthFacts.Total] = 3, [HealthFacts.Missing] = 12 } }), isChecking: false, work ?? Done, DateTimeOffset.UtcNow);

    /// <summary>Everything else in order, and no catalog backup yet: the first is still to come, or with automatic backups off won't.</summary>
    public static LibraryHealthSnapshot NoCatalogBackup(BackgroundWorkCounts? work = null, bool automaticBackupsOn = true)
        => LibraryHealthStatusBuilder.Build(Report(
            backups: Category(LibraryHealthReportService.BackupsKey, HealthStatus.Attention)
                with { Counts = new Dictionary<string, int> { [HealthFacts.Total] = 0 } }), isChecking: false, work ?? Done, DateTimeOffset.UtcNow, automaticBackupsOn: automaticBackupsOn);

    /// <summary>No catalog backup, and the automatic one failed when Pearl last closed.</summary>
    public static LibraryHealthSnapshot NoCatalogBackupAfterAFailure(BackgroundWorkCounts? work = null)
        => LibraryHealthStatusBuilder.Build(Report(
            backups: Category(LibraryHealthReportService.BackupsKey, HealthStatus.Attention)
                with { Counts = new Dictionary<string, int> { [HealthFacts.Total] = 0, [HealthFacts.AutomaticFailed] = 1 } }), isChecking: false, work ?? Done, DateTimeOffset.UtcNow, automaticBackupsOn: true);

    private static HealthCategoryResult LeftoverCopies
        => Category(LibraryHealthReportService.StagingKey, HealthStatus.Repairable,
                [new SafeRepairAction(SafeRepairKind.CleanPearlStaging, "Remove 3 leftover copies from unfinished imports (2048 KB).", 3)])
            with { Counts = new Dictionary<string, int> { [HealthFacts.Leftover] = 3 } };

    private static HealthCategoryResult ThumbnailsToRemake
        => Category(LibraryHealthReportService.CacheKey, HealthStatus.Repairable,
                [new SafeRepairAction(SafeRepairKind.RequeueThumbnails, "Make 12 thumbnails again.", 12)],
                ["12 thumbnails are missing; they will be made again."])
            with { Counts = new Dictionary<string, int> { [HealthFacts.Remake] = 12 } };

    /// <summary>The catalog can't be used normally.</summary>
    public static LibraryHealthSnapshot Problem(BackgroundWorkCounts? work = null)
        => LibraryHealthStatusBuilder.Build(Report(
            database: Category(LibraryHealthReportService.DatabaseKey, HealthStatus.Blocked, [],
                ["The catalog file could not be read."])
                with { Summary = "The catalog can't be read. Close Pearl, then open the library again; if this stays, restore the latest catalog backup." }),
            isChecking: false, work ?? Done, DateTimeOffset.UtcNow);

    /// <summary>The cards' other side: the folder Drive E can't be reached, no catalog backup yet.</summary>
    public static LibraryHealthSnapshot FolderAndBackupNeedALook(BackgroundWorkCounts? work = null)
        => LibraryHealthStatusBuilder.Build(Report(
            folders: Category(LibraryHealthReportService.FoldersKey, HealthStatus.Unavailable)
                with
                {
                    Counts = new Dictionary<string, int> { [HealthFacts.Total] = 3, [HealthFacts.Unavailable] = 1 },
                    Names = ["Drive E"]
                },
            backups: Category(LibraryHealthReportService.BackupsKey, HealthStatus.Attention)
                with { Counts = new Dictionary<string, int> { [HealthFacts.Total] = 0 } }), isChecking: false, work ?? Working, DateTimeOffset.UtcNow, automaticBackupsOn: true);

    /// <summary>Everything made and read.</summary>
    public static BackgroundWorkCounts Done { get; } = new(ThumbnailsReady: 1_300, ThumbnailsWaiting: 0, ThumbnailsFailed: 0, DetailsTotal: 1_300, DetailsWaiting: 0, JobsFailed: 0);

    /// <summary>Thumbnails and photo details still being made and read, two items left out.</summary>
    public static BackgroundWorkCounts Working { get; } = new(ThumbnailsReady: 1_240, ThumbnailsWaiting: 58, ThumbnailsFailed: 2, DetailsTotal: 1_300, DetailsWaiting: 220, JobsFailed: 0);

    public static IReadOnlyList<LibraryFolder> FoldersWithOneUnavailable { get; } =
    [
        Folder("Holidays", @"D:\Photos\Holidays", LibraryFolderAvailability.Available, 1_204),
        Folder("Family", @"D:\Photos\Family", LibraryFolderAvailability.Available, 812),
        Folder("Drive E", @"E:\Pictures", LibraryFolderAvailability.Unavailable, 3_410)
    ];

    public static IReadOnlyList<LibraryFolder> FoldersAllFound { get; } =
    [
        Folder("Holidays", @"D:\Photos\Holidays", LibraryFolderAvailability.Available, 1_204),
        Folder("Family", @"D:\Photos\Family", LibraryFolderAvailability.Available, 812),
        Folder("Scans", @"D:\Photos\Scans", LibraryFolderAvailability.Available, 96)
    ];

    private static LibraryFolder Folder(string name, string path, LibraryFolderAvailability availability, int files)
        => new(Guid.NewGuid().ToString("N"), name, path, LibraryFolderKind.UserMedia, IsActive: true, IsDefaultImportDestination: false,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, Availability: availability, FileCount: files);

    private static HealthCategoryResult Category(string key, HealthStatus status, IReadOnlyList<SafeRepairAction>? actions = null, IReadOnlyList<string>? details = null)
        => new(key, key, status, status == HealthStatus.Healthy ? 0 : 1, $"{key} summary", details ?? [], actions ?? []);

    private static LibraryHealthReport Report(
        HealthCategoryResult? database = null,
        HealthCategoryResult? staging = null,
        HealthCategoryResult? cache = null,
        HealthCategoryResult? folders = null,
        HealthCategoryResult? backups = null)
    {
        // Twelve minutes ago, but always today: the samples say "Checked today", also just after midnight (T74).
        var now = DateTimeOffset.Now;
        var at = new[] { now.AddMinutes(-12), new DateTimeOffset(now.Date, now.Offset) }.Max();
        return new LibraryHealthReport(at, HealthCheckDepth.Quick, TimeSpan.FromMilliseconds(84),
        [
            database ?? Category(LibraryHealthReportService.DatabaseKey, HealthStatus.Healthy),
            folders ?? Category(LibraryHealthReportService.FoldersKey, HealthStatus.Healthy) with { Counts = new Dictionary<string, int> { [HealthFacts.Total] = 3 } },
            Category(LibraryHealthReportService.ManagedKey, HealthStatus.Healthy) with { Summary = "412 photos copied into Pearl are where they should be." },
            staging ?? Category(LibraryHealthReportService.StagingKey, HealthStatus.Healthy),
            cache ?? Category(LibraryHealthReportService.CacheKey, HealthStatus.Healthy),
            Category(LibraryHealthReportService.BackgroundKey, HealthStatus.Healthy),
            Category(LibraryHealthReportService.LivePhotosKey, HealthStatus.Healthy) with { Summary = "Every Live Photo has its motion." },
            Category(LibraryHealthReportService.TrashKey, HealthStatus.Healthy) with { Summary = "Trash is in order." },
            Category(LibraryHealthReportService.StorageKey, HealthStatus.Healthy) with { Summary = "Enough free space on the library's drive." },
            backups ?? Category(LibraryHealthReportService.BackupsKey, HealthStatus.Healthy) with
            {
                Counts = new Dictionary<string, int> { [HealthFacts.Total] = 4 },
                LatestAtUtc = at.AddDays(-2)
            }
        ]);
    }
}

/// <summary>Asks what goes into a diagnostic report before it is saved (tests replace it).</summary>
public interface IDiagnosticExportDialogService
{
    /// <summary>True to save; the choice of folder paths is then on <paramref name="dialog"/>.</summary>
    bool Confirm(DiagnosticExportDialogViewModel dialog);
}

public sealed class DiagnosticExportDialogService : IDiagnosticExportDialogService
{
    public bool Confirm(DiagnosticExportDialogViewModel dialog)
    {
        var window = new DiagnosticExportWindow(dialog);
        return PearlDialogScrim.ShowModal(window) == true;
    }
}
