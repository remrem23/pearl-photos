using System.Globalization;
using PearlPhotos.Storage;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Import;

/// <summary>The one answer to "Is my library OK?".</summary>
public enum LibraryHealthState
{
    /// <summary>No check has ever finished for this library.</summary>
    NotChecked,
    /// <summary>A check is running; the areas still show the previous result.</summary>
    Checking,
    Healthy,
    /// <summary>Something is worth a look or can be fixed safely; the library works.</summary>
    NeedsAttention,
    /// <summary>Pearl cannot use the library normally (for example a damaged catalog or a drive that cannot be written).</summary>
    Problem
}

public enum HealthAreaState
{
    NotChecked,
    Healthy,
    /// <summary>Work in progress (thumbnails being made, photo details being read, an import running). Not a problem.</summary>
    Working,
    NeedsAttention,
    Problem
}

/// <summary>One row of the Library Health page: a status and one plain sentence.</summary>
public sealed record LibraryHealthArea(string Key, string Title, HealthAreaState State, string Sentence, IReadOnlyList<string> Details)
{
    /// <summary>
    /// The check found records whose file is gone: the row offers "Review missing items…" (removing them is its own
    /// confirmed step, never part of "Fix safe issues").
    /// </summary>
    public bool OffersMissingReview { get; init; }
}

/// <summary>
/// What the Library Health page and the background-work card show. Built by <see cref="LibraryHealthStatusBuilder"/>
/// from the latest check (<see cref="Report"/>, kept in the catalog) and the background work right now
/// (<see cref="Background"/>); <see cref="LibraryHealthMonitor"/> publishes a new one whenever either changes.
/// </summary>
public sealed record LibraryHealthSnapshot(
    LibraryHealthState State,
    DateTimeOffset? LastCheckedAtUtc,
    HealthCheckDepth? LastDepth,
    string Headline,
    IReadOnlyList<SafeRepairAction> SafeFixes,
    IReadOnlyList<LibraryHealthArea> Areas,
    IReadOnlyList<LibraryHealthArea> OtherChecks,
    BackgroundWorkCounts Background,
    LibraryHealthReport? Report,
    string? LastError = null)
{
    public static LibraryHealthSnapshot NotChecked { get; } =
        LibraryHealthStatusBuilder.Build(null, isChecking: false, BackgroundWorkCounts.None, DateTimeOffset.UtcNow);

    public bool IsChecking => State == LibraryHealthState.Checking;

    /// <summary>"Fix N issues" has something to do. It always asks first and runs only <see cref="SafeFixes"/>.</summary>
    public bool CanFixSafely => SafeFixes.Count > 0 && !IsChecking;

    /// <summary>
    /// The rows the safe fixes repair (one per check, however many steps it takes): the N of "Fix N issues" and of the
    /// headline, so the number matches the amber rows (T53).
    /// </summary>
    public int FixableIssueCount => LibraryHealthStatusBuilder.FixableIssues(Report);

    /// <summary>Some check found records of files that are gone: "Review missing items…" is offered (its own confirmation).</summary>
    public bool HasMissingItems => !IsChecking && Areas.Concat(OtherChecks).Any(area => area.OffersMissingReview);

    public LibraryHealthArea? Area(string key) => Areas.Concat(OtherChecks).FirstOrDefault(area => area.Key == key);

    /// <summary>"Checked today 14:02", "Checked yesterday 09:15", "Checked 3 Oct 18:40", or "Never checked".</summary>
    public string LastCheckedText(DateTimeOffset nowUtc, TimeZoneInfo? zone = null)
        => LibraryHealthText.LastChecked(LastCheckedAtUtc, nowUtc, zone);
}

/// <summary>Turns a check result and the background work into the status model. Pure: no I/O.</summary>
public static class LibraryHealthStatusBuilder
{
    /// <summary>The rows of the page, in order (keys of <see cref="LibraryHealthReportService"/>).</summary>
    public static IReadOnlyList<string> AreaKeys { get; } =
    [
        LibraryHealthReportService.DatabaseKey,
        LibraryHealthReportService.FoldersKey,
        LibraryHealthReportService.StagingKey,
        LibraryHealthReportService.CacheKey,
        LibraryHealthReportService.BackupsKey,
        LibraryHealthReportService.BackgroundKey
    ];

    // The resource behind each check's name, read in the language now (T150: a dictionary of the words themselves, made
    // once, kept the first language's names after another language was applied, as the sort words did in T138).
    private static readonly IReadOnlyDictionary<string, string> TitleResources = new Dictionary<string, string>
    {
        [LibraryHealthReportService.DatabaseKey] = nameof(Strings.Health_TitleCatalogDatabase),
        [LibraryHealthReportService.FoldersKey] = nameof(Strings.Health_TitleLibraryFolders),
        [LibraryHealthReportService.StagingKey] = nameof(Strings.Health_TitleUnfinishedImports),
        [LibraryHealthReportService.CacheKey] = nameof(Strings.Health_TitleThumbnails),
        [LibraryHealthReportService.BackupsKey] = nameof(Strings.Health_TitleCatalogBackups),
        [LibraryHealthReportService.BackgroundKey] = nameof(Strings.Health_TitleBackgroundWork),
        [LibraryHealthReportService.ManagedKey] = nameof(Strings.Health_TitleManagedOriginals),
        [LibraryHealthReportService.LivePhotosKey] = nameof(Strings.Health_TitleLivePhotos),
        [LibraryHealthReportService.TrashKey] = nameof(Strings.Health_TitleTrash),
        [LibraryHealthReportService.StorageKey] = nameof(Strings.Health_TitleDiskSpace)
    };

    /// <summary>A check's name in the language now (null for a key Pearl does not name).</summary>
    public static string? TitleFor(string key)
        => TitleResources.TryGetValue(key, out var resource) ? Strings.ResourceManager.GetString(resource, Strings.Culture) : null;

    public static LibraryHealthSnapshot Build(
        LibraryHealthReport? report,
        bool isChecking,
        BackgroundWorkCounts background,
        DateTimeOffset nowUtc,
        string? lastError = null,
        TimeZoneInfo? zone = null,
        bool automaticBackupsOn = false)
    {
        ArgumentNullException.ThrowIfNull(background);
        var areas = AreaKeys.Select(key => key == LibraryHealthReportService.BackgroundKey
                ? BackgroundArea(report?.Category(key), report is not null, background)
                : CheckedArea(key, report, nowUtc, zone))
            .ToList();
        var others = report is null
            ? []
            : report.Categories.Where(category => !AreaKeys.Contains(category.Key))
                .Select(category => new LibraryHealthArea(category.Key, TitleOf(category), ToAreaState(category.Status), category.Summary, category.Details))
                .ToList();
        var fixes = report is null ? [] : SafeRepairService.Plan(report);
        areas = areas.Select(area => WithMissingReview(area, report)).ToList();
        others = others.Select(area => WithMissingReview(area, report)).ToList();
        if (automaticBackupsOn && IsOnlyTheFirstBackupToCome(report, areas, others))
        {
            areas = areas.Select(area => area.Key == LibraryHealthReportService.BackupsKey
                ? area with { State = HealthAreaState.Healthy, Sentence = FirstBackupToComeSentence }
                : area).ToList();
        }

        var state = isChecking ? LibraryHealthState.Checking
            : report is null ? LibraryHealthState.NotChecked
            : areas.Concat(others).Any(area => area.State == HealthAreaState.Problem) ? LibraryHealthState.Problem
            : areas.Concat(others).Any(area => area.State == HealthAreaState.NeedsAttention) ? LibraryHealthState.NeedsAttention
            : LibraryHealthState.Healthy;
        return new LibraryHealthSnapshot(
            state,
            report?.CheckedAtUtc,
            report?.Depth,
            Headline(state, areas.Concat(others).ToList(), fixes.Count == 0 ? 0 : FixableIssues(report), report is not null),
            fixes,
            areas,
            others,
            background,
            report,
            lastError);
    }

    private static string FirstBackupToComeSentence => Strings.Health_FirstBackupToCome;

    /// <summary>
    /// All that is amber is that no catalog backup exists yet, and with automatic backups on Pearl makes the first by itself
    /// when it closes: nothing for the person to do, so the library is healthy (T74, T82). The one place this is decided; the
    /// page and the sidebar's dot both follow the status. A failed backup, leftover files or anything else keeps it amber.
    /// </summary>
    private static bool IsOnlyTheFirstBackupToCome(LibraryHealthReport? report, IReadOnlyList<LibraryHealthArea> areas, IReadOnlyList<LibraryHealthArea> others)
        => report?.Category(LibraryHealthReportService.BackupsKey) is { Status: HealthStatus.Attention } backups
           && backups.Count(HealthFacts.Total) == 0
           && backups.Count(HealthFacts.AutomaticFailed) == 0
           && backups.Count(HealthFacts.TemporaryFiles) == 0
           && !areas.Concat(others).Any(area => area.Key != LibraryHealthReportService.BackupsKey
                                                && area.State is HealthAreaState.NeedsAttention or HealthAreaState.Problem);

    /// <summary>The checks that can find records of files that are gone (library folders, Pearl Originals, Trash).</summary>
    private static readonly string[] MissingReviewKeys =
    [
        LibraryHealthReportService.FoldersKey,
        LibraryHealthReportService.ManagedKey,
        LibraryHealthReportService.TrashKey
    ];

    private static LibraryHealthArea WithMissingReview(LibraryHealthArea area, LibraryHealthReport? report)
        => MissingReviewKeys.Contains(area.Key) && report?.Category(area.Key) is { } category && category.Count(HealthFacts.Missing) > 0
            ? area with { OffersMissingReview = true }
            : area;

    private static string Headline(LibraryHealthState state, IReadOnlyList<LibraryHealthArea> areas, int fixable, bool hasResult)
    {
        switch (state)
        {
            case LibraryHealthState.NotChecked:
                return Strings.Health_NotCheckedYet;
            case LibraryHealthState.Checking:
                return hasResult ? Strings.Health_CheckingAgain : Strings.Health_Checking;
            case LibraryHealthState.Healthy:
                return Strings.Health_EverythingGood;
            case LibraryHealthState.Problem:
                return Strings.Health_ProblemHeadline;
        }

        var needLook = areas.Count(area => area.State == HealthAreaState.NeedsAttention);
        if (fixable == 0)
        {
            // One area: its own sentence names the problem (T46); several: which ones.
            var looks = areas.Where(area => area.State == HealthAreaState.NeedsAttention).ToList();
            return looks.Count == 1
                ? looks[0].Sentence
                : PearlText.Plural(Strings.Health_AreasNeedLook, needLook, string.Join(", ", looks.Select(area => area.Title)));
        }

        return fixable >= needLook
            ? PearlText.Plural(Strings.Health_IssuesFixable, fixable)
            : PearlText.Plural(Strings.Health_AreasNeedLookSomeFixable, needLook, fixable);
    }

    /// <summary>The checks with at least one safe fix to do (see <see cref="LibraryHealthSnapshot.FixableIssueCount"/>).</summary>
    public static int FixableIssues(LibraryHealthReport? report)
        => report?.Categories.Count(category => category.SafeActions.Any(action => action.Count > 0)) ?? 0;

    private static LibraryHealthArea CheckedArea(string key, LibraryHealthReport? report, DateTimeOffset nowUtc, TimeZoneInfo? zone)
    {
        var title = TitleFor(key)!;
        if (report is null)
        {
            return new LibraryHealthArea(key, title, HealthAreaState.NotChecked, Strings.Health_NotCheckedYet, []);
        }

        if (report.Category(key) is not { } category)
        {
            // The catalog could not be read, so the check stopped before this area.
            return new LibraryHealthArea(key, title, HealthAreaState.NotChecked, Strings.Health_NotCheckedCatalogUnreadable, []);
        }

        var state = ToAreaState(category.Status);
        var sentence = key switch
        {
            LibraryHealthReportService.DatabaseKey => DatabaseSentence(category, report.Depth),
            LibraryHealthReportService.FoldersKey => FoldersSentence(category),
            LibraryHealthReportService.StagingKey => StagingSentence(category, ref state),
            LibraryHealthReportService.CacheKey => ThumbnailsSentence(category, report.Depth),
            LibraryHealthReportService.BackupsKey => BackupsSentence(category, nowUtc, zone),
            _ => category.Summary
        };
        return new LibraryHealthArea(key, title, state, sentence, category.Details);
    }

    private static string DatabaseSentence(HealthCategoryResult category, HealthCheckDepth depth)
    {
        if (category.Status == HealthStatus.Blocked)
        {
            return category.Summary;
        }

        var references = category.Count(HealthFacts.References);
        if (references > 0)
        {
            return PearlText.Plural(Strings.Health_BrokenReferences, references);
        }

        if (category.Count(HealthFacts.Structure) > 0)
        {
            return Strings.Health_StructureMissing;
        }

        return depth == HealthCheckDepth.Deep ? Strings.Health_CatalogCheckedInFull : Strings.Health_CatalogOpensNormally;
    }

    private static string FoldersSentence(HealthCategoryResult category)
    {
        var total = category.Count(HealthFacts.Total);
        var unavailable = category.Count(HealthFacts.Unavailable);
        var missing = category.Count(HealthFacts.Missing);
        var back = category.Count(HealthFacts.ReachableAgain);
        if (total == 0)
        {
            return Strings.Health_NoLibraryFolders;
        }

        if (unavailable > 0)
        {
            var names = string.Join(", ", category.Names);
            return total == 1
                ? PearlText.Format(Strings.Health_FolderUnreachable, names)
                : PearlText.Format(Strings.Health_FoldersUnreachable, unavailable, total, names);
        }

        if (back > 0)
        {
            return PearlText.Plural(Strings.Health_FoldersBack, back);
        }

        if (total == 1)
        {
            return missing > 0 ? PearlText.Plural(Strings.Health_FolderFoundFilesMissing, missing) : Strings.Health_FolderFound;
        }

        return missing > 0
            ? PearlText.Plural(Strings.Health_AllFoldersFoundFilesMissing, missing, total)
            : PearlText.Format(Strings.Health_AllFoldersFound, total);
    }

    private static string StagingSentence(HealthCategoryResult category, ref HealthAreaState state)
    {
        var leftover = category.Count(HealthFacts.Leftover);
        var kept = category.Count(HealthFacts.Interrupted) + category.Count(HealthFacts.Unknown);
        var active = category.Count(HealthFacts.Active);
        if (leftover > 0 && kept > 0)
        {
            return PearlText.Format(Strings.Health_StagingLeftoverAndKept,
                PearlText.Plural(Strings.Health_StagingLeftoverCount, leftover),
                PearlText.Plural(Strings.Health_StagingOtherKept, kept));
        }

        if (leftover > 0)
        {
            return PearlText.Format(Strings.Health_StagingLeftoverOnly, PearlText.Plural(Strings.Health_StagingLeftoverCount, leftover));
        }

        if (kept > 0)
        {
            return PearlText.Plural(Strings.Health_StagingKeptOnly, kept);
        }

        if (active > 0)
        {
            state = HealthAreaState.Working;
            return Strings.Health_ImportInProgress;
        }

        return Strings.Health_NoUnfinishedImports;
    }

    private static string ThumbnailsSentence(HealthCategoryResult category, HealthCheckDepth depth)
    {
        var remake = category.Count(HealthFacts.Remake);
        var orphans = category.Count(HealthFacts.Orphans);
        var parts = new List<string>();
        if (remake > 0)
        {
            parts.Add(depth == HealthCheckDepth.Deep
                ? PearlText.Plural(Strings.Health_ThumbnailsMissingCount, remake)
                : Strings.Health_ThumbnailsMissingSome);
        }

        if (orphans > 0)
        {
            parts.Add(PearlText.Plural(Strings.Health_OldThumbnailFilesRemovable, orphans));
        }

        return parts.Count == 0 ? Strings.Health_ThumbnailsInOrder : string.Join(" ", parts);
    }

    private static string BackupsSentence(HealthCategoryResult category, DateTimeOffset nowUtc, TimeZoneInfo? zone)
    {
        var total = category.Count(HealthFacts.Total);
        var failed = category.Count(HealthFacts.AutomaticFailed) > 0
            ? Strings.Health_BackupAutomaticFailed + " "
            : "";
        if (total == 0 || category.LatestAtUtc is not { } latest)
        {
            return failed + Strings.Health_NoBackupYet;
        }

        if (failed.Length > 0)
        {
            return failed + PearlText.Format(Strings.Health_BackupLastRetry, LibraryHealthText.When(latest, nowUtc, zone));
        }

        var last = PearlText.Format(
            category.Count(HealthFacts.Automatic) > 0 ? Strings.Health_BackupLastAutomatic : Strings.Health_BackupLast,
            LibraryHealthText.When(latest, nowUtc, zone));
        var kept = total == 1 ? "" : " " + PearlText.Format(Strings.Health_BackupsKept, total);
        if (category.Count(HealthFacts.Invalid) > 0)
        {
            return PearlText.Format(Strings.Health_BackupNotVerified, LibraryHealthText.When(latest, nowUtc, zone));
        }

        if (category.Count(HealthFacts.Stale) > 0)
        {
            return $"{last}{kept}. {Strings.Health_BackupTimeForNew}";
        }

        var temps = category.Count(HealthFacts.TemporaryFiles);
        return temps > 0
            ? $"{last}{kept}. {PearlText.Plural(Strings.Health_UnfinishedBackupFilesRemovable, temps)}"
            : $"{last}{kept}.";
    }

    /// <summary>Background work is live: the counts of right now, plus what the latest check found that can be restarted.</summary>
    private static LibraryHealthArea BackgroundArea(HealthCategoryResult? category, bool hasResult, BackgroundWorkCounts work)
    {
        var parts = new List<string>();
        if (work.ThumbnailsWaiting > 0)
        {
            parts.Add(PearlText.Format(Strings.Health_MakingThumbnails, work.ThumbnailsProcessed, work.ThumbnailsTotal));
        }

        if (work.DetailsWaiting > 0)
        {
            parts.Add(PearlText.Format(Strings.Health_ReadingDetails, work.DetailsRead, work.DetailsTotal));
        }

        if (work.Failed > 0)
        {
            parts.Add(PearlText.Plural(Strings.Health_ItemsNotProcessed, work.Failed));
        }

        // T185: left out only because their folder can't be reached (Library folders says so): not "damaged files".
        if (work.InUnavailableFolders > 0)
        {
            parts.Add(PearlText.Plural(Strings.Health_ItemsInUnavailableFolder, work.InUnavailableFolders));
        }

        var restart = (category?.Count(HealthFacts.StaleJobs) ?? 0) + (category?.Count(HealthFacts.RetiredJobs) ?? 0);
        if (restart > 0)
        {
            parts.Add(PearlText.Plural(Strings.Health_TasksRestartable, restart));
        }

        var noDetails = category?.Count(HealthFacts.MissingDetails) ?? 0;
        if (noDetails > 0)
        {
            parts.Add(PearlText.Plural(Strings.Health_ItemsNoDetails, noDetails));
        }

        // Items whose file is not on disk: their details cannot be read (T46).
        var noFile = category?.Count(HealthFacts.NoFile) ?? 0;
        if (noFile > 0)
        {
            parts.Add(PearlText.Plural(Strings.Health_ItemsNoFile, noFile));
        }

        var state = work.Failed > 0 || restart > 0 || noDetails > 0 || noFile > 0 ? HealthAreaState.NeedsAttention
            : work.IsWorking ? HealthAreaState.Working
            : hasResult || work.DetailsTotal > 0 ? HealthAreaState.Healthy
            : HealthAreaState.NotChecked;
        var sentence = parts.Count > 0 ? string.Join(" ", parts)
            : work.DetailsTotal == 0 && !hasResult ? Strings.Health_NotCheckedYet
            : Strings.Health_BackgroundDone;
        return new LibraryHealthArea(LibraryHealthReportService.BackgroundKey, TitleFor(LibraryHealthReportService.BackgroundKey)!, state, sentence, category?.Details ?? []);
    }

    private static HealthAreaState ToAreaState(HealthStatus status) => status switch
    {
        HealthStatus.Healthy => HealthAreaState.Healthy,
        HealthStatus.Blocked => HealthAreaState.Problem,
        _ => HealthAreaState.NeedsAttention
    };

    private static string TitleOf(HealthCategoryResult category)
        => TitleFor(category.Key) ?? category.Title;

    // As Pearl's language writes it (T151): "1 234" or "1,234", as on every page.
    private static string N(int value) => PearlFormat.Number(value);

    internal static string Things(int count, string one, string many) => $"{N(count)} {(count == 1 ? one : many)}";
}

/// <summary>Times in the words the page uses, in the user's local time.</summary>
public static class LibraryHealthText
{
    public static string LastChecked(DateTimeOffset? checkedAtUtc, DateTimeOffset nowUtc, TimeZoneInfo? zone = null)
        => checkedAtUtc is { } at ? PearlText.Format(Strings.Health_LastChecked, DayAndTime(at, nowUtc, zone)) : Strings.Health_NeverChecked;

    /// <summary>
    /// In a sentence (D20): "today · 14:02", "yesterday · 09:15", "3 October 2026 · 18:40"; the time as Pearl's
    /// language writes it (T151).
    /// </summary>
    public static string DayAndTime(DateTimeOffset at, DateTimeOffset nowUtc, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var local = TimeZoneInfo.ConvertTime(at, zone);
        var today = TimeZoneInfo.ConvertTime(nowUtc, zone).Date;
        var time = PearlFormat.Time(local);
        return local.Date == today ? PearlText.Format(Strings.Health_TodayAndTime, time)
            : local.Date == today.AddDays(-1) ? PearlText.Format(Strings.Health_YesterdayAndTime, time)
            : $"{PearlText.Date(local, "d MMMM yyyy")} · {time}";
    }

    /// <summary>"today at 14:02", "yesterday", "3 days ago".</summary>
    public static string When(DateTimeOffset at, DateTimeOffset nowUtc, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var local = TimeZoneInfo.ConvertTime(at, zone);
        var today = TimeZoneInfo.ConvertTime(nowUtc, zone).Date;
        var days = (int)(today - local.Date).TotalDays;
        return days <= 0 ? PearlText.Format(Strings.Health_TodayAt, PearlFormat.Time(local))
            : days == 1 ? Strings.Health_Yesterday
            : PearlText.Plural(Strings.Health_DaysAgo, days);
    }
}
