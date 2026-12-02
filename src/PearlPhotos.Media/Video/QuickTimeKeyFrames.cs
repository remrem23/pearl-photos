using System.Buffers.Binary;
using System.Text;

namespace PearlPhotos.Media;

/// <summary>
/// T96: the frames for a video thumbnail with the least reading. Windows' movie decoder, given the file, reads ahead
/// 20–30 MB of it even for the first frame (measured on 50–200 MB videos on a hard disk), which for a typical iPhone
/// movie of 12 MB is the whole file. Instead the movie's own tables (in its header, which Pearl reads anyway) say where
/// the key frames lie; only the key frames nearest 1/10 and 1/2 of the length are read, and a small movie holding just
/// those two frames is built in memory for the decoder. Everything that is not a plain, unfragmented QuickTime/MP4 video
/// track returns null, and the decoder then reads the file as before.
/// </summary>
public static class QuickTimeKeyFrames
{
    /// <summary>A key frame larger than this is not read into memory (the decoder reads the file instead).</summary>
    public const int MaxFrameBytes = 16 * 1024 * 1024;

    /// <summary>A key frame movie and the rotation the original's header gives (null: none written there).</summary>
    public sealed record KeyFrameMovie(byte[] Movie, int? RotationDegrees);

    /// <summary>The movie formats of the QuickTime family (ISO base media), whose header holds the key frame tables.</summary>
    public static bool AppliesTo(string extension)
        => extension.Trim().TrimStart('.').ToLowerInvariant() is "mov" or "mp4" or "m4v" or "3gp" or "3g2";

    /// <summary>Where the thumbnail's key frame is looked for first, as a share of the movie's length.</summary>
    public const double FirstLook = 0.1;

    /// <summary>Where it is looked for when the first one is almost black (T99: read only then, a short read).</summary>
    public const double SecondLook = 0.5;

    /// <summary>
    /// Reads the movie header from <paramref name="movie"/> (the media data is skipped by its size, not read) and then
    /// only the key frames nearest <paramref name="positions"/> (shares of the length; default <see cref="FirstLook"/>);
    /// null when the movie cannot be cut so.
    /// </summary>
    public static KeyFrameMovie? TryRead(Stream movie, params double[] positions)
    {
        ArgumentNullException.ThrowIfNull(movie);
        try
        {
            return AppleLivePhotoMetadataReader.ReadTopLevelAtom(movie, "moov") is { } moov ? TryRead(movie, moov, positions) : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            return null;
        }
    }

    /// <summary>The rotation written in a key frame movie's header (it keeps the original track's); null when none.</summary>
    public static int? RotationOf(byte[] keyFrameMovie)
    {
        try
        {
            using var stream = new MemoryStream(keyFrameMovie, writable: false);
            return AppleLivePhotoMetadataReader.ReadTopLevelAtom(stream, "moov") is { } moov ? QuickTimeVideoRotation.TryReadRotationDegrees(moov) : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// T106: how an HEVC video track keeps its colour: chroma format (1 = 4:2:0, 2 = 4:2:2, 3 = 4:4:4), bits per sample
    /// and the colour matrix the header names (9 = BT.2020; null when it names none).
    /// </summary>
    public sealed record HevcFormat(int ChromaFormat, int BitDepth, int? Matrix);

    /// <summary>
    /// T106: the colour format of the first video track when it is HEVC (from its <c>hvcC</c> and <c>colr</c>); null for
    /// any other codec or a header that cannot be read. Log movies from camera apps on the iPhone 15/16 Pro are HEVC 4:2:2
    /// 10-bit, which Windows' decoder hands out as packed 4:2:2 whatever is asked for (see MediaFoundationVideoFrameSource).
    /// </summary>
    public static HevcFormat? HevcFormatOf(byte[] moov)
    {
        ArgumentNullException.ThrowIfNull(moov);
        try
        {
            if (VideoTrack.TryRead(moov) is not { } track)
            {
                return null;
            }

            // stsd: header, version and flags, entry count; then the first sample entry, whose child boxes follow the
            // 78 bytes of a visual sample entry.
            var entry = track.Stsd.Start + 16;
            var end = track.Stsd.Start + track.Stsd.Length;
            if (entry + 8 > end)
            {
                return null;
            }

            var entryLength = (int)BinaryPrimitives.ReadUInt32BigEndian(moov.AsSpan(entry));
            var type = Encoding.ASCII.GetString(moov, entry + 4, 4);
            if (type is not ("hvc1" or "hev1") || entryLength < 86 || entry + entryLength > end)
            {
                return null;
            }

            int? chroma = null, depth = null, matrix = null;
            foreach (var (child, start, length) in VideoTrack.Children(moov, entry + 86, entry + entryLength))
            {
                if (child == "hvcC" && length >= 8 + 19)
                {
                    chroma = moov[start + 8 + 16] & 3;
                    depth = (moov[start + 8 + 17] & 7) + 8;
                }
                else if (child == "colr" && length >= 8 + 10 && Encoding.ASCII.GetString(moov, start + 8, 4) is "nclc" or "nclx")
                {
                    matrix = BinaryPrimitives.ReadUInt16BigEndian(moov.AsSpan(start + 8 + 8));
                }
            }

            return chroma is { } c && depth is { } d ? new HevcFormat(c, d, matrix) : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>T106: <see cref="HevcFormatOf(byte[])"/> of a movie file or a key frame movie in a stream.</summary>
    public static HevcFormat? HevcFormatOf(Stream movie)
    {
        ArgumentNullException.ThrowIfNull(movie);
        try
        {
            return AppleLivePhotoMetadataReader.ReadTopLevelAtom(movie, "moov") is { } moov ? HevcFormatOf(moov) : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            return null;
        }
    }

    /// <summary>The key frames of a movie whose header (<paramref name="moov"/>) was already read from <paramref name="movie"/>.</summary>
    public static KeyFrameMovie? TryRead(Stream movie, byte[] moov, params double[] positions)
        => TryBuildPreviewMovie(movie, moov, positions) is { } built ? new KeyFrameMovie(built, QuickTimeVideoRotation.TryReadRotationDegrees(moov)) : null;

    /// <summary>
    /// A movie of the video track's key frames nearest <paramref name="positions"/> (shares of its length; default
    /// <see cref="FirstLook"/>), built from <paramref name="moov"/> (the movie header body) and the frames read from
    /// <paramref name="movie"/>; null when the movie cannot be cut so. T99: one frame by default. On 205 real iPhone
    /// movies the key frame near 1/10 was almost black in none; when it is, the renderer reads the one near 1/2 then.
    /// </summary>
    public static byte[]? TryBuildPreviewMovie(Stream movie, byte[] moov, params double[] positions)
    {
        ArgumentNullException.ThrowIfNull(movie);
        ArgumentNullException.ThrowIfNull(moov);
        try
        {
            if (VideoTrack.TryRead(moov) is not { } track)
            {
                return null;
            }

            var picks = new List<int>();
            foreach (var target in (positions.Length == 0 ? [FirstLook] : positions).Select(share => (long)(track.Duration * Math.Clamp(share, 0, 1))))
            {
                var sync = track.SyncSampleNearest(track.SampleAt(target));
                if (!picks.Contains(sync))
                {
                    picks.Add(sync);
                }
            }

            var frames = new List<byte[]>();
            foreach (var sample in picks)
            {
                var (offset, size) = track.Location(sample);
                if (size <= 0 || size > MaxFrameBytes || offset < 0 || offset + size > movie.Length)
                {
                    return null;
                }

                var frame = new byte[size];
                movie.Position = offset;
                movie.ReadExactly(frame);
                frames.Add(frame);
            }

            return Build(moov, track, frames);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException or OverflowException or EndOfStreamException)
        {
            return null;
        }
    }

    private static byte[] Build(byte[] moov, VideoTrack track, IReadOnlyList<byte[]> frames)
    {
        var ftyp = Box("ftyp", [.. "isom"u8, 0, 0, 2, 0, .. "isom"u8, .. "iso2"u8, .. "mp41"u8]);
        var delta = (uint)Math.Max(1, track.Duration / frames.Count);
        var stts = FullBox("stts", w => { w.U32(1); w.U32((uint)frames.Count); w.U32(delta); });
        var stss = FullBox("stss", w => { w.U32((uint)frames.Count); for (var i = 1; i <= frames.Count; i++) w.U32((uint)i); });
        var stsc = FullBox("stsc", w => { w.U32(1); w.U32(1); w.U32(1); w.U32(track.FirstDescriptionIndex); });
        var stsz = FullBox("stsz", w => { w.U32(0); w.U32((uint)frames.Count); foreach (var f in frames) w.U32((uint)f.Length); });

        // The chunk offsets depend on the header's own length, which stco does not change: build it once with zeros.
        byte[] MoovWith(uint[] offsets)
        {
            var stco = FullBox("stco", w => { w.U32((uint)offsets.Length); foreach (var o in offsets) w.U32(o); });
            var stbl = Box("stbl", [.. Slice(moov, track.Stsd), .. stts, .. stss, .. stsc, .. stsz, .. stco]);
            var minf = Box("minf", [.. track.Vmhd is { } vmhd ? Slice(moov, vmhd) : [], .. track.Dinf is { } dinf ? Slice(moov, dinf) : SelfReference(), .. stbl]);
            var mdia = Box("mdia", [.. Slice(moov, track.Mdhd), .. Slice(moov, track.Hdlr), .. minf]);
            var trak = Box("trak", [.. Slice(moov, track.Tkhd), .. mdia]);
            return Box("moov", [.. track.Mvhd is { } mvhd ? Slice(moov, mvhd) : [], .. trak]);
        }

        var header = MoovWith(new uint[frames.Count]);
        var offsets = new uint[frames.Count];
        var position = (uint)(ftyp.Length + header.Length + 8);
        for (var i = 0; i < frames.Count; i++)
        {
            offsets[i] = position;
            position += (uint)frames[i].Length;
        }

        var mdatLength = 8 + frames.Sum(f => f.Length);
        using var output = new MemoryStream(ftyp.Length + header.Length + mdatLength);
        output.Write(ftyp);
        output.Write(MoovWith(offsets));
        var mdatHeader = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(mdatHeader, (uint)mdatLength);
        "mdat"u8.CopyTo(mdatHeader.AsSpan(4));
        output.Write(mdatHeader);
        foreach (var frame in frames)
        {
            output.Write(frame);
        }

        return output.ToArray();
    }

    private static byte[] SelfReference()
        => Box("dinf", FullBox("dref", w => { w.U32(1); w.Raw(FullBox("url ", _ => { }, flags: 1)); }));

    private static byte[] Slice(byte[] data, (int Start, int Length) box) => data.AsSpan(box.Start, box.Length).ToArray();

    private static byte[] Box(string type, byte[] body)
    {
        var box = new byte[8 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(box, 4);
        body.CopyTo(box, 8);
        return box;
    }

    private static byte[] FullBox(string type, Action<Writer> write, uint flags = 0)
    {
        var writer = new Writer();
        writer.U32(flags & 0xFFFFFF);
        write(writer);
        return Box(type, writer.ToArray());
    }

    private sealed class Writer
    {
        private readonly MemoryStream stream = new();

        public void U32(uint value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            stream.Write(bytes);
        }

        public void Raw(byte[] bytes) => stream.Write(bytes);

        public byte[] ToArray() => stream.ToArray();
    }

    /// <summary>The tables of the movie's first video track; positions are whole boxes (header included) inside moov.</summary>
    private sealed class VideoTrack
    {
        public (int Start, int Length)? Mvhd { get; private set; }
        public (int Start, int Length) Tkhd { get; private set; }
        public (int Start, int Length) Mdhd { get; private set; }
        public (int Start, int Length) Hdlr { get; private set; }
        public (int Start, int Length)? Vmhd { get; private set; }
        public (int Start, int Length)? Dinf { get; private set; }
        public (int Start, int Length) Stsd { get; private set; }
        public long Duration { get; private set; }
        public uint FirstDescriptionIndex { get; private set; } = 1;

        private (uint Count, uint Delta)[] timeToSample = [];
        private uint[]? syncSamples;
        private uint constantSize;
        private uint[] sizes = [];
        private uint sampleCount;
        private (uint FirstChunk, uint PerChunk, uint Description)[] sampleToChunk = [];
        private long[] chunkOffsets = [];

        public static VideoTrack? TryRead(byte[] moov)
        {
            var track = new VideoTrack();
            (int Start, int Length)? mvhd = null;
            foreach (var (type, start, length) in Children(moov, 0, moov.Length))
            {
                if (type == "mvhd")
                {
                    mvhd = (start, length);
                }
                else if (type == "mvex" || type == "moof")
                {
                    return null; // a fragmented movie keeps its samples elsewhere
                }
            }

            foreach (var (type, start, length) in Children(moov, 0, moov.Length))
            {
                if (type == "trak" && track.TryReadTrack(moov, start, length))
                {
                    track.Mvhd = mvhd;
                    return track;
                }
            }

            return null;
        }

        private bool TryReadTrack(byte[] moov, int trakStart, int trakLength)
        {
            var body = trakStart + 8;
            (int, int)? tkhd = null, mdhd = null, hdlr = null, vmhd = null, dinf = null, stsd = null;
            byte[]? stts = null, stss = null, stsz = null, stsc = null, stco = null, co64 = null;
            var isVideo = false;
            foreach (var (type, start, length) in Children(moov, body, trakStart + trakLength))
            {
                if (type == "tkhd") tkhd = (start, length);
                if (type != "mdia") continue;
                foreach (var (mType, mStart, mLength) in Children(moov, BodyOf(start), start + length))
                {
                    if (mType == "mdhd") mdhd = (mStart, mLength);
                    if (mType == "hdlr")
                    {
                        hdlr = (mStart, mLength);
                        isVideo = mLength >= 20 && Encoding.ASCII.GetString(moov, mStart + 16, 4) == "vide";
                    }

                    if (mType != "minf") continue;
                    foreach (var (iType, iStart, iLength) in Children(moov, BodyOf(mStart), mStart + mLength))
                    {
                        if (iType == "vmhd") vmhd = (iStart, iLength);
                        if (iType == "dinf") dinf = (iStart, iLength);
                        if (iType != "stbl") continue;
                        foreach (var (sType, sStart, sLength) in Children(moov, BodyOf(iStart), iStart + iLength))
                        {
                            var content = moov.AsSpan(sStart + 8, sLength - 8).ToArray();
                            switch (sType)
                            {
                                case "stsd": stsd = (sStart, sLength); break;
                                case "stts": stts = content; break;
                                case "stss": stss = content; break;
                                case "stsz": stsz = content; break;
                                case "stsc": stsc = content; break;
                                case "stco": stco = content; break;
                                case "co64": co64 = content; break;
                            }
                        }
                    }
                }
            }

            if (!isVideo || tkhd is null || mdhd is null || hdlr is null || stsd is null || stts is null || stsz is null || stsc is null
                || (stco is null && co64 is null))
            {
                return false;
            }

            (Tkhd, Mdhd, Hdlr, Vmhd, Dinf, Stsd) = (tkhd.Value, mdhd.Value, hdlr.Value, vmhd, dinf, stsd.Value);
            var mdhdBody = moov.AsSpan(Mdhd.Start + 8);
            Duration = mdhdBody[0] == 1 ? (long)BinaryPrimitives.ReadUInt64BigEndian(mdhdBody[24..]) : BinaryPrimitives.ReadUInt32BigEndian(mdhdBody[16..]);
            timeToSample = Entries(stts, 2).Select(e => (e[0], e[1])).ToArray();
            syncSamples = stss is null ? null : Entries(stss, 1).Select(e => e[0]).ToArray();
            constantSize = BinaryPrimitives.ReadUInt32BigEndian(stsz.AsSpan(4));
            sampleCount = BinaryPrimitives.ReadUInt32BigEndian(stsz.AsSpan(8));
            // T99: the counts come from the file. Before a table is read, its count must fit in the box it came in, so a
            // damaged header cannot make Pearl set aside gigabytes (or run out of memory) for a few bytes of table.
            if (constantSize == 0 && 12 + (4L * sampleCount) > stsz.Length)
            {
                return false;
            }

            sizes = constantSize != 0 ? [] : Enumerable.Range(0, (int)sampleCount).Select(i => BinaryPrimitives.ReadUInt32BigEndian(stsz.AsSpan(12 + (4 * i)))).ToArray();
            if (co64 is not null && 8 + (8L * BinaryPrimitives.ReadUInt32BigEndian(co64.AsSpan(4))) > co64.Length)
            {
                return false;
            }

            sampleToChunk = Entries(stsc, 3).Select(e => (e[0], e[1], e[2])).ToArray();
            chunkOffsets = co64 is not null
                ? Enumerable.Range(0, (int)BinaryPrimitives.ReadUInt32BigEndian(co64.AsSpan(4))).Select(i => (long)BinaryPrimitives.ReadUInt64BigEndian(co64.AsSpan(8 + (8 * i)))).ToArray()
                : Entries(stco!, 1).Select(e => (long)e[0]).ToArray();
            FirstDescriptionIndex = sampleToChunk.Length > 0 ? sampleToChunk[0].Description : 1;
            return sampleCount > 0 && sampleToChunk.Length > 0 && chunkOffsets.Length > 0 && Duration > 0;
        }

        private static int BodyOf(int boxStart) => boxStart + 8;

        /// <summary>The 1-based number of the sample shown at <paramref name="time"/> (media time scale).</summary>
        public int SampleAt(long time)
        {
            long elapsed = 0;
            long sample = 1;
            foreach (var (count, delta) in timeToSample)
            {
                if (delta > 0 && time < elapsed + ((long)count * delta))
                {
                    return (int)Math.Min(sampleCount, sample + ((time - elapsed) / delta));
                }

                elapsed += (long)count * delta;
                sample += count;
            }

            return (int)sampleCount;
        }

        /// <summary>The key frame closest to <paramref name="sample"/> (1-based), before or after it, within [1, samples].</summary>
        public int SyncSampleNearest(int sample)
        {
            long best = sample; // without a key frame table every sample is a key frame
            if (syncSamples is { Length: > 0 })
            {
                best = syncSamples[0];
                foreach (var sync in syncSamples)
                {
                    if (Math.Abs((long)sync - sample) < Math.Abs(best - sample))
                    {
                        best = sync;
                    }
                }
            }

            return (int)Math.Clamp(best, 1, sampleCount);
        }

        /// <summary>Where the 1-based <paramref name="sample"/> lies in the file, and its size.</summary>
        public (long Offset, int Size) Location(int sample)
        {
            var index = sample - 1;
            var chunkFirstSample = 0L;
            for (var entry = 0; entry < sampleToChunk.Length; entry++)
            {
                var (firstChunk, perChunk, _) = sampleToChunk[entry];
                var lastChunk = entry + 1 < sampleToChunk.Length ? sampleToChunk[entry + 1].FirstChunk - 1 : (uint)chunkOffsets.Length;
                var samplesHere = (long)(lastChunk - firstChunk + 1) * perChunk;
                if (perChunk > 0 && index < chunkFirstSample + samplesHere)
                {
                    var chunk = (int)(firstChunk - 1 + ((index - chunkFirstSample) / perChunk));
                    var firstInChunk = chunkFirstSample + ((chunk - (firstChunk - 1)) * perChunk);
                    var offset = chunkOffsets[chunk];
                    for (var s = firstInChunk; s < index; s++)
                    {
                        offset += SizeOf((int)s);
                    }

                    return (offset, (int)SizeOf(index));
                }

                chunkFirstSample += samplesHere;
            }

            throw new InvalidDataException("Sample is outside the movie's chunks.");
        }

        private uint SizeOf(int index) => constantSize != 0 ? constantSize : sizes[index];

        private static IEnumerable<uint[]> Entries(byte[] content, int fields)
        {
            var count = BinaryPrimitives.ReadUInt32BigEndian(content.AsSpan(4));
            if (8 + (4L * fields * count) > content.Length)
            {
                throw new InvalidDataException("A movie table says it holds more entries than its box has room for.");
            }

            for (var i = 0; i < count; i++)
            {
                var entry = new uint[fields];
                for (var f = 0; f < fields; f++)
                {
                    entry[f] = BinaryPrimitives.ReadUInt32BigEndian(content.AsSpan(8 + (((i * fields) + f) * 4)));
                }

                yield return entry;
            }
        }

        /// <summary>Child boxes of [start, end): type, start of the whole box, its length (header included).</summary>
        internal static List<(string Type, int Start, int Length)> Children(byte[] data, int start, int end)
        {
            var children = new List<(string, int, int)>();
            var position = start;
            while (position + 8 <= end && children.Count < 10_000)
            {
                var size = (long)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position));
                if (size == 1 && position + 16 <= end)
                {
                    size = (long)BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(position + 8));
                }
                else if (size == 0)
                {
                    size = end - position;
                }

                if (size < 8 || position + size > end)
                {
                    break;
                }

                children.Add((Encoding.ASCII.GetString(data, position + 4, 4), position, (int)size));
                position += (int)size;
            }

            return children;
        }
    }
}
