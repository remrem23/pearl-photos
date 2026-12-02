using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using ImageMagick;

namespace PearlPhotos.Media;

/// <summary>Live Photo evidence found in a still image (JPEG/HEIC).</summary>
public sealed record StillLivePhotoEvidence(
    string? ContentIdentifier,
    string? Make,
    string? Model,
    DateTime? CaptureLocal,
    TimeSpan? CaptureOffset,
    IReadOnlyList<string> AppleMakerNoteTags,
    string? ReadError)
{
    public DateTimeOffset? CaptureUtc => CaptureLocal is { } local && CaptureOffset is { } offset
        ? CaptureDates.ToUtc(local, offset)
        : null;
}

/// <summary>Live Photo evidence found in a QuickTime movie (MOV).</summary>
public sealed record MotionLivePhotoEvidence(
    string? ContentIdentifier,
    bool HasStillImageTime,
    bool HasLivePhotoInfo,
    string? Make,
    string? Model,
    DateTimeOffset? CreationDate,
    DateTime? CreationDateUtcFromHeader,
    long? DurationMs,
    IReadOnlyList<string> MetadataKeys,
    string? ReadError,
    double? Latitude = null,
    double? Longitude = null)
{
    /// <summary>
    /// The movie carries Apple markers that only Live Photo motion resources have: the still-image-time marker or
    /// a QuickTime content identifier. <see cref="HasLivePhotoInfo"/> is not one of them: iPhones write
    /// <c>com.apple.quicktime.live-photo-info</c> into regular videos too.
    /// </summary>
    public bool LooksLikeLivePhotoMotion => HasStillImageTime || ContentIdentifier is not null;
}

/// <summary>
/// Reads the metadata Apple uses to tie the two resources of a Live Photo together, without ExifTool:
/// the ContentIdentifier in the Apple MakerNote of the still (tag 0x0011) and
/// <c>com.apple.quicktime.content.identifier</c> in the movie's <c>moov/meta</c> keys. Files are only read.
/// </summary>
public static class AppleLivePhotoMetadataReader
{
    private const string ContentIdentifierKey = "com.apple.quicktime.content.identifier";
    private const string StillImageTimeKey = "com.apple.quicktime.still-image-time";
    private const string LivePhotoInfoKey = "com.apple.quicktime.live-photo-info";
    private const string CreationDateKey = "com.apple.quicktime.creationdate";
    private const string MakeKey = "com.apple.quicktime.make";
    private const string ModelKey = "com.apple.quicktime.model";

    /// <summary>T200: where an iPhone video was taken (ISO 6709 text).</summary>
    private const string LocationKey = "com.apple.quicktime.location.ISO6709";
    private const long MaxMoovBytes = 64L * 1024 * 1024;

    private static readonly Dictionary<int, string> AppleMakerNoteTagNames = new()
    {
        [0x0008] = "AccelerationVector",
        [0x000A] = "HDRImageType",
        [0x000B] = "BurstUUID",
        [0x0011] = "ContentIdentifier",
        [0x0014] = "ImageCaptureType",
        [0x0015] = "ImageUniqueID",
        [0x0017] = "LivePhotoVideoIndex",
        [0x0019] = "ImageProcessingFlags",
        [0x001F] = "PhotosAppFeatureFlags",
        [0x002B] = "PhotoIdentifier"
    };

    public static StillLivePhotoEvidence ReadStill(string path)
        => ReadStill(
            image =>
            {
                if (MagickGuard.SettingsForFile(path) is { } settings)
                {
                    image.Ping(path, settings);
                }
            },
            () => FindAppleMakerNote(path));

    /// <summary>
    /// The same evidence from the whole file already in memory (T96: the import pass reads each photo once, and the
    /// Live Photo pass then finds this evidence stored instead of opening the file again).
    /// </summary>
    public static StillLivePhotoEvidence ReadStill(byte[] sourceBytes, string extension)
        => ReadStill(
            image =>
            {
                if (MagickGuard.SettingsFor(sourceBytes, extension) is { } settings)
                {
                    image.Ping(sourceBytes, settings);
                }
            },
            () =>
            {
                using var stream = new MemoryStream(sourceBytes, writable: false);
                return FindAppleMakerNote(stream);
            });

    private static StillLivePhotoEvidence ReadStill(Action<MagickImage> ping, Func<byte[]?> findAppleMakerNote)
    {
        try
        {
            MagickGuard.EnsureInitialized();
            using var image = new MagickImage();
            // T85: only a photo's own decoder reads it; other content is read as a photo without EXIF.
            ping(image);

            var exif = image.Width == 0 ? null : image.GetExifProfile();
            if (exif is null)
            {
                var rawNote = findAppleMakerNote();
                var rawId = rawNote is null
                    ? null
                    : ReadAppleMakerNote(rawNote).Where(entry => entry.Tag == 0x0011).Select(entry => entry.Value).FirstOrDefault();
                return new StillLivePhotoEvidence(
                    string.IsNullOrWhiteSpace(rawId) ? null : NormalizeIdentifier(rawId), null, null, null, null,
                    rawNote is null ? [] : ["MakerNote found without EXIF profile"], null);
            }

            var make = exif.GetValue(ExifTag.Make)?.Value?.Trim();
            var model = exif.GetValue(ExifTag.Model)?.Value?.Trim();
            var dateText = exif.GetValue(ExifTag.DateTimeOriginal)?.Value ?? exif.GetValue(ExifTag.DateTime)?.Value;
            var offsetText = exif.GetValue(ExifTag.OffsetTimeOriginal)?.Value ?? exif.GetValue(ExifTag.OffsetTime)?.Value;
            var captureLocal = ParseExifDate(dateText);
            var captureOffset = ParseOffset(offsetText);

            // HEIC keeps EXIF in a separate item that some decoder builds do not surface; the Apple MakerNote is
            // stored contiguously with its own relative offsets, so it can also be found directly in the file.
            var makerNote = exif.GetValue(ExifTag.MakerNote)?.Value ?? findAppleMakerNote();
            var tags = new List<string>();
            string? contentIdentifier = null;
            if (makerNote is not null)
            {
                foreach (var (tag, value) in ReadAppleMakerNote(makerNote))
                {
                    var name = AppleMakerNoteTagNames.TryGetValue(tag, out var known) ? known : $"0x{tag:X4}";
                    tags.Add(value is null ? name : $"{name}={value}");
                    if (tag == 0x0011 && !string.IsNullOrWhiteSpace(value))
                    {
                        contentIdentifier = NormalizeIdentifier(value);
                    }
                }
            }

            return new StillLivePhotoEvidence(contentIdentifier, make, model, captureLocal, captureOffset, tags, null);
        }
        catch (MagickException ex)
        {
            // No decoder for the container (for example HEIC without libheif): the MakerNote may still be readable.
            try
            {
                var rawNote = findAppleMakerNote();
                var rawId = rawNote is null
                    ? null
                    : ReadAppleMakerNote(rawNote).Where(entry => entry.Tag == 0x0011).Select(entry => entry.Value).FirstOrDefault();
                return new StillLivePhotoEvidence(
                    string.IsNullOrWhiteSpace(rawId) ? null : NormalizeIdentifier(rawId), null, null, null, null, [], ex.GetType().Name);
            }
            catch (Exception inner) when (inner is not OperationCanceledException)
            {
                return new StillLivePhotoEvidence(null, null, null, null, null, [], inner.GetType().Name);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Whatever one file does, it only loses its own evidence; the Live Photo pass goes on with the others (T87).
            return new StillLivePhotoEvidence(null, null, null, null, null, [], ex.GetType().Name);
        }
    }

    public static MotionLivePhotoEvidence ReadMotion(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return ReadMotion(ReadTopLevelAtom(stream, "moov"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new MotionLivePhotoEvidence(null, false, false, null, null, null, null, null, [], ex.GetType().Name);
        }
    }

    /// <summary>
    /// The same evidence from the movie header (moov body) the import pass already read (T96): a movie is opened once,
    /// and only its header and two key frames are read, never its media data.
    /// </summary>
    public static MotionLivePhotoEvidence ReadMotion(byte[]? moov)
    {
        try
        {
            if (moov is null)
            {
                return new MotionLivePhotoEvidence(null, false, false, null, null, null, null, null, [], "NoMovieHeader");
            }

            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            var keys = new List<string>();
            long? durationMs = null;
            DateTime? headerCreation = null;
            string? userDataPlace = null;
            (double Latitude, double Longitude)? locationBox = null;
            WalkAtoms(moov, 0, moov.Length, (type, start, length) =>
            {
                switch (type)
                {
                    case "mvhd":
                        (durationMs, headerCreation) = ReadMovieHeader(moov.AsSpan(start, length));
                        break;
                    case "meta":
                        ReadMetaKeys(moov.AsSpan(start, length), keys, values);
                        break;
                    // T200: '©xyz' in the user data (Android videos, older iPhones): a 16-bit length and language, then
                    // the ISO 6709 text. Its first byte is 0xA9, which ASCII reads as '?'.
                    case "?xyz" when start >= 4 && moov[start - 4] == 0xA9 && length > 4:
                        var textLength = Math.Min(BinaryPrimitives.ReadUInt16BigEndian(moov.AsSpan(start)), length - 4);
                        userDataPlace = Encoding.UTF8.GetString(moov, start + 4, textLength);
                        break;
                    // T200: 3GPP 'loci' (ffmpeg's MP4s, some cameras): version and flags, language, a name ending in 0, a role,
                    // then longitude, latitude and altitude as 16.16 fixed-point numbers.
                    case "loci" when locationBox is null:
                        locationBox = ReadLocationBox(moov.AsSpan(start, length));
                        break;
                }
            });

            // The still-image-time key lives in the sample description of a timed metadata track.
            var hasStillImageTime = ContainsAscii(moov, StillImageTimeKey);
            // Informational only: regular iPhone videos carry this key in their timed metadata track as well.
            var hasLivePhotoInfo = ContainsAscii(moov, LivePhotoInfoKey);
            values.TryGetValue(ContentIdentifierKey, out var contentIdentifier);
            values.TryGetValue(CreationDateKey, out var creationText);
            values.TryGetValue(MakeKey, out var make);
            values.TryGetValue(ModelKey, out var model);
            values.TryGetValue(LocationKey, out var place);
            double? latitude = null, longitude = null;
            if (Iso6709.TryParse(place, out var lat, out var lon) || Iso6709.TryParse(userDataPlace, out lat, out lon))
            {
                (latitude, longitude) = (lat, lon);
            }
            else if (locationBox is { } box)
            {
                (latitude, longitude) = box;
            }

            return new MotionLivePhotoEvidence(
                string.IsNullOrWhiteSpace(contentIdentifier) ? null : NormalizeIdentifier(contentIdentifier),
                hasStillImageTime,
                hasLivePhotoInfo,
                make,
                model,
                ParseQuickTimeDate(creationText),
                headerCreation,
                durationMs,
                keys,
                null,
                latitude,
                longitude);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new MotionLivePhotoEvidence(null, false, false, null, null, null, null, null, [], ex.GetType().Name);
        }
    }

    /// <summary>
    /// The Apple MakerNote, looked for only where EXIF lives: the APP1 segments before a JPEG's image data, or the
    /// Exif item of a HEIF file (found through its item tables). Reading whole files instead made the Live Photo pass
    /// read nearly every photo of a library from start to end (T87: 57 minutes for 50,000 items on a hard disk).
    /// </summary>
    internal static byte[]? FindAppleMakerNote(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 16 * 1024);
        return FindAppleMakerNote(stream);
    }

    private static byte[]? FindAppleMakerNote(Stream stream)
    {
        var head = new byte[12];
        if (stream.Read(head, 0, head.Length) < head.Length)
        {
            return null;
        }

        if (head[0] == 0xFF && head[1] == 0xD8)
        {
            return FindInJpegExif(stream);
        }

        return Encoding.ASCII.GetString(head, 4, 4) == "ftyp" ? FindInHeifExif(stream) : null;
    }

    private static readonly byte[] AppleMakerNoteSignature = Encoding.ASCII.GetBytes("Apple iOS\0");

    private static byte[]? SliceFromSignature(byte[] data)
    {
        var index = data.AsSpan().IndexOf(AppleMakerNoteSignature);
        return index < 0 ? null : data.AsSpan(index, Math.Min(64 * 1024, data.Length - index)).ToArray();
    }

    /// <summary>JPEG: marker segments up to the start of the image data; EXIF is an APP1 segment (at most 64 KB).</summary>
    private static byte[]? FindInJpegExif(Stream stream)
    {
        long position = 2;
        var marker = new byte[4];
        for (var segments = 0; segments < 256 && position + 4 <= stream.Length; segments++)
        {
            stream.Position = position;
            if (stream.Read(marker, 0, 4) < 4 || marker[0] != 0xFF)
            {
                return null;
            }

            var type = marker[1];
            if (type is 0xDA or 0xD9)
            {
                // Start of scan or end of image: no metadata comes after this point.
                return null;
            }

            if (type is 0xD8 or 0x01 or >= 0xD0 and <= 0xD7)
            {
                position += 2;
                continue;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(marker.AsSpan(2));
            if (length < 2)
            {
                return null;
            }

            if (type == 0xE1)
            {
                var segment = new byte[length - 2];
                if (stream.Read(segment, 0, segment.Length) < segment.Length)
                {
                    return null;
                }

                if (SliceFromSignature(segment) is { } note)
                {
                    return note;
                }
            }

            position += 2 + length;
        }

        return null;
    }

    /// <summary>
    /// HEIF (ISO base media): the top-level 'meta' box lists items ('iinf') and where their bytes are ('iloc'); EXIF is
    /// the item of type 'Exif'. Only the meta box and that item's extents are read.
    /// </summary>
    private static byte[]? FindInHeifExif(Stream stream)
    {
        const long maxMetaBytes = 4L * 1024 * 1024;
        const long maxExifBytes = 1024 * 1024;
        var meta = ReadTopLevelAtom(stream, "meta", maxMetaBytes);
        if (meta is null || meta.Length < 4)
        {
            return null;
        }

        // 'meta' is a full box: version and flags come before its children.
        byte[]? itemInfo = null, itemLocations = null, itemData = null;
        WalkBoxes(meta, 4, meta.Length, (type, start, length) =>
        {
            switch (type)
            {
                case "iinf":
                    itemInfo = meta.AsSpan(start, length).ToArray();
                    break;
                case "iloc":
                    itemLocations = meta.AsSpan(start, length).ToArray();
                    break;
                case "idat":
                    itemData = meta.AsSpan(start, length).ToArray();
                    break;
            }
        });

        if (itemInfo is null || itemLocations is null)
        {
            return null;
        }

        var exifItems = ReadExifItemIds(itemInfo);
        foreach (var (method, extents) in ReadItemLocations(itemLocations, exifItems))
        {
            using var buffer = new MemoryStream();
            foreach (var (offset, length) in extents)
            {
                if (length <= 0 || buffer.Length + length > maxExifBytes)
                {
                    break;
                }

                if (method == 1)
                {
                    // Stored inside the meta box's own 'idat'.
                    if (itemData is null || offset < 0 || offset + length > itemData.Length)
                    {
                        break;
                    }

                    buffer.Write(itemData, (int)offset, (int)length);
                }
                else if (method == 0 && offset >= 0 && offset + length <= stream.Length)
                {
                    var bytes = new byte[length];
                    stream.Position = offset;
                    stream.ReadExactly(bytes);
                    buffer.Write(bytes);
                }
            }

            if (SliceFromSignature(buffer.ToArray()) is { } note)
            {
                return note;
            }
        }

        return null;
    }

    /// <summary>Child boxes of a box body, one level, with their bodies' positions (sizes checked against the body).</summary>
    private static void WalkBoxes(byte[] data, int start, int end, Action<string, int, int> visit)
    {
        long position = start;
        while (position + 8 <= end)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan((int)position));
            var type = Encoding.ASCII.GetString(data, (int)position + 4, 4);
            var header = 8;
            if (size == 1 && position + 16 <= end)
            {
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan((int)position + 8));
                header = 16;
            }
            else if (size == 0)
            {
                size = end - position;
            }

            if (size < header || position + size > end)
            {
                return;
            }

            visit(type, (int)position + header, (int)(size - header));
            position += size;
        }
    }

    /// <summary>'iinf' (full box): item info entries ('infe' version 2 or 3); returns the ids of items of type 'Exif'.</summary>
    private static HashSet<uint> ReadExifItemIds(byte[] itemInfo)
    {
        var ids = new HashSet<uint>();
        if (itemInfo.Length < 6)
        {
            return ids;
        }

        var start = itemInfo[0] == 0 ? 6 : 8;
        WalkBoxes(itemInfo, Math.Min(start, itemInfo.Length), itemInfo.Length, (type, entryStart, entryLength) =>
        {
            if (type != "infe" || entryLength < 4)
            {
                return;
            }

            var entry = itemInfo.AsSpan(entryStart, entryLength);
            var version = entry[0];
            int typeOffset;
            uint id;
            if (version == 2 && entry.Length >= 12)
            {
                id = BinaryPrimitives.ReadUInt16BigEndian(entry[4..]);
                typeOffset = 8;
            }
            else if (version == 3 && entry.Length >= 14)
            {
                id = BinaryPrimitives.ReadUInt32BigEndian(entry[4..]);
                typeOffset = 10;
            }
            else
            {
                return;
            }

            if (Encoding.ASCII.GetString(entry.Slice(typeOffset, 4)) == "Exif")
            {
                ids.Add(id);
            }
        });
        return ids;
    }

    /// <summary>'iloc' (full box, versions 0 to 2): the construction method and extents of the wanted items.</summary>
    private static List<(int Method, List<(long Offset, long Length)> Extents)> ReadItemLocations(byte[] iloc, HashSet<uint> wanted)
    {
        var items = new List<(int, List<(long, long)>)>();
        if (wanted.Count == 0 || iloc.Length < 8)
        {
            return items;
        }

        var version = iloc[0];
        var offsetSize = iloc[4] >> 4;
        var lengthSize = iloc[4] & 0x0F;
        var baseOffsetSize = iloc[5] >> 4;
        var indexSize = version is 1 or 2 ? iloc[5] & 0x0F : 0;
        var position = 6;
        long ReadSized(int size)
        {
            if (size == 0)
            {
                return 0;
            }

            if (position + size > iloc.Length || size is not (4 or 8))
            {
                throw new InvalidDataException("Item location table is malformed.");
            }

            var value = size == 4 ? BinaryPrimitives.ReadUInt32BigEndian(iloc.AsSpan(position)) : (long)BinaryPrimitives.ReadUInt64BigEndian(iloc.AsSpan(position));
            position += size;
            return value;
        }

        uint ReadCount(int size) => (uint)ReadSizedUnsigned(size);
        long ReadSizedUnsigned(int size)
        {
            if (position + size > iloc.Length)
            {
                throw new InvalidDataException("Item location table is malformed.");
            }

            var value = size == 2 ? BinaryPrimitives.ReadUInt16BigEndian(iloc.AsSpan(position)) : (long)BinaryPrimitives.ReadUInt32BigEndian(iloc.AsSpan(position));
            position += size;
            return value;
        }

        try
        {
            var itemCount = ReadCount(version < 2 ? 2 : 4);
            for (var item = 0; item < itemCount; item++)
            {
                var id = ReadCount(version < 2 ? 2 : 4);
                var method = version is 1 or 2 ? (int)(ReadSizedUnsigned(2) & 0x0F) : 0;
                ReadSizedUnsigned(2); // data reference index
                var baseOffset = ReadSized(baseOffsetSize);
                var extentCount = ReadCount(2);
                var extents = new List<(long, long)>();
                for (var extent = 0; extent < extentCount; extent++)
                {
                    if (indexSize > 0)
                    {
                        ReadSized(indexSize);
                    }

                    var offset = ReadSized(offsetSize);
                    var length = ReadSized(lengthSize);
                    extents.Add((baseOffset + offset, length));
                }

                if (wanted.Contains(id))
                {
                    items.Add((method, extents));
                }
            }
        }
        catch (InvalidDataException)
        {
            // A broken table: whatever was read before the damage is still used.
        }

        return items;
    }

    public static string NormalizeIdentifier(string value)
        => value.Trim().Trim('\0').ToUpperInvariant();

    /// <summary>Apple MakerNote: "Apple iOS\0", version (2 bytes), byte order ("MM"/"II"), then an IFD at offset 14.</summary>
    internal static IEnumerable<(int Tag, string? Value)> ReadAppleMakerNote(byte[] data)
    {
        if (data.Length < 16 || !Encoding.ASCII.GetString(data, 0, 9).Equals("Apple iOS", StringComparison.Ordinal))
        {
            yield break;
        }

        var bigEndian = data[12] == (byte)'M';
        var entryCount = ReadUInt16(data, 14, bigEndian);
        for (var index = 0; index < entryCount; index++)
        {
            var entry = 16 + index * 12;
            if (entry + 12 > data.Length)
            {
                yield break;
            }

            var tag = ReadUInt16(data, entry, bigEndian);
            var type = ReadUInt16(data, entry + 2, bigEndian);
            var count = (int)ReadUInt32(data, entry + 4, bigEndian);
            string? value = null;
            if (type == 2 && count > 0)
            {
                // ASCII: inline when it fits in four bytes, otherwise at an offset from the start of the note.
                var offset = count <= 4 ? entry + 8 : (int)ReadUInt32(data, entry + 8, bigEndian);
                // In long: an offset and a count near 2^31 must not wrap around and pass the check (T87).
                if (offset >= 0 && (long)offset + count <= data.Length)
                {
                    value = Encoding.ASCII.GetString(data, offset, count).TrimEnd('\0');
                }
            }
            else if (type is 3 or 4 or 8 or 9 && count == 1)
            {
                value = type is 3 or 8
                    ? ReadUInt16(data, entry + 8, bigEndian).ToString(CultureInfo.InvariantCulture)
                    : ReadUInt32(data, entry + 8, bigEndian).ToString(CultureInfo.InvariantCulture);
            }

            yield return (tag, value);
        }
    }

    internal static byte[]? ReadTopLevelAtom(Stream stream, string wanted, long maxBytes = MaxMoovBytes)
    {
        var header = new byte[16];
        long position = 0;
        var length = stream.Length;
        while (position + 8 <= length)
        {
            stream.Position = position;
            if (stream.Read(header, 0, 8) < 8)
            {
                return null;
            }

            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var type = Encoding.ASCII.GetString(header, 4, 4);
            var headerSize = 8;
            if (size == 1)
            {
                if (stream.Read(header, 8, 8) < 8)
                {
                    return null;
                }

                size = (long)BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8));
                headerSize = 16;
            }
            else if (size == 0)
            {
                size = length - position;
            }

            if (size < headerSize)
            {
                return null;
            }

            if (type == wanted)
            {
                var bodyLength = size - headerSize;
                if (bodyLength > maxBytes)
                {
                    throw new InvalidDataException("Movie header is unexpectedly large.");
                }

                var body = new byte[bodyLength];
                stream.Position = position + headerSize;
                stream.ReadExactly(body);
                return body;
            }

            position += size;
        }

        return null;
    }

    private static readonly HashSet<string> ContainerAtoms = new(StringComparer.Ordinal)
    {
        "trak", "mdia", "minf", "stbl", "udta", "edts", "dinf"
    };

    /// <summary>Deepest nesting walked. A real movie header nests 5 or 6 levels (moov, trak, mdia, minf, stbl, ...).</summary>
    internal const int MaxAtomDepth = 16;

    /// <summary>Most atoms visited in one walk. A real movie header has a few hundred.</summary>
    internal const int MaxAtomsPerWalk = 100_000;

    /// <summary>
    /// Visits the atoms of a QuickTime header body and those inside its container atoms. T85: the walk was recursive
    /// without a limit, so a file whose atoms nest a hundred thousand levels deep (a few bytes each) overflowed the stack,
    /// which ends the process; Pearl then crashed on that file at every start. Deeper levels and atoms past the budget are
    /// left unread.
    /// </summary>
    internal static void WalkAtoms(byte[] data, int start, int end, Action<string, int, int> visit)
    {
        var budget = MaxAtomsPerWalk;
        WalkAtoms(data, start, end, visit, depth: 0, ref budget);
    }

    private static void WalkAtoms(byte[] data, int start, int end, Action<string, int, int> visit, int depth, ref int budget)
    {
        var position = start;
        while (position + 8 <= end && budget-- > 0)
        {
            var size = (long)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position));
            var type = Encoding.ASCII.GetString(data, position + 4, 4);
            var headerSize = 8;
            if (size == 1 && position + 16 <= end)
            {
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(position + 8));
                headerSize = 16;
            }
            else if (size == 0)
            {
                size = end - position;
            }

            if (size < headerSize || position + size > end)
            {
                return;
            }

            var bodyStart = position + headerSize;
            var bodyLength = (int)size - headerSize;
            visit(type, bodyStart, bodyLength);
            if (ContainerAtoms.Contains(type) && depth < MaxAtomDepth)
            {
                WalkAtoms(data, bodyStart, bodyStart + bodyLength, visit, depth + 1, ref budget);
            }

            position += (int)size;
        }
    }

    private static (long? DurationMs, DateTime? CreationUtc) ReadMovieHeader(ReadOnlySpan<byte> body)
    {
        if (body.Length < 20)
        {
            return (null, null);
        }

        var version = body[0];
        ulong creation;
        uint timescale;
        ulong duration;
        if (version == 1 && body.Length >= 32)
        {
            creation = BinaryPrimitives.ReadUInt64BigEndian(body[4..]);
            timescale = BinaryPrimitives.ReadUInt32BigEndian(body[20..]);
            duration = BinaryPrimitives.ReadUInt64BigEndian(body[24..]);
        }
        else
        {
            creation = BinaryPrimitives.ReadUInt32BigEndian(body[4..]);
            timescale = BinaryPrimitives.ReadUInt32BigEndian(body[12..]);
            duration = BinaryPrimitives.ReadUInt32BigEndian(body[16..]);
        }

        long? durationMs = timescale > 0 ? (long)(duration * 1000 / timescale) : null;
        DateTime? creationUtc = creation > 0 && creation < 10_000_000_000
            ? new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(creation)
            : null;
        return (durationMs, creationUtc);
    }

    /// <summary>QuickTime metadata: 'meta' holds 'hdlr' (mdta), 'keys' (names) and 'ilst' (values by 1-based key index).</summary>
    private static void ReadMetaKeys(ReadOnlySpan<byte> meta, List<string> keys, Dictionary<string, string> values)
    {
        // QuickTime 'meta' has no version/flags; the ISO flavour does. Skip them when the next atom is not 'hdlr'.
        var offset = meta.Length >= 12 && Encoding.ASCII.GetString(meta.Slice(4, 4)) != "hdlr" ? 4 : 0;
        var localKeys = new List<string>();
        var position = offset;
        while (position + 8 <= meta.Length)
        {
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(meta[position..]);
            var type = Encoding.ASCII.GetString(meta.Slice(position + 4, 4));
            if (size < 8 || position + size > meta.Length)
            {
                break;
            }

            var body = meta.Slice(position + 8, size - 8);
            if (type == "keys" && body.Length >= 8)
            {
                var count = BinaryPrimitives.ReadUInt32BigEndian(body[4..]);
                var keyPosition = 8;
                for (var index = 0; index < count && keyPosition + 8 <= body.Length; index++)
                {
                    var keySize = (int)BinaryPrimitives.ReadUInt32BigEndian(body[keyPosition..]);
                    if (keySize < 8 || keyPosition + keySize > body.Length)
                    {
                        break;
                    }

                    localKeys.Add(Encoding.UTF8.GetString(body.Slice(keyPosition + 8, keySize - 8)));
                    keyPosition += keySize;
                }
            }
            else if (type == "ilst")
            {
                var itemPosition = 0;
                while (itemPosition + 8 <= body.Length)
                {
                    var itemSize = (int)BinaryPrimitives.ReadUInt32BigEndian(body[itemPosition..]);
                    if (itemSize < 8 || itemPosition + itemSize > body.Length)
                    {
                        break;
                    }

                    var keyIndex = (int)BinaryPrimitives.ReadUInt32BigEndian(body[(itemPosition + 4)..]);
                    var item = body.Slice(itemPosition + 8, itemSize - 8);
                    // 'data' atom: size, 'data', type indicator (4), locale (4), value.
                    if (item.Length >= 16 && Encoding.ASCII.GetString(item.Slice(4, 4)) == "data" && keyIndex >= 1 && keyIndex <= localKeys.Count)
                    {
                        var dataSize = (int)BinaryPrimitives.ReadUInt32BigEndian(item);
                        var dataType = BinaryPrimitives.ReadUInt32BigEndian(item[8..]) & 0xFFFFFF;
                        if (dataSize >= 16 && dataSize <= item.Length && dataType == 1)
                        {
                            values[localKeys[keyIndex - 1]] = Encoding.UTF8.GetString(item.Slice(16, dataSize - 16));
                        }
                    }

                    itemPosition += itemSize;
                }
            }

            position += size;
        }

        keys.AddRange(localKeys);
    }

    /// <summary>T200: a 3GPP 'loci' box's longitude and latitude (null when it is cut short or out of range).</summary>
    internal static (double Latitude, double Longitude)? ReadLocationBox(ReadOnlySpan<byte> body)
    {
        // version/flags (4), language (2), then the name up to its 0.
        var position = 6;
        if (body.Length < position)
        {
            return null;
        }

        var nameEnd = body[position..].IndexOf((byte)0);
        if (nameEnd < 0)
        {
            return null;
        }

        position += nameEnd + 1 + 1;
        if (body.Length < position + 8)
        {
            return null;
        }

        var longitude = BinaryPrimitives.ReadInt32BigEndian(body[position..]) / 65536.0;
        var latitude = BinaryPrimitives.ReadInt32BigEndian(body[(position + 4)..]) / 65536.0;
        return Math.Abs(latitude) <= 90 && Math.Abs(longitude) <= 180 ? (latitude, longitude) : null;
    }

    private static bool ContainsAscii(byte[] data, string text)
        => data.AsSpan().IndexOf(Encoding.ASCII.GetBytes(text)) >= 0;

    private static DateTime? ParseExifDate(string? value)
        => value is not null && DateTime.TryParseExact(value.Trim().TrimEnd('\0'), "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed
            : null;

    private static TimeSpan? ParseOffset(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim().TrimEnd('\0');
        return text.Length == 6 && (text[0] == '+' || text[0] == '-')
            && TimeSpan.TryParseExact(text[1..], @"hh\:mm", CultureInfo.InvariantCulture, out var parsed)
            ? (text[0] == '-' ? -parsed : parsed)
            : null;
    }

    private static DateTimeOffset? ParseQuickTimeDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var formats = new[] { "yyyy-MM-dd'T'HH:mm:sszzzz", "yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ssK" };
        var text = value.Trim();
        // Apple writes offsets as +0300; .NET wants +03:00.
        if (text.Length >= 5 && (text[^5] == '+' || text[^5] == '-') && char.IsDigit(text[^1]) && text[^3] != ':')
        {
            text = text[..^2] + ":" + text[^2..];
        }

        return DateTimeOffset.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            || DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed)
            ? parsed
            : null;
    }

    private static int ReadUInt16(byte[] data, int offset, bool bigEndian)
        => offset + 2 > data.Length ? 0 : bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset)) : BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));

    private static uint ReadUInt32(byte[] data, int offset, bool bigEndian)
        => offset + 4 > data.Length ? 0 : bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset)) : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
}
