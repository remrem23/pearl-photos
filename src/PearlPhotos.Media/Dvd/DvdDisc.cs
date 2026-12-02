using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;

namespace PearlPhotos.Media.Dvd;

public enum DvdVideoStandard
{
    Unknown,
    Ntsc,
    Pal,
}

/// <summary>A stretch of one VOB file that belongs to a movie, in playing order.</summary>
public sealed record DvdMoviePart(string Path, long Offset, long Length);

/// <summary>
/// T100 (D27): one movie of a DVD-Video folder: what a person recorded, shown as one video. Its parts are stretches of
/// the title set's VOB files (VTS_NN_1..9.VOB, read as one), in playing order. Menus (VIDEO_TS.VOB, VTS_NN_0.VOB) are
/// never part of a movie.
/// </summary>
/// <param name="TitleSet">NN of VTS_NN.</param>
/// <param name="Title">The movie's number on the disc (1, 2...): the disc's title table when it has one.</param>
/// <param name="Duration">The length the disc's IFO gives; null when the movie was found by file names alone.</param>
/// <param name="Widescreen">16:9 (by the IFO); false for 4:3 and when unknown.</param>
/// <param name="FromIfo">Described by VTS_NN_0.IFO (or its copy .BUP); false: VTS_NN_1..K.VOB taken whole.</param>
/// <param name="Complete">Every stretch the IFO names is on the disk (false: a VOB is missing or shorter).</param>
public sealed record DvdMovie(
    string Folder,
    int TitleSet,
    int Title,
    TimeSpan? Duration,
    bool Widescreen,
    DvdVideoStandard Standard,
    IReadOnlyList<DvdMoviePart> Parts,
    IReadOnlyList<string> AudioFormats,
    bool FromIfo,
    bool Complete)
{
    public long Length => Parts.Sum(part => part.Length);

    /// <summary>The VOB files the movie plays from, in order, each once.</summary>
    public IReadOnlyList<string> Files => Parts.Select(part => part.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

/// <summary>
/// T100: reads a VIDEO_TS folder (DVD-Video) into movies. The IFO files are a few kilobytes: reading them opens one small
/// file per title set; the VOB files are only measured. A damaged IFO falls back to its .BUP copy, then to the file
/// names (each VTS_NN_1..K.VOB set is one movie).
/// </summary>
public static partial class DvdDisc
{
    private const int Sector = 2048;

    /// <summary>A folder that holds a DVD-Video title set (VTS_NN_K.VOB with K ≥ 1).</summary>
    public static bool IsDvdVideoFolder(string folder)
        => Directory.Exists(folder) && Directory.EnumerateFiles(folder, "VTS_*_*.VOB").Any(path => TitleVob().Match(Path.GetFileNameWithoutExtension(path)) is { Success: true } match && match.Groups[2].Value != "0");

    /// <summary>The movies of a DVD-Video folder, in disc order. Empty when the folder has none.</summary>
    public static IReadOnlyList<DvdMovie> ReadMovies(string folder)
    {
        var sets = new SortedDictionary<int, SortedDictionary<int, string>>();
        foreach (var path in SafeFiles(folder, "*.VOB"))
        {
            var match = TitleVob().Match(Path.GetFileNameWithoutExtension(path));
            if (!match.Success)
            {
                continue;
            }

            var set = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            var part = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            if (part == 0)
            {
                continue; // the title set's menu
            }

            if (!sets.TryGetValue(set, out var parts))
            {
                sets[set] = parts = [];
            }

            parts[part] = path;
        }

        var discOrder = ReadDiscTitles(folder);
        var movies = new List<DvdMovie>();
        foreach (var (set, parts) in sets)
        {
            // The title VOBs are one run of sectors: VTS_NN_1, 2, 3... up to the first missing number.
            var files = new List<(string Path, long Start, long Length)>();
            long start = 0;
            for (var number = 1; parts.TryGetValue(number, out var path); number++)
            {
                var length = SafeLength(path);
                files.Add((path, start, length));
                start += length;
            }

            if (files.Count == 0)
            {
                continue;
            }

            var described = ReadTitleSet(folder, set, files);
            if (described.Count > 0)
            {
                movies.AddRange(described);
            }
            else
            {
                movies.Add(new DvdMovie(folder, set, 0, null, false, DvdVideoStandard.Unknown, files.Select(file => new DvdMoviePart(file.Path, 0, file.Length)).ToList(), [], FromIfo: false, Complete: parts.Count == files.Count));
            }
        }

        // Disc numbering: the disc's title table when there is one, otherwise title set by title set.
        var numbered = movies
            .OrderBy(movie => discOrder.TryGetValue((movie.TitleSet, movie.Title), out var number) ? number : int.MaxValue)
            .ThenBy(movie => movie.TitleSet)
            .ThenBy(movie => movie.Title)
            .Select((movie, index) => movie with { Title = discOrder.TryGetValue((movie.TitleSet, movie.Title), out var number) ? number : index + 1 })
            .ToList();
        return numbered;
    }

    /// <summary>
    /// T100 stage C: a whole title set (VTS_NN) as one movie, its recordings one after another in disc order: what the
    /// catalog shows as one DVD video. Null when the folder has none of it.
    /// </summary>
    public static DvdMovie? ReadTitleSet(string folder, int titleSet)
    {
        var titles = ReadMovies(folder).Where(movie => movie.TitleSet == titleSet).OrderBy(movie => movie.Title).ToList();
        if (titles.Count == 0)
        {
            return null;
        }

        if (titles.Count == 1)
        {
            return titles[0];
        }

        var parts = new List<DvdMoviePart>();
        foreach (var part in titles.SelectMany(movie => movie.Parts))
        {
            // A stretch an earlier recording already plays (a "play all" title) is not played twice.
            if (!parts.Any(seen => string.Equals(seen.Path, part.Path, StringComparison.OrdinalIgnoreCase)
                    && part.Offset < seen.Offset + seen.Length && seen.Offset < part.Offset + part.Length))
            {
                parts.Add(part);
            }
        }

        return titles[0] with
        {
            Duration = titles.All(movie => movie.Duration is not null) ? TimeSpan.FromTicks(titles.Sum(movie => movie.Duration!.Value.Ticks)) : null,
            Widescreen = titles.Any(movie => movie.Widescreen),
            Parts = parts,
            Complete = titles.All(movie => movie.Complete),
        };
    }

    /// <summary>The movie that plays from <paramref name="vobPath"/> (a title VOB); null for a menu or a file of no DVD.</summary>
    public static DvdMovie? MovieContaining(string vobPath)
    {
        var folder = Path.GetDirectoryName(vobPath);
        if (folder is null || !TitleVob().IsMatch(Path.GetFileNameWithoutExtension(vobPath)))
        {
            return null;
        }

        return ReadMovies(folder).FirstOrDefault(movie => movie.Files.Contains(vobPath, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>VIDEO_TS.IFO's title table: (title set, title in the set) → number on the disc.</summary>
    private static Dictionary<(int Set, int Title), int> ReadDiscTitles(string folder)
    {
        var result = new Dictionary<(int, int), int>();
        foreach (var name in new[] { "VIDEO_TS.IFO", "VIDEO_TS.BUP" })
        {
            var ifo = ReadSmallFile(Path.Combine(folder, name));
            if (ifo is null || !HasId(ifo, "DVDVIDEO-VMG"))
            {
                continue;
            }

            try
            {
                var table = (int)U32(ifo, 0xC4) * Sector;
                var count = U16(ifo, table);
                for (var index = 0; index < count; index++)
                {
                    var entry = table + 8 + (index * 12);
                    result.TryAdd((ifo[entry + 6], ifo[entry + 7]), index + 1);
                }

                return result;
            }
            catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException)
            {
                result.Clear();
            }
        }

        return result;
    }

    private static List<DvdMovie> ReadTitleSet(string folder, int set, List<(string Path, long Start, long Length)> files)
    {
        var stem = string.Create(CultureInfo.InvariantCulture, $"VTS_{set:00}_0");
        foreach (var extension in new[] { ".IFO", ".BUP" })
        {
            var ifo = ReadSmallFile(Path.Combine(folder, stem + extension));
            if (ifo is null || !HasId(ifo, "DVDVIDEO-VTS"))
            {
                continue;
            }

            try
            {
                var movies = ParseTitleSet(folder, set, ifo, files);
                if (movies.Count > 0)
                {
                    return movies;
                }
            }
            catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException)
            {
                // A damaged table: the copy, then the file names.
            }
        }

        return [];
    }

    internal static List<DvdMovie> ParseTitleSet(string folder, int set, byte[] ifo, List<(string Path, long Start, long Length)> files)
    {
        var video = U16(ifo, 0x200);
        var widescreen = ((video >> 10) & 3) == 3;
        var standard = ((video >> 12) & 3) switch { 0 => DvdVideoStandard.Ntsc, 1 => DvdVideoStandard.Pal, _ => DvdVideoStandard.Unknown };
        var audio = new List<string>();
        var audioCount = Math.Min(8, (int)U16(ifo, 0x202));
        for (var index = 0; index < audioCount; index++)
        {
            audio.Add((ifo[0x204 + (index * 8)] >> 5) switch { 0 => "AC-3", 2 or 3 => "MPEG", 4 => "LPCM", 6 => "DTS", _ => "Other" });
        }

        var pgci = (int)U32(ifo, 0xCC) * Sector;
        var pgcCount = U16(ifo, pgci);
        var pgcs = new List<(int Offset, bool Entry, int Title)>();
        for (var index = 0; index < pgcCount; index++)
        {
            var entry = pgci + 8 + (index * 8);
            pgcs.Add((pgci + (int)U32(ifo, entry + 4), (ifo[entry] & 0x80) != 0, ifo[entry] & 0x7F));
        }

        // The titles and their chapters (PTT): each chapter names a program chain; a title plays its chains in order.
        var titles = new List<List<int>>();
        var ptt = (int)U32(ifo, 0xC8) * Sector;
        if (ptt > 0)
        {
            var titleCount = U16(ifo, ptt);
            var end = ptt + (int)U32(ifo, ptt + 4) + 1;
            for (var title = 0; title < titleCount; title++)
            {
                var from = ptt + (int)U32(ifo, ptt + 8 + (title * 4));
                var to = title + 1 < titleCount ? ptt + (int)U32(ifo, ptt + 8 + ((title + 1) * 4)) : end;
                var chains = new List<int>();
                for (var at = from; at + 4 <= to; at += 4)
                {
                    var chain = U16(ifo, at);
                    if (chain >= 1 && chain <= pgcs.Count && !chains.Contains(chain))
                    {
                        chains.Add(chain);
                    }
                }

                titles.Add(chains);
            }
        }

        if (titles.Count == 0)
        {
            // No chapter table: the entry chains, by the title number they carry.
            foreach (var group in pgcs.Select((pgc, index) => (pgc, number: index + 1)).Where(item => item.pgc.Entry).GroupBy(item => item.pgc.Title).OrderBy(group => group.Key))
            {
                titles.Add(group.Select(item => item.number).ToList());
            }
        }

        var available = files.Count == 0 ? 0 : files[^1].Start + files[^1].Length;
        var movies = new List<DvdMovie>();
        for (var title = 0; title < titles.Count; title++)
        {
            var ranges = new List<(long Start, long End)>();
            var ticks = 0L;
            foreach (var chain in titles[title])
            {
                var pgc = pgcs[chain - 1].Offset;
                ticks += PlaybackTicks(ifo, pgc + 4);
                var cells = ifo[pgc + 3];
                var cellTable = pgc + U16(ifo, pgc + 0xE8);
                for (var cell = 0; cell < cells; cell++)
                {
                    var at = cellTable + (cell * 24);
                    var blockMode = ifo[at] >> 6;
                    var blockType = (ifo[at] >> 4) & 3;
                    if (blockType == 1 && blockMode != 1)
                    {
                        continue; // another camera angle of the same scene: the first angle plays
                    }

                    var first = (long)U32(ifo, at + 8) * Sector;
                    var last = ((long)U32(ifo, at + 20) + 1) * Sector;
                    if (last <= first)
                    {
                        continue;
                    }

                    if (ranges.Count > 0 && ranges[^1].End == first)
                    {
                        ranges[^1] = (ranges[^1].Start, last);
                    }
                    else
                    {
                        ranges.Add((first, last));
                    }
                }
            }

            if (ranges.Count == 0)
            {
                continue;
            }

            var parts = new List<DvdMoviePart>();
            foreach (var (start, end) in ranges)
            {
                foreach (var file in files)
                {
                    var from = Math.Max(start, file.Start);
                    var to = Math.Min(end, file.Start + file.Length);
                    if (to > from)
                    {
                        parts.Add(new DvdMoviePart(file.Path, from - file.Start, to - from));
                    }
                }
            }

            if (parts.Count == 0)
            {
                continue;
            }

            var complete = ranges.All(range => range.End <= available);
            movies.Add(new DvdMovie(folder, set, title + 1, ticks > 0 ? TimeSpan.FromTicks(ticks) : null, widescreen, standard, parts, audio, FromIfo: true, complete));
        }

        return movies;
    }

    /// <summary>A playback time of the IFO: hours, minutes, seconds and frames in BCD; the frame byte's top bits are the rate.</summary>
    internal static long PlaybackTicks(byte[] ifo, int at)
    {
        static int Bcd(byte value) => ((value >> 4) * 10) + (value & 0x0F);
        var hours = Bcd(ifo[at]);
        var minutes = Bcd(ifo[at + 1]);
        var seconds = Bcd(ifo[at + 2]);
        var frames = Bcd((byte)(ifo[at + 3] & 0x3F));
        var rate = (ifo[at + 3] >> 6) switch { 1 => 25.0, 3 => 30000.0 / 1001, _ => 0 };
        var total = TimeSpan.FromHours(hours) + TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(seconds);
        return total.Ticks + (rate > 0 ? (long)(frames / rate * TimeSpan.TicksPerSecond) : 0);
    }

    private static bool HasId(byte[] ifo, string id)
        => ifo.Length >= 0x300 && System.Text.Encoding.ASCII.GetString(ifo, 0, 12) == id;

    private static ushort U16(byte[] data, int at) => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at, 2));

    private static uint U32(byte[] data, int at) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at, 4));

    private static byte[]? ReadSmallFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length is > 0 and < 16 * 1024 * 1024 ? File.ReadAllBytes(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static long SafeLength(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static IEnumerable<string> SafeFiles(string folder, string pattern)
    {
        try
        {
            return Directory.GetFiles(folder, pattern);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    [GeneratedRegex(@"^VTS_(\d\d)_(\d)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TitleVob();
}
