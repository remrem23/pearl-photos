using PearlPhotos.Import;

namespace PearlPhotos.Tests;

/// <summary>
/// The scan timing diagnostic (T73a): its numbers per object and folder, the "newest month first" estimate, and the
/// comparison of two runs by hashed identities. The device part runs only on a real iPhone; the lists it hands to WPD
/// are checked against Windows' own collection objects.
/// </summary>
public sealed class IPhoneScanTimingTests
{
    [Fact]
    public void The_summary_gives_each_step_per_object_and_per_folder()
    {
        var text = IPhoneScanTimingSummary.Format(Report(), lookupMs: 12);

        Assert.Contains("Open it read-only: 40 ms", text, StringComparison.Ordinal);
        Assert.Contains("First read of each object: every property, one object at a time (as the scanner does)", text, StringComparison.Ordinal);
        Assert.Contains("First read of each object: only the name and kind (3 properties)",
            IPhoneScanTimingSummary.Format(Report() with { FirstRead = WpdFirstRead.NameOnly }, lookupMs: 12), StringComparison.Ordinal);
        Assert.Contains("First scan: 1003 objects (1000 files, 4 folders incl. the device) in 3000 ms", text, StringComparison.Ordinal);
        Assert.Contains("listing ids, one at a time: 500 ms", text, StringComparison.Ordinal);
        Assert.Contains("only the 8 a scan needs", text, StringComparison.Ordinal);
        Assert.Contains("bulk: not offered", text, StringComparison.Ordinal);
        Assert.Contains("found 50, the same object as scanned 50", text, StringComparison.Ordinal);
        Assert.Contains("Newest photo folder first (202501__, 600 files)", text, StringComparison.Ordinal);
        Assert.Contains("WPD_OBJECT_DATE_MODIFIED=2025-01-26", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Newest_first_costs_the_way_down_and_the_newest_folder_only()
    {
        var newest = IPhoneScanTimingSummary.NewestFirst(Report());

        Assert.NotNull(newest);
        Assert.Equal("202501__", newest.Value.Name);
        // Device 5 + 5, storage 10 + 20, then 202501__ 300 + 900; not 202409__.
        Assert.Equal(1240, newest.Value.Ms, precision: 3);
    }

    [Theory]
    [InlineData(new[] { "Internal Storage", "202409__", "202501__", "202410__" }, "202501__")]
    [InlineData(new[] { "Internal Storage", "DCIM", "100APPLE", "101APPLE" }, "101APPLE")]
    [InlineData(new[] { "Internal Storage", "DCIM" }, null)]
    public void The_newest_photo_folder_is_the_last_month_or_the_last_apple_folder(string[] names, string? expected)
        => Assert.Equal(expected, WpdPortableDeviceApi.NewestPhotoFolder(names.Select(name => (name, name)))?.Name);

    [Fact]
    public void Two_runs_are_compared_by_persistent_id_without_names()
    {
        var created = new DateTimeOffset(2025, 1, 18, 0, 56, 0, TimeSpan.Zero);
        IReadOnlyList<WpdObjectIdentity> before =
        [
            new("o1", "p1", "n1", 10, created, "202501__"),
            new("o2", "p2", "n2", 20, created, "202501__"),
            new("o3", "p3", "n3", 30, created, "202501__")
        ];
        var lines = IPhoneScanTimingSummary.IdentityLines(before).ToList();
        Assert.Equal(before, IPhoneScanTimingSummary.ParseIdentityLines(lines));

        // Reconnected: new object ids, the same persistent ids; one file came back under another persistent id.
        IReadOnlyList<WpdObjectIdentity> after =
        [
            new("o7", "p1", "n1", 10, created, "202501__"),
            new("o2", "p2", "n2", 20, created, "202501__"),
            new("o9", "p9", "n3", 30, created, "202501__")
        ];
        var comparison = IPhoneScanTimingSummary.Compare(before, IPhoneScanTimingSummary.ParseIdentityLines(IPhoneScanTimingSummary.IdentityLines(after)));

        Assert.Equal(new IPhoneScanTimingSummary.Comparison(3, 3, 2, 1, 2, 1), comparison);
    }

    [Fact]
    public void The_lists_pearl_hands_to_wpd_hold_what_was_put_in()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var ids = new[] { "o1D7", "{8F0C2B17-1D5E-4C8B-9E0A-3F1B5A7C9D2E}", "" };
        var collection = WpdPortableDeviceApi.CreateStringCollection(ids);
        try
        {
            Assert.Equal(ids, WpdPortableDeviceApi.ReadStringCollection(collection));
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(collection);
        }

        var keys = WpdPortableDeviceApi.CreateKeyCollection(WpdPortableDeviceApi.ScanKeys);
        try
        {
            var count = 0u;
            Assert.Equal(0, keys.GetCount(ref count));
            Assert.Equal((uint)WpdPortableDeviceApi.ScanKeys.Count, count);
            var key = default(WpdPropertyKey);
            Assert.Equal(0, keys.GetAt(7, ref key));
            Assert.Equal(WpdConstants.ObjectPersistentUniqueId.PropertyId, key.PropertyId);
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(keys);
        }
    }

    [Fact]
    public void The_bulk_callback_can_be_called_from_com_and_tells_when_it_ended()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // WPD calls back on its own thread through a COM interface: the callback must be reachable that way.
        var callback = new WpdPortableDeviceApi.BulkCallback();
        var pointer = System.Runtime.InteropServices.Marshal.GetComInterfaceForObject(callback, typeof(IPortableDevicePropertiesBulkCallback));
        try
        {
            var throughCom = (IPortableDevicePropertiesBulkCallback)System.Runtime.InteropServices.Marshal.GetObjectForIUnknown(pointer);
            var context = Guid.NewGuid();
            Assert.Equal(0, throughCom.OnStart(ref context));
            Assert.Equal(0, throughCom.OnEnd(ref context, 0));
            Assert.True(callback.Done.IsSet);
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.Release(pointer);
        }
    }

    private static WpdScanTimingReport Report()
        => new(
            OpenMs: 40,
            FirstScan: new WpdScanTimingPass(Objects: 1003, Files: 1000, Folders: 4, EnumerateMs: 500, PropertiesMs: 2500, TotalMs: 3000),
            IdsOnlyOneAtATimeMs: 400,
            IdsOnlyBatchedMs: 60,
            BatchSize: 256,
            Properties: new WpdPropertyReadTiming(100, 300, 120, BulkAvailable: false, null, null, null, null, null, "The device does not offer bulk property reads."),
            PersistentIdLookup: new WpdPersistentIdLookupTiming(50, 30, 50, 50, null),
            Folders:
            [
                new WpdFolderTiming("Device", null, 0, 1, 0, 5, 5, []),
                new WpdFolderTiming("Internal Storage", "Device", 1, 2, 0, 10, 20, []),
                new WpdFolderTiming("202501__", "Internal Storage", 2, 600, 600, 300, 900, [new WpdPropertyDump("WPD_OBJECT_DATE_MODIFIED", "VT_DATE", "2025-01-26 21:15:05 (wall clock)")]),
                new WpdFolderTiming("202409__", "Internal Storage", 2, 400, 400, 185, 1575, [])
            ],
            Files: []);
}
