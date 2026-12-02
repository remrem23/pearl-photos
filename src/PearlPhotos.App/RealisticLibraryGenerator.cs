using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using ImageMagick;

namespace PearlPhotos.App;

/// <summary>
/// T07: a realistic photo folder on disk, for testing Pearl on a library of 1k, 10k or 50k items: JPEG from eight
/// cameras with EXIF dates, offsets, orientation and GPS, iPhone HEIC, Live Photos (a still and its 2 s movie with an
/// Apple content identifier), PNG screenshots and messenger photos without a date, DNG, MP4/MOV videos, exact copies
/// (duplicates), long and Russian names, over twelve years in year/month folders. The same seed and size give the same
/// files. Synthetic pictures only (gradients and shapes): no real photo or name is used.
///
/// The catalog-only <see cref="PearlPhotos.Storage.SyntheticLibraryBuilder"/> (-Perf) fakes rows without files; this
/// writes the files, so importing, thumbnails, metadata, duplicates and Live Photo pairing do their real work.
/// HEIC needs an encoder Magick.NET doesn't have: the stills are written as JPEG into a queue that
/// scripts/qa-library/heic-encode.ps1 turns into HEIC with Windows' own encoder (HEIF Image Extensions).
/// </summary>
internal static class RealisticLibraryGenerator
{
    public const string HeicQueueFile = "_heic-queue.txt";
    public const string ManifestFile = "_generator.json";

    private static readonly DateTime First = new(2014, 1, 1, 9, 0, 0);
    private static readonly DateTime Last = new(2026, 10, 1, 18, 0, 0);

    private static readonly (string Make, string Model, string Prefix)[] Cameras =
    [
        ("Canon", "Canon EOS 600D", "IMG_"),
        ("NIKON CORPORATION", "NIKON D5300", "DSC_"),
        ("SONY", "ILCE-6000", "DSC0"),
        ("FUJIFILM", "X-T20", "DSCF"),
        ("samsung", "SM-G960F", "20"),
        ("Google", "Pixel 6", "PXL_"),
        ("Xiaomi", "Redmi Note 8 Pro", "IMG_"),
        ("Apple", "iPhone 8", "IMG_")
    ];

    private static readonly string[] Events =
    [
        "Отпуск", "Дача", "День рождения", "Новый год", "Море", "Горы", "Свадьба", "Выпускной", "Прогулка",
        "Trip", "Family", "Weekend", "Concert", "Зоопарк", "Поход", "Школа"
    ];

    private static readonly string[] Descriptions =
    [
        "Дача у бабушки", "Первый снег во дворе", "Кот спит на подоконнике", "Мама и папа на юбилее", "Закат над рекой",
        "Новогодний стол", "Едем на море", "Пикник в парке", "Ёлка на площади", "Сашин день рождения"
    ];

    public enum Kind
    {
        CameraJpeg,
        IPhoneHeic,
        LivePhoto,
        Screenshot,
        MessengerNoDate,
        Raw,
        Video,
        Duplicate
    }

    public sealed record PlannedItem(
        int Index,
        Kind Kind,
        string RelativePath,
        int Width,
        int Height,
        DateTime TakenLocal,
        TimeSpan Offset,
        string? Make,
        string? Model,
        ushort Orientation,
        bool Gps,
        bool Heic,
        string? MotionRelativePath,
        int DuplicateOf);

    public static async Task<int> RunAsync(string[] args)
    {
        // --generate-realistic-library <folder> <count> [--seed N] [--estimate] [--ffmpeg <path>] [--parallel N]
        if (args.Length < 3 || !int.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) || count < 1 || count > 200_000)
        {
            Console.Error.WriteLine("Usage: --generate-realistic-library <folder> <count 1..200000> [--seed N] [--estimate] [--ffmpeg <path>] [--parallel N]");
            return 2;
        }

        var output = Path.GetFullPath(args[1]);
        var seed = IntOption(args, "--seed", 7);
        var parallel = IntOption(args, "--parallel", Math.Max(1, Environment.ProcessorCount - 2));
        var plan = Plan(count, seed);
        if (args.Contains("--estimate", StringComparer.Ordinal))
        {
            PrintEstimate(plan);
            return 0;
        }

        var ffmpeg = StringOption(args, "--ffmpeg") ?? FindOnPath("ffmpeg.exe");
        if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
        {
            Console.Error.WriteLine($"The folder is not empty: {output}. The generator writes only into a new or empty folder.");
            return 2;
        }

        Directory.CreateDirectory(output);
        var clock = Stopwatch.StartNew();
        var baseClips = ffmpeg is null ? null : MakeBaseClips(ffmpeg, Path.Combine(output, "_base-clips"));
        var heicQueue = new ConcurrentQueue<string>();
        var failures = new ConcurrentBag<string>();
        var done = 0;

        // Copies of other files come last: their originals exist by then.
        foreach (var batch in new[] { plan.Where(item => item.Kind != Kind.Duplicate), plan.Where(item => item.Kind == Kind.Duplicate) })
        {
            await Parallel.ForEachAsync(batch, new ParallelOptions { MaxDegreeOfParallelism = parallel }, (item, _) =>
            {
                try
                {
                    Write(output, item, plan, baseClips, ffmpeg, heicQueue);
                }
                catch (Exception ex) when (ex is IOException or MagickException or InvalidOperationException or UnauthorizedAccessException)
                {
                    failures.Add($"{item.RelativePath}: {ex.Message}");
                }

                var finished = Interlocked.Increment(ref done);
                if (finished % 1000 == 0)
                {
                    Console.WriteLine($"  {finished:N0} of {plan.Count:N0} items ({clock.Elapsed.TotalSeconds:0} s)");
                }

                return ValueTask.CompletedTask;
            }).ConfigureAwait(false);
        }

        File.WriteAllLines(Path.Combine(output, HeicQueueFile), heicQueue.OrderBy(line => line, StringComparer.Ordinal), new UTF8Encoding(false));
        var summary = Summarize(plan, seed, ffmpeg is not null, failures.Count);
        File.WriteAllText(Path.Combine(output, ManifestFile), summary, new UTF8Encoding(false));
        Console.WriteLine(summary);
        Console.WriteLine($"Written in {clock.Elapsed.TotalSeconds:0} s; {heicQueue.Count:N0} HEIC stills wait in {HeicQueueFile}.");
        foreach (var failure in failures.Take(20))
        {
            Console.Error.WriteLine("Failed: " + failure);
        }

        return failures.IsEmpty ? 0 : 1;
    }

    /// <summary>The library's contents, decided only by <paramref name="count"/> and <paramref name="seed"/>.</summary>
    public static IReadOnlyList<PlannedItem> Plan(int count, int seed)
    {
        var items = new List<PlannedItem>(count);
        var span = (Last - First).TotalMinutes;
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < count; index++)
        {
            var random = new Random(unchecked(seed * 1_000_003 + index));
            // Time grows with the index, with bursts: a day out gives a run of photos minutes apart.
            var taken = First.AddMinutes(span * index / count + random.Next(0, 240));
            var roll = random.Next(100);
            var kind = roll switch
            {
                < 53 => Kind.CameraJpeg,
                < 71 => Kind.IPhoneHeic,
                < 77 => Kind.LivePhoto,
                < 82 => Kind.Screenshot,
                < 86 => Kind.MessengerNoDate,
                < 89 => Kind.Raw,
                < 97 => Kind.Video,
                _ => index > 20 ? Kind.Duplicate : Kind.CameraJpeg
            };

            var offset = TimeSpan.FromHours(random.Next(100) < 80 ? 3 : random.Next(-5, 9));
            if (kind is Kind.IPhoneHeic or Kind.LivePhoto)
            {
                // A HEIC written by Windows' encoder carries its date without an offset, which Pearl reads in this PC's
                // time zone: the still and its Live Photo movie then agree to the second.
                offset = TimeZoneInfo.Local.GetUtcOffset(taken);
            }
            var camera = Cameras[random.Next(Cameras.Length)];
            var large = random.Next(100) < 10;
            var portrait = random.Next(100) < 30;
            var (width, height) = kind switch
            {
                Kind.Screenshot => (828, 1792),
                Kind.Raw => (1200, 900),
                Kind.Video => (640, 360),
                _ when large => (4032, 3024),
                _ when random.Next(100) < 6 => (640, 480),
                _ => (1600, 1200)
            };
            if (portrait && kind is Kind.CameraJpeg or Kind.IPhoneHeic or Kind.LivePhoto or Kind.MessengerNoDate)
            {
                (width, height) = (height, width);
            }

            var month = taken.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var year = taken.Year.ToString(CultureInfo.InvariantCulture);
            var eventName = Events[(taken.Year * 13 + taken.Month) % Events.Length];
            string folder;
            string name;
            string? motion = null;
            var duplicateOf = -1;
            var heic = false;
            switch (kind)
            {
                case Kind.IPhoneHeic:
                case Kind.LivePhoto:
                    folder = Path.Combine("iPhone", year, month);
                    heic = kind == Kind.IPhoneHeic || random.Next(2) == 0;
                    name = $"IMG_{index % 10_000:0000}{(heic ? ".HEIC" : ".JPG")}";
                    camera = ("Apple", random.Next(2) == 0 ? "iPhone 12" : "iPhone 15 Pro", "IMG_");
                    break;
                case Kind.Screenshot:
                    folder = Path.Combine("Screenshots", year);
                    name = $"Screenshot_{taken:yyyyMMdd-HHmmss}.png";
                    break;
                case Kind.MessengerNoDate:
                    folder = Path.Combine("WhatsApp Images", year);
                    name = $"IMG-{taken:yyyyMMdd}-WA{index % 10_000:0000}.jpg";
                    break;
                case Kind.Raw:
                    folder = Path.Combine("RAW", year);
                    name = $"DSC_{index % 10_000:0000}.dng";
                    camera = Cameras[1];
                    break;
                case Kind.Video:
                    folder = Path.Combine("Видео", year);
                    name = random.Next(2) == 0 ? $"VID_{taken:yyyyMMdd_HHmmss}.mp4" : $"MVI_{index % 10_000:0000}.MOV";
                    break;
                case Kind.Duplicate:
                    folder = Path.Combine("Копии с телефона", year);
                    duplicateOf = random.Next(Math.Max(1, index - 1));
                    name = $"копия_{index:000000}.jpg";
                    break;
                default:
                    folder = Path.Combine("Камера", year, $"{month} {eventName}");
                    var descriptive = random.Next(100);
                    name = descriptive < 10
                        ? $"{Descriptions[random.Next(Descriptions.Length)]} ({index % 1000}).jpg"
                        : descriptive < 12
                            ? $"{eventName} {year} — очень длинное название фотографии, которое не помещается ни в одну строку и обрезается посередине {index}.jpg"
                            : $"{camera.Prefix}{index % 10_000:0000}.JPG";
                    break;
            }

            var relative = Path.Combine(folder, name);
            if (!usedNames.Add(relative))
            {
                relative = Path.Combine(folder, Path.GetFileNameWithoutExtension(name) + $"_{index}" + Path.GetExtension(name));
                usedNames.Add(relative);
            }

            if (kind == Kind.LivePhoto)
            {
                motion = Path.ChangeExtension(relative, ".MOV");
            }

            items.Add(new PlannedItem(
                index,
                kind,
                relative,
                width,
                height,
                taken,
                offset,
                kind is Kind.Screenshot or Kind.MessengerNoDate or Kind.Video ? null : camera.Make,
                kind is Kind.Screenshot or Kind.MessengerNoDate or Kind.Video ? null : camera.Model,
                (ushort)(kind == Kind.CameraJpeg && random.Next(100) < 5 ? 6 : 1),
                kind is Kind.IPhoneHeic or Kind.LivePhoto || (kind == Kind.CameraJpeg && random.Next(100) < 15),
                heic,
                motion,
                duplicateOf));
        }

        // A copy repeats a photo written as JPEG or PNG (never another copy).
        for (var index = 0; index < items.Count; index++)
        {
            if (items[index].Kind != Kind.Duplicate)
            {
                continue;
            }

            var source = items[index].DuplicateOf;
            while (source > 0 && items[source].Kind is not (Kind.CameraJpeg or Kind.MessengerNoDate))
            {
                source--;
            }

            items[index] = items[index] with { DuplicateOf = Math.Max(0, source) };
        }

        return items;
    }

    private static void Write(string output, PlannedItem item, IReadOnlyList<PlannedItem> plan, string[]? baseClips, string? ffmpeg, ConcurrentQueue<string> heicQueue)
    {
        var path = Path.Combine(output, item.RelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var taken = new DateTimeOffset(item.TakenLocal, item.Offset);
        switch (item.Kind)
        {
            case Kind.Duplicate:
                File.Copy(Path.Combine(output, plan[item.DuplicateOf].RelativePath), path);
                break;
            case Kind.Video:
                if (ffmpeg is null || baseClips is null)
                {
                    return;
                }

                // T200: an MP4 carries its place as Android writes it (the ©xyz atom), a MOV as an iPhone does (the
                // com.apple.quicktime.location.ISO6709 key).
                var place = VideoHasPlace(item.Index)
                    ? path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)
                        ? new[] { "-metadata", $"location={Iso6709(item.Index)}" }
                        : ["-movflags", "use_metadata_tags", "-metadata", $"com.apple.quicktime.location.ISO6709={Iso6709(item.Index)}"]
                    : [];
                RunFfmpeg(ffmpeg, ["-i", baseClips[item.Index % 6], "-c", "copy", "-map_metadata", "-1", .. place,
                    "-metadata", $"creation_time={taken.UtcDateTime:yyyy-MM-ddTHH:mm:ss}.000000Z", path]);
                break;
            case Kind.LivePhoto:
                WritePicture(item, item.Heic ? HeicSource(output, path) : path, withExif: true);
                if (item.Heic)
                {
                    heicQueue.Enqueue(Queue(output, path, taken, item.Gps ? Place(item.Index) : null));
                }

                if (ffmpeg is not null && baseClips is not null)
                {
                    var motion = Path.Combine(output, item.MotionRelativePath!);
                    var identifier = new Guid(unchecked(item.Index * 7919), 0x4c49, 0x5645, 0, 0, 0, 0, 0, 0, 0, 7).ToString().ToUpperInvariant();
                    RunFfmpeg(ffmpeg, ["-i", baseClips[6 + item.Index % 2], "-c", "copy", "-map_metadata", "-1", "-movflags", "use_metadata_tags",
                        "-metadata", $"com.apple.quicktime.content.identifier={identifier}",
                        "-metadata", $"com.apple.quicktime.creationdate={taken:yyyy-MM-ddTHH:mm:sszzz}",
                        "-metadata", "com.apple.quicktime.make=Apple",
                        // T200: an iPhone writes the photo's place into its movie too.
                        "-metadata", $"com.apple.quicktime.location.ISO6709={Iso6709(item.Index)}",
                        "-metadata", $"creation_time={taken.UtcDateTime:yyyy-MM-ddTHH:mm:ss}.000000Z", motion]);
                    SetTimes(motion, taken);
                }

                break;
            case Kind.IPhoneHeic:
                WritePicture(item, HeicSource(output, path), withExif: true);
                heicQueue.Enqueue(Queue(output, path, taken, item.Gps ? Place(item.Index) : null));
                return;
            default:
                WritePicture(item, path, withExif: item.Kind is not (Kind.Screenshot or Kind.MessengerNoDate));
                break;
        }

        if (File.Exists(path))
        {
            SetTimes(path, taken);
        }
    }

    private static string HeicSource(string output, string heicPath)
        => Path.Combine(output, "_heic-sources", Path.GetRelativePath(output, Path.ChangeExtension(heicPath, ".jpg")));

    /// <summary>source|destination|taken[|latitude,longitude] (T200: the place for the HEIC's EXIF).</summary>
    private static string Queue(string output, string heicPath, DateTimeOffset taken, (double Latitude, double Longitude)? place = null)
        => $"{HeicSource(output, heicPath)}|{heicPath}|{taken:O}"
           + (place is { } where ? FormattableString.Invariant($"|{where.Latitude},{where.Longitude}") : "");

    private static void SetTimes(string path, DateTimeOffset taken)
    {
        File.SetCreationTimeUtc(path, taken.UtcDateTime);
        File.SetLastWriteTimeUtc(path, taken.UtcDateTime);
    }

    /// <summary>A picture that compresses like a photo: gradients, shapes and fine grain, never the same twice.</summary>
    private static void WritePicture(PlannedItem item, string path, bool withExif)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var random = new Random(item.Index * 31 + 5);
        var (width, height) = item.Orientation == 6 ? (item.Height, item.Width) : (item.Width, item.Height);
        var pixels = new byte[width * height * 3];
        var (r0, g0, b0) = (random.Next(256), random.Next(256), random.Next(256));
        var (r1, g1, b1) = (random.Next(256), random.Next(256), random.Next(256));
        var shapes = Enumerable.Range(0, 6).Select(_ => (X: random.Next(width), Y: random.Next(height), R: random.Next(20, Math.Max(21, width / 4)), C: (byte)random.Next(256))).ToArray();
        var grain = item.Kind == Kind.Screenshot ? 0 : item.Kind == Kind.Raw ? 3 : 10;
        uint state = (uint)(item.Index * 2654435761u) | 1;
        for (var y = 0; y < height; y++)
        {
            var t = (double)y / height;
            var rowR = r0 + (r1 - r0) * t;
            var rowG = g0 + (g1 - g0) * t;
            var rowB = b0 + (b1 - b0) * t;
            var offset = y * width * 3;
            for (var x = 0; x < width; x++)
            {
                var shade = 0;
                foreach (var shape in shapes)
                {
                    var dx = x - shape.X;
                    var dy = y - shape.Y;
                    if (dx * dx + dy * dy < shape.R * shape.R)
                    {
                        shade = shape.C - 128;
                        break;
                    }
                }

                state ^= state << 13;
                state ^= state >> 17;
                state ^= state << 5;
                var noise = grain == 0 ? 0 : (int)(state % (uint)(grain * 2 + 1)) - grain;
                pixels[offset++] = Clamp(rowR + shade / 2 + noise);
                pixels[offset++] = Clamp(rowG + shade / 3 + noise);
                pixels[offset++] = Clamp(rowB - shade / 2 + noise);
            }
        }

        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension == ".dng")
        {
            var sign = item.Offset < TimeSpan.Zero ? "-" : "+";
            MinimalDngWriter.Write(path, pixels, width, height, item.Make ?? "NIKON CORPORATION", item.Model ?? "NIKON D5300", item.TakenLocal,
                sign + item.Offset.ToString(@"hh\:mm", CultureInfo.InvariantCulture), item.Orientation);
            return;
        }

        using var image = new MagickImage(pixels, new PixelReadSettings((uint)width, (uint)height, StorageType.Char, PixelMapping.RGB));
        image.Format = extension switch
        {
            ".png" => MagickFormat.Png,
            _ => MagickFormat.Jpeg
        };
        if (image.Format == MagickFormat.Jpeg)
        {
            image.Quality = 88;
        }
        else if (image.Format == MagickFormat.Tiff)
        {
            image.Settings.Compression = CompressionMethod.Zip;
        }

        if (withExif)
        {
            var exif = new ExifProfile();
            var stamp = item.TakenLocal.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture);
            exif.SetValue(ExifTag.DateTimeOriginal, stamp);
            exif.SetValue(ExifTag.DateTimeDigitized, stamp);
            exif.SetValue(ExifTag.OffsetTimeOriginal, (item.Offset < TimeSpan.Zero ? "-" : "+") + item.Offset.ToString(@"hh\:mm", CultureInfo.InvariantCulture));
            if (item.Make is not null)
            {
                exif.SetValue(ExifTag.Make, item.Make);
                exif.SetValue(ExifTag.Model, item.Model!);
            }

            exif.SetValue(ExifTag.Orientation, item.Orientation);
            if (item.Gps)
            {
                var (latitude, longitude) = Place(item.Index);
                exif.SetValue(ExifTag.GPSLatitudeRef, latitude < 0 ? "S" : "N");
                exif.SetValue(ExifTag.GPSLatitude, DegreesMinutesSeconds(latitude));
                exif.SetValue(ExifTag.GPSLongitudeRef, longitude < 0 ? "W" : "E");
                exif.SetValue(ExifTag.GPSLongitude, DegreesMinutesSeconds(longitude));
            }

            image.SetProfile(exif);
        }

        image.Write(path);
    }

    private static byte Clamp(double value) => (byte)Math.Clamp((int)value, 0, 255);

    /// <summary>
    /// T200: where an item was taken: one of a dozen places around the world (so a map has spread-out clusters), a few
    /// kilometres apart within each. The same item always gets the same place.
    /// </summary>
    internal static (double Latitude, double Longitude) Place(int index)
    {
        (double Lat, double Lon)[] places =
        [
            (48.8566, 2.3522), (40.7128, -74.0060), (35.6762, 139.6503), (-33.8688, 151.2093), (-22.9068, -43.1729),
            (41.9028, 12.4964), (34.0522, -118.2437), (-33.9249, 18.4241), (64.1466, -21.9426), (1.3521, 103.8198),
            (37.9838, 23.7275), (19.4326, -99.1332)
        ];
        var random = new Random(index * 7 + 3);
        var place = places[(index / 7) % places.Length];
        return (Math.Round(place.Lat + (random.NextDouble() - 0.5) * 0.08, 6), Math.Round(place.Lon + (random.NextDouble() - 0.5) * 0.08, 6));
    }

    private static Rational[] DegreesMinutesSeconds(double value)
    {
        var degrees = Math.Abs(value);
        var whole = Math.Floor(degrees);
        var minutes = Math.Floor((degrees - whole) * 60);
        var seconds = ((degrees - whole) * 60 - minutes) * 60;
        return [new Rational((uint)whole, 1), new Rational((uint)minutes, 1), new Rational((uint)Math.Round(seconds * 100), 100)];
    }

    /// <summary>T200: a place as QuickTime writes it (ISO 6709): "+48.8566+002.3522/".</summary>
    internal static string Iso6709(int index)
    {
        var (latitude, longitude) = Place(index);
        return latitude.ToString("+00.0000;-00.0000", CultureInfo.InvariantCulture) + longitude.ToString("+000.0000;-000.0000", CultureInfo.InvariantCulture) + "/";
    }

    /// <summary>T200: two of every three videos carry where they were taken (as phones write it).</summary>
    internal static bool VideoHasPlace(int index) => index % 3 != 0;

    /// <summary>Six video clips (H.264, 640 x 360, 3-8 s) and two Live Photo movies (2 s); every video is one of them with its own date.</summary>
    private static string[] MakeBaseClips(string ffmpeg, string folder)
    {
        Directory.CreateDirectory(folder);
        var clips = new List<string>();
        for (var index = 0; index < 8; index++)
        {
            var live = index >= 6;
            var clip = Path.Combine(folder, live ? $"live{index}.mov" : $"clip{index}.mp4");
            var seconds = live ? 2 : 3 + index;
            var size = live ? "480x360" : "640x360";
            RunFfmpeg(ffmpeg, ["-f", "lavfi", "-i", $"testsrc2=size={size}:rate=24:duration={seconds}", "-f", "lavfi", "-i", $"sine=frequency={220 + index * 55}:duration={seconds}",
                "-vf", $"hue=h={index * 45}", "-c:v", "libx264", "-preset", "veryfast", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", clip]);
            clips.Add(clip);
        }

        return clips.ToArray();
    }

    private static void RunFfmpeg(string ffmpeg, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true };
        foreach (var argument in new[] { "-y", "-hide_banner", "-loglevel", "error" }.Concat(arguments))
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("ffmpeg did not start.");
        var errors = process.StandardError.ReadToEnd();
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"ffmpeg failed: {errors.Trim()}");
        }
    }

    private static void PrintEstimate(IReadOnlyList<PlannedItem> plan)
    {
        // Bytes per file measured on generated samples (T07): JPEG/HEIC by pixel count, the rest by kind.
        long Size(PlannedItem item) => item.Kind switch
        {
            Kind.Video => 900_000,
            Kind.Screenshot => 60_000,
            Kind.Raw => 3_300_000,
            Kind.Duplicate => 700_000,
            _ => (long)(item.Width * (long)item.Height * (item.Heic ? 0.16 : 0.36))
        } + (item.MotionRelativePath is null ? 0 : 300_000);
        var total = plan.Sum(Size);
        Console.WriteLine($"{plan.Count:N0} items, {plan.Count + plan.Count(item => item.MotionRelativePath is not null):N0} files; about {total / 1e9:0.0} GB");
        foreach (var group in plan.GroupBy(item => item.Kind).OrderBy(group => group.Key))
        {
            Console.WriteLine($"  {group.Key}: {group.Count():N0} ({group.Sum(Size) / 1e9:0.00} GB)");
        }
    }

    private static string Summarize(IReadOnlyList<PlannedItem> plan, int seed, bool videos, int failures)
    {
        var builder = new StringBuilder();
        builder.AppendLine("{");
        builder.AppendLine($"  \"items\": {plan.Count},");
        builder.AppendLine($"  \"seed\": {seed},");
        builder.AppendLine($"  \"videos\": {(videos ? "true" : "false")},");
        builder.AppendLine($"  \"failures\": {failures},");
        foreach (var group in plan.GroupBy(item => item.Kind).OrderBy(group => group.Key))
        {
            builder.AppendLine($"  \"{group.Key}\": {group.Count()},");
        }

        builder.AppendLine($"  \"years\": \"{plan.Min(item => item.TakenLocal.Year)}-{plan.Max(item => item.TakenLocal.Year)}\"");
        builder.AppendLine("}");
        return builder.ToString();
    }

    /// <summary>
    /// A smaller library from a full one without copying: every n-th item of the full plan (so it still spans all twelve
    /// years), as hard links to the same files on the same drive. --link-realistic-subset &lt;full&gt; &lt;target&gt; &lt;count&gt;
    /// </summary>
    public static int LinkSubset(string[] args)
    {
        if (args.Length < 4 || !int.TryParse(args[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) || count < 1)
        {
            Console.Error.WriteLine("Usage: --link-realistic-subset <full-folder> <target-folder> <count> [--seed N]");
            return 2;
        }

        var full = Path.GetFullPath(args[1]);
        var target = Path.GetFullPath(args[2]);
        var manifest = File.ReadAllText(Path.Combine(full, ManifestFile));
        var fullCount = int.Parse(System.Text.RegularExpressions.Regex.Match(manifest, "\"items\": ([0-9]+)").Groups[1].Value, CultureInfo.InvariantCulture);
        var seed = int.Parse(System.Text.RegularExpressions.Regex.Match(manifest, "\"seed\": ([0-9]+)").Groups[1].Value, CultureInfo.InvariantCulture);
        if (count > fullCount)
        {
            Console.Error.WriteLine($"The full folder has {fullCount:N0} items, fewer than {count:N0}.");
            return 2;
        }

        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
        {
            Console.Error.WriteLine($"The folder is not empty: {target}.");
            return 2;
        }

        var plan = Plan(fullCount, seed);
        var stride = (double)fullCount / count;
        var chosen = Enumerable.Range(0, count).Select(position => plan[(int)(position * stride)]).ToList();
        foreach (var item in chosen)
        {
            foreach (var relative in new[] { item.RelativePath, item.MotionRelativePath }.OfType<string>())
            {
                var source = Path.Combine(full, relative);
                if (!File.Exists(source))
                {
                    continue;
                }

                var link = Path.Combine(target, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(link)!);
                if (!CreateHardLink(link, source, IntPtr.Zero))
                {
                    throw new IOException($"Could not link {relative} (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}).");
                }
            }
        }

        var summary = Summarize(chosen, seed, File.Exists(Path.Combine(full, "_base-clips", "clip0.mp4")), 0)
            .Replace($"\"items\": {chosen.Count},", $"\"items\": {chosen.Count},\n  \"subsetOf\": {fullCount},", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(target, ManifestFile), summary, new UTF8Encoding(false));
        Console.WriteLine(summary);
        return 0;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string link, string existing, IntPtr security);

    /// <summary>
    /// After the folder is in a library: favorites (every 29th item) and albums as people make them: a trip of each
    /// summer, the best ones (every 50th, the large album spread over the whole library) and a small one.
    /// --decorate-realistic-library &lt;library&gt;
    /// </summary>
    public static async Task<int> DecorateAsync(string libraryRoot)
    {
        var paths = PearlPhotos.Core.LibraryPaths.FromRoot(libraryRoot);
        var assets = new PearlPhotos.Storage.AssetRepository(paths);
        var albums = new PearlPhotos.Storage.AlbumRepository(paths);
        var rows = new List<(string Id, DateTimeOffset? Taken)>();
        await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = paths.DatabaseFile, Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            await connection.OpenAsync().ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT id, taken_at_utc FROM assets WHERE is_deleted = 0 AND media_type <> 'LivePhotoMotion' ORDER BY original_filename, id;";
            await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                rows.Add((reader.GetString(0), reader.IsDBNull(1) ? null : DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture)));
            }
        }

        var favorites = 0;
        for (var index = 0; index < rows.Count; index += 29)
        {
            await assets.SetFavoriteAsync(rows[index].Id, isFavorite: true).ConfigureAwait(false);
            favorites++;
        }

        var made = new List<string>();
        async Task AlbumAsync(string name, IEnumerable<string> ids)
        {
            var list = ids.ToList();
            if (list.Count == 0)
            {
                return;
            }

            var album = await albums.CreateAsync(name).ConfigureAwait(false);
            await albums.AddAssetsAsync(album.AlbumId, list).ConfigureAwait(false);
            made.Add($"{name}: {list.Count:N0}");
        }

        foreach (var year in rows.Where(row => row.Taken is not null).Select(row => row.Taken!.Value.Year).Distinct().Order())
        {
            await AlbumAsync($"Лето {year}", rows.Where(row => row.Taken is { Month: 7 or 8 } taken && taken.Year == year).Select(row => row.Id)).ConfigureAwait(false);
        }

        await AlbumAsync("Лучшие", rows.Where((_, index) => index % 50 == 0).Select(row => row.Id)).ConfigureAwait(false);
        await AlbumAsync("Для печати", rows.Where((_, index) => index % 997 == 3).Select(row => row.Id)).ConfigureAwait(false);
        Console.WriteLine($"Favorites: {favorites:N0}; albums: {made.Count} ({string.Join(", ", made)})");
        return 0;
    }

    private static int IntOption(string[] args, string name, int fallback)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length && int.TryParse(args[index + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
    }

    private static string? StringOption(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static string? FindOnPath(string executable)
        => (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(Path.IsPathFullyQualified)
            .Select(folder => Path.Combine(folder, executable))
            .FirstOrDefault(File.Exists);
}
