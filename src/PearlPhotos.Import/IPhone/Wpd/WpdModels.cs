using PearlPhotos.Core;

namespace PearlPhotos.Import;

public sealed record WpdDeviceInfo(
    string DeviceId,
    string FriendlyName,
    string? Manufacturer = null,
    string? Description = null);

public sealed record WpdObjectInfo(
    string DeviceId,
    string ObjectId,
    string? ParentObjectId,
    string Name,
    string? OriginalFilename = null,
    string? VirtualPath = null,
    long? Size = null,
    DateTimeOffset? CreatedAtUtc = null,
    DateTimeOffset? ModifiedAtUtc = null,
    int? Width = null,
    int? Height = null,
    long? DurationMs = null,
    Guid? ContentType = null,
    Guid? Format = null,
    bool IsReadable = true,
    bool IsPossiblyICloudOnly = false,
    string? WarningCode = null,
    string? WarningMessage = null,
    int Depth = 0,
    string? PersistentUniqueId = null);

/// <summary>One property as the device returned it (diagnostics: what an iPhone actually exposes over WPD).</summary>
public sealed record WpdPropertyDump(string Name, string VariantType, string? Value);

public sealed record WpdObjectTraversalResult(
    IReadOnlyList<WpdObjectInfo> Objects,
    string TerminationReason,
    int MaxDepth,
    bool DepthLimitReached,
    int? ExplicitItemLimit = null,
    IReadOnlyList<IPhoneTraversalContainerSummary>? ContainerSummaries = null);

/// <summary>One folder as the iPhone lists it (T73c): its number, and its children's numbers when asked.</summary>
public sealed record WpdProbedFolder(string Name, string ObjectId, bool Readable, int Children, IReadOnlyList<string> ChildIds);

/// <summary>The iPhone's folder listing in the raw order (T73c).</summary>
public sealed record WpdFolderProbe(int Roots, string? StorageId, IReadOnlyList<WpdProbedFolder> Folders, double ElapsedMs);

/// <summary>What the iPhone says of one object number (T73c): no name.</summary>
public sealed record WpdHoleRead(string ObjectId, bool Readable, string? ContentType, string? ParentId, long? Size, string? Error);

public sealed class WpdOperationProgress
{
    /// <summary>The stage while a folder's objects are read one by one; its count is how many of them so far.</summary>
    public const string ReadingObjectsStage = "ReadObjectProperties";

    private readonly object syncRoot = new();
    private string lastStage = "NotStarted";
    private string? objectHash;
    private int objectCount;
    private int filesFound;
    private string phase = "";
    private int foldersRead;
    private int foldersTotal;
    private int filesKnown;
    private int objectsTotal;
    private int filesToRead;
    private int filesReadInFolders;
    private int foldersToRead;
    private int foldersReadNow;
    private DateTimeOffset updatedAtUtc = DateTimeOffset.UtcNow;

    public void Mark(string stage, string? objectId = null, int? count = null)
    {
        lock (syncRoot)
        {
            lastStage = string.IsNullOrWhiteSpace(stage) ? "Unknown" : stage;
            objectHash = string.IsNullOrWhiteSpace(objectId) ? null : WpdDeviceMatcher.StableHashShort(objectId);
            if (count is not null)
            {
                objectCount = Math.Max(0, count.Value);
            }

            updatedAtUtc = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>A file (not a folder) was listed: the scan's "found so far" (T64).</summary>
    public void FileFound()
    {
        lock (syncRoot)
        {
            filesFound++;
            updatedAtUtc = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>
    /// Where a scan that saves as it goes stands (T73b): its phase ("Listing", "Reading", "Rechecking"), photo folders read
    /// of all, files known so far (saved and read), and about how many objects the iPhone holds. And what this run has to
    /// read (T73d): the files and folders it was given, and those finished; the files of the folder being read are added
    /// from <see cref="Mark"/>'s count.
    /// </summary>
    public void Folders(
        string phase,
        int foldersRead,
        int foldersTotal,
        int filesKnown,
        int objectsTotal,
        int filesToRead = 0,
        int filesReadInFolders = 0,
        int foldersToRead = 0,
        int foldersReadNow = 0)
    {
        lock (syncRoot)
        {
            this.phase = phase;
            this.foldersRead = foldersRead;
            this.foldersTotal = foldersTotal;
            this.filesKnown = filesKnown;
            this.objectsTotal = objectsTotal;
            this.filesToRead = filesToRead;
            this.filesReadInFolders = filesReadInFolders;
            this.foldersToRead = foldersToRead;
            this.foldersReadNow = foldersReadNow;
            objectCount = 0;
            updatedAtUtc = DateTimeOffset.UtcNow;
        }
    }

    public WpdOperationProgressSnapshot Snapshot()
    {
        lock (syncRoot)
        {
            // Inside a folder its objects are counted as they are read: the bar moves within a month of hundreds of files.
            var inFolder = lastStage == ReadingObjectsStage ? objectCount : 0;
            return new WpdOperationProgressSnapshot(
                lastStage, objectHash, objectCount, updatedAtUtc, filesFound, phase, foldersRead, foldersTotal, filesKnown, objectsTotal,
                filesToRead, Math.Min(filesToRead, filesReadInFolders + inFolder), foldersToRead, foldersReadNow);
        }
    }
}

public sealed record WpdOperationProgressSnapshot(
    string LastStage,
    string? ObjectHash,
    int ObjectCount,
    DateTimeOffset UpdatedAtUtc,
    int FilesFound = 0,
    string Phase = "",
    int FoldersRead = 0,
    int FoldersTotal = 0,
    int FilesKnown = 0,
    int ObjectsTotal = 0,
    int FilesToRead = 0,
    int FilesRead = 0,
    int FoldersToRead = 0,
    int FoldersReadNow = 0);

public sealed record WpdDiagnosticDeviceSummary(
    string DisplayName,
    string? Manufacturer,
    string? Description,
    string StableHashShort,
    int ObjectCount,
    int RootChildCount,
    int DcimObjectCount,
    int MediaObjectCount,
    IReadOnlyDictionary<string, int> ExtensionCounts,
    IReadOnlyList<WpdObjectInfo> SampleMedia,
    string? WarningCode = null,
    string? WarningMessage = null,
    IReadOnlyList<WpdObjectInfo>? SampleObjects = null,
    string ScanStatus = IPhoneMediaScanStatuses.Completed,
    int? TraversalLimit = null,
    int FolderCount = 0,
    string TerminationReason = IPhoneScanTerminationReasons.UnknownFailure,
    int? DepthLimit = null,
    bool DepthLimitReached = false,
    // False only when the device refused to open (T72: a warning, such as a partial listing, is not a failed open).
    bool Opened = true);

public sealed record WpdDiagnosticDumpResult(
    DateTimeOffset CapturedAtUtc,
    IReadOnlyList<WpdDiagnosticDeviceSummary> Devices,
    string? WarningCode = null,
    string? WarningMessage = null);

public sealed class WpdPortableDeviceException : Exception
{
    public WpdPortableDeviceException(string errorCode, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}
