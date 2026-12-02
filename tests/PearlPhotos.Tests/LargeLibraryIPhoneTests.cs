using System.Diagnostics;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using Xunit.Abstractions;

namespace PearlPhotos.Tests;

/// <summary>Runs only when PEARL_PHOTOS_LARGE_TESTS is set (scripts/qa-library-large.ps1): too long for -Quick and -Full.</summary>
public sealed class LargeLibraryFactAttribute : FactAttribute
{
    public const string Variable = "PEARL_PHOTOS_LARGE_TESTS";

    public LargeLibraryFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Variable)))
        {
            Skip = $"Large library test: set {Variable}=1 (scripts/qa-library-large.ps1).";
        }
    }
}

/// <summary>
/// T07: the iPhone page with a fake iPhone of PEARL_PHOTOS_LARGE_IPHONE_MONTHS month folders of 1,000 files (20 by
/// default), on top of the large library in PEARL_PHOTOS_LARGE_LIBRARY when set (else a new empty one): the first full
/// read, the saved list when the same iPhone is plugged in again the next day, and a new month of 1,000 photos since
/// then. The numbers go to the test output and to PEARL_PHOTOS_LARGE_REPORT when set.
/// </summary>
[Collection("Saved list timing")]
public sealed class LargeLibraryIPhoneTests(ITestOutputHelper output)
{
    [LargeLibraryFact]
    public async Task A_large_iphone_shows_its_saved_list_and_finds_a_new_month()
    {
        var months = int.TryParse(Environment.GetEnvironmentVariable("PEARL_PHOTOS_LARGE_IPHONE_MONTHS"), out var value) ? value : 20;
        var files = months * 1000;
        var lines = new List<string>();
        void Note(string line)
        {
            output.WriteLine(line);
            lines.Add(line);
        }

        await using var library = Environment.GetEnvironmentVariable("PEARL_PHOTOS_LARGE_LIBRARY") is { Length: > 0 } large
            ? IPhoneCampaignStageATests.TestLibrary.Existing(large)
            : await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months);
        var now = new IPhoneFastRescanTests.StepClock(new DateTimeOffset(2026, 10, 29, 20, 0, 0, TimeSpan.Zero));
        var clock = Stopwatch.StartNew();
        await using (var first = await IPhoneFastRescanPageTests.Page.OpenAsync(library, phone, now))
        {
            await first.ViewModel.RefreshIPhoneDevicesAsync();
            await first.ViewModel.ScanIPhoneAsync();
            await first.ViewModel.IPhoneCheckTask;
            Assert.Equal(files, first.ViewModel.IPhoneMediaCandidates.Count);
        }

        Note($"| iPhone of {files:N0}: first full read and list | {clock.Elapsed.TotalSeconds:0.0} s |");

        // Plugged in again the next day, nothing new: the saved list at once, then the check.
        now.Now = now.Now.AddDays(1);
        phone.Reconnect();
        await using (var again = await IPhoneFastRescanPageTests.Page.OpenAsync(library, phone, now))
        {
            clock.Restart();
            await again.ViewModel.RefreshIPhoneDevicesAsync();
            var listed = clock.Elapsed;
            Assert.True(again.ViewModel.IPhoneMediaCandidates.Count >= files);
            await again.ViewModel.IPhoneCheckTask;
            Note($"| iPhone of {files:N0}: saved list on screen | {listed.TotalMilliseconds:0} ms |");
            Note($"| iPhone of {files:N0}: check that nothing is new | {clock.Elapsed.TotalSeconds:0.0} s |");
            Assert.False(again.ViewModel.HasIPhoneNewItems);
        }

        // A month later: 1,000 new photos in a new month folder, all taken since the last visit.
        now.Now = now.Now.AddDays(30);
        var newMonth = $"{now.Now:yyyyMM}__";
        for (var index = 0; index < 1000; index++)
        {
            phone.Add(newMonth, $"IMG_N{index:0000}.JPG", BitConverter.GetBytes(10_000_000 + index), now.Now.AddDays(-20).AddMinutes(index));
        }

        phone.Reconnect();
        await using (var later = await IPhoneFastRescanPageTests.Page.OpenAsync(library, phone, now))
        {
            clock.Restart();
            await later.ViewModel.RefreshIPhoneDevicesAsync();
            var listed = clock.Elapsed;
            await later.ViewModel.IPhoneCheckTask;
            Note($"| iPhone of {files:N0} + new month of 1,000: saved list on screen | {listed.TotalMilliseconds:0} ms |");
            Note($"| iPhone of {files:N0} + new month of 1,000: check finds them | {clock.Elapsed.TotalSeconds:0.0} s |");
            Assert.True(later.ViewModel.HasIPhoneNewItems);
            Assert.Equal(1000, later.ViewModel.IPhoneNewItems.Count);
        }

        if (Environment.GetEnvironmentVariable("PEARL_PHOTOS_LARGE_REPORT") is { Length: > 0 } report)
        {
            File.AppendAllLines(report, lines);
        }
    }
}
