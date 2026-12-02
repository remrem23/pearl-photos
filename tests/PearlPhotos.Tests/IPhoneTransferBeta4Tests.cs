using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T133 (a beta tester: 11 files, 1 copied, 10 failed; the file was on the phone and in the library): with Transfer to
/// Mac or PC set to Automatic the iPhone gives HEIC photos as JPEG converted while they are read, and the size of that
/// conversion changes between reads; after a reconnect a file may be listed in another folder; some originals are only in
/// iCloud (a read fault), some were deleted, and a busy iPhone sometimes hands over nothing. A pretend WPD source plays
/// each of these. Nothing real is read.
/// </summary>
public sealed class IPhoneTransferBeta4Tests
{
    private static readonly DateTimeOffset Taken = new(2024, 6, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_converted_photo_whose_size_changed_since_the_scan_is_copied()
    {
        var phone = new Phone();
        var jpeg = RealisticFakeIPhone.Jpeg(1, padding: 300);
        phone.Add("o1", "100APPLE", "IMG_2046.JPG", Taken, reportedSize: 9_999, delivered: jpeg);

        var result = await TransferAsync(phone, Candidate("o1", "100APPLE", "IMG_2046.JPG", size: 12_345));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(jpeg.LongLength, result.BytesWritten);
    }

    [Fact]
    public async Task A_file_the_iPhone_lists_in_another_folder_after_a_reconnect_is_found_there()
    {
        var phone = new Phone();
        phone.Add("o77", "101APPLE", "IMG_2046.JPG", Taken, reportedSize: 500, delivered: RealisticFakeIPhone.Jpeg(2, padding: 400));

        // Scanned as object o1 in 100APPLE; this connection numbers it o77 and files it in 101APPLE.
        var result = await TransferAsync(phone, Candidate("o1", "100APPLE", "IMG_2046.JPG", size: 500));

        Assert.True(result.Success, result.ErrorMessage);
    }

    [Fact]
    public async Task A_file_in_no_folder_of_the_iPhone_is_no_longer_on_it()
    {
        var phone = new Phone();
        phone.Add("o2", "100APPLE", "IMG_0001.JPG", Taken, reportedSize: 500, delivered: RealisticFakeIPhone.Jpeg(3));

        var result = await TransferAsync(phone, Candidate("o1", "100APPLE", "IMG_2046.JPG", size: 500));

        Assert.False(result.Success);
        Assert.Equal(IPhoneImportErrorCodes.NotOnIPhone, result.ErrorCode);
    }

    [Fact]
    public async Task A_folder_that_answers_nothing_never_makes_a_file_look_deleted()
    {
        var phone = new Phone { SilentFolder = "101APPLE" };
        phone.Add("o2", "101APPLE", "IMG_0001.JPG", Taken, reportedSize: 500, delivered: RealisticFakeIPhone.Jpeg(3));

        var result = await TransferAsync(phone, Candidate("o1", "100APPLE", "IMG_2046.JPG", size: 500));

        Assert.Equal(IPhoneImportErrorCodes.FileChangedOnIPhone, result.ErrorCode);
    }

    [Fact]
    public async Task An_original_the_iPhone_cannot_read_is_probably_only_in_iCloud()
    {
        var phone = new Phone();
        phone.Add("o1", "100APPLE", "IMG_2046.HEIC", Taken, reportedSize: 500, delivered: null);

        var result = await TransferAsync(phone, Candidate("o1", "100APPLE", "IMG_2046.HEIC", size: 500));

        Assert.Equal(IPhoneImportErrorCodes.PossiblyInICloud, result.ErrorCode);
    }

    [Fact]
    public async Task An_empty_copy_is_read_again_by_itself()
    {
        var phone = new Phone { EmptyCopies = 1 };
        var jpeg = RealisticFakeIPhone.Jpeg(4);
        phone.Add("o1", "100APPLE", "IMG_2046.JPG", Taken, reportedSize: jpeg.Length, delivered: jpeg);
        WpdIPhoneMediaTransferService.EmptyCopyPause = TimeSpan.Zero;

        var result = await TransferAsync(phone, Candidate("o1", "100APPLE", "IMG_2046.JPG", size: jpeg.Length));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(2, phone.CopyAttempts);
    }

    [Fact]
    public void The_library_knows_a_photo_by_name_and_date_whatever_its_size_and_in_its_other_form()
    {
        var prior = new IPhonePriorImports(
        [
            new IPhoneImportedItem("IMG_2046.HEIC", 2_000_000, Taken, null, "heic-asset"),
            new IPhoneImportedItem("IMG_2050.JPG", 1_000_000, Taken.AddMinutes(5), null, "jpeg-asset"),
        ]);

        // The JPEG conversion of an imported HEIC: the same photo.
        Assert.Equal("heic-asset", prior.FindOtherForm("IMG_2046.JPG", Taken.AddSeconds(1)));
        Assert.Null(prior.FindOtherForm("IMG_2046.JPG", Taken.AddMinutes(1)));
        Assert.Null(prior.FindOtherForm("IMG_2046.HEIC", Taken));
        // A conversion of another size than last time, same name and date: imported before.
        Assert.Equal("jpeg-asset", prior.Find("IMG_2050.JPG", 1_100_000, Taken.AddMinutes(5), null));
        Assert.Null(prior.Find("IMG_2050.JPG", 1_100_000, Taken.AddMinutes(9), null));
    }

    [Fact]
    public void Files_that_were_not_copied_are_told_one_line_for_each_reason()
    {
        IPhoneImportItemResult Item(string name, IPhoneImportItemStatus status, string? code)
            => new(name, name, MediaType.Photo, 100, status, ErrorCode: code);

        var lines = LibraryShellViewModel.DescribeIPhoneFailuresByReason(
        [
            Item("IMG_1.JPG", IPhoneImportItemStatus.Failed, IPhoneImportErrorCodes.FileChangedOnIPhone),
            Item("IMG_2.JPG", IPhoneImportItemStatus.Failed, IPhoneImportErrorCodes.FileChangedOnIPhone),
            Item("IMG_3.JPG", IPhoneImportItemStatus.Failed, IPhoneImportErrorCodes.FileChangedOnIPhone),
            Item("IMG_4.JPG", IPhoneImportItemStatus.Failed, IPhoneImportErrorCodes.FileChangedOnIPhone),
            Item("IMG_5.HEIC", IPhoneImportItemStatus.PossiblyInICloud, IPhoneImportErrorCodes.PossiblyInICloud),
            Item("IMG_6.JPG", IPhoneImportItemStatus.NotOnIPhone, IPhoneImportErrorCodes.NotOnIPhone),
            Item("IMG_7.JPG", IPhoneImportItemStatus.Imported, null),
        ]);

        Assert.Equal(2, lines.Count);
        Assert.Contains("IMG_1.JPG, IMG_2.JPG, IMG_3.JPG", lines[0], StringComparison.Ordinal);
        Assert.Contains("4", lines[0], StringComparison.Ordinal);
        Assert.Contains("IMG_5.HEIC", lines[1], StringComparison.Ordinal);
        Assert.DoesNotContain(lines, line => line.Contains("IMG_6", StringComparison.Ordinal));
    }

    private static async Task<IPhoneTransferResult> TransferAsync(Phone phone, IPhoneMediaCandidate candidate)
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            return await new WpdIPhoneMediaTransferService(phone).TransferToStagingAsync(paths, candidate, "session-1");
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    private static IPhoneMediaCandidate Candidate(string objectId, string folder, string name, long size)
        => new(
            CandidateId: "candidate-" + name,
            DeviceId: RealisticFakeIPhone.DeviceIdA,
            DeviceDisplayName: "Apple iPhone",
            OriginalFilename: name,
            Extension: Path.GetExtension(name).TrimStart('.'),
            MediaTypeGuess: MediaType.Photo,
            FastFingerprint: "",
            PlanningStatus: IPhoneMediaPlanningStatus.New,
            AccessStatus: IPhoneMediaAccessStatus.Readable,
            SourceObjectId: objectId,
            SourcePath: objectId,
            ParentPath: Phone.Root + "/" + folder,
            FileSize: size,
            CreatedAtUtc: Taken);

    /// <summary>A pretend iPhone: folders of files, read through one session that can also list every photo folder.</summary>
    private sealed class Phone : IWpdPortableDeviceApi, IWpdReadSession, IWpdScanSession
    {
        public const string Root = "Internal Storage/DCIM";

        private readonly List<(string ObjectId, string Folder, string Name, DateTimeOffset Created, long ReportedSize, byte[]? Delivered)> files = [];

        public string? SilentFolder { get; init; }

        public int EmptyCopies { get; set; }

        public int CopyAttempts { get; private set; }

        public void Add(string objectId, string folder, string name, DateTimeOffset created, long reportedSize, byte[]? delivered)
            => files.Add((objectId, folder, name, created, reportedSize, delivered));

        public Task<IReadOnlyList<WpdDeviceInfo>> ListDevicesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<WpdDeviceInfo>>([new WpdDeviceInfo(RealisticFakeIPhone.DeviceIdA, "Apple iPhone", "Apple Inc.")]);

        public Task<WpdObjectTraversalResult> ListObjectsAsync(string deviceId, int maxDepth, int maxItems, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<long> CopyObjectToFileAsync(string deviceId, string objectId, string destinationPath, long? expectedBytes = null, CancellationToken cancellationToken = default)
            => CopyObjectToFileAsync(objectId, destinationPath, expectedBytes, cancellationToken);

        public IWpdReadSession OpenReadSession(string deviceId) => this;

        public async Task<long> CopyObjectToFileAsync(string objectId, string destinationPath, long? expectedBytes = null, CancellationToken cancellationToken = default)
        {
            CopyAttempts++;
            var file = files.Single(entry => entry.ObjectId == objectId);
            if (file.Delivered is null)
            {
                // What the real WPD layer now says for a read fault (0x8007001E) while the iPhone is there.
                throw new WpdPortableDeviceException(IPhoneImportErrorCodes.PossiblyInICloud, "The iPhone could not read this original.");
            }

            var bytes = EmptyCopies-- > 0 ? [] : file.Delivered;
            await File.WriteAllBytesAsync(destinationPath, bytes, cancellationToken);
            return bytes.LongLength;
        }

        public Task<WpdObjectInfo> GetObjectInfoAsync(string objectId, CancellationToken cancellationToken = default)
            => Task.FromResult(files.FirstOrDefault(entry => entry.ObjectId == objectId) is { ObjectId: not null } file
                ? Info(file)
                : new WpdObjectInfo(RealisticFakeIPhone.DeviceIdA, objectId, null, "", IsReadable: false));

        public Task<IReadOnlyList<WpdObjectInfo>?> ListFolderAsync(string folderPath, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<WpdObjectInfo>?>(SilentFolder is not null && folderPath.EndsWith(SilentFolder, StringComparison.Ordinal)
                ? null
                : files.Where(file => Root + "/" + file.Folder == folderPath).Select(Info).ToList());

        public Task<IReadOnlyList<WpdPhotoFolder>> ListPhotoFoldersAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<WpdPhotoFolder>>(
                files.Select(file => file.Folder).Append("100APPLE").Distinct().Select(folder => new WpdPhotoFolder(Root + "/" + folder, "folder-" + folder)).ToList());

        public Task<IReadOnlyList<string>> ListIdsAsync(WpdPhotoFolder folder, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<WpdObjectInfo>> ReadObjectsAsync(WpdPhotoFolder folder, IReadOnlyList<string> ids, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public void Dispose()
        {
        }

        private static WpdObjectInfo Info((string ObjectId, string Folder, string Name, DateTimeOffset Created, long ReportedSize, byte[]? Delivered) file)
            => new(RealisticFakeIPhone.DeviceIdA, file.ObjectId, "folder-" + file.Folder, file.Name, file.Name, Root + "/" + file.Folder + "/" + file.Name, file.ReportedSize, file.Created, file.Created);
    }
}
