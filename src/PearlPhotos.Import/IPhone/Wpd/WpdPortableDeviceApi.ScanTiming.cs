using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using PearlPhotos.Core;

namespace PearlPhotos.Import;

/// <summary>
/// Where a first iPhone scan spends its time (T73a), to design the fast rescan (T73b, D22) on numbers. Read only: the
/// device is opened as every open is (T64), and only listings and property reads are asked for. Ids and names leave
/// this class as hashes; folder names (DCIM, 1nnAPPLE, YYYYMM__) and counts as they are.
/// </summary>
public sealed record WpdScanTimingReport(
    double OpenMs,
    WpdScanTimingPass FirstScan,
    double IdsOnlyOneAtATimeMs,
    double IdsOnlyBatchedMs,
    int BatchSize,
    WpdPropertyReadTiming Properties,
    WpdPersistentIdLookupTiming PersistentIdLookup,
    IReadOnlyList<WpdFolderTiming> Folders,
    IReadOnlyList<WpdObjectIdentity> Files,
    WpdFirstRead FirstRead = WpdFirstRead.All);

/// <summary>
/// How the first scan reads each object (T73a): every property, as the scanner does today; only the 8 a scan needs; only
/// the name and kind (enough to tell files apart and find folders); or each folder's children in one bulk request.
/// Only the first read of a connection is slow, so each way is timed right after the iPhone is plugged in.
/// </summary>
public enum WpdFirstRead
{
    All,
    Needed,
    NameOnly,
    Bulk
}

/// <summary>The first scan as the scanner does it: each folder's ids one at a time, then every property of each object.</summary>
public sealed record WpdScanTimingPass(int Objects, int Files, int Folders, double EnumerateMs, double PropertiesMs, double TotalMs);

/// <summary>
/// The same sample of files read three ways: every property (as the scanner asks), only the seven a scan needs, and the
/// seven for the whole sample in one bulk request (when the device offers bulk reads); and one bulk request for every
/// object in the newest photo folder.
/// </summary>
public sealed record WpdPropertyReadTiming(
    int Sample,
    double AllPropertiesMs,
    double NeededPropertiesMs,
    bool BulkAvailable,
    double? BulkNeededPropertiesMs,
    int? BulkResults,
    string? BulkFolderName,
    double? BulkFolderMs,
    int? BulkFolderResults,
    string? BulkError);

/// <summary>Saved persistent ids turned back into this connection's object ids in one call (how a rescan could find known files).</summary>
public sealed record WpdPersistentIdLookupTiming(int Sample, double Ms, int Found, int Matching, string? Error);

/// <summary>A folder in the first scan: what listing it and reading its children cost, and every property it has itself.</summary>
public sealed record WpdFolderTiming(
    string Name,
    string? ParentName,
    int Depth,
    int Children,
    int Files,
    double EnumerateMs,
    double ChildPropertiesMs,
    IReadOnlyList<WpdPropertyDump> OwnProperties);

/// <summary>A file as hashes, to compare scans across reconnects and days without names leaving the machine.</summary>
public sealed record WpdObjectIdentity(
    string ObjectIdHash,
    string? PersistentIdHash,
    string NameHash,
    long? Size,
    DateTimeOffset? CreatedAtUtc,
    string Folder);

public sealed partial class WpdPortableDeviceApi
{
    private static readonly Guid FormatAll = new("C1F62EB2-4BB3-479C-9CFA-05B5F3A57B22");
    private static readonly TimeSpan BulkTimeout = TimeSpan.FromMinutes(5);

    /// <summary>The properties a scan needs of each object (the scanner asks for all of them today).</summary>
    internal static IReadOnlyList<WpdPropertyKey> ScanKeys { get; } =
    [
        WpdConstants.ObjectParentId,
        WpdConstants.ObjectName,
        WpdConstants.ObjectOriginalFileName,
        WpdConstants.ObjectContentType,
        WpdConstants.ObjectSize,
        WpdConstants.ObjectDateCreated,
        WpdConstants.ObjectDateModified,
        WpdConstants.ObjectPersistentUniqueId
    ];

    /// <summary>The name and kind only: enough to tell files apart and to know which objects are folders.</summary>
    internal static IReadOnlyList<WpdPropertyKey> NameKeys { get; } =
    [
        WpdConstants.ObjectName,
        WpdConstants.ObjectOriginalFileName,
        WpdConstants.ObjectContentType
    ];

    public Task<WpdScanTimingReport> MeasureScanTimingAsync(
        string deviceId,
        int sampleSize = 200,
        int batchSize = 256,
        WpdFirstRead firstRead = WpdFirstRead.All,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new WpdPortableDeviceException(DiagnosticEventCodes.IPhoneWpdUnsupportedBackend, "WPD timing is only available on Windows.");
        }

#pragma warning disable CA1416
        return Task.Run(() => MeasureScanTimingOnWindows(deviceId, Math.Max(1, sampleSize), Math.Max(1, batchSize), firstRead, cancellationToken, progress), cancellationToken);
#pragma warning restore CA1416
    }

    [SupportedOSPlatform("windows")]
    private static WpdScanTimingReport MeasureScanTimingOnWindows(
        string deviceId,
        int sampleSize,
        int batchSize,
        WpdFirstRead firstRead,
        CancellationToken cancellationToken,
        WpdOperationProgress? progress)
    {
        object? portableDevice = null;
        IPortableDeviceProperties? properties = null;
        IPortableDeviceKeyCollection? firstKeys = null;
        try
        {
            firstKeys = firstRead switch
            {
                WpdFirstRead.Needed or WpdFirstRead.Bulk => CreateKeyCollection(ScanKeys),
                WpdFirstRead.NameOnly => CreateKeyCollection(NameKeys),
                _ => null
            };
            var clock = Stopwatch.StartNew();
            portableDevice = OpenDevice(deviceId, progress);
            var content = GetContent(portableDevice);
            ThrowForHResult(content.Properties(out properties));
            var openMs = clock.Elapsed.TotalMilliseconds;

            // 1. The first scan, folder by folder: ids first, then each child's properties.
            var folders = new List<(string Id, WpdFolderTiming Timing, List<string> ChildIds)>();
            var files = new List<WpdObjectInfo>();
            var virtualPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [WpdConstants.DeviceObjectId] = string.Empty };
            var pending = new Stack<(string Id, string Name, string? Parent, int Depth)>();
            pending.Push((WpdConstants.DeviceObjectId, "Device", null, 0));
            double enumerateMs = 0, propertiesMs = 0;
            var objectCount = 0;
            var scanClock = Stopwatch.StartNew();
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (folderId, folderName, parentName, depth) = pending.Pop();
                var step = Stopwatch.StartNew();
                var childIds = EnumerateIds(content, folderId, 1, cancellationToken);
                var folderEnumerateMs = step.Elapsed.TotalMilliseconds;
                step.Restart();
                var children = firstRead == WpdFirstRead.Bulk && properties is IPortableDevicePropertiesBulk bulkRead && childIds.Count > 0
                    ? ReadInBulk(bulkRead, firstKeys!, deviceId, folderId, childIds, virtualPaths)
                    : childIds.Select(id => ReadObjectInfo(properties, deviceId, id, folderId, virtualPaths, firstKeys)).ToList();
                var folderPropertiesMs = step.Elapsed.TotalMilliseconds;
                enumerateMs += folderEnumerateMs;
                propertiesMs += folderPropertiesMs;
                objectCount += children.Count;
                foreach (var child in children)
                {
                    virtualPaths[child.ObjectId] = child.VirtualPath ?? child.Name;
                    if (CanContainChildren(child))
                    {
                        pending.Push((child.ObjectId, child.Name, folderName, depth + 1));
                    }
                    else
                    {
                        files.Add(child with { Depth = depth + 1 });
                    }
                }

                progress?.Mark("TimingFolder", folderId, objectCount);
                folders.Add((folderId, new WpdFolderTiming(folderName, parentName, depth, children.Count, children.Count(child => !CanContainChildren(child)), folderEnumerateMs, folderPropertiesMs, []), childIds));
            }

            var firstScan = new WpdScanTimingPass(objectCount, files.Count, folders.Count, enumerateMs, propertiesMs, scanClock.Elapsed.TotalMilliseconds);

            // 2. The same folders again, ids only: one at a time, then in batches.
            var idsClock = Stopwatch.StartNew();
            foreach (var folder in folders)
            {
                EnumerateIds(content, folder.Id, 1, cancellationToken);
            }

            var idsOneMs = idsClock.Elapsed.TotalMilliseconds;
            idsClock.Restart();
            foreach (var folder in folders)
            {
                EnumerateIds(content, folder.Id, batchSize, cancellationToken);
            }

            var idsBatchedMs = idsClock.Elapsed.TotalMilliseconds;

            // 3. Properties of a sample spread over the scan, three ways.
            var step3 = Math.Max(1, files.Count / sampleSize);
            var sample = files.Where((_, index) => index % step3 == 0).Take(sampleSize).ToList();
            var all = Time(() => sample.ForEach(file => ReadValues(properties, file.ObjectId, null)));
            var keys = CreateKeyCollection(ScanKeys);
            double needed;
            WpdPropertyReadTiming propertyTiming;
            try
            {
                needed = Time(() => sample.ForEach(file => ReadValues(properties, file.ObjectId, keys)));
                var newest = NewestPhotoFolder(folders.Select(folder => (folder.Id, folder.Timing.Name)));
                propertyTiming = MeasureBulk(properties, keys, sample.Select(file => file.ObjectId).ToList(), newest)
                    with { Sample = sample.Count, AllPropertiesMs = all, NeededPropertiesMs = needed };
            }
            finally
            {
                Release(keys);
            }

            // 4. Saved persistent ids back to object ids in one call.
            var lookup = MeasurePersistentIdLookup(content, sample);

            // 5. What each folder says about itself (dates, counts: anything that shows "unchanged" cheaply).
            var withOwn = folders.Select(folder => folder.Timing with { OwnProperties = DumpOwnProperties(properties, folder.Id) }).ToList();

            var identities = files.Select(file => new WpdObjectIdentity(
                    WpdDeviceMatcher.StableHashShort(file.ObjectId),
                    file.PersistentUniqueId is { } puid ? WpdDeviceMatcher.StableHashShort(puid) : null,
                    WpdDeviceMatcher.StableHashShort(file.OriginalFilename ?? file.Name),
                    file.Size,
                    file.CreatedAtUtc,
                    FolderOf(file, folders)))
                .ToList();

            return new WpdScanTimingReport(openMs, firstScan, idsOneMs, idsBatchedMs, batchSize, propertyTiming, lookup, withOwn, identities, firstRead);
        }
        catch (COMException ex)
        {
            throw ToWpdException(ex);
        }
        finally
        {
            Release(firstKeys);
            Release(properties);
            Release(portableDevice);
        }
    }

    private static double Time(Action action)
    {
        var clock = Stopwatch.StartNew();
        action();
        return clock.Elapsed.TotalMilliseconds;
    }

    [SupportedOSPlatform("windows")]
    private static List<string> EnumerateIds(IPortableDeviceContent content, string parentObjectId, int batchSize, CancellationToken cancellationToken)
    {
        IEnumPortableDeviceObjectIDs? enumObjectIds = null;
        var ids = new List<string>();
        try
        {
            ThrowForHResult(content.EnumObjects(0, parentObjectId, null, out enumObjectIds));
            var buffer = new string[batchSize];
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fetched = 0u;
                var hr = enumObjectIds.Next((uint)batchSize, buffer, ref fetched);
                for (var index = 0; index < fetched; index++)
                {
                    if (!string.IsNullOrWhiteSpace(buffer[index]))
                    {
                        ids.Add(buffer[index]);
                    }
                }

                if (hr != 0 || fetched < batchSize)
                {
                    // S_FALSE (1): the last ids came with this call.
                    if (hr is not 0 and not 1)
                    {
                        Marshal.ThrowExceptionForHR(hr);
                    }

                    return ids;
                }
            }
        }
        finally
        {
            Release(enumObjectIds);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ReadValues(IPortableDeviceProperties properties, string objectId, IPortableDeviceKeyCollection? keys)
    {
        IPortableDeviceValues? values = null;
        try
        {
            ThrowForHResult(properties.GetValues(objectId, keys, out values));
        }
        finally
        {
            Release(values);
        }
    }

    [SupportedOSPlatform("windows")]
    internal static IPortableDeviceKeyCollection CreateKeyCollection(IEnumerable<WpdPropertyKey> keys)
    {
        var collection = (IPortableDeviceKeyCollection)(object)new PortableDeviceKeyCollectionCom();
        foreach (var key in keys)
        {
            var copy = key;
            ThrowForHResult(collection.Add(ref copy));
        }

        return collection;
    }

    [SupportedOSPlatform("windows")]
    internal static IPortableDevicePropVariantCollection CreateStringCollection(IEnumerable<string> values)
    {
        var collection = (IPortableDevicePropVariantCollection)(object)new PortableDevicePropVariantCollectionCom();
        var buffer = Marshal.AllocCoTaskMem(PropVariantSize);
        try
        {
            foreach (var value in values)
            {
                for (var offset = 0; offset < PropVariantSize; offset += 8)
                {
                    Marshal.WriteInt64(buffer, offset, 0);
                }

                Marshal.WriteInt16(buffer, 0, (short)VtLpwstr);
                Marshal.WriteIntPtr(buffer, 8, Marshal.StringToCoTaskMemUni(value));
                var hr = collection.Add(buffer);
                PropVariantClear(buffer);
                ThrowForHResult(hr);
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(buffer);
        }

        return collection;
    }

    [SupportedOSPlatform("windows")]
    internal static List<string?> ReadStringCollection(IPortableDevicePropVariantCollection collection)
    {
        var count = 0u;
        ThrowForHResult(collection.GetCount(ref count));
        var result = new List<string?>((int)count);
        var buffer = Marshal.AllocCoTaskMem(PropVariantSize);
        try
        {
            for (var index = 0u; index < count; index++)
            {
                for (var offset = 0; offset < PropVariantSize; offset += 8)
                {
                    Marshal.WriteInt64(buffer, offset, 0);
                }

                ThrowForHResult(collection.GetAt(index, buffer));
                result.Add(unchecked((ushort)Marshal.ReadInt16(buffer)) == VtLpwstr ? Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, 8)) : null);
                PropVariantClear(buffer);
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(buffer);
        }

        return result;
    }

    /// <summary>The newest month folder (iOS 18, "YYYYMM__"), else the last 1nnAPPLE folder by name.</summary>
    internal static (string Id, string Name)? NewestPhotoFolder(IEnumerable<(string Id, string Name)> folders)
        => folders
            .Where(folder => IPhonePhotoFolders.IsPhotoFolderName(folder.Name) && !folder.Name.Equals("DCIM", StringComparison.OrdinalIgnoreCase)
                             || folder.Name.EndsWith("APPLE", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(folder => folder.Name, StringComparer.Ordinal)
            .Select(folder => ((string, string)?)folder)
            .FirstOrDefault();

    [SupportedOSPlatform("windows")]
    private static WpdPropertyReadTiming MeasureBulk(
        IPortableDeviceProperties properties,
        IPortableDeviceKeyCollection keys,
        IReadOnlyList<string> objectIds,
        (string Id, string Name)? newestFolder)
    {
        if (properties is not IPortableDevicePropertiesBulk bulk)
        {
            return new WpdPropertyReadTiming(0, 0, 0, BulkAvailable: false, null, null, null, null, null, "The device does not offer bulk property reads.");
        }

        try
        {
            var ids = CreateStringCollection(objectIds);
            try
            {
                var (listMs, listResults, listError) = RunBulk(bulk, (IPortableDevicePropertiesBulkCallback callback, out Guid context)
                    => bulk.QueueGetValuesByObjectList(ids, keys, callback, out context));
                double? folderMs = null;
                int? folderResults = null;
                string? folderError = null;
                if (newestFolder is { } newest)
                {
                    var format = FormatAll;
                    (folderMs, folderResults, folderError) = RunBulk(bulk, (IPortableDevicePropertiesBulkCallback callback, out Guid context)
                        => bulk.QueueGetValuesByObjectFormat(ref format, newest.Id, 1, keys, callback, out context));
                }

                return new WpdPropertyReadTiming(0, 0, 0, BulkAvailable: true, listMs, listResults, newestFolder?.Name, folderMs, folderResults, listError ?? folderError);
            }
            finally
            {
                Release(ids);
            }
        }
        catch (COMException ex)
        {
            return new WpdPropertyReadTiming(0, 0, 0, BulkAvailable: true, null, null, newestFolder?.Name, null, null, ex.Message);
        }
    }

    /// <summary>A folder's children in one bulk request; any the device leaves out are marked unreadable.</summary>
    [SupportedOSPlatform("windows")]
    private static List<WpdObjectInfo> ReadInBulk(
        IPortableDevicePropertiesBulk bulk,
        IPortableDeviceKeyCollection keys,
        string deviceId,
        string folderId,
        IReadOnlyList<string> childIds,
        IReadOnlyDictionary<string, string> virtualPaths)
    {
        var read = new Dictionary<string, WpdObjectInfo>(StringComparer.Ordinal);
        var ids = CreateStringCollection(childIds);
        try
        {
            var callback = new BulkCallback(values =>
            {
                if (ReadString(values, WpdConstants.ObjectId) is { } id)
                {
                    lock (read)
                    {
                        read[id] = ToObjectInfo(values, deviceId, id, folderId, virtualPaths);
                    }
                }
            });
            if (bulk.QueueGetValuesByObjectList(ids, keys, callback, out var context) == 0 && bulk.Start(ref context) == 0)
            {
                callback.Done.Wait(BulkTimeout);
            }
        }
        finally
        {
            Release(ids);
        }

        return childIds
            .Select(id => read.TryGetValue(id, out var info)
                ? info
                : new WpdObjectInfo(deviceId, id, folderId, id, VirtualPath: id, IsReadable: false, WarningCode: DiagnosticEventCodes.IPhoneWpdEnumerationFailed, WarningMessage: "Left out of the bulk answer."))
            .ToList();
    }

    private delegate int QueueBulk(IPortableDevicePropertiesBulkCallback callback, out Guid context);

    [SupportedOSPlatform("windows")]
    private static (double? Ms, int? Results, string? Error) RunBulk(IPortableDevicePropertiesBulk bulk, QueueBulk queue)
    {
        var callback = new BulkCallback();
        var clock = Stopwatch.StartNew();
        var hr = queue(callback, out var context);
        if (hr != 0)
        {
            return (null, null, $"Queue refused: 0x{hr:X8}");
        }

        hr = bulk.Start(ref context);
        if (hr != 0)
        {
            return (null, null, $"Start refused: 0x{hr:X8}");
        }

        if (!callback.Done.Wait(BulkTimeout))
        {
            bulk.Cancel(ref context);
            return (null, callback.Results, "No answer within 5 min.");
        }

        return (clock.Elapsed.TotalMilliseconds, callback.Results, callback.Status == 0 ? null : $"Ended with 0x{callback.Status:X8}");
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    internal sealed class BulkCallback(Action<IPortableDeviceValues>? onResult = null) : IPortableDevicePropertiesBulkCallback
    {
        public ManualResetEventSlim Done { get; } = new();

        public int Results { get; private set; }

        public int Status { get; private set; }

        public int OnStart(ref Guid pContext) => 0;

        public int OnProgress(ref Guid pContext, IPortableDeviceValuesCollection pResults)
        {
            var count = 0u;
            if (pResults.GetCount(ref count) == 0)
            {
                Results += (int)count;
                for (var index = 0u; onResult is not null && index < count; index++)
                {
                    if (pResults.GetAt(index, out var values) == 0)
                    {
                        onResult(values);
                    }
                }
            }

            return 0;
        }

        public int OnEnd(ref Guid pContext, int hrStatus)
        {
            Status = hrStatus;
            Done.Set();
            return 0;
        }
    }

    [SupportedOSPlatform("windows")]
    private static WpdPersistentIdLookupTiming MeasurePersistentIdLookup(IPortableDeviceContent content, IReadOnlyList<WpdObjectInfo> sample)
    {
        var known = sample.Where(file => !string.IsNullOrWhiteSpace(file.PersistentUniqueId)).ToList();
        if (known.Count == 0)
        {
            return new WpdPersistentIdLookupTiming(0, 0, 0, 0, "No persistent ids in the sample.");
        }

        IPortableDevicePropVariantCollection? puids = null;
        IPortableDevicePropVariantCollection? objectIds = null;
        try
        {
            puids = CreateStringCollection(known.Select(file => file.PersistentUniqueId!));
            var clock = Stopwatch.StartNew();
            var hr = content.GetObjectIDsFromPersistentUniqueIDs(puids, out objectIds);
            var ms = clock.Elapsed.TotalMilliseconds;
            if (hr != 0)
            {
                return new WpdPersistentIdLookupTiming(known.Count, ms, 0, 0, $"Refused: 0x{hr:X8}");
            }

            var found = ReadStringCollection(objectIds);
            var matching = known.Zip(found).Count(pair => string.Equals(pair.First.ObjectId, pair.Second, StringComparison.Ordinal));
            return new WpdPersistentIdLookupTiming(known.Count, ms, found.Count(id => !string.IsNullOrEmpty(id)), matching, null);
        }
        catch (COMException ex)
        {
            return new WpdPersistentIdLookupTiming(known.Count, 0, 0, 0, ex.Message);
        }
        finally
        {
            Release(objectIds);
            Release(puids);
        }
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<WpdPropertyDump> DumpOwnProperties(IPortableDeviceProperties properties, string objectId)
    {
        IPortableDeviceValues? values = null;
        try
        {
            ThrowForHResult(properties.GetValues(objectId, null, out values));
            return DumpValues(values);
        }
        catch (COMException ex)
        {
            return [new WpdPropertyDump("error", "-", ex.Message)];
        }
        finally
        {
            Release(values);
        }
    }

    private static string FolderOf(WpdObjectInfo file, IEnumerable<(string Id, WpdFolderTiming Timing, List<string> ChildIds)> folders)
        => folders.FirstOrDefault(folder => string.Equals(folder.Id, file.ParentObjectId, StringComparison.OrdinalIgnoreCase)).Timing?.Name ?? "?";
}
