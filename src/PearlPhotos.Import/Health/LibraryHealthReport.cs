using System.Text.Json.Serialization;

namespace PearlPhotos.Import;

public enum HealthStatus
{
    Healthy,
    /// <summary>Something the user may want to look at; nothing is broken.</summary>
    Attention,
    /// <summary>A library folder or drive cannot be reached right now; the catalog keeps everything.</summary>
    Unavailable,
    /// <summary>A problem the safe repair can fix (only Pearl's own derived or temporary data).</summary>
    Repairable,
    /// <summary>Normal use is not possible until this is resolved (for example a damaged catalog).</summary>
    Blocked
}

public enum HealthCheckDepth
{
    /// <summary>Cheap: catalog queries, a sample of thumbnails, folder availability. Never reads every original.</summary>
    Quick,
    /// <summary>Exhaustive: SQLite integrity/foreign-key checks, every thumbnail and managed original (optional hashes).</summary>
    Deep
}

public enum SafeRepairKind
{
    RequeueThumbnails,
    RemoveOrphanThumbnails,
    ResetDeadJobs,
    QueueMissingMetadata,
    CleanPearlStaging,
    RemoveStaleBackupTemporaryFiles,
    RemoveOrphanTrashRecords,
    RunLibraryFolderReconciliation
}

public sealed record SafeRepairAction(SafeRepairKind Kind, string Description, int Count);

public sealed record HealthCategoryResult(
    string Key,
    string Title,
    HealthStatus Status,
    int IssueCount,
    string Summary,
    IReadOnlyList<string> Details,
    IReadOnlyList<SafeRepairAction> SafeActions)
{
    /// <summary>
    /// The numbers and names behind <see cref="Summary"/> (keys in <see cref="HealthFacts"/>), so the status model can
    /// word one plain sentence at display time, for example "Last backup 2 days ago" from the backup's own time.
    /// </summary>
    public IReadOnlyDictionary<string, int> Counts { get; init; } = new Dictionary<string, int>();

    /// <summary>Names that belong to the sentence, for example the library folders that cannot be reached.</summary>
    public IReadOnlyList<string> Names { get; init; } = [];

    /// <summary>A time that belongs to the sentence, for example when the latest catalog backup was made.</summary>
    public DateTimeOffset? LatestAtUtc { get; init; }

    public int Count(string key) => Counts.TryGetValue(key, out var value) ? value : 0;
}

/// <summary>Keys of <see cref="HealthCategoryResult.Counts"/>.</summary>
public static class HealthFacts
{
    public const string Total = "total";
    public const string Unavailable = "unavailable";
    public const string Missing = "missing";
    public const string ReachableAgain = "reachableAgain";
    public const string Leftover = "leftover";
    public const string Interrupted = "interrupted";
    public const string Active = "active";
    public const string Unknown = "unknown";
    public const string Remake = "remake";
    public const string Orphans = "orphans";
    public const string Invalid = "invalid";
    public const string Stale = "stale";
    public const string TemporaryFiles = "temporaryFiles";
    public const string AutomaticFailed = "automaticFailed";
    public const string Automatic = "automatic";
    public const string References = "references";
    public const string Structure = "structure";
    public const string StaleJobs = "staleJobs";
    public const string MissingDetails = "missingDetails";
    public const string FailedJobs = "failedJobs";
    public const string RetiredJobs = "retiredJobs";
    public const string Checked = "checked";
    public const string Changed = "changed";
    public const string NoFile = "noFile";
}

public sealed record LibraryHealthReport(
    DateTimeOffset CheckedAtUtc,
    HealthCheckDepth Depth,
    TimeSpan Elapsed,
    IReadOnlyList<HealthCategoryResult> Categories)
{
    [JsonIgnore]
    public HealthStatus Overall => Categories.Count == 0
        ? HealthStatus.Healthy
        : Categories.Max(category => category.Status switch
        {
            HealthStatus.Blocked => 4,
            HealthStatus.Unavailable => 3,
            HealthStatus.Repairable => 2,
            HealthStatus.Attention => 1,
            _ => 0
        }) switch
        {
            4 => HealthStatus.Blocked,
            3 => HealthStatus.Unavailable,
            2 => HealthStatus.Repairable,
            1 => HealthStatus.Attention,
            _ => HealthStatus.Healthy
        };

    [JsonIgnore]
    public bool IsHealthy => Overall == HealthStatus.Healthy;

    [JsonIgnore]
    public string OverallLabel => IsHealthy ? "Healthy" : "Needs attention";

    [JsonIgnore]
    public IReadOnlyList<SafeRepairAction> SafeActions => Categories.SelectMany(category => category.SafeActions).ToList();

    public HealthCategoryResult? Category(string key) => Categories.FirstOrDefault(category => category.Key == key);
}
