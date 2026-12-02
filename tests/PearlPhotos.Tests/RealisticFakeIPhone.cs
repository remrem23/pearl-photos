using System.Text;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// A pretend iPhone at the WPD level (T58), so the real detector, scanner, planner, transfer service and executor run
/// against it. It behaves the way the real devices were seen to (B0, iPhone 5c / iOS 10; RC1, a large iPhone):
/// objects under Internal Storage/DCIM/1nnAPPLE with small session-local object ids, WPD dates (or none, on demand),
/// a persistent unique id, and the size the device reports. On demand it converts while copying (Transfer: Automatic,
/// so the bytes delivered differ from the size reported), loses the connection after a number of copies, locks (no
/// storage is exposed and reads are refused), keeps iCloud-only stubs that fail on read, and can be swapped for
/// another iPhone. It never writes anything back: there is nothing to write to.
/// </summary>
internal sealed class RealisticFakeIPhone : IWpdPortableDeviceApi
{
    public const string DeviceIdA = @"\\?\usb#vid_05ac&pid_12a8#a1b2c3d4e5f6#{6ac27878-a6fa-4155-ba85-f98f491d4f33}";
    public const string DeviceIdB = @"\\?\usb#vid_05ac&pid_12a8#ffeeddccbbaa#{6ac27878-a6fa-4155-ba85-f98f491d4f33}";

    /// <summary>The same iPhone as A under another device id, as after tapping Trust and plugging in again (iPhone XS, T72).</summary>
    public const string DeviceIdA2 = @"\\?\usb#vid_05ac&pid_12a8&mi_00#7&2b9c4e1&0&0000#{6ac27878-a6fa-4155-ba85-f98f491d4f33}";

    private readonly List<FakeItem> items = [];
    private int copies;
    private int opens;
    private int lookups;
    private int nextObject;
    private int connection;
    private int infoReads;
    private int folderListings;

    public string DeviceId { get; set; } = DeviceIdA;

    public string FriendlyName { get; set; } = "Apple iPhone";

    public bool Connected { get; set; } = true;

    /// <summary>Locked or not trusted: the device is listed, but no storage is exposed and reads are refused.</summary>
    public bool Locked { get; set; }

    /// <summary>Photos in month folders ("202409__") right under Internal Storage, as iOS 18 lays them out (no DCIM).</summary>
    public bool MonthFolders { get; set; }

    /// <summary>Locked the way iOS 18 answers (iPhone XS, T72): Internal Storage is listed, with nothing in it.</summary>
    public bool ShowsStorageOnlyWhileLocked { get; set; }

    /// <summary>False: WPD gives no dates (as some devices and the old fakes assumed).</summary>
    public bool ReportsDates { get; set; } = true;

    /// <summary>After this many successful copies the cable is "pulled": the device disappears and reads fail.</summary>
    public int? DisconnectAfterCopies { get; set; }

    /// <summary>The cable is pulled in the middle of this copy (1 = the first): part of the file arrives, then reads fail.</summary>
    public int? CableGoesDuringCopy { get; set; }

    /// <summary>After this many successful copies another iPhone is plugged in instead (MULTI-02, in the middle of an import).</summary>
    public int? SwapAfterCopies { get; set; }

    /// <summary>After this many successful copies the phone locks: reads are refused (access denied).</summary>
    public int? LockAfterCopies { get; set; }

    /// <summary>A read fails with this HRESULT-like code from the given copy on (for example 0x8007001F).</summary>
    public (int FromCopy, string Code)? FailReadsFrom { get; set; }

    public int Copies => copies;

    /// <summary>Told about each object listed, as the real WPD layer tells it (T64: "found N").</summary>
    public WpdOperationProgress? Progress { get; set; }

    /// <summary>How long listing one object takes (a large iPhone over USB is slow).</summary>
    public TimeSpan PerObject { get; set; }

    /// <summary>After listing this many files the listing never returns (a hung WPD call), until cancelled.</summary>
    public int? HangAfterFiles { get; set; }

    /// <summary>Free bytes the import gate sees on every drive (null: the real drives).</summary>
    public long? FreeBytes { get; set; }

    /// <summary>What opening the device costs (T71): each open, whatever it is for, waits this long.</summary>
    public TimeSpan OpenCost { get; set; }

    /// <summary>What listing the connected devices costs (T71).</summary>
    public TimeSpan ListCost { get; set; }


    /// <summary>How fast the device delivers a file's bytes (null: at once), as USB does.</summary>
    public double? ReadBytesPerSecond { get; set; }

    /// <summary>How fast the disk takes the copy (null: at once).</summary>
    public double? WriteBytesPerSecond { get; set; }

    /// <summary>How many times the device was opened (T71: once for a scan, once for an import).</summary>
    public int Opens => opens;

    /// <summary>How many times the connected devices were listed (T71: once for an import, not once per file).</summary>
    public int Lookups => lookups;

    /// <summary>While set, listing the photo folders waits here (T73d: a check held in its first seconds; cancellable).</summary>
    public TaskCompletionSource? HoldListing { get; set; }

    /// <summary>Listing the photo folders fails with an error that isn't a lock or a pulled cable (T73d).</summary>
    public bool ListingFails { get; set; }

    /// <summary>T140: this many folder listings show no photo folder (an iPhone right after plugging in), then all as usual.</summary>
    public int EmptyListings { get; set; }

    public List<string> Read { get; } = [];

    public IReadOnlyList<FakeItem> Items => items;

    public sealed record FakeItem(
        string ObjectId,
        string Folder,
        string Name,
        byte[] Bytes,
        DateTimeOffset Created,
        DateTimeOffset Modified,
        string PersistentUniqueId)
    {
        /// <summary>What the stream delivers when the phone converts while copying (Transfer: Automatic).</summary>
        public byte[]? Converted { get; init; }

        /// <summary>The original isn't on the phone (iCloud Optimize): listed, but the read fails.</summary>
        public bool ICloudOnly { get; init; }

        public long ReportedSize => Bytes.LongLength;
    }

    /// <summary>
    /// A typical camera roll: <paramref name="count"/> photos named IMG_0001.JPG… in 100APPLE, one minute apart from
    /// 2024-05-01 10:00 (the phone's wall clock, read in this PC's zone), each with different bytes.
    /// </summary>
    public static RealisticFakeIPhone WithPhotos(int count, int startNumber = 1, string folder = "100APPLE")
    {
        var phone = new RealisticFakeIPhone();
        phone.AddPhotos(count, startNumber, folder);
        return phone;
    }

    public RealisticFakeIPhone AddPhotos(int count, int startNumber = 1, string folder = "100APPLE", DateTimeOffset? from = null)
    {
        var start = from ?? new DateTimeOffset(2024, 5, 1, 10, 0, 0, TimeSpan.Zero);
        for (var index = 0; index < count; index++)
        {
            var number = startNumber + index;
            Add(folder, $"IMG_{number:0000}.JPG", Jpeg(number), start.AddMinutes(number));
        }

        return this;
    }

    /// <summary>
    /// A large camera roll for scan-only tests: <paramref name="count"/> photos over 1nnAPPLE folders of 1000 each, named
    /// IMG_0001… and starting over after IMG_9999 (as iOS does), with tiny bytes that are never read.
    /// </summary>
    public RealisticFakeIPhone AddCameraRoll(int count)
    {
        var start = new DateTimeOffset(2019, 1, 1, 9, 0, 0, TimeSpan.Zero);
        for (var index = 0; index < count; index++)
        {
            Add($"{100 + index / 1000}APPLE", $"IMG_{index % 9999 + 1:0000}.JPG", BitConverter.GetBytes(index), start.AddMinutes(17 * index));
        }

        return this;
    }

    public FakeItem Add(string folder, string name, byte[] bytes, DateTimeOffset created, bool iCloudOnly = false, byte[]? converted = null)
    {
        var item = new FakeItem($"{ObjectIdPrefix}{nextObject++ + 10:X}", folder, name, bytes, created, created.AddDays(30), $"{{{Guid.NewGuid().ToString().ToUpperInvariant()}}}")
        {
            ICloudOnly = iCloudOnly,
            Converted = converted
        };
        items.Add(item);
        return item;
    }

    /// <summary>
    /// Another iPhone is plugged in instead (MULTI-02): another device id, and other photos under the same small object
    /// ids, as iOS numbers objects per session.
    /// </summary>
    public RealisticFakeIPhone SwapForAnotherIPhone()
    {
        DeviceId = DeviceIdB;
        for (var index = 0; index < items.Count; index++)
        {
            items[index] = items[index] with { Name = $"IMG_{7000 + index:0000}.JPG", Bytes = Jpeg(7000 + index) };
        }

        return this;
    }

    /// <summary>Transfer: Automatic — every JPEG/HEIC is delivered as a different (valid) JPEG than the size reported.</summary>
    public RealisticFakeIPhone ConvertWhileCopying()
    {
        for (var index = 0; index < items.Count; index++)
        {
            if (items[index].Name.EndsWith(".JPG", StringComparison.OrdinalIgnoreCase) || items[index].Name.EndsWith(".HEIC", StringComparison.OrdinalIgnoreCase))
            {
                items[index] = items[index] with { Converted = Jpeg(9000 + index, padding: 7 + index) };
            }
        }

        return this;
    }

    /// <summary>A small valid JPEG whose bytes depend on <paramref name="seed"/> (an APP comment before the image data).</summary>
    public static byte[] Jpeg(int seed, int padding = 1024)
    {
        var path = Path.Combine(Path.GetTempPath(), $"pearl-fake-jpeg-{Guid.NewGuid():N}.jpg");
        TestImageFactory.CreateJpeg(path);
        var jpeg = File.ReadAllBytes(path);
        File.Delete(path);
        var comment = Encoding.ASCII.GetBytes($"pearl-fake-{seed}-{new string('x', padding)}");
        var segment = new byte[4 + comment.Length];
        segment[0] = 0xFF;
        segment[1] = 0xFE;
        segment[2] = (byte)((comment.Length + 2) >> 8);
        segment[3] = (byte)(comment.Length + 2);
        comment.CopyTo(segment, 4);
        return [.. jpeg.Take(2), .. segment, .. jpeg.Skip(2)];
    }

    public async Task<IReadOnlyList<WpdDeviceInfo>> ListDevicesAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref lookups);
        if (ListCost > TimeSpan.Zero)
        {
            await Task.Delay(ListCost, cancellationToken);
        }

        return Connected
            ? [new WpdDeviceInfo(DeviceId, FriendlyName, "Apple Inc.", "Apple iPhone")]
            : [];
    }

    public async Task<WpdObjectTraversalResult> ListObjectsAsync(string deviceId, int maxDepth, int maxItems, CancellationToken cancellationToken = default)
    {
        await OpenAsync(deviceId, cancellationToken);
        Progress?.Mark("GetProperties", deviceId);
        var objects = new List<WpdObjectInfo>();
        if (Locked && ShowsStorageOnlyWhileLocked)
        {
            objects.Add(Folder("s1", "DEVICE", "Internal Storage", "Internal Storage"));
        }

        if (!Locked)
        {
            objects.Add(Folder("s1", "DEVICE", "Internal Storage", "Internal Storage"));
            // iOS 18 keeps month folders right under Internal Storage, with no DCIM (iPhone XS, T72).
            var (photoRootId, photoRoot) = MonthFolders ? ("s1", "Internal Storage") : ("f1", "Internal Storage/DCIM");
            if (!MonthFolders)
            {
                objects.Add(Folder("f1", "s1", "DCIM", "Internal Storage/DCIM"));
            }

            var folderIds = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var folder in items.Select(item => item.Folder).Distinct(StringComparer.Ordinal))
            {
                folderIds[folder] = $"f{folderIds.Count + 2}";
                objects.Add(Folder(folderIds[folder], photoRootId, folder, $"{photoRoot}/{folder}"));
            }

            var listed = 0;
            foreach (var item in items)
            {
                if (HangAfterFiles == listed)
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }

                if (PerObject > TimeSpan.Zero)
                {
                    await Task.Delay(PerObject, cancellationToken);
                }

                listed++;
                Progress?.Mark("ObjectMapped", item.ObjectId, objects.Count + 1);
                objects.Add(new WpdObjectInfo(
                    DeviceId: deviceId,
                    ObjectId: item.ObjectId,
                    ParentObjectId: folderIds[item.Folder],
                    Name: item.Name,
                    OriginalFilename: item.Name,
                    VirtualPath: $"{photoRoot}/{item.Folder}/{item.Name}",
                    Size: item.ReportedSize,
                    CreatedAtUtc: ReportsDates ? item.Created : null,
                    ModifiedAtUtc: ReportsDates ? item.Modified : null,
                    ContentType: ContentTypeOf(item.Name),
                    Depth: 3,
                    PersistentUniqueId: item.PersistentUniqueId));
                if (WpdIPhoneMediaEnumerator.IsMediaCandidate(objects[^1], SupportedMediaTypePolicy.Shared))
                {
                    Progress?.FileFound();
                }
            }
        }

        var returned = maxItems > 0 ? objects.Take(maxItems).ToList() : objects;
        return new WpdObjectTraversalResult(
            returned,
            maxItems > 0 && objects.Count > maxItems ? IPhoneScanTerminationReasons.ExplicitItemLimit : IPhoneScanTerminationReasons.Exhausted,
            maxDepth,
            DepthLimitReached: false,
            maxItems > 0 ? maxItems : null);
    }

    public async Task<long> CopyObjectToFileAsync(string deviceId, string objectId, string destinationPath, long? expectedBytes = null, CancellationToken cancellationToken = default)
    {
        await OpenAsync(deviceId, cancellationToken);
        return await CopyOpenedAsync(deviceId, objectId, destinationPath, cancellationToken);
    }

    private async Task<long> CopyOpenedAsync(string deviceId, string objectId, string destinationPath, CancellationToken cancellationToken)
    {
        EnsureSameDevice(deviceId);
        if (Locked)
        {
            throw new WpdPortableDeviceException(DiagnosticEventCodes.IPhoneWpdAccessDenied, "Access is denied. (0x80070005)");
        }

        if (FailReadsFrom is { } failure && copies + 1 >= failure.FromCopy)
        {
            throw new WpdPortableDeviceException(failure.Code, "A device attached to the system is not functioning. (0x8007001F)");
        }

        var item = items.Single(entry => entry.ObjectId == objectId);
        Read.Add(item.Name);
        if (item.ICloudOnly)
        {
            throw new WpdPortableDeviceException(DiagnosticEventCodes.IPhoneWpdEnumerationFailed, "The original is not on the device.");
        }

        var bytes = item.Converted ?? item.Bytes;
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        await WriteAsync(bytes, destinationPath, cableGoes: CableGoesDuringCopy == copies + 1, cancellationToken);
        copies++;
        if (ReconnectAfterCopies == copies)
        {
            Reconnect();
        }

        if (SwapAfterCopies == copies)
        {
            SwapForAnotherIPhone();
        }

        if (DisconnectAfterCopies == copies)
        {
            Connected = false;
        }

        if (LockAfterCopies == copies)
        {
            Locked = true;
        }

        return bytes.LongLength;
    }

    public async Task<WpdObjectInfo> GetObjectInfoAsync(string deviceId, string objectId, CancellationToken cancellationToken = default)
    {
        await OpenAsync(deviceId, cancellationToken);
        return InfoOf(deviceId, objectId);
    }

    private WpdObjectInfo InfoOf(string deviceId, string objectId)
    {
        EnsureSameDevice(deviceId);
        Interlocked.Increment(ref infoReads);
        var item = items.SingleOrDefault(entry => entry.ObjectId == objectId);
        return item is null
            ? new WpdObjectInfo(deviceId, objectId, "", objectId, VirtualPath: objectId, IsReadable: false)
            : ToInfo(deviceId, item);
    }

    private WpdObjectInfo ToInfo(string deviceId, FakeItem item)
        => new(deviceId, item.ObjectId, "", item.Name, item.Name, $"{PhotoRoot}/{item.Folder}/{item.Name}", Size: item.ReportedSize,
            CreatedAtUtc: ReportsDates ? item.Created : null, ModifiedAtUtc: ReportsDates ? item.Modified : null);

    private string PhotoRoot => MonthFolders ? "Internal Storage" : "Internal Storage/DCIM";

    /// <summary>Property reads of single objects (T75: the check each file gets before it is read).</summary>
    public int InfoReads => infoReads;

    /// <summary>Folders listed to find a file again after a reconnect (T75).</summary>
    public int FolderListings => folderListings;

    /// <summary>
    /// The cable is pulled and plugged in again (T73a, iPhone XS): sessions opened before fail, and every file gets a new
    /// number. Most old numbers come back on other files (in each folder they move along by three), every fifth file
    /// gets a number never seen before, and the old number of that file is gone.
    /// </summary>
    public RealisticFakeIPhone Reconnect()
    {
        Interlocked.Increment(ref connection);
        readInConnection.Clear();
        foreach (var folder in items.Select(item => item.Folder).Distinct(StringComparer.Ordinal).ToList())
        {
            var indexes = items.Select((item, index) => (item, index)).Where(pair => pair.item.Folder == folder).Select(pair => pair.index).ToList();
            var oldIds = indexes.Select(index => items[index].ObjectId).ToList();
            for (var position = 0; position < indexes.Count; position++)
            {
                var newId = position % 5 == 4 ? $"n{connection}x{indexes[position]}" : oldIds[(position + 3) % oldIds.Count];
                items[indexes[position]] = items[indexes[position]] with { ObjectId = newId, PersistentUniqueId = $"{{{Guid.NewGuid().ToString().ToUpperInvariant()}}}" };
            }
        }

        return this;
    }

    /// <summary>After this many successful copies the cable is pulled and plugged straight back in (see <see cref="Reconnect"/>).</summary>
    public int? ReconnectAfterCopies { get; set; }

    /// <summary>The file is deleted on the phone (gone from its folder).</summary>
    public void Remove(string name) => items.RemoveAll(item => item.Name == name);

    /// <summary>The listing is short, not the iPhone: hidden objects still answer by number (T73c, the 15 Pro's first moments).</summary>
    public bool ListsPartly { get; set; }

    /// <summary>What the numbers outside a listing answer, for a mix of dead and real ones; instead of <see cref="ListsPartly"/>.</summary>
    public Func<IReadOnlyList<string>, bool>? AnswersOutsideListing { get; set; }

    /// <summary>What object ids start with. Anything but "o" gives ids without a number, so a listing can't be checked for holes.</summary>
    public string ObjectIdPrefix { get; init; } = "o";

    /// <summary>Objects that answer nothing though listed (T73c: 2 files of the 15 Pro).</summary>
    public HashSet<string> UnreadableNames { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Folders this connection doesn't show (T73b: the 15 Pro showed 96 of its 118 after a pulled cable).</summary>
    public HashSet<string> HiddenFolders { get; } = new(StringComparer.Ordinal);

    /// <summary>What the first read of an object in a connection costs (T73a: 13 ms on the iPhone XS, 47 ms on the 15 Pro).</summary>
    public TimeSpan ColdReadCost { get; set; }

    /// <summary>Property reads of objects in scan sessions, and of them the first ones in their connection.</summary>
    public int ObjectReads => objectReads;

    public int ColdObjectReads => coldObjectReads;

    /// <summary>After this many object reads in scan sessions the cable is pulled (Connected becomes false).</summary>
    public int? DisconnectAfterObjectReads { get; set; }

    /// <summary>After this many object reads in scan sessions the iPhone locks (its files stop answering).</summary>
    public int? LockAfterObjectReads { get; set; }

    private int objectReads;
    private int coldObjectReads;
    private readonly HashSet<string> readInConnection = new(StringComparer.Ordinal);

    public IWpdScanSession OpenScanSession(string deviceId)
    {
        EnsureSameDevice(deviceId);
        Interlocked.Increment(ref opens);
        return new ScanningPhone(this, deviceId, connection);
    }

    /// <summary>The fake's folder-by-folder reads (T73b): folders by name, ids cheaply, properties at the first-read price.</summary>
    private sealed class ScanningPhone(RealisticFakeIPhone phone, string deviceId, int openedOnConnection) : IWpdScanSession
    {
        private readonly RealisticFakeIPhone.Pace pace = new();

        public async Task<IReadOnlyList<WpdPhotoFolder>> ListPhotoFoldersAsync(CancellationToken cancellationToken = default)
        {
            if (phone.HoldListing is { } hold)
            {
                await hold.Task.WaitAsync(cancellationToken);
            }

            if (phone.ListingFails)
            {
                throw new IOException("The pretend iPhone answers nonsense.");
            }

            Ensure();
            if (phone.EmptyListings > 0)
            {
                phone.EmptyListings--;
                return [];
            }

            IReadOnlyList<WpdPhotoFolder> folders = phone.Locked
                ? []
                : phone.items.Select(item => item.Folder).Distinct(StringComparer.Ordinal)
                    .Where(folder => !phone.HiddenFolders.Contains(folder))
                    .Select(folder => new WpdPhotoFolder($"{phone.PhotoRoot}/{folder}", $"folder-{folder}"))
                    .ToList();
            return folders;
        }

        public Task<IReadOnlyList<string>> ListIdsAsync(WpdPhotoFolder folder, CancellationToken cancellationToken = default)
        {
            Ensure();
            IReadOnlyList<string> ids = phone.items.Where(item => $"folder-{item.Folder}" == folder.ObjectId).Select(item => item.ObjectId).ToList();
            return Task.FromResult(ids);
        }

        public Task<IReadOnlyList<WpdObjectInfo>> ReadObjectsAsync(WpdPhotoFolder folder, IReadOnlyList<string> ids, CancellationToken cancellationToken = default)
        {
            var byId = phone.items.ToDictionary(item => item.ObjectId, StringComparer.Ordinal);
            var read = new List<WpdObjectInfo>(ids.Count);
            foreach (var id in ids)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Ensure();
                if (phone.DisconnectAfterObjectReads == phone.objectReads)
                {
                    phone.Connected = false;
                    Ensure();
                }

                if (phone.LockAfterObjectReads == phone.objectReads)
                {
                    phone.Locked = true;
                }

                if (phone.Locked)
                {
                    throw new WpdPortableDeviceException(DiagnosticEventCodes.IPhoneWpdAccessDenied, "The iPhone stopped showing this folder's files (locked, or not trusted any more).");
                }

                phone.objectReads++;
                if (phone.readInConnection.Add(id))
                {
                    phone.coldObjectReads++;
                    if (phone.ColdReadCost > TimeSpan.Zero)
                    {
                        pace.Spend(1, 1 / phone.ColdReadCost.TotalSeconds);
                    }
                }

                read.Add(byId.TryGetValue(id, out var item) && !phone.UnreadableNames.Contains(item.Name)
                    ? phone.ToInfo(deviceId, item)
                    : new WpdObjectInfo(deviceId, id, folder.ObjectId, id, VirtualPath: id, IsReadable: false));
            }

            return Task.FromResult<IReadOnlyList<WpdObjectInfo>>(read);
        }

        public Task<bool> AnyMissingFromListingAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken = default)
        {
            Ensure();
            return Task.FromResult(phone.AnswersOutsideListing?.Invoke(ids) ?? (phone.ListsPartly && phone.items.Any(item => phone.HiddenFolders.Contains(item.Folder))));
        }

        public void Dispose()
        {
        }

        private void Ensure()
        {
            phone.EnsureSameDevice(deviceId);
            if (openedOnConnection != phone.connection)
            {
                throw new WpdPortableDeviceException(DiagnosticEventCodes.IPhoneWpdDeviceDisconnected, "The device that does not exist was specified. (0x800701B1)");
            }
        }
    }

    private async Task OpenAsync(string deviceId, CancellationToken cancellationToken)
    {
        EnsureSameDevice(deviceId);
        Interlocked.Increment(ref opens);
        if (OpenCost > TimeSpan.Zero)
        {
            await Task.Delay(OpenCost, cancellationToken);
        }
    }

    public IWpdReadSession OpenReadSession(string deviceId)
    {
        EnsureSameDevice(deviceId);
        Interlocked.Increment(ref opens);
        if (OpenCost > TimeSpan.Zero)
        {
            Thread.Sleep(OpenCost);
        }

        return new OpenedPhone(this, deviceId, connection);
    }

    /// <summary>One open of the phone; after a reconnect it answers no more, as a real WPD handle doesn't.</summary>
    private sealed class OpenedPhone(RealisticFakeIPhone phone, string deviceId, int openedOnConnection) : IWpdReadSession
    {
        public Task<long> CopyObjectToFileAsync(string objectId, string destinationPath, long? expectedBytes = null, CancellationToken cancellationToken = default)
        {
            EnsureSameConnection();
            return phone.CopyOpenedAsync(deviceId, objectId, destinationPath, cancellationToken);
        }

        public Task<WpdObjectInfo> GetObjectInfoAsync(string objectId, CancellationToken cancellationToken = default)
        {
            EnsureSameConnection();
            return Task.FromResult(phone.InfoOf(deviceId, objectId));
        }

        private readonly Dictionary<string, IReadOnlyList<WpdObjectInfo>?> folders = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>As the real session: each folder is listed once a session.</summary>
        public Task<IReadOnlyList<WpdObjectInfo>?> ListFolderAsync(string folderPath, CancellationToken cancellationToken = default)
        {
            EnsureSameConnection();
            phone.EnsureSameDevice(deviceId);
            if (!folders.TryGetValue(folderPath, out var files))
            {
                Interlocked.Increment(ref phone.folderListings);
                files = phone.items
                    .Where(item => string.Equals($"{phone.PhotoRoot}/{item.Folder}", folderPath, StringComparison.OrdinalIgnoreCase))
                    .Select(item => phone.ToInfo(deviceId, item))
                    .ToList();
                folders[folderPath] = files;
            }

            return Task.FromResult(files);
        }

        private void EnsureSameConnection()
        {
            if (openedOnConnection != phone.connection)
            {
                throw new WpdPortableDeviceException(DiagnosticEventCodes.IPhoneWpdDeviceDisconnected, "The device that does not exist was specified. (0x800701B1)");
            }
        }

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// The file's bytes as the device delivers them, through Pearl's own copy loop (T71), the device and the disk each
    /// at their own pace.
    /// </summary>
    private async Task WriteAsync(byte[] bytes, string destinationPath, bool cableGoes, CancellationToken cancellationToken)
    {
        await using var destination = new PacedStream(
            new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 0, FileOptions.Asynchronous),
            WriteBytesPerSecond);
        var reading = new Pace();
        var offset = 0;
        await WpdStreamCopy.CopyAsync(
            buffer =>
            {
                if (cableGoes && offset > 0)
                {
                    Connected = false;
                    throw new WpdPortableDeviceException(DiagnosticEventCodes.IPhoneWpdDeviceDisconnected, "The device that does not exist was specified. (0x800701B1)");
                }

                var count = Math.Min(buffer.Length, bytes.Length - offset);
                Array.Copy(bytes, offset, buffer, 0, count);
                offset += count;
                reading.Spend(count, ReadBytesPerSecond);
                return count;
            },
            destination,
            1024 * 1024,
            cancellationToken);
    }

    /// <summary>A file that takes its bytes no faster than the given rate.</summary>
    private sealed class PacedStream(Stream inner, double? bytesPerSecond) : Stream
    {
        private readonly Pace pace = new();

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => inner.Length;

        public override long Position
        {
            get => inner.Position;
            set => throw new NotSupportedException();
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await inner.WriteAsync(buffer, cancellationToken);
            pace.Spend(buffer.Length, bytesPerSecond);
        }

        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync();
            await base.DisposeAsync();
        }
    }

    /// <summary>
    /// Holds byte rates on average: each chunk adds its share of time, and the caller sleeps until the clock catches up
    /// (so the timer's 15 ms steps don't add up). One pace is one thread of work: what it spends adds up.
    /// </summary>
    internal sealed class Pace
    {
        private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        private double due;

        public void Spend(int bytes, double? bytesPerSecond)
        {
            if (bytesPerSecond is not { } rate)
            {
                return;
            }

            due += bytes / rate;
            var wait = due - clock.Elapsed.TotalSeconds;
            if (wait > 0)
            {
                Thread.Sleep(TimeSpan.FromSeconds(wait));
            }
        }
    }

    private void EnsureSameDevice(string deviceId)
    {
        if (!Connected || !string.Equals(deviceId, DeviceId, StringComparison.Ordinal))
        {
            throw new WpdPortableDeviceException(DiagnosticEventCodes.IPhoneWpdDeviceDisconnected, "The device is not connected. (0x8007048F)");
        }
    }

    /// <summary>As the iPhone XS reported them: photos as images; videos and .AAE edits as "unspecified" (not a folder).</summary>
    private static Guid ContentTypeOf(string name)
        => name.EndsWith(".MOV", StringComparison.OrdinalIgnoreCase) ? WpdConstants.ContentTypeVideo
            : name.EndsWith(".AAE", StringComparison.OrdinalIgnoreCase) ? Guid.Parse("28d8d31e-249c-454e-aabc-34883168e634")
            : WpdConstants.ContentTypeImage;

    /// <summary>Plugged in again after Trust: the same photos under the same object ids, another device id.</summary>
    public RealisticFakeIPhone ReconnectUnderAnotherId()
    {
        DeviceId = DeviceIdA2;
        return this;
    }

    private WpdObjectInfo Folder(string objectId, string parentId, string name, string virtualPath)
        => new(DeviceId, objectId, parentId, name, name, virtualPath, ContentType: WpdConstants.ContentTypeFolder);

    /// <summary>The real pipeline over this phone: scanner (with its planner) and the import executor.</summary>
    /// <param name="remember">The scan that saves folder by folder and reads again only what changed (T73b).</param>
    public (WindowsIPhoneMediaScanner Scanner, IPhoneImportExecutor Executor) Pipeline(IPhoneRememberingScanner? remember = null)
    {
        var detector = new WindowsIPhoneDeviceDetector(new WpdPortableDeviceEnumerator(this));
        var scanner = new WindowsIPhoneMediaScanner(
            detector,
            new WindowsIPhoneMediaEnumerator(wpdEnumerator: new WpdIPhoneMediaEnumerator(this), useShellFallback: false),
            rememberingScanner: remember);
        var executor = new IPhoneImportExecutor(
            scanner,
            new WindowsIPhoneMediaTransferService(wpdTransferService: new WpdIPhoneMediaTransferService(this)),
            importGate: FreeBytes is null ? null : new IPhoneImportGate(freeBytesAt: _ => FreeBytes));
        return (scanner, executor);
    }

    /// <summary>Scans, then selects the given items (all importable ones when null) and imports them into a fresh folder.</summary>
    public async Task<(IPhoneMediaScanResult Scan, IPhoneImportExecutionResult Result)> ScanAndImportAsync(
        LibraryPaths paths,
        string destination,
        Func<IPhoneMediaCandidate, bool>? select = null,
        bool skipExactDuplicates = true,
        IPhoneImportRunControl? control = null)
    {
        var (scanner, executor) = Pipeline();
        var scan = await scanner.ScanFirstAvailableAsync(paths);
        var chosen = scan.Candidates
            .Where(candidate => IPhoneImportSelectionPolicy.IsEligible(candidate.PlanningStatus.ToString(), candidate.AccessStatus.ToString()))
            .Where(select ?? (_ => true))
            .Select(candidate => candidate.CandidateId)
            .ToArray();
        await new ImportSessionItemRepository(paths).SetSelectionAsync(scan.ImportSessionId!, chosen, selected: true);
        var options = ImportOptions.Default with { DestinationFolderPath = destination, SkipExactDuplicates = skipExactDuplicates };
        var result = await executor.ExecuteAsync(paths, new IPhoneImportRequest(
            scan.ImportSessionId!,
            chosen,
            options,
            ConfirmedDestinationFolderPath: destination,
            ConfirmedSkipExactDuplicates: skipExactDuplicates) with { RunControl = control });
        return (scan, result);
    }
}
