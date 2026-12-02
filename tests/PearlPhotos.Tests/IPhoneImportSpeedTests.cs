using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using Xunit.Abstractions;

namespace PearlPhotos.Tests;

/// <summary>
/// How fast an import from an iPhone goes (T71). The iPhone XS session measured about 29 MB/s on a large video, against
/// about 50 MB/s for Explorer, and about 0.13 s per file beyond the bytes: the device was looked up and opened again for
/// every file, and each chunk was read and then written in turn. The fake iPhone here charges what the real one does for
/// an open, a device lookup and the bytes in each direction; the real scanner, transfer service and executor run on it.
/// </summary>
[Trait("Category", "Slow")]
public sealed class IPhoneImportSpeedTests(ITestOutputHelper output)
{
    private const double DeviceBytesPerSecond = 40e6;
    private const double DiskBytesPerSecond = 40e6;

    [Fact]
    public async Task An_import_opens_the_iphone_once_and_not_for_every_file()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(30);

        var (scanner, _) = phone.Pipeline();
        await scanner.ScanFirstAvailableAsync(library.Paths);
        Assert.Equal(1, phone.Opens);

        var (_, result) = await phone.ScanAndImportAsync(library.Paths, library.Destination);

        Assert.Equal(30, result.ImportedCount);
        // One open for the second scan, one for the whole import.
        Assert.Equal(3, phone.Opens);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public async Task The_device_is_read_while_the_disk_writes()
    {
        // 20 chunks, 40 ms to read each and 40 ms to write each: one after the other at least 1.6 s, side by side about
        // 0.9 s (a little more with the timer's 15 ms steps). Waiting is what costs here, not the processor, so a machine busy with other tests doesn't change it.
        var reads = 0;
        var load = MachineLoad.Start();
        var clock = Stopwatch.StartNew();

        await WpdStreamCopy.CopyAsync(
            buffer =>
            {
                Thread.Sleep(40);
                return ++reads <= 20 ? buffer.Length : 0;
            },
            new SlowStream(Stream.Null) { WriteDelay = TimeSpan.FromMilliseconds(40) },
            chunkSize: 1024,
            CancellationToken.None);

        Assert.True(clock.ElapsedMilliseconds < 1300, $"{clock.ElapsedMilliseconds} ms. {load.Describe()}");
    }

    /// <summary>The numbers for the report: a large video through the whole pipeline (before T71: 16.8 MB/s here).</summary>
    [Fact]
    public async Task A_large_video_is_timed()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = SlowPhone();
        phone.Add("100APPLE", "IMG_0100.MOV", Movie(24 * 1024 * 1024, seed: 1), new DateTimeOffset(2024, 5, 1, 10, 0, 0, TimeSpan.Zero));

        var (seconds, opens, _) = await TimedImportAsync(library, phone);

        output.WriteLine($"Large video: {seconds:0.00} s, {24 * 1024 * 1024 / seconds / 1e6:0.0} MB/s (device {DeviceBytesPerSecond / 1e6:0} MB/s, disk {DiskBytesPerSecond / 1e6:0} MB/s)");
        Assert.Equal(1, opens);
    }

    /// <summary>
    /// Small files: one lookup and one open for all 40 (before T71: 40 of each), and the time beyond the bytes for the
    /// report (before: 131 ms a file here; after: about 27 ms on a quiet machine).
    /// </summary>
    [Fact]
    public async Task Small_files_share_one_lookup_and_one_open()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = SlowPhone();
        phone.AddPhotos(40);
        var bytes = phone.Items.Sum(item => item.Bytes.LongLength);

        var (seconds, opens, lookups) = await TimedImportAsync(library, phone);

        var perFile = (seconds - bytes / DeviceBytesPerSecond) / 40;
        output.WriteLine($"40 small files: {seconds:0.00} s, {perFile * 1000:0} ms per file beyond the bytes (an open costs {phone.OpenCost.TotalMilliseconds:0} ms, a lookup {phone.ListCost.TotalMilliseconds:0} ms)");
        Assert.Equal(1, opens);
        Assert.Equal(1, lookups);
    }

    [Fact]
    public async Task A_cable_pulled_in_the_middle_of_a_file_stops_once_and_leaves_no_part_of_it()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(6);
        phone.CableGoesDuringCopy = 4;

        var (_, result) = await phone.ScanAndImportAsync(library.Paths, library.Destination);

        Assert.True(result.Stopped);
        Assert.Equal(IPhoneImportStopReasons.DeviceDisconnected, result.StopReason);
        Assert.Equal(3, result.ImportedCount);
        Assert.Equal(3, result.NotStartedCount);
        Assert.Equal("iPhone import stopped: 3 copied, 3 left on the iPhone.", result.UserMessage);
        // Only the three whole files: nothing of the fourth in the destination or in Staging.
        var copied = Directory.GetFiles(library.Destination);
        Assert.Equal(3, copied.Length);
        Assert.All(copied, path => Assert.Equal(phone.Items.Single(item => item.Name == Path.GetFileName(path)).Bytes, File.ReadAllBytes(path)));
        Assert.Empty(Directory.EnumerateFiles(library.Paths.Staging, "*", SearchOption.AllDirectories));

        // Plugged in again: "Continue" brings the other three, and nothing twice.
        phone.Connected = true;
        phone.CableGoesDuringCopy = null;
        var (_, resumed) = await phone.ScanAndImportAsync(library.Paths, library.Destination);
        Assert.Equal(3, resumed.ImportedCount);
        Assert.Equal(6, Directory.GetFiles(library.Destination).Length);
    }

    [Fact]
    public async Task Another_iphone_plugged_in_during_an_import_is_noticed_and_nothing_is_read_from_it()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(6);
        phone.SwapAfterCopies = 2;

        var (_, result) = await phone.ScanAndImportAsync(library.Paths, library.Destination);

        Assert.True(result.Stopped);
        Assert.Equal(IPhoneImportStopReasons.DeviceChanged, result.StopReason);
        Assert.Equal(2, result.ImportedCount);
        Assert.Equal(["IMG_0001.JPG", "IMG_0002.JPG"], phone.Read.Order());
    }

    [Fact]
    public async Task The_copy_keeps_a_few_chunks_in_memory_whatever_the_size()
    {
        var file = new byte[40 * 1024 + 123];
        new Random(5).NextBytes(file);
        var buffers = new HashSet<byte[]>(ReferenceEqualityComparer.Instance);
        var offset = 0;
        using var destination = new MemoryStream();

        var copied = await WpdStreamCopy.CopyAsync(
            buffer =>
            {
                buffers.Add(buffer);
                var count = Math.Min(buffer.Length, file.Length - offset);
                Array.Copy(file, offset, buffer, 0, count);
                offset += count;
                return count;
            },
            new SlowStream(destination),
            chunkSize: 1024,
            CancellationToken.None);

        Assert.Equal(file.Length, copied);
        Assert.Equal(file, destination.ToArray());
        // 41 chunks went through 4 buffers.
        Assert.True(buffers.Count <= 4, $"{buffers.Count} buffers");
    }

    [Fact]
    public async Task A_failed_read_ends_the_copy_with_that_failure_and_nothing_is_written_after()
    {
        var reads = 0;
        var destination = new SlowStream(new MemoryStream());

        var failure = await Assert.ThrowsAsync<WpdPortableDeviceException>(() => WpdStreamCopy.CopyAsync(
            buffer => ++reads < 3 ? buffer.Length : throw new WpdPortableDeviceException(Core.DiagnosticEventCodes.IPhoneWpdDeviceDisconnected, "gone"),
            destination,
            chunkSize: 1024,
            CancellationToken.None));

        Assert.Equal("gone", failure.Message);
        var written = destination.Writes;
        await Task.Delay(100);
        Assert.Equal(written, destination.Writes);
    }

    [Fact]
    public async Task A_failed_write_ends_the_copy_with_that_failure_and_the_device_is_not_read_on()
    {
        var reads = 0;
        var destination = new SlowStream(new MemoryStream()) { FailAtWrite = 2 };

        await Assert.ThrowsAsync<IOException>(() => WpdStreamCopy.CopyAsync(
            buffer => ++reads < 1000 ? buffer.Length : 0,
            destination,
            chunkSize: 1024,
            CancellationToken.None));

        // At most the chunks read ahead of the disk.
        Assert.True(reads <= 8, $"{reads} reads");
    }

    /// <summary>A disk that takes a moment per write, and can fail.</summary>
    private sealed class SlowStream(Stream inner) : Stream
    {
        public int Writes { get; private set; }

        public int? FailAtWrite { get; init; }

        public TimeSpan WriteDelay { get; init; } = TimeSpan.FromMilliseconds(2);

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
            await Task.Delay(WriteDelay, cancellationToken);
            Writes++;
            if (Writes == FailAtWrite)
            {
                throw new IOException("There is not enough space on the disk.");
            }

            await inner.WriteAsync(buffer, cancellationToken);
        }

        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>An iPhone whose open, device lookup and bytes cost about what the iPhone XS's did.</summary>
    private static RealisticFakeIPhone SlowPhone()
        => new()
        {
            OpenCost = TimeSpan.FromMilliseconds(40),
            ListCost = TimeSpan.FromMilliseconds(15),
            ReadBytesPerSecond = DeviceBytesPerSecond,
            WriteBytesPerSecond = DiskBytesPerSecond
        };

    /// <summary>Scans, then times the import of everything on the phone, and counts the opens and lookups it took.</summary>
    private static async Task<(double Seconds, int Opens, int Lookups)> TimedImportAsync(IPhoneCampaignStageATests.TestLibrary library, RealisticFakeIPhone phone)
    {
        var (scanner, executor) = phone.Pipeline();
        var scan = await scanner.ScanFirstAvailableAsync(library.Paths);
        var chosen = scan.Candidates.Select(candidate => candidate.CandidateId).ToArray();
        await new ImportSessionItemRepository(library.Paths).SetSelectionAsync(scan.ImportSessionId!, chosen, selected: true);
        var options = ImportOptions.Default with { DestinationFolderPath = library.Destination };
        var (opensBefore, lookupsBefore) = (phone.Opens, phone.Lookups);
        var clock = Stopwatch.StartNew();
        var result = await executor.ExecuteAsync(library.Paths, new IPhoneImportRequest(
            scan.ImportSessionId!, chosen, options, ConfirmedDestinationFolderPath: library.Destination, ConfirmedSkipExactDuplicates: true));
        clock.Stop();
        Assert.Equal(chosen.Length, result.ImportedCount);
        return (clock.Elapsed.TotalSeconds, phone.Opens - opensBefore, phone.Lookups - lookupsBefore);
    }

    /// <summary>A QuickTime file of <paramref name="size"/> bytes: an ftyp box and one mdat box filled from the seed.</summary>
    internal static byte[] Movie(int size, int seed)
    {
        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        BinaryPrimitives.WriteUInt32BigEndian(bytes, 20);
        Encoding.ASCII.GetBytes("ftypqt  \0\0\0\0qt  ").CopyTo(bytes, 4);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), (uint)(size - 20));
        Encoding.ASCII.GetBytes("mdat").CopyTo(bytes, 24);
        return bytes;
    }
}
