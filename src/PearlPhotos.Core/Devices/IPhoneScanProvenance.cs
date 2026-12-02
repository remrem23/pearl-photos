namespace PearlPhotos.Core;

public sealed record IPhoneScanOptions(
    int TimeoutSeconds,
    int MaxDepth,
    int ItemLimit,
    int CandidateLimit,
    bool FreshScan,
    string PreferredBackend)
{
    /// <summary>
    /// How long a whole scan may take before it is given up (T75): the first scan after plugging in reads every file once,
    /// and the iPhone 15 Pro took 16 minutes for 20 000 files (T73a). The desktop's scans and the command line's alike.
    /// </summary>
    public static readonly TimeSpan LongestScan = TimeSpan.FromHours(6);

    public static IPhoneScanOptions Default { get; } = new(
        TimeoutSeconds: 900,
        MaxDepth: 12,
        ItemLimit: 0,
        CandidateLimit: 0,
        FreshScan: true,
        PreferredBackend: "WPD");
}

public sealed record IPhoneTraversalContainerSummary(
    string ObjectIdHash,
    string? ParentObjectIdHash,
    string SafeLabel,
    string ContentType,
    string Classification,
    int Depth,
    int ChildrenCount,
    int MediaCount,
    int FolderCount,
    IReadOnlyDictionary<string, int> ExtensionCounts,
    string? FirstChildHash,
    string? LastChildHash,
    string EnumerationStatus,
    string? HResult,
    string TerminationReason);

public sealed record IPhoneScanProvenance(
    string AppVersion,
    string BuildVersion,
    string HelperExecutablePath,
    string ParentProcessType,
    string ScanInvocationMode,
    string RequestSource,
    string LibraryPath,
    string? ScanSessionId,
    string Backend,
    int TimeoutSeconds,
    int MaxDepth,
    int ItemLimit,
    int CandidateLimit,
    bool PreviewEnabled,
    bool DuplicateComparisonEnabled,
    bool IsFreshScan,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? FinishedAtUtc,
    string TerminationReason,
    int ObjectsVisited,
    int FoldersVisited,
    int CandidatesEnumerated,
    int CandidatesPersisted,
    int DbCandidateRowCount,
    int CandidatesReturnedInJson,
    int CandidatesHydratedByDesktop,
    int CandidatesVisibleInDesktop,
    string? HydrationFilter,
    DateTimeOffset? FirstPersistedAtUtc,
    DateTimeOffset? LastPersistedAtUtc,
    IReadOnlyList<IPhoneTraversalContainerSummary>? ContainerSummaries = null,
    IReadOnlyDictionary<string, int>? ExtensionCounts = null,
    IReadOnlyDictionary<string, int>? SkippedReasonCounts = null,
    string? Warning = null)
{
    public static IPhoneScanProvenance Create(
        IPhoneScanOptions options,
        string libraryPath,
        string parentProcessType,
        string invocationMode,
        string requestSource,
        string helperExecutablePath,
        DateTimeOffset startedAtUtc)
    {
        var assembly = typeof(IPhoneScanProvenance).Assembly;
        var version = assembly.GetName().Version?.ToString() ?? "unknown";
        var build = assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion ?? version;
        return new IPhoneScanProvenance(
            version,
            build,
            helperExecutablePath,
            parentProcessType,
            invocationMode,
            requestSource,
            libraryPath,
            null,
            options.PreferredBackend,
            options.TimeoutSeconds,
            options.MaxDepth,
            options.ItemLimit,
            options.CandidateLimit,
            false,
            true,
            options.FreshScan,
            startedAtUtc,
            null,
            IPhoneScanTerminationReasons.UnknownFailure,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            null,
            null,
            null);
    }
}

public sealed record IPhoneHelperScanRequest(
    int SchemaVersion,
    IPhoneScanOptions Options,
    string ParentProcessType,
    string InvocationMode,
    string RequestSource,
    string? ProgressFilePath = null,
    // Also read folders already read in full whose count didn't change: the quiet background check (T73b).
    bool RecheckUnchanged = false,
    // Start no folder after this many seconds (0: only the time limit): Pearl reads a long scan in steps, so the list,
    // the thumbnails and an import never wait for the whole iPhone (T73b).
    int ReadForSeconds = 0,
    // With RecheckUnchanged: only folders last read before this, so a check cut short goes on where it stopped.
    DateTimeOffset? RecheckReadBeforeUtc = null,
    // Plugging in again gave the same short listing: read what it shows, without taking the rest for deleted.
    bool AcceptShortListing = false,
    // T133: folders read in full at or after this (earlier steps of the same check) are not read again in this check.
    DateTimeOffset? FreshSinceUtc = null)
{
    public const int CurrentSchemaVersion = 1;
}
