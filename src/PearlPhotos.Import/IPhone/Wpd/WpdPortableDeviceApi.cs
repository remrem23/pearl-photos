using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using PearlPhotos.Core;

namespace PearlPhotos.Import;

public sealed partial class WpdPortableDeviceApi : IWpdPortableDeviceApi
{
    private const uint HResultAccessDenied = 0x80070005;
    private const uint HResultReadFault = 0x8007001E;
    private const uint HResultWpdObjectUnavailable = 0x80042007;
    private const uint HResultDeviceNotConnected = 0x8007048F;
    private const uint HResultDeviceNotReady = 0x80070015;
    private const uint HResultNoSuchObject = 0x80070490;
    private const uint HResultGenFailure = 0x8007001F;
    private const uint HResultDeviceDoesNotExist = 0x800701B1;

    private readonly WpdOperationProgress? progress;

    public WpdPortableDeviceApi(WpdOperationProgress? progress = null)
    {
        this.progress = progress;
    }

    public Task<IReadOnlyList<WpdDeviceInfo>> ListDevicesAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult<IReadOnlyList<WpdDeviceInfo>>([]);
        }

#pragma warning disable CA1416
        return Task.Run<IReadOnlyList<WpdDeviceInfo>>(
            () => ListDevicesOnWindows(cancellationToken, progress),
            cancellationToken);
#pragma warning restore CA1416
    }

    public Task<WpdObjectTraversalResult> ListObjectsAsync(
        string deviceId,
        int maxDepth,
        int maxItems,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult(new WpdObjectTraversalResult([], IPhoneScanTerminationReasons.BackendUnavailable, maxDepth, false, maxItems > 0 ? maxItems : null));
        }

#pragma warning disable CA1416
        return Task.Run(
            () => ListObjectsOnWindows(deviceId, maxDepth, maxItems, cancellationToken, progress),
            cancellationToken);
#pragma warning restore CA1416
    }

    public async Task<long> CopyObjectToFileAsync(
        string deviceId,
        string objectId,
        string destinationPath,
        long? expectedBytes = null,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new WpdPortableDeviceException(
                DiagnosticEventCodes.IPhoneWpdUnsupportedBackend,
                "WPD transfer is only available on Windows.");
        }

#pragma warning disable CA1416
        using var session = OpenReadSession(deviceId);
        return await session.CopyObjectToFileAsync(objectId, destinationPath, expectedBytes, cancellationToken).ConfigureAwait(false);
#pragma warning restore CA1416
    }

    public IWpdScanSession OpenScanSession(string deviceId)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new NotSupportedException();
        }

#pragma warning disable CA1416
        return ReadSession.Open(deviceId, progress);
#pragma warning restore CA1416
    }

    /// <summary>
    /// What the iPhone's folder listing really answers (T73b): each enumeration call's result and count, and which children
    /// could be read. Read only; folder names (DCIM, YYYYMM__) and counts only, no file is named.
    /// </summary>
    public IReadOnlyList<string> ProbePhotoFolders(string deviceId, int passes)
    {
#pragma warning disable CA1416
        using var session = ReadSession.Open(deviceId, progress);
        return session.ProbeFolders(passes);
#pragma warning restore CA1416
    }

    public IWpdReadSession OpenReadSession(string deviceId)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new WpdPortableDeviceException(
                DiagnosticEventCodes.IPhoneWpdUnsupportedBackend,
                "WPD transfer is only available on Windows.");
        }

#pragma warning disable CA1416
        return ReadSession.Open(deviceId, progress);
#pragma warning restore CA1416
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<WpdDeviceInfo> ListDevicesOnWindows(
        CancellationToken cancellationToken,
        WpdOperationProgress? progress)
    {
        object? managerObject = null;
        try
        {
            progress?.Mark("GetDevices");
            managerObject = new PortableDeviceManagerCom();
            var manager = (IPortableDeviceManager)managerObject;
            var count = 0u;
            ThrowForHResult(manager.GetDevices(null, ref count));
            if (count == 0)
            {
                return [];
            }

            var ids = new string[count];
            ThrowForHResult(manager.GetDevices(ids, ref count));
            var devices = new List<WpdDeviceInfo>();
            foreach (var id in ids.Where(id => !string.IsNullOrWhiteSpace(id)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Mark("GetDeviceMetadata", id, devices.Count);
                devices.Add(new WpdDeviceInfo(
                    DeviceId: id,
                    FriendlyName: ReadManagerString((builder, length) => manager.GetDeviceFriendlyName(id, builder, ref length), "Portable Device"),
                    Manufacturer: ReadManagerString((builder, length) => manager.GetDeviceManufacturer(id, builder, ref length), null),
                    Description: ReadManagerString((builder, length) => manager.GetDeviceDescription(id, builder, ref length), null)));
            }

            return devices;
        }
        catch (COMException ex)
        {
            throw ToWpdException(ex);
        }
        finally
        {
            Release(managerObject);
        }
    }

    [SupportedOSPlatform("windows")]
    private static WpdObjectTraversalResult ListObjectsOnWindows(
        string deviceId,
        int maxDepth,
        int maxItems,
        CancellationToken cancellationToken,
        WpdOperationProgress? progress)
    {
        object? portableDevice = null;
        IPortableDeviceProperties? properties = null;
        try
        {
            portableDevice = OpenDevice(deviceId, progress);
            var content = GetContent(portableDevice);
            progress?.Mark("GetProperties", deviceId);
            ThrowForHResult(content.Properties(out properties));
            var objects = new List<WpdObjectInfo>();
            var virtualPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [WpdConstants.DeviceObjectId] = string.Empty
            };
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var traversal = new TraversalState(maxDepth, maxItems);
            TraverseChildren(
                content,
                properties,
                deviceId,
                WpdConstants.DeviceObjectId,
                depth: 0,
                maxDepth,
                maxItems,
                objects,
                virtualPaths,
                visited,
                traversal,
                cancellationToken,
                progress);
            return new WpdObjectTraversalResult(
                objects,
                traversal.TerminationReason,
                maxDepth,
                traversal.DepthLimitReached,
                maxItems > 0 ? maxItems : null,
                BuildContainerSummaries(objects, traversal.TerminationReason));
        }
        catch (COMException ex)
        {
            throw ToWpdException(ex);
        }
        finally
        {
            Release(properties);
            Release(portableDevice);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void TraverseChildren(
        IPortableDeviceContent content,
        IPortableDeviceProperties properties,
        string deviceId,
        string parentObjectId,
        int depth,
        int maxDepth,
        int maxItems,
        List<WpdObjectInfo> objects,
        Dictionary<string, string> virtualPaths,
        HashSet<string> visited,
        TraversalState traversal,
        CancellationToken cancellationToken,
        WpdOperationProgress? progress)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (HasReachedLimit(objects.Count, maxItems))
        {
            traversal.Mark(IPhoneScanTerminationReasons.ExplicitItemLimit);
            return;
        }

        if (depth > maxDepth)
        {
            traversal.DepthLimitReached = true;
            traversal.Mark(IPhoneScanTerminationReasons.DepthLimit);
            return;
        }

        if (!visited.Add(parentObjectId))
        {
            return;
        }

        IEnumPortableDeviceObjectIDs? enumObjectIds = null;
        try
        {
            progress?.Mark("EnumObjects", parentObjectId, objects.Count);
            var hr = content.EnumObjects(0, parentObjectId, null, out enumObjectIds);
            if (hr != 0 || enumObjectIds is null)
            {
                throw new WpdPortableDeviceException(
                    DiagnosticEventCodes.IPhoneWpdEnumerationFailed,
                    $"WPD EnumObjects failed at parent {WpdDeviceMatcher.StableHashShort(parentObjectId)} with HRESULT 0x{hr:X8}.");
            }

            while (!HasReachedLimit(objects.Count, maxItems))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var ids = new string[1];
                var fetched = 0u;
                hr = enumObjectIds.Next(1, ids, ref fetched);
                if (IsEnumerationEnd(hr, fetched))
                {
                    break;
                }

                if (hr is not 0 and not 1)
                {
                    throw new WpdPortableDeviceException(
                        DiagnosticEventCodes.IPhoneWpdEnumerationFailed,
                        $"WPD Next failed at parent {WpdDeviceMatcher.StableHashShort(parentObjectId)} with HRESULT 0x{hr:X8}.");
                }

                if (string.IsNullOrWhiteSpace(ids[0]))
                {
                    throw new WpdPortableDeviceException(
                        DiagnosticEventCodes.IPhoneWpdEnumerationFailed,
                        "WPD returned an empty object id before enumeration was exhausted.");
                }

                var objectId = ids[0];
                progress?.Mark("ReadObjectProperties", objectId, objects.Count);
                var info = ReadObjectInfo(properties, deviceId, objectId, parentObjectId, virtualPaths) with { Depth = depth };
                objects.Add(info);
                progress?.Mark("ObjectMapped", objectId, objects.Count);
                if (WpdIPhoneMediaEnumerator.IsMediaCandidate(info, SupportedMediaTypePolicy.Shared))
                {
                    // "Found N" counts what the scan will list (T72): photos and videos, not the .AAE edit files beside them.
                    progress?.FileFound();
                }

                virtualPaths[objectId] = info.VirtualPath ?? info.Name;

                // Portable-device storage roots are functional objects, not folders.
                // They still own the DCIM/month containers and must be traversed.
                if (CanContainChildren(info))
                {
                    if (depth >= maxDepth)
                    {
                        traversal.DepthLimitReached = true;
                        traversal.Mark(IPhoneScanTerminationReasons.DepthLimit);
                    }
                    else
                    {
                        TraverseChildren(
                            content,
                            properties,
                            deviceId,
                            objectId,
                            depth + 1,
                            maxDepth,
                            maxItems,
                            objects,
                            virtualPaths,
                            visited,
                            traversal,
                            cancellationToken,
                            progress);
                    }
                }
            }


            if (HasReachedLimit(objects.Count, maxItems))
            {
                traversal.Mark(IPhoneScanTerminationReasons.ExplicitItemLimit);
            }
        }
        finally
        {
            Release(enumObjectIds);
        }
    }

    private static bool HasReachedLimit(int count, int maxItems)
        => maxItems > 0 && count >= maxItems;

    private static IReadOnlyList<IPhoneTraversalContainerSummary> BuildContainerSummaries(
        IReadOnlyList<WpdObjectInfo> objects,
        string terminationReason)
    {
        var byParent = objects
            .GroupBy(item => item.ParentObjectId ?? WpdConstants.DeviceObjectId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
        var containers = objects.Where(CanContainChildren).ToList();
        containers.Insert(0, new WpdObjectInfo("", WpdConstants.DeviceObjectId, null, "Device", ContentType: WpdConstants.ContentTypeFunctionalObject, Depth: -1));

        return containers.Select(container =>
        {
            var children = byParent.GetValueOrDefault(container.ObjectId) ?? [];
            var extensions = children
                .Select(item => Path.GetExtension(item.OriginalFilename ?? item.Name).ToLowerInvariant())
                .Where(IsMediaExtension)
                .GroupBy(extension => extension, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
            var mediaCount = extensions.Values.Sum();
            var childHashes = children.Select(item => WpdDeviceMatcher.StableHashShort(item.ObjectId)).ToArray();
            return new IPhoneTraversalContainerSummary(
                ObjectIdHash: WpdDeviceMatcher.StableHashShort(container.ObjectId),
                ParentObjectIdHash: string.IsNullOrWhiteSpace(container.ParentObjectId)
                    ? null
                    : WpdDeviceMatcher.StableHashShort(container.ParentObjectId),
                SafeLabel: GetSafeContainerLabel(container),
                ContentType: container.ContentType?.ToString("D") ?? "unknown",
                Classification: container.ContentType == WpdConstants.ContentTypeFunctionalObject ? "FunctionalObject" : "Folder",
                Depth: container.Depth,
                ChildrenCount: children.Length,
                MediaCount: mediaCount,
                FolderCount: children.Count(CanContainChildren),
                ExtensionCounts: extensions,
                FirstChildHash: childHashes.FirstOrDefault(),
                LastChildHash: childHashes.LastOrDefault(),
                EnumerationStatus: string.Equals(
                    terminationReason,
                    IPhoneScanTerminationReasons.Exhausted,
                    StringComparison.OrdinalIgnoreCase)
                    ? IPhoneMediaScanStatuses.Completed
                    : IPhoneMediaScanStatuses.Partial,
                HResult: null,
                TerminationReason: terminationReason);
        }).ToArray();
    }

    private static string GetSafeContainerLabel(WpdObjectInfo item)
    {
        if (item.ObjectId == WpdConstants.DeviceObjectId)
        {
            return "DeviceRoot";
        }

        if (IPhonePhotoFolders.Contains(item.Name, item.VirtualPath))
        {
            return "DCIM";
        }

        return item.ContentType == WpdConstants.ContentTypeFunctionalObject ? "Storage" : "Folder";
    }

    private static bool IsMediaExtension(string extension)
        => extension is ".jpg" or ".jpeg" or ".heic" or ".heif" or ".avif" or ".png"
            or ".mov" or ".mp4" or ".dng" or ".tif" or ".tiff";

    internal static bool CanContainChildren(WpdObjectInfo item)
        => item.ContentType == WpdConstants.ContentTypeFolder
           || item.ContentType == WpdConstants.ContentTypeFunctionalObject;

    private sealed class TraversalState
    {
        public TraversalState(int maxDepth, int maxItems)
        {
            MaxDepth = maxDepth;
            MaxItems = maxItems;
        }

        public int MaxDepth { get; }
        public int MaxItems { get; }
        public bool DepthLimitReached { get; set; }
        public string TerminationReason { get; private set; } = IPhoneScanTerminationReasons.Exhausted;

        public void Mark(string reason)
        {
            if (TerminationReason == IPhoneScanTerminationReasons.Exhausted
                || reason == IPhoneScanTerminationReasons.ExplicitItemLimit)
            {
                TerminationReason = reason;
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static WpdObjectInfo ReadObjectInfo(
        IPortableDeviceProperties properties,
        string deviceId,
        string objectId,
        string parentObjectId,
        IReadOnlyDictionary<string, string> virtualPaths,
        IPortableDeviceKeyCollection? keys = null)
    {
        IPortableDeviceValues? values = null;
        try
        {
            // Every property when no keys are given (the scanner today); only those keys otherwise (T73a timing).
            ThrowForHResult(properties.GetValues(objectId, keys, out values));
            var info = ToObjectInfo(values, deviceId, objectId, parentObjectId, virtualPaths);

            return AnsweredNothing(ReadString(values, WpdConstants.ObjectOriginalFileName), ReadString(values, WpdConstants.ObjectName))
                ? new WpdObjectInfo(
                    DeviceId: deviceId,
                    ObjectId: objectId,
                    ParentObjectId: parentObjectId,
                    Name: objectId,
                    VirtualPath: objectId,
                    IsReadable: false,
                    WarningCode: DiagnosticEventCodes.IPhoneWpdEnumerationFailed,
                    WarningMessage: "The object's properties came back empty.")
                : info;
        }
        catch (Exception ex) when (ex is COMException or ArithmeticException)
        {
            // ArithmeticException is how .NET names HRESULT 0x80070216, which the 15 Pro's driver answers at times (T73c).
            return new WpdObjectInfo(
                DeviceId: deviceId,
                ObjectId: objectId,
                ParentObjectId: parentObjectId,
                Name: objectId,
                VirtualPath: objectId,
                IsReadable: false,
                WarningCode: DiagnosticEventCodes.IPhoneWpdEnumerationFailed,
                WarningMessage: $"0x{ex.HResult:X8} {ex.Message}");
        }
        finally
        {
            Release(values);
        }
    }

    /// <summary>
    /// An iPhone can answer "all fine" without the object's name (T73c, iPhone XS: 227 of 1,029 objects). That isn't a file whose
    /// name is its object number: it is an object that didn't answer, and the file behind it must not look deleted.
    /// </summary>
    internal static bool AnsweredNothing(string? originalFileName, string? name)
        => string.IsNullOrWhiteSpace(originalFileName) && string.IsNullOrWhiteSpace(name);


    [SupportedOSPlatform("windows")]
    private static WpdObjectInfo ToObjectInfo(
        IPortableDeviceValues values,
        string deviceId,
        string objectId,
        string parentObjectId,
        IReadOnlyDictionary<string, string> virtualPaths)
    {
        var name = ReadString(values, WpdConstants.ObjectOriginalFileName)
                   ?? ReadString(values, WpdConstants.ObjectName)
                   ?? objectId;
        var parent = ReadString(values, WpdConstants.ObjectParentId) ?? parentObjectId;
        var basePath = virtualPaths.TryGetValue(parent, out var existing) ? existing : string.Empty;
        var virtualPath = string.IsNullOrWhiteSpace(basePath)
            ? name
            : $"{basePath}/{name}";

        // Dates (T58): an iPhone gives no capture date in EXIF terms, but WPD carries the object's own dates.
        // Created (else authored) is when the photo or video was made; modified is its last change.
        var created = ReadDate(values, WpdConstants.ObjectDateCreated) ?? ReadDate(values, WpdConstants.ObjectDateAuthored);
        var modified = ReadDate(values, WpdConstants.ObjectDateModified);
        var durationMs = ReadUInt64(values, WpdConstants.MediaDuration);
        return new WpdObjectInfo(
            DeviceId: deviceId,
            ObjectId: objectId,
            ParentObjectId: parent,
            Name: ReadString(values, WpdConstants.ObjectName) ?? name,
            OriginalFilename: ReadString(values, WpdConstants.ObjectOriginalFileName) ?? name,
            VirtualPath: virtualPath,
            Size: ReadUInt64(values, WpdConstants.ObjectSize),
            CreatedAtUtc: created,
            ModifiedAtUtc: modified,
            Width: ReadUInt32AsInt(values, WpdConstants.MediaWidth),
            Height: ReadUInt32AsInt(values, WpdConstants.MediaHeight),
            DurationMs: durationMs,
            ContentType: ReadGuid(values, WpdConstants.ObjectContentType),
            Format: ReadGuid(values, WpdConstants.ObjectFormat),
            PersistentUniqueId: ReadString(values, WpdConstants.ObjectPersistentUniqueId));
    }

    /// <summary>
    /// The device opened once for many reads (T71): its transfer resources and properties are asked for once, then each
    /// file is one stream, read while the disk writes the chunk before. Read only, like every open (T64).
    /// </summary>
    [SupportedOSPlatform("windows")]
    private sealed class ReadSession : IWpdReadSession, IWpdScanSession
    {
        // Asked of the device per read at least: over USB a few large reads answer faster than many small ones.
        private const int AskAgainPasses = 2;
        private static readonly TimeSpan AskAgainPause = TimeSpan.FromMilliseconds(500);
        private const int MinimumChunk = 1024 * 1024;
        private const int MaximumChunk = 4 * 1024 * 1024;

        private readonly string deviceId;
        private readonly object portableDevice;
        private readonly IPortableDeviceContent content;
        private readonly IPortableDeviceResources resources;
        private readonly IPortableDeviceProperties properties;
        private readonly WpdOperationProgress? progress;

        private static readonly IReadOnlyDictionary<string, string> NoPaths = new Dictionary<string, string>();

        // Folders found and read in this connection (T75): container ids by path, and each read folder's files.
        private readonly Dictionary<string, string> containerIds = new(StringComparer.OrdinalIgnoreCase) { [string.Empty] = WpdConstants.DeviceObjectId };
        private readonly Dictionary<string, IReadOnlyList<WpdObjectInfo>?> folders = new(StringComparer.OrdinalIgnoreCase);
        private bool disposed;

        private ReadSession(string deviceId, object portableDevice, IPortableDeviceContent content, IPortableDeviceResources resources, IPortableDeviceProperties properties, WpdOperationProgress? progress)
        {
            this.deviceId = deviceId;
            this.portableDevice = portableDevice;
            this.content = content;
            this.resources = resources;
            this.properties = properties;
            this.progress = progress;
        }

        public static ReadSession Open(string deviceId, WpdOperationProgress? progress)
        {
            object? portableDevice = null;
            IPortableDeviceResources? resources = null;
            try
            {
                portableDevice = OpenDevice(deviceId, progress);
                var content = GetContent(portableDevice);
                progress?.Mark("GetTransferResources", deviceId);
                ThrowForHResult(content.Transfer(out resources));
                ThrowForHResult(content.Properties(out var properties));
                return new ReadSession(deviceId, portableDevice, content, resources, properties, progress);
            }
            catch (COMException ex)
            {
                Release(resources);
                Release(portableDevice);
                throw ToWpdException(ex);
            }
            catch
            {
                Release(resources);
                Release(portableDevice);
                throw;
            }
        }

        public Task<long> CopyObjectToFileAsync(string objectId, string destinationPath, long? expectedBytes = null, CancellationToken cancellationToken = default)
            => Task.Run(() => CopyAsync(objectId, destinationPath, cancellationToken), cancellationToken);

        public Task<IReadOnlyList<WpdObjectInfo>?> ListFolderAsync(string folderPath, CancellationToken cancellationToken = default)
            => Task.Run(
                () =>
                {
                    try
                    {
                        if (!folders.TryGetValue(folderPath, out var files))
                        {
                            files = ListFolder(folderPath, cancellationToken);
                            folders[folderPath] = files;
                        }

                        return files;
                    }
                    catch (COMException ex)
                    {
                        throw ToWpdException(ex);
                    }
                },
                cancellationToken);

        public Task<IReadOnlyList<WpdPhotoFolder>> ListPhotoFoldersAsync(CancellationToken cancellationToken = default)
            => Task.Run<IReadOnlyList<WpdPhotoFolder>>(
                () =>
                {
                    try
                    {
                        return FindPhotoFolders(cancellationToken);
                    }
                    catch (COMException ex)
                    {
                        throw ToWpdException(ex);
                    }
                },
                cancellationToken);

        public Task<IReadOnlyList<string>> ListIdsAsync(WpdPhotoFolder folder, CancellationToken cancellationToken = default)
            => Task.Run<IReadOnlyList<string>>(
                () =>
                {
                    try
                    {
                        return EnumerateIds(content, folder.ObjectId, 256, cancellationToken);
                    }
                    catch (COMException ex)
                    {
                        throw ToWpdException(ex);
                    }
                },
                cancellationToken);

        public Task<IReadOnlyList<WpdObjectInfo>> ReadObjectsAsync(WpdPhotoFolder folder, IReadOnlyList<string> ids, CancellationToken cancellationToken = default)
            => Task.Run<IReadOnlyList<WpdObjectInfo>>(
                () =>
                {
                    var keys = CreateKeyCollection(ScanKeys);
                    try
                    {
                        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [folder.ObjectId] = folder.Path };
                        var read = new List<WpdObjectInfo>(ids.Count);
                        var unreadableInARow = 0;
                        foreach (var id in ids)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            progress?.Mark(WpdOperationProgress.ReadingObjectsStage, id, read.Count);
                            var info = ReadObjectInfo(properties, deviceId, id, folder.ObjectId, paths, keys);
                            unreadableInARow = info.IsReadable ? 0 : unreadableInARow + 1;
                            if (unreadableInARow == 3)
                            {
                                ThrowIfGone();
                            }

                            read.Add(info);
                            if (WpdIPhoneMediaEnumerator.IsMediaCandidate(info, SupportedMediaTypePolicy.Shared))
                            {
                                progress?.FileFound();
                            }
                        }

                        // An object that answers nothing may be one the iPhone won't show; a whole folder like that, or an iPhone
                        // that went away, must not be saved as empty (its saved files would all look deleted).
                        var unreadable = read.Count(info => !info.IsReadable);
                        if (unreadable > 0)
                        {
                            ThrowIfGone();

                            // A busy iPhone answers some objects with nothing, and the same objects a moment later (T73c).
                            for (var pass = 0; pass < AskAgainPasses && unreadable > 0; pass++)
                            {
                                Thread.Sleep(AskAgainPause);
                                for (var index = 0; index < read.Count; index++)
                                {
                                    cancellationToken.ThrowIfCancellationRequested();
                                    if (!read[index].IsReadable)
                                    {
                                        read[index] = ReadObjectInfo(properties, deviceId, read[index].ObjectId, folder.ObjectId, paths, keys);
                                    }
                                }

                                unreadable = read.Count(info => !info.IsReadable);
                            }

                            // Files that answer nothing while the iPhone still shows its folders are just those files (T73c: a
                            // folder of 2 such files was taken for a locked iPhone, over and over). A locked one shows none.
                            if (unreadable * 2 > read.Count && FindPhotoFolders(cancellationToken).Count == 0)
                            {
                                throw new WpdPortableDeviceException(
                                    DiagnosticEventCodes.IPhoneWpdAccessDenied,
                                    "The iPhone stopped showing this folder's files (locked, or not trusted any more).");
                            }
                        }

                        return read;
                    }
                    catch (COMException ex)
                    {
                        throw ToWpdException(ex);
                    }
                    finally
                    {
                        Release(keys);
                    }
                },
                cancellationToken);

        public Task<bool> AnyMissingFromListingAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken = default)
            => Task.Run(
                () =>
                {
                    var keys = CreateKeyCollection(ScanKeys);
                    try
                    {
                        return ids.Any(id => IPhoneListingNumbers.CountsAsMissing(ReadObjectInfo(properties, deviceId, id, WpdConstants.DeviceObjectId, NoPaths, keys), SupportedMediaTypePolicy.Shared));
                    }
                    finally
                    {
                        Release(keys);
                    }
                },
                cancellationToken);

        /// <summary>The device no longer answers a listing of its root (an unplugged or locked iPhone): the read stops here.</summary>
        private void ThrowIfGone()
        {
            try
            {
                EnumerateIds(content, WpdConstants.DeviceObjectId, 1, CancellationToken.None);
            }
            catch (COMException ex)
            {
                throw ToWpdException(ex);
            }
        }

        /// <summary>
        /// From the device down: a folder named like a month or a DCIM folder holds files (no file is read to know it);
        /// other containers have their children's names and kinds read, and a container with a file among them holds files
        /// too. Paths are "Internal Storage/202501__", as the whole-device scan names them.
        /// </summary>
        internal WpdFolderProbe ProbeListing(bool children)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var names = CreateKeyCollection(NameKeys);
            try
            {
                var roots = EnumerateIds(content, WpdConstants.DeviceObjectId, 256, CancellationToken.None)
                    .Select(id => ReadObjectInfo(properties, deviceId, id, WpdConstants.DeviceObjectId, NoPaths, names))
                    .ToList();
                var storage = roots.FirstOrDefault(CanContainChildren);
                var folders = new List<WpdProbedFolder>();
                if (storage is not null)
                {
                    foreach (var id in EnumerateIds(content, storage.ObjectId, 256, CancellationToken.None))
                    {
                        var info = ReadObjectInfo(properties, deviceId, id, storage.ObjectId, NoPaths, names);
                        var kids = children && CanContainChildren(info) ? EnumerateIds(content, id, 256, CancellationToken.None) : [];
                        folders.Add(new WpdProbedFolder(CanContainChildren(info) ? info.Name : "(not a folder)", id, info.IsReadable, kids.Count, kids));
                    }
                }

                return new WpdFolderProbe(roots.Count, storage?.ObjectId, folders, clock.Elapsed.TotalMilliseconds);
            }
            finally
            {
                Release(names);
            }
        }

        internal IReadOnlyList<string> ProbeFolders(int passes)
        {
            var lines = new List<string>();
            var names = CreateKeyCollection(NameKeys);
            try
            {
                var parent = WpdConstants.DeviceObjectId;
                var label = "DEVICE";
                for (var level = 0; level < 2; level++)
                {
                    string? next = null;
                    for (var pass = 1; pass <= passes; pass++)
                    {
                        IEnumPortableDeviceObjectIDs? ids = null;
                        var all = new List<string>();
                        var calls = new List<string>();
                        try
                        {
                            ThrowForHResult(content.EnumObjects(0, parent, null, out ids));
                            var buffer = new string[256];
                            for (var call = 0; call < 64; call++)
                            {
                                var fetched = 0u;
                                var hr = ids.Next(256, buffer, ref fetched);
                                calls.Add($"{fetched}/0x{hr:X}");
                                all.AddRange(buffer.Take((int)fetched));
                                if (fetched == 0)
                                {
                                    break;
                                }
                            }
                        }
                        finally
                        {
                            Release(ids);
                        }

                        var children = all.Select(id => ReadObjectInfo(properties, deviceId, id, parent, NoPaths, names)).ToList();
                        lines.Add($"{label} pass {pass}: Next calls [{string.Join(' ', calls)}]; children {children.Count}; readable {children.Count(child => child.IsReadable)}; containers {children.Count(CanContainChildren)}");
                        lines.AddRange(children.Where(child => !child.IsReadable).Take(40).Select(child => $"  unreadable: {child.WarningCode}"));
                        if (pass == passes)
                        {
                            lines.Add("  containers: " + string.Join(' ', children.Where(CanContainChildren).Select(child => child.Name).Order(StringComparer.Ordinal)));
                        }

                        next ??= children.FirstOrDefault(CanContainChildren)?.ObjectId;
                    }

                    if (next is null)
                    {
                        break;
                    }

                    parent = next;
                    label = "STORAGE";
                }

                return lines;
            }
            finally
            {
                Release(names);
            }
        }

        private List<WpdPhotoFolder> FindPhotoFolders(CancellationToken cancellationToken)
        {
            var names = CreateKeyCollection(NameKeys);
            try
            {
                var found = new List<WpdPhotoFolder>();
                var pending = new Stack<(string Id, string Path, int Depth)>();
                pending.Push((WpdConstants.DeviceObjectId, string.Empty, 0));
                while (pending.Count > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var (id, path, depth) = pending.Pop();
                    if (depth > 0 && IPhonePhotoFolders.IsLeafFolderName(path[(path.LastIndexOf('/') + 1)..]))
                    {
                        found.Add(new WpdPhotoFolder(path, id));
                        continue;
                    }

                    var children = EnumerateIds(content, id, 256, cancellationToken)
                        .Select(childId => ReadObjectInfo(properties, deviceId, childId, id, NoPaths, names))
                        .ToList();
                    if (depth > 0 && children.Any(child => child.IsReadable && !CanContainChildren(child)))
                    {
                        found.Add(new WpdPhotoFolder(path, id));
                    }

                    foreach (var child in children.Where(CanContainChildren))
                    {
                        var childPath = path.Length == 0 ? child.Name : $"{path}/{child.Name}";
                        containerIds[childPath] = child.ObjectId;
                        if (depth < 8)
                        {
                            pending.Push((child.ObjectId, childPath, depth + 1));
                        }
                    }
                }

                return found;
            }
            finally
            {
                Release(names);
            }
        }

        /// <summary>
        /// Walks the path from the device down, reading only names and kinds of the containers on the way, then reads
        /// the scan's properties of each file in the folder.
        /// </summary>
        private IReadOnlyList<WpdObjectInfo>? ListFolder(string folderPath, CancellationToken cancellationToken)
        {
            var names = CreateKeyCollection(NameKeys);
            try
            {
                var path = string.Empty;
                foreach (var segment in folderPath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
                {
                    var next = string.IsNullOrEmpty(path) ? segment : $"{path}/{segment}";
                    if (!containerIds.ContainsKey(next))
                    {
                        var parentId = containerIds[path];
                        foreach (var childId in EnumerateIds(content, parentId, 256, cancellationToken))
                        {
                            var child = ReadObjectInfo(properties, deviceId, childId, parentId, NoPaths, names);
                            if (CanContainChildren(child))
                            {
                                containerIds[string.IsNullOrEmpty(path) ? child.Name : $"{path}/{child.Name}"] = childId;
                            }
                        }

                        if (!containerIds.ContainsKey(next))
                        {
                            return null;
                        }
                    }

                    path = next;
                }

                var folderId = containerIds[path];
                var virtualPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [folderId] = path };
                var keys = CreateKeyCollection(ScanKeys);
                try
                {
                    return EnumerateIds(content, folderId, 256, cancellationToken)
                        .Select(id => ReadObjectInfo(properties, deviceId, id, folderId, virtualPaths, keys))
                        .Where(file => !CanContainChildren(file))
                        .ToList();
                }
                finally
                {
                    Release(keys);
                }
            }
            finally
            {
                Release(names);
            }
        }

        public Task<WpdObjectInfo> GetObjectInfoAsync(string objectId, CancellationToken cancellationToken = default)
            => Task.Run(
                () =>
                {
                    try
                    {
                        progress?.Mark("ReadObjectProperties", objectId);
                        return ReadObjectInfo(properties, deviceId, objectId, string.Empty, new Dictionary<string, string>());
                    }
                    catch (COMException ex)
                    {
                        throw ToWpdException(ex);
                    }
                },
                cancellationToken);

        private async Task<long> CopyAsync(string objectId, string destinationPath, CancellationToken cancellationToken)
        {
            IStream? sourceStream = null;
            var readPointer = Marshal.AllocCoTaskMem(sizeof(int));
            try
            {
                var optimalBufferSize = 0u;
                var resourceKey = WpdConstants.ResourceDefault;
                progress?.Mark("GetStream", objectId);
                ThrowForHResult(resources.GetStream(
                    objectId,
                    ref resourceKey,
                    WpdConstants.StgmRead,
                    ref optimalBufferSize,
                    out sourceStream));

                var stream = sourceStream;
                var bytesRead = 0L;
                long bytesWritten;
                await using (var destination = new FileStream(
                                 destinationPath,
                                 FileMode.CreateNew,
                                 FileAccess.Write,
                                 FileShare.None,
                                 bufferSize: 0,
                                 FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    bytesWritten = await WpdStreamCopy.CopyAsync(
                            buffer =>
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                progress?.Mark("ReadStream", objectId, unchecked((int)Math.Min(bytesRead, int.MaxValue)));
                                stream.Read(buffer, buffer.Length, readPointer);
                                var read = Marshal.ReadInt32(readPointer);
                                bytesRead += Math.Max(read, 0);
                                return read;
                            },
                            destination,
                            (int)Math.Clamp(optimalBufferSize, (uint)MinimumChunk, (uint)MaximumChunk),
                            cancellationToken)
                        .ConfigureAwait(false);
                    await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
                }

                // The size the device reported before the copy may differ from what it delivered: with Transfer to Mac or
                // PC set to Automatic, iOS converts photos while they are read. The importer judges the file it got (T58).
                progress?.Mark("TransferCompleted", objectId, unchecked((int)Math.Min(bytesWritten, int.MaxValue)));
                return bytesWritten;
            }
            catch (COMException ex)
            {
                throw ToCopyException(ex);
            }
            finally
            {
                Marshal.FreeCoTaskMem(readPointer);
                Release(sourceStream);
            }
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            Release(properties);
            Release(resources);
            Release(portableDevice);
        }
    }

    /// <summary>
    /// Opens the device to read object thumbnails (WPD_RESOURCE_THUMBNAIL) one after another. Read only: the session
    /// asks for read streams of the thumbnail resource and nothing else.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal IIPhoneThumbnailSession OpenThumbnailSession(string deviceId)
    {
        object? portableDevice = null;
        try
        {
            portableDevice = OpenDevice(deviceId, progress);
            var content = GetContent(portableDevice);
            ThrowForHResult(content.Transfer(out var resources));
            return new ThumbnailSession(portableDevice, resources, progress);
        }
        catch (COMException ex)
        {
            Release(portableDevice);
            throw ToWpdException(ex);
        }
        catch
        {
            Release(portableDevice);
            throw;
        }
    }

    [SupportedOSPlatform("windows")]
    private sealed class ThumbnailSession(object portableDevice, IPortableDeviceResources resources, WpdOperationProgress? progress) : IIPhoneThumbnailSession
    {
        // The object has no thumbnail resource, or the device doesn't support one for its kind.
        private const uint HResultNotSupported = 0x80070032;
        private const uint HResultInvalidArgument = 0x80070057;
        private const uint HResultNotImplemented = 0x80004001;

        public byte[]? Read(string objectId, int maxBytes, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IStream? stream = null;
            try
            {
                var key = WpdConstants.ResourceThumbnail;
                var optimalBufferSize = 0u;
                progress?.Mark("GetThumbnailStream", objectId);
                var hresult = resources.GetStream(objectId, ref key, WpdConstants.StgmRead, ref optimalBufferSize, out stream);
                if (hresult != 0)
                {
                    if (unchecked((uint)hresult) is HResultNoSuchObject or HResultNotSupported or HResultInvalidArgument or HResultNotImplemented)
                    {
                        return null;
                    }

                    Marshal.ThrowExceptionForHR(hresult);
                }

                // The device's own block size (T73c): asked with another, an iPhone can answer a read fault.
                var buffer = new byte[optimalBufferSize > 0 ? Math.Min(optimalBufferSize, 4u * 1024 * 1024) : 64 * 1024];
                var readPointer = Marshal.AllocCoTaskMem(sizeof(int));
                try
                {
                    using var bytes = new MemoryStream();
                    while (true)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        stream!.Read(buffer, buffer.Length, readPointer);
                        var read = Marshal.ReadInt32(readPointer);
                        if (read <= 0)
                        {
                            break;
                        }

                        if (bytes.Length + read > maxBytes)
                        {
                            // Not a thumbnail: the placeholder is shown instead of reading on.
                            return null;
                        }

                        bytes.Write(buffer, 0, read);
                    }

                    return bytes.ToArray();
                }
                finally
                {
                    Marshal.FreeCoTaskMem(readPointer);
                }
            }
            catch (COMException ex)
            {
                throw ToWpdException(ex);
            }
            finally
            {
                Release(stream);
            }
        }

        /// <summary>The first bytes of the file itself (T73c): read only, and the stream is closed as soon as there are enough.</summary>
        public byte[]? ReadHead(string objectId, int maxBytes, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IStream? stream = null;
            try
            {
                var key = WpdConstants.ResourceDefault;
                var optimalBufferSize = 0u;
                var hresult = resources.GetStream(objectId, ref key, WpdConstants.StgmRead, ref optimalBufferSize, out stream);
                if (hresult != 0)
                {
                    return null;
                }

                var buffer = new byte[maxBytes];
                var readPointer = Marshal.AllocCoTaskMem(sizeof(int));
                try
                {
                    // To the end of the file, keeping only its start: a transfer cut off midway upsets the iPhone, and
                    // the thumbnails after it fail (T73c, iPhone XS: 65 of 360 good against 360 of 360).
                    var total = 0;
                    var chunk = new byte[optimalBufferSize > 0 ? optimalBufferSize : (uint)(64 * 1024)];
                    while (true)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        stream!.Read(chunk, chunk.Length, readPointer);
                        var read = Marshal.ReadInt32(readPointer);
                        if (read <= 0)
                        {
                            break;
                        }

                        var take = Math.Min(read, maxBytes - total);
                        Array.Copy(chunk, 0, buffer, total, take);
                        total += take;
                    }

                    return buffer[..total];
                }
                finally
                {
                    Marshal.FreeCoTaskMem(readPointer);
                }
            }
            catch (COMException ex)
            {
                throw ToWpdException(ex);
            }
            finally
            {
                Release(stream);
            }
        }

        public void Dispose()
        {
            Release(resources);
            Release(portableDevice);
        }
    }

    /// <summary>
    /// Whether a Next that asked for one object brought none: an object that comes with S_FALSE ("no more after this") is
    /// still an object, so only an empty answer ends the list (T73c; a file must never be lost here).
    /// </summary>
    internal static bool IsEnumerationEnd(int hresult, uint fetched) => fetched == 0 && hresult is 0 or 1;

    /// <summary>
    /// What the iPhone's listing answers, for the hidden-folders experiment (T73c): in the raw order, with object numbers
    /// (folders', and their children's when asked). Read only; folder names and numbers, no file name.
    /// </summary>
    public WpdFolderProbe ProbeFolderListing(string deviceId, bool children)
    {
#pragma warning disable CA1416
        using var session = ReadSession.Open(deviceId, progress);
        return session.ProbeListing(children);
#pragma warning restore CA1416
    }

    /// <summary>What the iPhone says of these object numbers (holes in the numbering, T73c): kinds and sizes, no names.</summary>
    public async Task<IReadOnlyList<WpdHoleRead>> ProbeObjectNumbersAsync(string deviceId, IReadOnlyList<string> ids)
    {
#pragma warning disable CA1416
        using var session = ReadSession.Open(deviceId, progress);
#pragma warning restore CA1416
        var reads = new List<WpdHoleRead>(ids.Count);
        foreach (var id in ids)
        {
            try
            {
                var info = await session.GetObjectInfoAsync(id).ConfigureAwait(false);
                reads.Add(new WpdHoleRead(id, info.IsReadable, info.ContentType?.ToString(), info.ParentObjectId, info.Size, info.IsReadable ? null : info.WarningMessage));
            }
            catch (WpdPortableDeviceException ex)
            {
                reads.Add(new WpdHoleRead(id, false, null, null, null, ex.ErrorCode));
            }
        }

        return reads;
    }

    /// <summary>Thumbnails of these numbers on one thread with one open session (T73c), to tell the device's answer from ours.</summary>
    public IReadOnlyList<string> ProbeThumbnailsOnly(string deviceId, IReadOnlyList<string> ids)
    {
#pragma warning disable CA1416
        using var thumbnails = OpenThumbnailSession(deviceId);
#pragma warning restore CA1416
        return ids.Select(id =>
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            string thumbText;
            try
            {
                var thumb = thumbnails.Read(id, 1024 * 1024);
                var size = thumb is null ? null : IPhoneThumbnailOrientation.JpegSize(thumb);
                thumbText = $"thumb {thumb?.Length} {size?.Width}x{size?.Height} {clock.ElapsedMilliseconds} ms";
            }
            catch (WpdPortableDeviceException ex)
            {
                thumbText = $"thumb failed {ex.InnerException?.HResult:X8} {clock.ElapsedMilliseconds} ms";
            }

            clock.Restart();
            try
            {
                var head = thumbnails.ReadHead(id, IPhoneThumbnailOrientation.HeadBytes);
                var turn = head is null ? null : IPhoneThumbnailOrientation.FromFileHead(head);
                return $"{thumbText}; head {head?.Length} turn {turn?.Orientation} stored {turn?.StoredWidth}x{turn?.StoredHeight} {clock.ElapsedMilliseconds} ms";
            }
            catch (WpdPortableDeviceException ex)
            {
                return $"{thumbText}; head failed {ex.InnerException?.HResult:X8} {clock.ElapsedMilliseconds} ms";
            }
        }).ToList();
    }

    /// <summary>
    /// What the iPhone's thumbnails and files say about their turn (T73c), and what reading it costs. Read only; no name
    /// leaves: kind, sizes, orientation and milliseconds.
    /// </summary>
    public async Task<IReadOnlyList<string>> ProbeThumbnailsAsync(string deviceId, int count)
    {
        var lines = new List<string>();
#pragma warning disable CA1416
        using var session = ReadSession.Open(deviceId, progress);
        var folders = (await session.ListPhotoFoldersAsync().ConfigureAwait(false)).OrderByDescending(folder => folder.Path, StringComparer.Ordinal).ToList();
        using var thumbnails = OpenThumbnailSession(deviceId);
#pragma warning restore CA1416
        var done = 0;
        double thumbTotal = 0, headTotal = 0;
        foreach (var folder in folders)
        {
            if (done >= count)
            {
                break;
            }

            var ids = await session.ListIdsAsync(folder).ConfigureAwait(false);
            var objects = await session.ReadObjectsAsync(folder, ids.Take(Math.Min(ids.Count, count * 2)).ToList()).ConfigureAwait(false);
            foreach (var item in objects.Where(item => item.IsReadable && IPhoneThumbnailOrientation.MayCarryTurn(item.OriginalFilename ?? item.Name)))
            {
                if (done++ >= count)
                {
                    break;
                }

                var clock = System.Diagnostics.Stopwatch.StartNew();
                byte[]? thumb = null;
                byte[]? head = null;
                var thumbMs = 0d;
                var headMs = 0d;
                try
                {
                    thumb = thumbnails.Read(item.ObjectId, 1024 * 1024);
                    thumbMs = clock.Elapsed.TotalMilliseconds;
                    clock.Restart();
                    head = thumbnails.ReadHead(item.ObjectId, IPhoneThumbnailOrientation.HeadBytes);
                    headMs = clock.Elapsed.TotalMilliseconds;
                }
                catch (WpdPortableDeviceException ex)
                {
                    lines.Add($"{Path.GetExtension(item.OriginalFilename ?? item.Name).ToUpperInvariant()} read failed: {ex.ErrorCode}");
                    continue;
                }

                thumbTotal += thumbMs;
                headTotal += headMs;
                var turn = head is null ? null : IPhoneThumbnailOrientation.FromFileHead(head);
                var size = thumb is null ? null : IPhoneThumbnailOrientation.JpegSize(thumb);
                lines.Add($"{Path.GetExtension(item.OriginalFilename ?? item.Name).ToUpperInvariant()} thumb {size?.Width}x{size?.Height} file turn {turn?.Orientation.ToString() ?? "-"} stored {turn?.StoredWidth}x{turn?.StoredHeight} head {head?.Length} thumbMs {thumbMs:0} headMs {headMs:0}");
            }
        }

        lines.Add($"files {done}; thumbnail avg {(done == 0 ? 0 : thumbTotal / done):0.0} ms; head avg {(done == 0 ? 0 : headTotal / done):0.0} ms");
        return lines;
    }

    /// <summary>
    /// How Pearl opens an iPhone (T64): read-only. Windows then refuses any write, delete or new object on the device
    /// for this connection, whatever the code asks; Pearl never asks. Other programs may still open it as usual (the
    /// share mode only says what Pearl lets others do). Every open (scan, import, thumbnails, diagnostics) uses this.
    /// </summary>
    internal static IReadOnlyList<(WpdPropertyKey Key, uint Value)> ReadOnlyAccess { get; } =
    [
        (WpdConstants.ClientDesiredAccess, WpdConstants.GenericRead),
        (WpdConstants.ClientShareMode, WpdConstants.FileShareRead | WpdConstants.FileShareWrite),
        (WpdConstants.ClientSecurityQualityOfService, WpdConstants.SecurityImpersonation)
    ];

    /// <summary>The client information passed to <c>IPortableDevice.Open</c>: Pearl's name and version, read-only access.</summary>
    [SupportedOSPlatform("windows")]
    internal static object CreateReadOnlyClientInfo()
    {
        var clientInfo = new PortableDeviceValuesCom();
        try
        {
            var values = (IPortableDeviceValues)(object)clientInfo;
            var version = typeof(WpdPortableDeviceApi).Assembly.GetName().Version ?? new Version(0, 0);
            var name = WpdConstants.ClientName;
            ThrowForHResult(values.SetStringValue(ref name, "Pearl Photos"));
            foreach (var (key, value) in new (WpdPropertyKey, uint)[]
                     {
                         (WpdConstants.ClientMajorVersion, (uint)Math.Max(0, version.Major)),
                         (WpdConstants.ClientMinorVersion, (uint)Math.Max(0, version.Minor)),
                         (WpdConstants.ClientRevision, (uint)Math.Max(0, version.Build))
                     }.Concat(ReadOnlyAccess))
            {
                var property = key;
                ThrowForHResult(values.SetUnsignedIntegerValue(ref property, value));
            }

            return clientInfo;
        }
        catch
        {
            Release(clientInfo);
            throw;
        }
    }

    [SupportedOSPlatform("windows")]
    private static object OpenDevice(string deviceId, WpdOperationProgress? progress)
    {
        object? clientInfo = null;
        try
        {
            progress?.Mark("OpenReadOnly", deviceId);
            clientInfo = CreateReadOnlyClientInfo();
            var portableDevice = new PortableDeviceCom();
            var device = (IPortableDevice)(object)portableDevice;
            ThrowForHResult(device.Open(deviceId, (IPortableDeviceValues)(object)clientInfo));
            return portableDevice;
        }
        catch (COMException ex)
        {
            // No second try with write access: a device that won't open read-only isn't opened at all (T64).
            var refused = ToWpdException(ex);
            throw new WpdPortableDeviceException(
                refused.ErrorCode,
                $"{refused.Message} Pearl opens the iPhone read-only and doesn't try any other way.",
                ex);
        }
        finally
        {
            Release(clientInfo);
        }
    }

    [SupportedOSPlatform("windows")]
    private static IPortableDeviceContent GetContent(object portableDevice)
    {
        var device = (IPortableDevice)portableDevice;
        ThrowForHResult(device.Content(out var content));
        return content;
    }

    private static string ReadManagerString(Func<System.Text.StringBuilder, uint, int> call, string? fallback)
    {
        var length = 512u;
        var builder = new System.Text.StringBuilder((int)length);
        var hr = call(builder, length);
        return hr == 0
            ? builder.ToString().TrimEnd('\0')
            : fallback ?? string.Empty;
    }

    private static string? ReadString(IPortableDeviceValues values, WpdPropertyKey key)
    {
        try
        {
            var mutable = key;
            return values.GetStringValue(ref mutable, out var result) == 0 ? result : null;
        }
        catch (COMException)
        {
            return null;
        }
    }

    private const int PropVariantSize = 24;
    private const ushort VtDate = 7;
    private const ushort VtFileTime = 64;
    private const ushort VtLpwstr = 31;

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(IntPtr propVariant);

    private static int? ReadUInt32AsInt(IPortableDeviceValues values, WpdPropertyKey key)
    {
        try
        {
            var mutable = key;
            return values.GetUnsignedIntegerValue(ref mutable, out var result) == 0 && result <= int.MaxValue ? (int)result : null;
        }
        catch (COMException)
        {
            return null;
        }
    }

    /// <summary>
    /// A WPD date (VT_DATE: the device's own wall clock, no time zone; or VT_FILETIME, UTC). The wall clock is taken as
    /// this PC's local time, which is the iPhone's when both are set to the same zone.
    /// </summary>
    private static DateTimeOffset? ReadDate(IPortableDeviceValues values, WpdPropertyKey key)
    {
        var buffer = Marshal.AllocCoTaskMem(PropVariantSize);
        try
        {
            for (var offset = 0; offset < PropVariantSize; offset += 8)
            {
                Marshal.WriteInt64(buffer, offset, 0);
            }

            var mutable = key;
            return values.GetValue(ref mutable, buffer) == 0 ? ToDate(buffer) : null;
        }
        catch (COMException)
        {
            return null;
        }
        finally
        {
            PropVariantClear(buffer);
            Marshal.FreeCoTaskMem(buffer);
        }
    }

    internal static DateTimeOffset? ToDate(IntPtr propVariant)
    {
        var type = unchecked((ushort)Marshal.ReadInt16(propVariant));
        switch (type)
        {
            case VtDate:
                var oa = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(propVariant, 8));
                return FromDeviceWallClock(oa);
            case VtFileTime:
                var fileTime = Marshal.ReadInt64(propVariant, 8);
                return fileTime > 0 ? new DateTimeOffset(DateTime.FromFileTimeUtc(fileTime)) : null;
            case VtLpwstr:
                var text = Marshal.PtrToStringUni(Marshal.ReadIntPtr(propVariant, 8));
                return DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeLocal, out var parsed)
                    ? parsed.ToUniversalTime()
                    : null;
            default:
                return null;
        }
    }

    /// <summary>An OLE automation date read as the device's wall clock; years before 1990 are a device's "no date".</summary>
    internal static DateTimeOffset? FromDeviceWallClock(double oleDate)
    {
        if (double.IsNaN(oleDate) || oleDate < 32874 || oleDate > 2958465)
        {
            return null;
        }

        var local = DateTime.SpecifyKind(DateTime.FromOADate(oleDate), DateTimeKind.Unspecified);
        return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)).ToUniversalTime();
    }

    /// <summary>
    /// Diagnostics (read only): every property the device returns for each object, named where Pearl knows the key.
    /// Values that identify the device or object (ids) are shortened to a hash.
    /// </summary>
    public Task<WpdObjectInfo> GetObjectInfoAsync(string deviceId, string objectId, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new NotSupportedException();
        }

#pragma warning disable CA1416
        return Task.Run(() => GetObjectInfoOnWindows(deviceId, objectId, progress), cancellationToken);
#pragma warning restore CA1416
    }

    [SupportedOSPlatform("windows")]
    private static WpdObjectInfo GetObjectInfoOnWindows(string deviceId, string objectId, WpdOperationProgress? progress)
    {
        object? portableDevice = null;
        IPortableDeviceProperties? properties = null;
        try
        {
            portableDevice = OpenDevice(deviceId, progress);
            var content = GetContent(portableDevice);
            ThrowForHResult(content.Properties(out properties));
            progress?.Mark("ReadObjectProperties", objectId);
            return ReadObjectInfo(properties, deviceId, objectId, string.Empty, new Dictionary<string, string>());
        }
        catch (COMException ex)
        {
            throw ToWpdException(ex);
        }
        finally
        {
            Release(properties);
            Release(portableDevice);
        }
    }

    public Task<IReadOnlyList<(string ObjectName, IReadOnlyList<WpdPropertyDump> Properties)>> DumpObjectPropertiesAsync(
        string deviceId,
        IReadOnlyList<string> objectIds,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult<IReadOnlyList<(string, IReadOnlyList<WpdPropertyDump>)>>([]);
        }

#pragma warning disable CA1416
        return Task.Run(() => DumpObjectPropertiesOnWindows(deviceId, objectIds, cancellationToken, progress), cancellationToken);
#pragma warning restore CA1416
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<(string ObjectName, IReadOnlyList<WpdPropertyDump> Properties)> DumpObjectPropertiesOnWindows(
        string deviceId,
        IReadOnlyList<string> objectIds,
        CancellationToken cancellationToken,
        WpdOperationProgress? progress)
    {
        object? portableDevice = null;
        IPortableDeviceProperties? properties = null;
        var result = new List<(string, IReadOnlyList<WpdPropertyDump>)>();
        try
        {
            portableDevice = OpenDevice(deviceId, progress);
            var content = GetContent(portableDevice);
            ThrowForHResult(content.Properties(out properties));
            foreach (var objectId in objectIds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                IPortableDeviceValues? values = null;
                try
                {
                    ThrowForHResult(properties.GetValues(objectId, null, out values));
                    var dumped = DumpValues(values);
                    result.Add((ReadString(values, WpdConstants.ObjectOriginalFileName) ?? ReadString(values, WpdConstants.ObjectName) ?? "?", dumped));
                }
                catch (COMException ex)
                {
                    result.Add(("?", [new WpdPropertyDump("error", "-", ex.Message)]));
                }
                finally
                {
                    Release(values);
                }
            }

            return result;
        }
        catch (COMException ex)
        {
            throw ToWpdException(ex);
        }
        finally
        {
            Release(properties);
            Release(portableDevice);
        }
    }

    /// <summary>Every property in the values, named where Pearl knows the key; ids as a hash.</summary>
    private static List<WpdPropertyDump> DumpValues(IPortableDeviceValues values)
    {
        var dumped = new List<WpdPropertyDump>();
        ThrowForHResult(values.GetCount(out var count));
        var buffer = Marshal.AllocCoTaskMem(PropVariantSize);
        try
        {
            for (var index = 0u; index < count; index++)
            {
                for (var offset = 0; offset < PropVariantSize; offset += 8)
                {
                    Marshal.WriteInt64(buffer, offset, 0);
                }

                if (values.GetAt(index, out var key, buffer) != 0)
                {
                    continue;
                }

                var name = WpdConstants.Describe(key.FormatId, key.PropertyId);
                dumped.Add(new WpdPropertyDump(name, DescribeVariantType(buffer), DescribeValue(name, buffer)));
                PropVariantClear(buffer);
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(buffer);
        }

        return dumped;
    }

    private static string DescribeVariantType(IntPtr propVariant)
    {
        var type = unchecked((ushort)Marshal.ReadInt16(propVariant));
        return type switch
        {
            0 => "VT_EMPTY",
            3 => "VT_I4",
            7 => "VT_DATE",
            11 => "VT_BOOL",
            19 => "VT_UI4",
            21 => "VT_UI8",
            31 => "VT_LPWSTR",
            64 => "VT_FILETIME",
            72 => "VT_CLSID",
            _ => $"VT_{type}"
        };
    }

    private static string? DescribeValue(string name, IntPtr propVariant)
    {
        var type = unchecked((ushort)Marshal.ReadInt16(propVariant));
        switch (type)
        {
            case VtDate:
                var oa = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(propVariant, 8));
                return double.IsNaN(oa) ? "NaN" : $"{DateTime.FromOADate(Math.Clamp(oa, -657434, 2958465)):yyyy-MM-dd HH:mm:ss} (wall clock)";
            case VtFileTime:
                return DateTime.FromFileTimeUtc(Math.Max(0, Marshal.ReadInt64(propVariant, 8))).ToString("yyyy-MM-dd HH:mm:ss 'UTC'", System.Globalization.CultureInfo.InvariantCulture);
            case 3:
                return Marshal.ReadInt32(propVariant, 8).ToString(System.Globalization.CultureInfo.InvariantCulture);
            case 19:
                return unchecked((uint)Marshal.ReadInt32(propVariant, 8)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            case 21:
                return unchecked((ulong)Marshal.ReadInt64(propVariant, 8)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            case 11:
                return Marshal.ReadInt16(propVariant, 8) != 0 ? "true" : "false";
            case VtLpwstr:
                var text = Marshal.PtrToStringUni(Marshal.ReadIntPtr(propVariant, 8)) ?? "";
                // Ids identify the phone and its objects: only their shape and a hash go into the dump.
                return name is "WPD_OBJECT_ID" or "WPD_OBJECT_PARENT_ID" or "WPD_OBJECT_PERSISTENT_UNIQUE_ID"
                    ? $"{text.Length} chars, hash {WpdDeviceMatcher.StableHashShort(text)}"
                    : text;
            case 72:
                return Marshal.PtrToStructure<Guid>(Marshal.ReadIntPtr(propVariant, 8)).ToString();
            default:
                return null;
        }
    }

    private static long? ReadUInt64(IPortableDeviceValues values, WpdPropertyKey key)
    {
        try
        {
            var mutable = key;
            return values.GetUnsignedLargeIntegerValue(ref mutable, out var result) == 0
                ? checked((long)Math.Min(result, (ulong)long.MaxValue))
                : null;
        }
        catch (Exception ex) when (ex is COMException or OverflowException)
        {
            return null;
        }
    }

    private static Guid? ReadGuid(IPortableDeviceValues values, WpdPropertyKey key)
    {
        try
        {
            var mutable = key;
            return values.GetGuidValue(ref mutable, out var result) == 0 ? result : null;
        }
        catch (COMException)
        {
            return null;
        }
    }

    private static void ThrowForHResult(int hresult)
    {
        if (hresult != 0)
        {
            Marshal.ThrowExceptionForHR(hresult);
        }
    }

    /// <summary>
    /// T133: a file whose read fails with "The system cannot read from the specified device" (0x8007001E, READ_FAULT) or
    /// WPD's 0x80042007 while the iPhone is still there: its original is most likely only in iCloud (Optimize iPhone
    /// Storage). Anything else as for any WPD call.
    /// </summary>
    private static WpdPortableDeviceException ToCopyException(COMException ex)
        => unchecked((uint)ex.HResult) is HResultReadFault or HResultWpdObjectUnavailable
            ? new WpdPortableDeviceException(IPhoneImportErrorCodes.PossiblyInICloud, "The iPhone could not read this original; it is probably only in iCloud.", ex)
            : ToWpdException(ex);

    private static WpdPortableDeviceException ToWpdException(COMException ex)
    {
        var hresult = unchecked((uint)ex.HResult);
        var code = hresult switch
        {
            HResultAccessDenied => DiagnosticEventCodes.IPhoneWpdAccessDenied,
            // 0x8007001F "A device attached to the system is not functioning" is the usual iPhone USB failure (T58).
            HResultDeviceNotConnected or HResultDeviceNotReady or HResultNoSuchObject or HResultGenFailure or HResultDeviceDoesNotExist
                => DiagnosticEventCodes.IPhoneWpdDeviceDisconnected,
            _ => DiagnosticEventCodes.IPhoneWpdEnumerationFailed
        };

        return new WpdPortableDeviceException(code, ex.Message, ex);
    }

    private static void Release(object? value)
    {
        if (OperatingSystem.IsWindows() && value is not null && Marshal.IsComObject(value))
        {
            try
            {
                Marshal.FinalReleaseComObject(value);
            }
            catch (ArgumentException)
            {
            }
        }
    }
}

[ComImport]
[Guid("0AF10CEC-2ECD-4B92-9581-34F6AE0637F3")]
internal sealed class PortableDeviceManagerCom
{
}

[ComImport]
[Guid("728A21C5-3D9E-48D7-9810-864848F0F404")]
internal sealed class PortableDeviceCom
{
}

[ComImport]
[Guid("0C15D503-D017-47CE-9016-7B3F978721CC")]
internal sealed class PortableDeviceValuesCom
{
}

[ComImport]
[Guid("A1567595-4C2F-4574-A6FA-ECEF917B9A40")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPortableDeviceManager
{
    [PreserveSig]
    int GetDevices(
        [Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr, SizeParamIndex = 1)] string[]? pPnPDeviceIDs,
        ref uint pcPnPDeviceIDs);

    [PreserveSig]
    int RefreshDeviceList();

    [PreserveSig]
    int GetDeviceFriendlyName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPnPDeviceID,
        [Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pDeviceFriendlyName,
        ref uint pcchDeviceFriendlyName);

    [PreserveSig]
    int GetDeviceDescription(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPnPDeviceID,
        [Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pDeviceDescription,
        ref uint pcchDeviceDescription);

    [PreserveSig]
    int GetDeviceManufacturer(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPnPDeviceID,
        [Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pDeviceManufacturer,
        ref uint pcchDeviceManufacturer);

    [PreserveSig]
    int GetDeviceProperty(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPnPDeviceID,
        [MarshalAs(UnmanagedType.LPWStr)] string pszDevicePropertyName,
        IntPtr pData,
        ref uint pcbData,
        ref uint pdwType);

    [PreserveSig]
    int GetPrivateDevices(
        [Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr, SizeParamIndex = 1)] string[]? pPnPDeviceIDs,
        ref uint pcPnPDeviceIDs);
}

[ComImport]
[Guid("625E2DF8-6392-4CF0-9AD1-3CFA5F17775C")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPortableDevice
{
    [PreserveSig]
    int Open([MarshalAs(UnmanagedType.LPWStr)] string pszPnPDeviceID, IPortableDeviceValues pClientInfo);

    [PreserveSig]
    int SendCommand(uint dwFlags, IPortableDeviceValues pParameters, out IPortableDeviceValues ppResults);

    [PreserveSig]
    int Content(out IPortableDeviceContent ppContent);

    [PreserveSig]
    int Capabilities(out IntPtr ppCapabilities);

    [PreserveSig]
    int Cancel();

    [PreserveSig]
    int Close();

    [PreserveSig]
    int Advise(uint dwFlags, IntPtr pCallback, IPortableDeviceValues? pParameters, out IntPtr ppszCookie);

    [PreserveSig]
    int Unadvise([MarshalAs(UnmanagedType.LPWStr)] string pszCookie);

    [PreserveSig]
    int GetPnPDeviceID([MarshalAs(UnmanagedType.LPWStr)] out string ppszPnPDeviceID);
}

[ComImport]
[Guid("6A96ED84-7C73-4480-9938-BF5AF477D426")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPortableDeviceContent
{
    [PreserveSig]
    int EnumObjects(uint dwFlags, [MarshalAs(UnmanagedType.LPWStr)] string pszParentObjectID, IPortableDeviceValues? pFilter, out IEnumPortableDeviceObjectIDs ppEnum);

    [PreserveSig]
    int Properties(out IPortableDeviceProperties ppProperties);

    [PreserveSig]
    int Transfer(out IPortableDeviceResources ppResources);

    [PreserveSig]
    int CreateObjectWithPropertiesOnly(IPortableDeviceValues pValues, [MarshalAs(UnmanagedType.LPWStr)] out string ppszObjectID);

    [PreserveSig]
    int CreateObjectWithPropertiesAndData(IPortableDeviceValues pValues, out IStream ppData, ref uint pdwOptimalWriteBufferSize, [MarshalAs(UnmanagedType.LPWStr)] out string ppszCookie);

    [PreserveSig]
    int Delete(uint dwOptions, IPortableDevicePropVariantCollection pObjectIDs, out IPortableDevicePropVariantCollection pResults);

    [PreserveSig]
    int GetObjectIDsFromPersistentUniqueIDs(IPortableDevicePropVariantCollection pPersistentUniqueIDs, out IPortableDevicePropVariantCollection ppObjectIDs);

    [PreserveSig]
    int Cancel();
}

[ComImport]
[Guid("10ECE955-CF41-4728-BFA0-41EEDF1BBF19")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IEnumPortableDeviceObjectIDs
{
    [PreserveSig]
    int Next(
        uint cObjects,
        [Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr, SizeParamIndex = 0)] string[] pObjIDs,
        ref uint pcFetched);

    [PreserveSig]
    int Skip(uint cObjects);

    [PreserveSig]
    int Reset();

    [PreserveSig]
    int Clone(out IEnumPortableDeviceObjectIDs ppEnum);

    [PreserveSig]
    int Cancel();
}

[ComImport]
[Guid("7F6D695C-03DF-4439-A809-59266BEEE3A6")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPortableDeviceProperties
{
    [PreserveSig]
    int GetSupportedProperties([MarshalAs(UnmanagedType.LPWStr)] string pszObjectID, out IPortableDeviceKeyCollection ppKeys);

    [PreserveSig]
    int GetPropertyAttributes([MarshalAs(UnmanagedType.LPWStr)] string pszObjectID, ref WpdPropertyKey key, out IPortableDeviceValues ppAttributes);

    [PreserveSig]
    int GetValues([MarshalAs(UnmanagedType.LPWStr)] string pszObjectID, IPortableDeviceKeyCollection? pKeys, out IPortableDeviceValues ppValues);

    [PreserveSig]
    int SetValues([MarshalAs(UnmanagedType.LPWStr)] string pszObjectID, IPortableDeviceValues pValues, out IPortableDeviceValues ppResults);

    [PreserveSig]
    int Delete([MarshalAs(UnmanagedType.LPWStr)] string pszObjectID, IPortableDeviceKeyCollection pKeys);

    [PreserveSig]
    int Cancel();
}

[ComImport]
[Guid("FD8878AC-D841-4D17-891C-E6829CDB6934")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPortableDeviceResources
{
    [PreserveSig]
    int GetSupportedResources([MarshalAs(UnmanagedType.LPWStr)] string pszObjectID, out IPortableDeviceKeyCollection ppKeys);

    [PreserveSig]
    int GetResourceAttributes([MarshalAs(UnmanagedType.LPWStr)] string pszObjectID, ref WpdPropertyKey key, out IPortableDeviceValues ppResourceAttributes);

    [PreserveSig]
    int GetStream([MarshalAs(UnmanagedType.LPWStr)] string pszObjectID, ref WpdPropertyKey key, uint dwMode, ref uint pdwOptimalBufferSize, out IStream ppStream);

    [PreserveSig]
    int Delete([MarshalAs(UnmanagedType.LPWStr)] string pszObjectID, IPortableDeviceKeyCollection pKeys);

    [PreserveSig]
    int Cancel();

    [PreserveSig]
    int CreateResource(IPortableDeviceValues pResourceAttributes, out IStream ppData, ref uint pdwOptimalWriteBufferSize, [MarshalAs(UnmanagedType.LPWStr)] out string ppszCookie);
}

[ComImport]
[Guid("DADA2357-E0AD-492E-98DB-DD61C53BA353")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPortableDeviceKeyCollection
{
    [PreserveSig]
    int GetCount(ref uint pcElems);

    [PreserveSig]
    int GetAt(uint dwIndex, ref WpdPropertyKey pKey);

    [PreserveSig]
    int Add(ref WpdPropertyKey key);

    [PreserveSig]
    int Clear();

    [PreserveSig]
    int RemoveAt(uint dwIndex);
}

/// <summary>A list Pearl builds in memory (keys to read, object ids to look up); nothing on the device.</summary>
[ComImport]
[Guid("DE2D022D-2480-43BE-97F0-D1FA2CF98F4F")]
internal sealed class PortableDeviceKeyCollectionCom
{
}

[ComImport]
[Guid("08A99E2F-6D6D-4B80-AF5A-BAF2BCBE4CB9")]
internal sealed class PortableDevicePropVariantCollectionCom
{
}

[ComImport]
[Guid("89B2E422-4F1B-4316-BCEF-A44AFEA83EB3")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPortableDevicePropVariantCollection
{
    [PreserveSig]
    int GetCount(ref uint pcElems);

    [PreserveSig]
    int GetAt(uint dwIndex, IntPtr pValue);

    [PreserveSig]
    int Add(IntPtr pValue);

    [PreserveSig]
    int GetType(out ushort pvt);

    [PreserveSig]
    int ChangeType(ushort vt);

    [PreserveSig]
    int Clear();

    [PreserveSig]
    int RemoveAt(uint dwIndex);
}

[ComImport]
[Guid("6E3F2D79-4E07-48C4-8208-D8C2E5AF4A99")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPortableDeviceValuesCollection
{
    [PreserveSig]
    int GetCount(ref uint pcElems);

    [PreserveSig]
    int GetAt(uint dwIndex, out IPortableDeviceValues ppValues);

    [PreserveSig]
    int Add(IPortableDeviceValues pValues);

    [PreserveSig]
    int Clear();

    [PreserveSig]
    int RemoveAt(uint dwIndex);
}

/// <summary>
/// Reads (and could write) many objects' properties in one device request. Pearl only queues reads (T73a); the write
/// method is declared for the vtable and never called (the read-only guard test checks).
/// </summary>
[ComImport]
[Guid("482B05C0-4056-44ED-9E0F-5E23B009DA93")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPortableDevicePropertiesBulk
{
    [PreserveSig]
    int QueueGetValuesByObjectList(IPortableDevicePropVariantCollection pObjectIDs, IPortableDeviceKeyCollection pKeys, IPortableDevicePropertiesBulkCallback pCallback, out Guid pContext);

    [PreserveSig]
    int QueueGetValuesByObjectFormat(ref Guid pguidObjectFormat, [MarshalAs(UnmanagedType.LPWStr)] string pszParentObjectID, uint dwDepth, IPortableDeviceKeyCollection pKeys, IPortableDevicePropertiesBulkCallback pCallback, out Guid pContext);

    [PreserveSig]
    int QueueSetValuesByObjectList(IPortableDeviceValuesCollection pObjectValues, IPortableDevicePropertiesBulkCallback pCallback, out Guid pContext);

    [PreserveSig]
    int Start(ref Guid pContext);

    [PreserveSig]
    int Cancel(ref Guid pContext);
}

[ComImport]
[Guid("9DEACB80-11E8-40E3-A9F3-F557986A7845")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPortableDevicePropertiesBulkCallback
{
    [PreserveSig]
    int OnStart(ref Guid pContext);

    [PreserveSig]
    int OnProgress(ref Guid pContext, IPortableDeviceValuesCollection pResults);

    [PreserveSig]
    int OnEnd(ref Guid pContext, int hrStatus);
}

[ComImport]
[Guid("6848F6F2-3155-4F86-B6F5-263EEEAB3143")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPortableDeviceValues
{
    [PreserveSig]
    int GetCount(out uint pcelt);

    [PreserveSig]
    int GetAt(uint index, out WpdPropertyKey pKey, IntPtr pValue);

    [PreserveSig]
    int SetValue(ref WpdPropertyKey key, IntPtr pValue);

    [PreserveSig]
    int GetValue(ref WpdPropertyKey key, IntPtr pValue);

    [PreserveSig]
    int SetStringValue(ref WpdPropertyKey key, [MarshalAs(UnmanagedType.LPWStr)] string value);

    [PreserveSig]
    int GetStringValue(ref WpdPropertyKey key, [MarshalAs(UnmanagedType.LPWStr)] out string value);

    [PreserveSig]
    int SetUnsignedIntegerValue(ref WpdPropertyKey key, uint value);

    [PreserveSig]
    int GetUnsignedIntegerValue(ref WpdPropertyKey key, out uint value);

    [PreserveSig]
    int SetSignedIntegerValue(ref WpdPropertyKey key, int value);

    [PreserveSig]
    int GetSignedIntegerValue(ref WpdPropertyKey key, out int value);

    [PreserveSig]
    int SetUnsignedLargeIntegerValue(ref WpdPropertyKey key, ulong value);

    [PreserveSig]
    int GetUnsignedLargeIntegerValue(ref WpdPropertyKey key, out ulong value);

    [PreserveSig]
    int SetSignedLargeIntegerValue(ref WpdPropertyKey key, long value);

    [PreserveSig]
    int GetSignedLargeIntegerValue(ref WpdPropertyKey key, out long value);

    [PreserveSig]
    int SetFloatValue(ref WpdPropertyKey key, float value);

    [PreserveSig]
    int GetFloatValue(ref WpdPropertyKey key, out float value);

    [PreserveSig]
    int SetErrorValue(ref WpdPropertyKey key, int value);

    [PreserveSig]
    int GetErrorValue(ref WpdPropertyKey key, out int value);

    [PreserveSig]
    int SetKeyValue(ref WpdPropertyKey key, ref WpdPropertyKey value);

    [PreserveSig]
    int GetKeyValue(ref WpdPropertyKey key, out WpdPropertyKey value);

    [PreserveSig]
    int SetBoolValue(ref WpdPropertyKey key, [MarshalAs(UnmanagedType.Bool)] bool value);

    [PreserveSig]
    int GetBoolValue(ref WpdPropertyKey key, [MarshalAs(UnmanagedType.Bool)] out bool value);

    [PreserveSig]
    int SetIUnknownValue(ref WpdPropertyKey key, [MarshalAs(UnmanagedType.IUnknown)] object value);

    [PreserveSig]
    int GetIUnknownValue(ref WpdPropertyKey key, [MarshalAs(UnmanagedType.IUnknown)] out object value);

    [PreserveSig]
    int SetGuidValue(ref WpdPropertyKey key, ref Guid value);

    [PreserveSig]
    int GetGuidValue(ref WpdPropertyKey key, out Guid value);

    [PreserveSig]
    int SetBufferValue(ref WpdPropertyKey key, IntPtr value, uint cbValue);

    [PreserveSig]
    int GetBufferValue(ref WpdPropertyKey key, out IntPtr value, out uint pcbValue);
}
