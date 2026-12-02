using System.IO;
using ImageMagick;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

/// <summary>
/// Design capture only: a pretend iPhone for the iPhone Import page, so its states can be captured without a phone.
/// The real scanner (with its planner) and the real import executor (Staging, verification, SHA-256, the duplicate
/// policy) run against it; only the device, its media list and the copy from the device are pretend. Its "photos" are
/// the capture library's own JPEGs (copied, never moved), a few changed by a few bytes so they are new to the library.
/// Nothing here can reach a real device.
/// </summary>
internal sealed class DesignCaptureIPhone : IIPhoneDeviceDetector, IWindowsIPhoneMediaEnumerator, IIPhoneMediaTransferService, IIPhoneThumbnailReader
{
    private readonly List<WindowsIPhoneMediaObject> media = [];
    private readonly Dictionary<string, string> files = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> failures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> thumbnails = new(StringComparer.Ordinal);

    /// <summary>How long reading one thumbnail takes (a phone answers in tens of milliseconds).</summary>
    public TimeSpan ThumbnailDelay { get; set; } = TimeSpan.FromMilliseconds(20);

    public enum Connection
    {
        None,
        Locked,
        Ready
    }

    public Connection State { get; set; } = Connection.None;

    /// <summary>The phone's name as Windows shows it (a long one with an emoji for the long names capture, T56).</summary>
    public string Name { get; set; } = "iPhone 15 Pro";

    /// <summary>A scan that stops early (the traversal's depth limit), for the incomplete-scan state.</summary>
    public bool Partial { get; set; }

    /// <summary>How long copying one item takes, so the import can be watched.</summary>
    public TimeSpan CopyDelay { get; set; } = TimeSpan.FromMilliseconds(40);

    public DesignCaptureIPhoneMediaScanner CreateScanner() => new(new WindowsIPhoneMediaScanner(this, this));

    /// <summary>
    /// The phone's media: <paramref name="count"/> items (one in nine a Live Photo's motion, one in thirteen a
    /// video) from the library's photos; the first <paramref name="known"/> are exact copies of photos already in the
    /// library. A few cannot be read (one only in iCloud), and a few fail when copied. <paramref name="dateOf"/> spreads
    /// the new items over days and months (the picker, T68); <paramref name="unreadableInICloud"/> makes the ones that
    /// can't be read stubs of iCloud originals.
    /// </summary>
    public void Load(
        IReadOnlyList<(string Path, string OriginalFilename, DateTimeOffset Date)> libraryPhotos,
        string workDirectory,
        int count,
        int known,
        Func<int, DateTimeOffset>? dateOf = null,
        bool unreadableInICloud = false)
    {
        media.Clear();
        files.Clear();
        failures.Clear();
        thumbnails.Clear();
        Directory.CreateDirectory(workDirectory);
        var taken = new DateTimeOffset(2026, 9, 14, 9, 30, 0, TimeSpan.Zero);
        for (var index = 0; index < count; index++)
        {
            var photo = libraryPhotos[index % libraryPhotos.Count];
            var number = 4101 + index;
            var isKnown = index < known;
            var name = isKnown ? photo.OriginalFilename : $"IMG_{number:0000}.JPG";
            var path = Copy(photo.Path, $"{index:000}-{name}", isKnown ? null : (byte)1);
            var size = new FileInfo(path).Length;
            var objectId = $"o{index}";
            var source = $"\\Internal Storage\\DCIM\\100APPLE\\{name}";
            files[source] = path;
            // The phone's own small picture; one in five is stored on its side with EXIF Orientation 6 (Pearl turns
            // it upright once). The unreadable ones have none.
            if (index % 41 != 40)
            {
                thumbnails[source] = Thumbnail(photo.Path, sideways: index % 5 == 2);
            }

            // Exact copies keep the library photo's name, size and date, so the scan plans them as likely existing.
            var date = isKnown ? photo.Date : dateOf?.Invoke(index) ?? taken.AddMinutes(-index * 7);
            media.Add(new WindowsIPhoneMediaObject(
                objectId,
                name,
                SourcePath: source,
                ParentPath: "\\Internal Storage\\DCIM\\100APPLE",
                FileSize: size,
                CreatedAtUtc: date,
                ModifiedAtUtc: date,
                IsAccessible: index % 41 != 40,
                IsICloudOnlyPossible: index % 53 == 52 || (unreadableInICloud && index % 41 == 40)));

            // Live Photos: the motion part next to its still, under the same name.
            if (!isKnown && index % 9 == 3)
            {
                var motion = $"IMG_{number:0000}.MOV";
                var motionSource = $"\\Internal Storage\\DCIM\\100APPLE\\{motion}";
                files[motionSource] = Copy(photo.Path, $"{index:000}-{motion}", 2);
                media.Add(new WindowsIPhoneMediaObject($"m{index}", motion, motionSource, "\\Internal Storage\\DCIM\\100APPLE", size, date, date));
            }
            else if (!isKnown && index % 13 == 6)
            {
                var video = $"IMG_{number + 5000:0000}.MOV";
                var videoSource = $"\\Internal Storage\\DCIM\\100APPLE\\{video}";
                files[videoSource] = Copy(photo.Path, $"{index:000}-{video}", 3);
                // Every other video has a frame as its thumbnail; the others show the video placeholder.
                if (index % 26 == 6)
                {
                    thumbnails[videoSource] = Thumbnail(photo.Path, sideways: false);
                }
                media.Add(new WindowsIPhoneMediaObject($"v{index}", video, videoSource, "\\Internal Storage\\DCIM\\100APPLE", size * 6, date, date,
                    DurationMs: 4_000 + index * 9_973 % 150_000));
            }

            if (!isKnown && index % 17 == 8)
            {
                failures[source] = index % 34 == 8 ? IPhoneImportErrorCodes.PossiblyInICloud : IPhoneImportErrorCodes.TransferFailed;
            }

            // A copy of a library photo; with a mark, a few bytes after the picture's end make it a new file (it
            // still opens).
            string Copy(string from, string fileName, byte? mark)
            {
                var target = Path.Combine(workDirectory, fileName);
                File.Copy(from, target, overwrite: true);
                if (mark is { } value)
                {
                    using var stream = new FileStream(target, FileMode.Append);
                    stream.Write([0, (byte)index, (byte)(index >> 8), value]);
                }

                return target;
            }
        }
    }

    /// <summary>
    /// A large camera roll (the picker at scale, T68): <paramref name="count"/> photos, one every 17 minutes back from
    /// now, every ninth with its Live Photo motion, every thirteenth a video. Nothing is copied to disk: each item is a
    /// library photo (with its thumbnail made once); nothing is imported from it.
    /// </summary>
    public void LoadLarge(IReadOnlyList<(string Path, string OriginalFilename, DateTimeOffset Date)> libraryPhotos, int count)
    {
        media.Clear();
        files.Clear();
        failures.Clear();
        thumbnails.Clear();
        var made = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var start = DateTimeOffset.Now;
        for (var index = 0; index < count; index++)
        {
            var photo = libraryPhotos[index % libraryPhotos.Count];
            var folder = $"\\Internal Storage\\DCIM\\{100 + index / 1000}APPLE";
            var name = $"IMG_{index % 9999 + 1:0000}.JPG";
            var source = $"{folder}\\{name}";
            var date = start.AddMinutes(-17 * index);
            var size = 1_800_000 + index % 7 * 310_000;
            files[source] = photo.Path;
            if (!made.TryGetValue(photo.Path, out var thumbnail))
            {
                made[photo.Path] = thumbnail = Thumbnail(photo.Path, sideways: false);
            }

            thumbnails[source] = thumbnail;
            media.Add(new WindowsIPhoneMediaObject($"o{index}", name, source, folder, size, date, date));
            if (index % 9 == 3)
            {
                var motion = name.Replace(".JPG", ".MOV", StringComparison.Ordinal);
                media.Add(new WindowsIPhoneMediaObject($"m{index}", motion, $"{folder}\\{motion}", folder, size / 2, date, date));
            }
            else if (index % 13 == 6)
            {
                var video = $"IMG_{(index + 5000) % 9999 + 1:0000}.MOV";
                media.Add(new WindowsIPhoneMediaObject($"v{index}", video, $"{folder}\\{video}", folder, size * 9, date, date, DurationMs: 3_000 + index % 140 * 1_000));
            }
        }
    }

    /// <summary>A 160 px JPEG of the photo, like the thumbnails an iPhone keeps.</summary>
    private static byte[] Thumbnail(string photoPath, bool sideways)
    {
        using var image = new MagickImage(photoPath);
        image.AutoOrient();
        image.Thumbnail(160, 160);
        image.Strip();
        if (sideways)
        {
            // Stored turned a quarter to the left, with the EXIF that says to turn it right.
            image.Rotate(-90);
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Orientation, (ushort)6);
            image.SetProfile(exif);
            image.Orientation = OrientationType.RightTop;
        }

        image.Quality = 85;
        return image.ToByteArray(MagickFormat.Jpeg);
    }

    public Task<IIPhoneThumbnailSession?> OpenAsync(string? deviceKey, string? deviceName, CancellationToken cancellationToken = default)
        => Task.FromResult<IIPhoneThumbnailSession?>(State == Connection.Ready ? new ThumbnailSession(this) : null);

    private sealed class ThumbnailSession(DesignCaptureIPhone phone) : IIPhoneThumbnailSession
    {
        public byte[]? Read(string objectId, int maxBytes, CancellationToken cancellationToken = default)
        {
            Thread.Sleep(phone.ThumbnailDelay);
            cancellationToken.ThrowIfCancellationRequested();
            return phone.thumbnails.TryGetValue(objectId, out var bytes) && bytes.Length <= maxBytes ? bytes : null;
        }

        public void Dispose()
        {
        }
    }

    public Task<IPhoneDetectionResult> DetectAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<IPhoneDeviceView> devices = State switch
        {
            Connection.None => [],
            Connection.Locked => [Device(IPhoneDeviceAccessStatus.Locked)],
            _ => [Device(IPhoneDeviceAccessStatus.Accessible)]
        };
        return Task.FromResult(new IPhoneDetectionResult(DateTimeOffset.UtcNow, devices, []));
    }

    private IPhoneDeviceView Device(IPhoneDeviceAccessStatus status)
        => new(
            DeviceId: "design-capture-iphone",
            DisplayName: Name,
            BackendKind: DeviceImportBackendKind.Wpd,
            AccessStatus: status,
            IsAccessible: status == IPhoneDeviceAccessStatus.Accessible,
            LastSeenAtUtc: DateTimeOffset.UtcNow,
            UserMessage: IPhoneDeviceStatusMessages.GetUserMessage(status),
            RecommendedAction: IPhoneDeviceStatusMessages.GetRecommendedAction(status),
            Model: "iPhone 15 Pro",
            Manufacturer: "Apple",
            StableDeviceHash: "design-capture");

    public Task<WindowsIPhoneMediaEnumerationResult> ListMediaObjectsAsync(IPhoneDeviceView device, CancellationToken cancellationToken = default)
        => Task.FromResult(new WindowsIPhoneMediaEnumerationResult(
            IsAvailable: true,
            Objects: [.. media],
            BackendName: "DesignCapture",
            ScanStatus: Partial ? IPhoneMediaScanStatuses.Partial : IPhoneMediaScanStatuses.Completed,
            ObjectsVisited: media.Count + 4,
            FoldersVisited: 4,
            TerminationReason: Partial ? IPhoneScanTerminationReasons.DepthLimit : IPhoneScanTerminationReasons.Exhausted,
            DepthLimitReached: Partial));

    public async Task<IPhoneTransferResult> TransferToStagingAsync(
        LibraryPaths libraryPaths,
        IPhoneMediaCandidate candidate,
        string importSessionId,
        CancellationToken cancellationToken = default)
    {
        var started = DateTimeOffset.UtcNow;
        await Task.Delay(CopyDelay, cancellationToken).ConfigureAwait(false);
        if (candidate.SourcePath is null || !files.TryGetValue(candidate.SourcePath, out var path))
        {
            return Failed(IPhoneImportErrorCodes.SourceUnavailable, "The item is no longer on the iPhone.");
        }

        if (failures.TryGetValue(candidate.SourcePath, out var code))
        {
            return Failed(code, code == IPhoneImportErrorCodes.PossiblyInICloud
                ? "The original is not on the iPhone (it may be kept only in iCloud)."
                : "The copy from the iPhone was interrupted.");
        }

        var stagingPath = new StagingPathService().GetCandidateStagingPath(libraryPaths, importSessionId, candidate.CandidateId, candidate.OriginalFilename);
        Directory.CreateDirectory(Path.GetDirectoryName(stagingPath)!);
        File.Copy(path, stagingPath, overwrite: true);
        var size = new FileInfo(stagingPath).Length;
        return new IPhoneTransferResult(candidate.CandidateId, true, stagingPath, size, size, started, DateTimeOffset.UtcNow);

        IPhoneTransferResult Failed(string errorCode, string message)
            => new(candidate.CandidateId, false, null, null, 0, started, DateTimeOffset.UtcNow, errorCode, message);
    }
}

/// <summary>The real scanner over the pretend phone, with a pause so the scanning state can be captured.</summary>
internal sealed class DesignCaptureIPhoneMediaScanner(IIPhoneMediaScanner inner) : IIPhoneMediaScanner
{
    /// <summary>While set, a scan waits here (the capture saves the scanning state, then releases it).</summary>
    public TaskCompletionSource? Hold { get; set; }

    /// <summary>When set, the scan fails as a helper that crashed would (the scan-failed state).</summary>
    public bool Fail { get; set; }

    public Task<IPhoneMediaScanResult> ScanAsync(LibraryPaths libraryPaths, IPhoneDeviceView device, CancellationToken cancellationToken = default)
        => inner.ScanAsync(libraryPaths, device, cancellationToken);

    public async Task<IPhoneMediaScanResult> ScanFirstAvailableAsync(LibraryPaths libraryPaths, CancellationToken cancellationToken = default)
    {
        if (Hold is { } hold)
        {
            await hold.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        if (Fail)
        {
            throw new IOException("The iPhone stopped answering while Pearl was looking at it.");
        }

        return await inner.ScanFirstAvailableAsync(libraryPaths, cancellationToken).ConfigureAwait(false);
    }
}
