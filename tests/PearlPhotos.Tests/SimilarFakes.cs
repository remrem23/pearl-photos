using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearlPhotos.Core;

namespace PearlPhotos.Tests;

/// <summary>
/// T160: a Similar photos search that answers from memory (months, groups, progress) and records the decisions, with
/// drawn pictures for the shots (a summer evening at a dacha: the person and the dog move a little from shot to shot).
/// </summary>
internal sealed class FakeSimilarService : ISimilarPhotosService
{
    public List<SimilarMonth> Months { get; } = [];

    public Dictionary<string, List<SimilarGroup>> Groups { get; } = new(StringComparer.Ordinal);

    public SimilarSearchProgress Progress { get; set; } = new(SimilarSearchState.Done, 1000, 1000, 0, null, []);

    public int MonthsReviewed { get; set; }

    public int TotalTrashed { get; set; }

    public List<string> Different { get; } = [];

    public List<(string Group, string Asset)> TakenOut { get; } = [];

    public List<(string Month, int Kept, int Trashed)> Reviewed { get; } = [];

    public List<string> Unmarked { get; } = [];

    public List<SimilarDismissal> Dismissals { get; } = [];

    public int Starts { get; private set; }

    public bool Paused { get; private set; }

    public event EventHandler<SimilarSearchProgress>? ProgressChanged;

    public void Raise(SimilarSearchProgress progress)
    {
        Progress = progress;
        ProgressChanged?.Invoke(this, progress);
    }

    public Task<SimilarOverview> GetOverviewAsync(LibraryPaths paths, CancellationToken ct = default)
        => Task.FromResult(new SimilarOverview(Months.ToList(), MonthsReviewed, TotalTrashed, Progress));

    public Task<IReadOnlyList<SimilarGroup>> GetMonthGroupsAsync(LibraryPaths paths, string monthKey, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<SimilarGroup>>(Groups.TryGetValue(monthKey, out var groups) ? groups : []);

    public Task<SimilarSearchProgress> GetProgressAsync(LibraryPaths paths, CancellationToken ct = default) => Task.FromResult(Progress);

    public Task StartSearchAsync(LibraryPaths paths, CancellationToken ct = default)
    {
        Starts++;
        return Task.CompletedTask;
    }

    public void PauseSearch() => Paused = true;

    public void ResumeSearch() => Paused = false;

    public Task MarkDifferentAsync(LibraryPaths paths, string groupId, CancellationToken ct = default)
    {
        Different.Add(groupId);
        return Task.CompletedTask;
    }

    public Task RemoveFrameFromGroupAsync(LibraryPaths paths, string groupId, string assetId, CancellationToken ct = default)
    {
        TakenOut.Add((groupId, assetId));
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<SimilarDismissal>> ListDismissalsAsync(LibraryPaths paths, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<SimilarDismissal>>(Dismissals.ToList());

    public Task RestoreDismissalAsync(LibraryPaths paths, string dismissalId, CancellationToken ct = default)
    {
        Dismissals.RemoveAll(dismissal => dismissal.DismissalId == dismissalId);
        return Task.CompletedTask;
    }

    public Task MarkMonthReviewedAsync(LibraryPaths paths, string monthKey, int kept, int trashed, CancellationToken ct = default)
    {
        Reviewed.Add((monthKey, kept, trashed));
        var index = Months.FindIndex(month => month.MonthKey == monthKey);
        if (index >= 0)
        {
            Months[index] = Months[index] with { IsReviewed = true, KeptCount = kept, TrashedCount = trashed, ReviewedAtUtc = DateTimeOffset.UtcNow };
        }

        MonthsReviewed = Months.Count(month => month.IsReviewed);
        TotalTrashed = Months.Sum(month => month.TrashedCount);
        return Task.CompletedTask;
    }

    public Task UnmarkMonthReviewedAsync(LibraryPaths paths, string monthKey, CancellationToken ct = default)
    {
        Unmarked.Add(monthKey);
        var index = Months.FindIndex(month => month.MonthKey == monthKey);
        if (index >= 0)
        {
            Months[index] = Months[index] with { IsReviewed = false, KeptCount = 0, TrashedCount = 0, ReviewedAtUtc = null };
        }

        MonthsReviewed = Months.Count(month => month.IsReviewed);
        TotalTrashed = Months.Sum(month => month.TrashedCount);
        return Task.CompletedTask;
    }

    /// <summary>
    /// The mock's picture: November 2026 with 12 groups (a burst of 7 at the dacha first, a copy of 3 files), October with
    /// 27, September with 9, August gone through (kept 31, to Trash 74), July with 2 groups marked "different".
    /// </summary>
    public static FakeSimilarService Mock(string pictures, bool worst = false)
    {
        var fake = new FakeSimilarService();
        var camera = worst ? new string('Ж', 60) + "📸" + "家庭相机" : "iPhone 15 Pro";
        var album = worst ? "ОченьДлинноеИмяАльбомаБезЕдиногоПробела_" + "صور العائلة" + "🙂" : "Лето на даче";
        var folder = worst ? @"G:\Фото\" + new string('Д', 90) + @"\WhatsApp Images 🙂" : "WhatsApp";
        var start = new DateTimeOffset(2026, 11, 14, 18, 42, 5, TimeSpan.FromHours(3));
        var november = new List<SimilarGroup>();
        var series = Enumerable.Range(0, 7).Select(index => Frame(pictures, $"n1-{index}", start.AddSeconds(index), camera, index,
            favorite: index == 1, albums: index == 3 ? [album] : [], name: worst && index == 0 ? new string('Я', 120) + ".HEIC" : $"IMG_{4210 + index}.HEIC")).ToList();
        // T163: shot 1 was taken with its RAW; T162: a messenger's copy of shot 3 stands right after it.
        series[0] = series[0] with { RawPairAssetId = "n1-0-raw" };
        series.Insert(3, Frame(pictures, "n1-2-copy", start.AddSeconds(2).AddDays(1), null, 2, size: 410_000, width: 1600, height: 1200, format: "JPEG", source: folder)
            with { CopyOfAssetId = "n1-2", CopyOfFrameNumber = 3 });
        var dacha = worst ? "ПапкаСОченьДлиннымИменемБезПробелов_" + new string('Д', 60) + "🏡" : "Дача 2026";
        november.Add(new SimilarGroup("g-dacha", SimilarGroupKind.Series, "2026-11", start, start.AddSeconds(6), camera, series, dacha));
        var copyAt = start.AddDays(-3);
        november.Add(new SimilarGroup("g-copy", SimilarGroupKind.Copy, "2026-11", copyAt, copyAt.AddDays(2), null,
        [
            Frame(pictures, "c-0", copyAt, camera, 3, size: 4_300_000, width: 4032, height: 3024, format: "HEIC", source: "iPhone 15 Pro"),
            Frame(pictures, "c-1", copyAt.AddDays(1), null, 3, size: 410_000, width: 1600, height: 1200, format: "JPEG", source: folder),
            Frame(pictures, "c-2", copyAt.AddDays(2), null, 3, size: 1_900_000, width: 4032, height: 3024, format: "JPEG", source: worst ? folder : "Сохранённые")
        ]));
        for (var group = 3; group <= 12; group++)
        {
            var at = start.AddDays(-group).AddHours(group);
            november.Add(new SimilarGroup($"g-{group}", SimilarGroupKind.Series, "2026-11", at, at.AddSeconds(3), camera,
                Enumerable.Range(0, 2 + group % 4).Select(index => Frame(pictures, $"n{group}-{index}", at.AddSeconds(index), camera, (index * 3 + group) % 7,
                    favorite: group == 5 && index == 1)).ToList()));
        }

        fake.Groups["2026-11"] = november;
        fake.Months.Add(new SimilarMonth("2026-11", 2026, 11, 12, 9, 3, november.Sum(group => group.Frames.Count), 3, false, null, 0, 0, 0, false));
        fake.Months.Add(new SimilarMonth("2026-10", 2026, 10, 27, 22, 5, 130, 7, false, null, 0, 0, 0, false));
        fake.Months.Add(new SimilarMonth("2026-09", 2026, 9, 9, 9, 0, 41, 2, false, null, 0, 0, 0, false));
        fake.Months.Add(new SimilarMonth("2026-08", 2026, 8, 30, 25, 5, 105, 8, true, DateTimeOffset.UtcNow.AddDays(-20), 31, 74, 0, false));
        fake.Months.Add(new SimilarMonth("2026-07", 2026, 7, 2, 2, 0, 6, 1, true, DateTimeOffset.UtcNow.AddDays(-40), 0, 0, 2, false));
        fake.MonthsReviewed = 2;
        fake.TotalTrashed = 186;
        fake.Dismissals.Add(new SimilarDismissal("d-1", SimilarDismissalKind.Different, ["a", "b", "c", "d", "e"], null, DateTimeOffset.UtcNow.AddDays(-40)));
        fake.Dismissals.Add(new SimilarDismissal("d-2", SimilarDismissalKind.FrameRemoved, ["f", "g"], "f", DateTimeOffset.UtcNow.AddDays(-12)));
        return fake;
    }

    private static SimilarFrame Frame(string pictures, string id, DateTimeOffset at, string? camera, int pose, bool favorite = false,
        IReadOnlyList<string>? albums = null, string? name = null, long size = 4_100_000, int width = 4032, int height = 3024, string format = "HEIC", string? source = null)
        => new(id, at, size + pose * 37_000, width, height, format, name ?? $"IMG_{id}.HEIC", source, camera, favorite, albums ?? [], false,
            SimilarPictures.Draw(pictures, pose));
}

/// <summary>The drawn pictures (written once per pose into a folder).</summary>
internal static class SimilarPictures
{
    public static string Draw(string folder, int pose)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"scene-{pose}.png");
        if (File.Exists(path))
        {
            return path;
        }

        const int width = 1200;
        const int height = 800;
        var visual = new DrawingVisual();
        using (var g = visual.RenderOpen())
        {
            var sky = new LinearGradientBrush(Color.FromRgb(0xF6, 0xB9, 0x8A), Color.FromRgb(0xFC, 0xEB, 0xD6), 90);
            g.DrawRectangle(sky, null, new Rect(0, 0, width, height));
            g.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xFF, 0xE3, 0xA3)), null, new Point(928, 256), 80, 80);
            g.DrawGeometry(new SolidColorBrush(Color.FromRgb(0x7F, 0xA3, 0x6A)), null, Geometry.Parse("M0,528 Q280,416 600,488 T1200,464 V800 H0Z"));
            g.DrawGeometry(new SolidColorBrush(Color.FromRgb(0x5E, 0x8A, 0x50)), null, Geometry.Parse("M0,600 Q360,528 680,584 T1200,560 V800 H0Z"));
            g.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xC9, 0x8B, 0x5A)), null, new Rect(112, 384, 184, 160));
            g.DrawGeometry(new SolidColorBrush(Color.FromRgb(0x8E, 0x4F, 0x3A)), null, Geometry.Parse("M88,392 L204,304 L320,392Z"));
            g.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x6B, 0x4A, 0x2E)), null, new Rect(1000, 368, 24, 208));
            g.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x4E, 0x7A, 0x3E)), null, new Point(1012, 344), 88, 88);
            var x = (pose - 3) * 26;
            var skin = new SolidColorBrush(Color.FromRgb(0xF1, 0xC7, 0xA5));
            g.DrawEllipse(skin, null, new Point(600 + x, 416), 36, 36);
            g.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x5A, 0x45, 0xD6)), null, new Rect(564 + x, 452, 72, 120), 28, 28);
            var arm = new Pen(skin, 20) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            g.DrawLine(arm, new Point(572 + x, 472), pose % 2 == 1 ? new Point(512 + x, 392) : new Point(536 + x, 552));
            g.DrawLine(arm, new Point(628 + x, 472), new Point(664 + x, 552));
            var dog = new SolidColorBrush(Color.FromRgb(0x8B, 0x5E, 0x3C));
            g.DrawEllipse(dog, null, new Point(784 + pose * 20, 624), 52, 28);
            g.DrawEllipse(dog, null, new Point(832 + pose * 20, 600), 22, 22);
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
        return path;
    }
}
