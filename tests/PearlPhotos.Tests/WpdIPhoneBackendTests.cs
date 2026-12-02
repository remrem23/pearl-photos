using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Diagnostics;
using PearlPhotos.Import;
using PearlPhotos.Media;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

public sealed class WpdIPhoneBackendTests
{
    [Fact]
    public async Task Wpd_enumerator_traverses_dcim_tree_and_maps_supported_candidates()
    {
        var api = new FakeWpdPortableDeviceApi()
            .WithDevice(TestDevice)
            .WithObjects(TestDevice.DeviceId,
            [
                Folder("storage", "DEVICE", "Internal Storage", "Internal Storage"),
                Folder("dcim", "storage", "DCIM", "Internal Storage/DCIM"),
                Folder("100apple", "dcim", "100APPLE", "Internal Storage/DCIM/100APPLE"),
                Media("jpg-1", "100apple", "IMG_0001.JPG", "Internal Storage/DCIM/100APPLE/IMG_0001.JPG", 101),
                Media("heic-1", "100apple", "IMG_0002.HEIC", "Internal Storage/DCIM/100APPLE/IMG_0002.HEIC", 202),
                Media("mov-1", "100apple", "IMG_0003.MOV", "Internal Storage/DCIM/100APPLE/IMG_0003.MOV", 303),
            ]);

        var result = await new WpdIPhoneMediaEnumerator(api).ListMediaObjectsAsync(ConnectedDevice());

        Assert.True(result.IsAvailable);
        Assert.Null(result.WarningCode);
        Assert.Equal(3, result.Objects.Count);
        Assert.Contains(result.Objects, item => item.ObjectId == "jpg-1" && item.Name == "IMG_0001.JPG" && item.SourcePath == "jpg-1");
        Assert.Contains(result.Objects, item => item.ObjectId == "heic-1" && item.Name == "IMG_0002.HEIC");
        Assert.Contains(result.Objects, item => item.ObjectId == "mov-1" && item.Name == "IMG_0003.MOV");
        Assert.All(result.Objects, item => Assert.Equal("Internal Storage/DCIM/100APPLE", item.ParentPath));
    }

    [Fact]
    public async Task Wpd_enumerator_default_scan_has_no_silent_250_object_cap()
    {
        var objects = new List<WpdObjectInfo>
        {
            Folder("storage", "DEVICE", "Internal Storage", "Internal Storage"),
            Folder("dcim", "storage", "DCIM", "Internal Storage/DCIM")
        };
        for (var folder = 100; folder < 110; folder++)
        {
            var folderId = $"{folder}apple";
            objects.Add(Folder(folderId, "dcim", $"{folder}APPLE", $"Internal Storage/DCIM/{folder}APPLE"));
            for (var index = 0; index < 1000; index++)
            {
                objects.Add(Media(
                    $"{folderId}-{index}",
                    folderId,
                    $"IMG_{folder}_{index:0000}.JPG",
                    $"Internal Storage/DCIM/{folder}APPLE/IMG_{folder}_{index:0000}.JPG",
                    1024 + index));
            }
        }

        var api = new FakeWpdPortableDeviceApi()
            .WithDevice(TestDevice)
            .WithObjects(TestDevice.DeviceId, objects);

        var result = await new WpdIPhoneMediaEnumerator(api).ListMediaObjectsAsync(ConnectedDevice());

        Assert.True(result.IsAvailable);
        Assert.Equal(IPhoneMediaScanStatuses.Completed, result.ScanStatus);
        Assert.Equal(IPhoneScanTerminationReasons.Exhausted, result.TerminationReason);
        Assert.Null(result.TraversalLimit);
        Assert.Equal(10000, result.Objects.Count);
        Assert.Equal(objects.Count, result.ObjectsVisited);
    }

    [Fact]
    public async Task Wpd_enumerator_marks_explicit_object_limit_as_partial()
    {
        var objects = Enumerable.Range(0, 500)
            .Select(index => Media(
                $"media-{index}",
                "DEVICE",
                $"IMG_{index:0000}.JPG",
                $"Internal Storage/DCIM/100APPLE/IMG_{index:0000}.JPG",
                100 + index))
            .ToArray();
        var api = new FakeWpdPortableDeviceApi()
            .WithDevice(TestDevice)
            .WithObjects(TestDevice.DeviceId, objects);

        var result = await new WpdIPhoneMediaEnumerator(api, maxItems: 250).ListMediaObjectsAsync(ConnectedDevice());

        Assert.True(result.IsAvailable);
        Assert.Equal(IPhoneMediaScanStatuses.Partial, result.ScanStatus);
        Assert.Equal(IPhoneScanTerminationReasons.ExplicitItemLimit, result.TerminationReason);
        Assert.Equal(DiagnosticEventCodes.IPhoneWpdEnumerationPartial, result.WarningCode);
        Assert.Equal(250, result.TraversalLimit);
        Assert.Equal(250, result.ObjectsVisited);
        Assert.Equal(250, result.Objects.Count);
    }

    [Fact]
    public async Task Wpd_enumerator_marks_depth_truncation_as_partial()
    {
        var api = new FakeWpdPortableDeviceApi()
            .WithDevice(TestDevice)
            .WithObjects(TestDevice.DeviceId, [Media("media-1", "DEVICE", "IMG_0001.JPG", "DCIM/IMG_0001.JPG", 100)])
            .WithTraversalTermination(IPhoneScanTerminationReasons.DepthLimit, depthLimitReached: true);

        var result = await new WpdIPhoneMediaEnumerator(api, maxDepth: 3).ListMediaObjectsAsync(ConnectedDevice());

        Assert.Equal(IPhoneMediaScanStatuses.Partial, result.ScanStatus);
        Assert.Equal(IPhoneScanTerminationReasons.DepthLimit, result.TerminationReason);
        Assert.True(result.DepthLimitReached);
    }

    [Fact]
    public async Task Wpd_enumerator_never_maps_unexpected_termination_to_completed()
    {
        var api = new FakeWpdPortableDeviceApi()
            .WithDevice(TestDevice)
            .WithObjects(TestDevice.DeviceId, [Media("media-1", "DEVICE", "IMG_0001.JPG", "DCIM/IMG_0001.JPG", 100)])
            .WithTraversalTermination(IPhoneScanTerminationReasons.EnumerationError, depthLimitReached: false);

        var result = await new WpdIPhoneMediaEnumerator(api).ListMediaObjectsAsync(ConnectedDevice());

        Assert.Equal(IPhoneMediaScanStatuses.Failed, result.ScanStatus);
        Assert.Equal(IPhoneScanTerminationReasons.EnumerationError, result.TerminationReason);
        Assert.Equal(DiagnosticEventCodes.IPhoneWpdEnumerationFailed, result.WarningCode);
    }

    [Fact]
    public async Task Wpd_enumerator_accepts_flattened_media_without_dcim_folder_name()
    {
        var api = new FakeWpdPortableDeviceApi()
            .WithDevice(TestDevice)
            .WithObjects(TestDevice.DeviceId,
            [
                Media("flat-1", "DEVICE", "IMG_2001.JPG", "Camera Roll/IMG_2001.JPG", 1024),
                Media("flat-2", "DEVICE", "IMG_2002.MOV", "Camera Roll/IMG_2002.MOV", 2048),
            ]);

        var result = await new WpdIPhoneMediaEnumerator(api).ListMediaObjectsAsync(ConnectedDevice());

        Assert.True(result.IsAvailable);
        Assert.Equal(2, result.Objects.Count);
        Assert.Contains(result.Objects, item => item.Name == "IMG_2001.JPG");
        Assert.Contains(result.Objects, item => item.Name == "IMG_2002.MOV");
    }

    [Fact]
    public async Task Wpd_enumerator_keeps_scanning_when_one_object_has_partial_properties()
    {
        var api = new FakeWpdPortableDeviceApi()
            .WithDevice(TestDevice)
            .WithObjects(TestDevice.DeviceId,
            [
                Media("partial", "DEVICE", "IMG_PARTIAL.JPG", "Internal Storage/DCIM/IMG_PARTIAL.JPG", null)
                    with
                    {
                        WarningCode = DiagnosticEventCodes.IPhoneWpdEnumerationFailed,
                        WarningMessage = "Fake object property read failed."
                    },
                Media("good", "DEVICE", "IMG_GOOD.JPG", "Internal Storage/DCIM/IMG_GOOD.JPG", 512),
            ]);

        var result = await new WpdIPhoneMediaEnumerator(api).ListMediaObjectsAsync(ConnectedDevice());

        Assert.True(result.IsAvailable);
        Assert.Equal(2, result.Objects.Count);
        Assert.Contains(result.Objects, item => item.ObjectId == "partial" && item.FileSize is null);
        Assert.Contains(result.Objects, item => item.ObjectId == "good" && item.FileSize == 512);
    }

    [Fact]
    public async Task Wpd_enumerator_maps_access_denied_to_clear_warning()
    {
        var api = new FakeWpdPortableDeviceApi()
            .WithDevice(TestDevice)
            .WithListObjectsFailure(DiagnosticEventCodes.IPhoneWpdAccessDenied, "Fake WPD access denied.");

        var result = await new WpdIPhoneMediaEnumerator(api).ListMediaObjectsAsync(ConnectedDevice());

        Assert.False(result.IsAvailable);
        Assert.Equal(DiagnosticEventCodes.IPhoneWpdAccessDenied, result.WarningCode);
        Assert.Contains("Unlock", result.RecommendedAction, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Wpd_dump_includes_object_tree_sample_and_media_counts()
    {
        var api = new FakeWpdPortableDeviceApi()
            .WithDevice(TestDevice)
            .WithObjects(TestDevice.DeviceId,
            [
                Folder("storage", "DEVICE", "Internal Storage", "Internal Storage"),
                Folder("dcim", "storage", "DCIM", "Internal Storage/DCIM"),
                Folder("100apple", "dcim", "100APPLE", "Internal Storage/DCIM/100APPLE"),
                Media("jpg-1", "100apple", "IMG_0001.JPG", "Internal Storage/DCIM/100APPLE/IMG_0001.JPG", 101),
                Media("mov-1", "100apple", "IMG_0002.MOV", "Internal Storage/DCIM/100APPLE/IMG_0002.MOV", 202),
            ]);

        var dump = await new WpdDiagnostics(api).DumpAsync(maxDepth: 5, limit: 20);

        var device = Assert.Single(dump.Devices);
        Assert.Equal(5, device.ObjectCount);
        Assert.Equal(4, device.DcimObjectCount);
        Assert.Equal(2, device.MediaObjectCount);
        Assert.NotNull(device.SampleObjects);
        Assert.Contains(device.SampleObjects!, item => item.Name == "Internal Storage");
        Assert.Contains(device.SampleMedia, item => item.OriginalFilename == "IMG_0001.JPG");
        Assert.Contains("jpg", device.ExtensionCounts.Keys, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("internal storage", device.ExtensionCounts.Keys, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Wpd_operation_progress_tracks_stage_with_redacted_object_hash()
    {
        var progress = new WpdOperationProgress();

        progress.Mark("EnumObjects", "raw-object-id-with-private-device-data", 42);
        var snapshot = progress.Snapshot();

        Assert.Equal("EnumObjects", snapshot.LastStage);
        Assert.Equal(42, snapshot.ObjectCount);
        Assert.NotNull(snapshot.ObjectHash);
        Assert.DoesNotContain("raw-object-id", snapshot.ObjectHash, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(12, snapshot.ObjectHash!.Length);
    }

    [Fact]
    public async Task Wpd_scanner_plans_candidates_from_real_backend_seam_without_copying_files()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var api = new FakeWpdPortableDeviceApi()
                .WithDevice(TestDevice)
                .WithObjects(TestDevice.DeviceId,
                [
                    Media("wpd-jpg", "DEVICE", "IMG_3001.JPG", "Internal Storage/DCIM/100APPLE/IMG_3001.JPG", 100, DateTimeOffset.UtcNow),
                    Media("wpd-mov", "DEVICE", "IMG_3002.MOV", "Internal Storage/DCIM/100APPLE/IMG_3002.MOV", 200, DateTimeOffset.UtcNow),
                    Media("wpd-aae", "DEVICE", "IMG_3003.AAE", "Internal Storage/DCIM/100APPLE/IMG_3003.AAE", 10, DateTimeOffset.UtcNow),
                ]);
            var scanner = new WindowsIPhoneMediaScanner(
                deviceDetector: new FakeIPhoneDeviceDetector(new IPhoneDetectionResult(DateTimeOffset.UtcNow, [ConnectedDevice()], [])),
                mediaEnumerator: new WpdIPhoneMediaEnumerator(api));

            var result = await scanner.ScanFirstAvailableAsync(paths);

            Assert.Equal(3, result.TotalFound);
            Assert.Equal(2, result.NewCount);
            Assert.Equal(1, result.UnsupportedCount);
            Assert.NotNull(result.ImportSessionId);
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Wpd_transfer_copies_object_stream_to_staging()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var bytes = "wpd staged bytes"u8.ToArray();
            var api = new FakeWpdPortableDeviceApi()
                .WithDevice(TestDevice)
                .WithBytes(TestDevice.DeviceId, "object-copy", bytes);
            var transfer = new WpdIPhoneMediaTransferService(api);

            var result = await transfer.TransferToStagingAsync(
                paths,
                Candidate("object-copy", "IMG_COPY.JPG", bytes.LongLength),
                "session-wpd");

            Assert.True(result.Success);
            Assert.True(File.Exists(result.StagingPath));
            Assert.Equal(bytes.LongLength, result.BytesWritten);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(result.StagingPath!));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task IPhone_import_executor_respects_duplicate_policy_after_wpd_transfer()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var bytes = "duplicate wpd bytes"u8.ToArray();
            var api = new FakeWpdPortableDeviceApi()
                .WithDevice(TestDevice)
                .WithBytes(TestDevice.DeviceId, "object-first", bytes)
                .WithBytes(TestDevice.DeviceId, "object-second", bytes)
                .WithBytes(TestDevice.DeviceId, "object-third", bytes);
            var executor = new IPhoneImportExecutor(
                transferService: new WpdIPhoneMediaTransferService(api));
            var skipOptions = WithDestination(paths, out var destination);
            var allowOptions = skipOptions with { SkipExactDuplicates = false };

            var firstSession = await CreateIPhoneSessionAsync(paths, ("IMG_DUP.JPG", "object-first"));
            var first = await executor.ExecuteAsync(paths, firstSession, skipOptions);
            var secondSession = await CreateIPhoneSessionAsync(paths, ("IMG_DUP.JPG", "object-second"));
            var second = await executor.ExecuteAsync(paths, secondSession, skipOptions);
            var thirdSession = await CreateIPhoneSessionAsync(paths, ("IMG_DUP.JPG", "object-third"));
            var third = await executor.ExecuteAsync(paths, thirdSession, allowOptions);

            Assert.Equal(1, first.ImportedCount);
            Assert.Equal(1, second.SkippedDuplicates);
            Assert.Equal(0, second.ImportedCount);
            Assert.Equal(1, third.ImportedCount);
            Assert.Equal(1, third.ImportedDuplicatesCount);
            Assert.Equal(2, await new AssetRepository(paths).CountAsync());
            var hash = await new FileHashService().ComputeSha256Async(
                Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories).First());
            Assert.Equal(2, (await new AssetHashRepository(paths).FindAssetsByHashAsync(FolderImportExecutor.Sha256HashType, hash)).Count);
            Assert.Equal(2, Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories).Count());
            Assert.Empty(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Composite_portable_device_enumerator_prefers_wpd_iphone_over_pnp_support_entries()
    {
        var composite = new CompositeWindowsPortableDeviceEnumerator(
            new FakePortableDeviceEnumerator(
            [
                new WindowsPortableDeviceInfo("wpd-iphone", "Apple iPhone", DeviceImportBackendKind.Wpd, Model: "iPhone", Manufacturer: "Apple")
            ]),
            new FakePortableDeviceEnumerator(
            [
                new WindowsPortableDeviceInfo("usb-support", "Apple Mobile USB Device", DeviceImportBackendKind.Unknown, Model: "Composite USB Device", Manufacturer: "Apple"),
                new WindowsPortableDeviceInfo("pnp-iphone", "iPhone", DeviceImportBackendKind.Unknown, Model: "iPhone", Manufacturer: "Apple")
            ]));

        var devices = await composite.ListPortableDevicesAsync();

        var device = Assert.Single(devices);
        Assert.Equal(DeviceImportBackendKind.Wpd, device.BackendKind);
        Assert.Equal("Apple iPhone", device.DisplayName);
    }

    private static readonly WpdDeviceInfo TestDevice = new(
        DeviceId: "wpd-test-device",
        FriendlyName: "Test iPhone",
        Manufacturer: "Apple",
        Description: "iPhone");

    private static WpdObjectInfo Folder(string objectId, string parentObjectId, string name, string virtualPath)
        => new(
            DeviceId: TestDevice.DeviceId,
            ObjectId: objectId,
            ParentObjectId: parentObjectId,
            Name: name,
            OriginalFilename: name,
            VirtualPath: virtualPath);

    private static WpdObjectInfo Media(
        string objectId,
        string parentObjectId,
        string name,
        string virtualPath,
        long? size,
        DateTimeOffset? modifiedAtUtc = null)
        => new(
            DeviceId: TestDevice.DeviceId,
            ObjectId: objectId,
            ParentObjectId: parentObjectId,
            Name: name,
            OriginalFilename: name,
            VirtualPath: virtualPath,
            Size: size,
            ModifiedAtUtc: modifiedAtUtc ?? DateTimeOffset.UtcNow);

    private static IPhoneMediaCandidate Candidate(string objectId, string filename, long? size)
        => new(
            CandidateId: AssetId.New().Value,
            DeviceId: "wpd-test-device",
            DeviceDisplayName: "Test iPhone",
            OriginalFilename: filename,
            Extension: Path.GetExtension(filename),
            MediaTypeGuess: MediaType.Unknown,
            FastFingerprint: string.Empty,
            PlanningStatus: IPhoneMediaPlanningStatus.Unknown,
            AccessStatus: IPhoneMediaAccessStatus.Readable,
            SourceObjectId: objectId,
            SourcePath: objectId,
            FileSize: size);

    private static IPhoneDeviceView ConnectedDevice()
        => new(
            DeviceId: "wpd-test-device",
            DisplayName: "Test iPhone",
            BackendKind: DeviceImportBackendKind.Wpd,
            AccessStatus: IPhoneDeviceAccessStatus.Connected,
            IsAccessible: false,
            LastSeenAtUtc: DateTimeOffset.UtcNow,
            UserMessage: IPhoneDeviceStatusMessages.GetUserMessage(IPhoneDeviceAccessStatus.Connected),
            RecommendedAction: IPhoneDeviceStatusMessages.GetRecommendedAction(IPhoneDeviceAccessStatus.Connected),
            StableDeviceHash: "abcdef1234567890");

    private static ImportOptions WithDestination(LibraryPaths paths, out string destination)
    {
        destination = TestLibraryFactory.CreateIPhoneDestination(paths);
        Directory.CreateDirectory(destination);
        return ImportOptions.Default with { DestinationFolderPath = destination };
    }

    private static async Task<string> CreateIPhoneSessionAsync(
        LibraryPaths paths,
        params (string Filename, string SourceObjectId)[] items)
    {
        var session = new ImportSession(
            Id: AssetId.New().Value,
            SourceType: ImportSourceType.IPhone.ToString(),
            Status: ImportSessionStatus.Pending,
            StartedAtUtc: DateTimeOffset.UtcNow,
            SourceName: "Test iPhone",
            SourcePath: "wpd-test-device",
            TotalFound: items.Length,
            ScanStatus: IPhoneMediaScanStatuses.Completed,
            ScanTerminationReason: IPhoneScanTerminationReasons.Exhausted,
            ScanBackend: "FakeWPD",
            IsActionable: true);
        await new ImportSessionRepository(paths).AddAsync(session);

        var itemRepository = new ImportSessionItemRepository(paths);
        foreach (var item in items)
        {
            await itemRepository.AddAsync(new ImportSessionItem(
                Id: AssetId.New().Value,
                SessionId: session.Id,
                SourceName: item.Filename,
                Status: ImportItemStatus.Pending,
                SourcePath: item.SourceObjectId,
                IsSelected: true,
                SelectedAtUtc: DateTimeOffset.UtcNow,
                PlanningStatus: IPhoneMediaPlanningStatus.New.ToString(),
                MediaType: MediaType.Photo.ToString(),
                AccessStatus: IPhoneMediaAccessStatus.Readable.ToString()));
        }

        return session.Id;
    }

    private sealed class FakeWpdPortableDeviceApi : IWpdPortableDeviceApi
    {
        private readonly List<WpdDeviceInfo> devices = [];
        private readonly Dictionary<string, IReadOnlyList<WpdObjectInfo>> objectsByDevice = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, byte[]> streams = new(StringComparer.OrdinalIgnoreCase);
        private WpdPortableDeviceException? listObjectsFailure;
        private string? traversalTerminationReason;
        private bool traversalDepthLimitReached;

        public FakeWpdPortableDeviceApi WithDevice(WpdDeviceInfo device)
        {
            devices.Add(device);
            return this;
        }

        public FakeWpdPortableDeviceApi WithObjects(string deviceId, IReadOnlyList<WpdObjectInfo> objects)
        {
            objectsByDevice[deviceId] = objects;
            return this;
        }

        public FakeWpdPortableDeviceApi WithListObjectsFailure(string code, string message)
        {
            listObjectsFailure = new WpdPortableDeviceException(code, message);
            return this;
        }

        public FakeWpdPortableDeviceApi WithTraversalTermination(string reason, bool depthLimitReached)
        {
            traversalTerminationReason = reason;
            traversalDepthLimitReached = depthLimitReached;
            return this;
        }

        public FakeWpdPortableDeviceApi WithBytes(string deviceId, string objectId, byte[] bytes)
        {
            streams[$"{deviceId}|{objectId}"] = bytes.ToArray();
            return this;
        }

        public Task<IReadOnlyList<WpdDeviceInfo>> ListDevicesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<WpdDeviceInfo>>(devices);

        public Task<WpdObjectTraversalResult> ListObjectsAsync(
            string deviceId,
            int maxDepth,
            int maxItems,
            CancellationToken cancellationToken = default)
        {
            if (listObjectsFailure is not null)
            {
                throw listObjectsFailure;
            }

            var source = objectsByDevice.TryGetValue(deviceId, out var entries)
                ? entries
                : Array.Empty<WpdObjectInfo>();
            var objects = maxItems > 0 ? source.Take(maxItems).ToArray() : source.ToArray();
            return Task.FromResult(new WpdObjectTraversalResult(
                objects,
                traversalTerminationReason ?? (maxItems > 0 && source.Count > maxItems
                    ? IPhoneScanTerminationReasons.ExplicitItemLimit
                    : IPhoneScanTerminationReasons.Exhausted),
                maxDepth,
                DepthLimitReached: traversalDepthLimitReached,
                maxItems > 0 ? maxItems : null));
        }

        public async Task<long> CopyObjectToFileAsync(
            string deviceId,
            string objectId,
            string destinationPath,
            long? expectedBytes = null,
            CancellationToken cancellationToken = default)
        {
            if (!streams.TryGetValue($"{deviceId}|{objectId}", out var bytes))
            {
                throw new WpdPortableDeviceException(DiagnosticEventCodes.IPhoneWpdDeviceDisconnected, "Fake stream disappeared.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            await File.WriteAllBytesAsync(destinationPath, bytes, cancellationToken);
            return bytes.LongLength;
        }
    }

    private sealed class FakeIPhoneDeviceDetector : IIPhoneDeviceDetector
    {
        private readonly IPhoneDetectionResult result;

        public FakeIPhoneDeviceDetector(IPhoneDetectionResult result)
        {
            this.result = result;
        }

        public Task<IPhoneDetectionResult> DetectAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(result);
    }

    private sealed class FakePortableDeviceEnumerator : IWindowsPortableDeviceEnumerator
    {
        private readonly IReadOnlyList<WindowsPortableDeviceInfo> devices;

        public FakePortableDeviceEnumerator(IReadOnlyList<WindowsPortableDeviceInfo> devices)
        {
            this.devices = devices;
        }

        public Task<IReadOnlyList<WindowsPortableDeviceInfo>> ListPortableDevicesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(devices);
    }
}
