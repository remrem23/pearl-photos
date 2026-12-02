using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>What Pearl remembers of an iPhone (schema v17, T73b): devices, folders and files, kept by key, never by number.</summary>
public sealed class IPhoneMemoryStoreTests
{
    private static readonly DateTimeOffset Day1 = new(2026, 10, 29, 20, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Day2 = Day1.AddDays(1);

    [Fact]
    public async Task A_device_is_remembered_by_its_key_and_its_previous_visit_moves_on()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var store = new IPhoneMemoryStore(library.Paths);

        var first = await store.BeginVisitAsync("iphone-366a0767915b", "Apple iPhone", "iPhone XS", Day1);
        Assert.Null(first.PreviousVisitUtc);
        await store.TouchAsync(first.Id, Day1.AddMinutes(20));

        // Back a few minutes later (a pulled cable, a lock): the same visit.
        var resumed = await store.BeginVisitAsync("iphone-366a0767915b", "Apple iPhone", null, Day1.AddMinutes(25));
        Assert.Null(resumed.PreviousVisitUtc);

        var again = await store.BeginVisitAsync("iphone-366a0767915b", "Apple iPhone", null, Day2);
        Assert.Equal(first.Id, again.Id);
        Assert.Equal(Day1.AddMinutes(25), again.PreviousVisitUtc);
        Assert.Equal("iPhone XS", again.Model);
        Assert.Single(await store.ListDevicesAsync());
    }

    [Fact]
    public async Task A_folder_read_in_full_stays_read_until_its_count_changes()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var store = new IPhoneMemoryStore(library.Paths);
        var device = await store.BeginVisitAsync("iphone-a", "Apple iPhone", null, Day1);

        await store.SaveListingAsync(device.Id, new Dictionary<string, int> { ["Internal Storage/202409__"] = 2, ["Internal Storage/202501__"] = 3 }, Day1);
        Assert.All(await store.ListFoldersAsync(device.Id), folder => Assert.False(folder.IsRead));

        await store.SaveFolderAsync(device.Id, "Internal Storage/202501__", [File("IMG_1.HEIC", 10), File("IMG_1.MOV", 20), File("IMG_2.JPG", 30)], objectsRead: 3, Day1);
        var folders = (await store.ListFoldersAsync(device.Id)).ToDictionary(folder => folder.Path);
        Assert.True(folders["Internal Storage/202501__"].IsRead);
        Assert.False(folders["Internal Storage/202409__"].IsRead);
        Assert.Equal("Internal Storage/202501__", folders.Values.First().Path);

        // A folder not listed is told and kept: an iPhone can hide folders. Listed with the same count: still read.
        var hidden = await store.SaveListingAsync(device.Id, new Dictionary<string, int> { ["Internal Storage/202501__"] = 3 }, Day2, leftOutMayBeThere: true);
        Assert.Equal(["Internal Storage/202409__"], hidden);
        Assert.Equal(2, (await store.ListFoldersAsync(device.Id)).Count);
        Assert.True((await store.ListFoldersAsync(device.Id)).Single(folder => folder.Path == "Internal Storage/202501__").IsRead);

        // With another count: to read again.
        await store.SaveListingAsync(device.Id, new Dictionary<string, int> { ["Internal Storage/202501__"] = 5 }, Day2, leftOutMayBeThere: true);
        Assert.False((await store.ListFoldersAsync(device.Id)).Single(folder => folder.Path == "Internal Storage/202501__").IsRead);
        Assert.Equal(3, (await store.ListFilesAsync(device.Id)).Count);
    }

    [Fact]
    public async Task A_new_photo_with_a_reused_name_and_size_is_new_because_its_date_differs()
    {
        // The owner's case: everything moved off the iPhone and deleted, numbering starts over, the same name comes back.
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var store = new IPhoneMemoryStore(library.Paths);
        var device = await store.BeginVisitAsync("iphone-a", "Apple iPhone", null, Day1);
        const string folder = "Internal Storage/202501__";
        var before = new IPhoneFileFacts(folder, "IMG_0001.HEIC", 1000, Day1.AddDays(-30));
        await store.SaveFolderAsync(device.Id, folder, [before], 1, Day1);

        var saved = await store.SaveFolderAsync(device.Id, folder, [before with { CreatedAtUtc = Day2.AddHours(-1) }], 1, Day2);

        Assert.Equal((1, 1, 1, 0), (saved.Files, saved.New, saved.Gone, saved.Changed));
        var now = Assert.Single(await store.ListFilesAsync(device.Id));
        Assert.Equal(Day2, now.FirstSeenUtc);
    }

    [Fact]
    public async Task Files_that_did_not_answer_at_a_folder_s_first_read_are_not_new_later_but_a_real_arrival_after_a_full_read_is()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var store = new IPhoneMemoryStore(library.Paths);
        const string folder = "Internal Storage/202501__";
        var device = await store.BeginVisitAsync("iphone-a", "Apple iPhone", null, Day1);
        await store.SaveListingAsync(device.Id, new Dictionary<string, int> { [folder] = 3 }, Day1);
        await store.SaveFolderAsync(device.Id, folder, [File("IMG_1.HEIC", 10), File("IMG_2.JPG", 30)], 2, Day1, objectsListed: 3);

        // Next day the third answers: an old file that hadn't been read, not a new one.
        device = await store.BeginVisitAsync("iphone-a", "Apple iPhone", null, Day2);
        await store.SaveListingAsync(device.Id, new Dictionary<string, int> { [folder] = 3 }, Day2);
        await store.SaveFolderAsync(device.Id, folder, [File("IMG_1.HEIC", 10), File("IMG_2.JPG", 30), File("IMG_3.JPG", 50)], 3, Day2, objectsListed: 3);
        Assert.Empty(await store.ListNewSinceLastVisitAsync(device));

        // The folder is read in full now: a file with an old date that comes later (AirDrop) is new, its listing changed or not.
        var day3 = Day2.AddDays(1);
        device = await store.BeginVisitAsync("iphone-a", "Apple iPhone", null, day3);
        await store.SaveListingAsync(device.Id, new Dictionary<string, int> { [folder] = 4 }, day3);
        await store.SaveFolderAsync(device.Id, folder, [File("IMG_1.HEIC", 10), File("IMG_2.JPG", 30), File("IMG_3.JPG", 50), File("IMG_4.JPG", 70)], 4, day3, objectsListed: 4);
        Assert.Equal(["IMG_4.JPG"], (await store.ListNewSinceLastVisitAsync(device)).Select(file => file.Facts.Name));
    }

    [Fact]
    public async Task Reading_a_folder_again_keeps_first_seen_and_tells_new_gone_and_changed_apart()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var store = new IPhoneMemoryStore(library.Paths);
        var device = await store.BeginVisitAsync("iphone-a", "Apple iPhone", null, Day1);
        const string folder = "Internal Storage/202501__";
        var edited = Day1.AddDays(-3);
        await store.SaveFolderAsync(device.Id, folder, [File("IMG_1.HEIC", 10), File("IMG_2.JPG", 30), File("IMG_1937.JPG", 1874610, edited)], 3, Day1);

        // Next day: IMG_2 deleted, two new videos, and the edited Live Photo delivered as HEIC with another size.
        var saved = await store.SaveFolderAsync(
            device.Id,
            folder,
            [File("IMG_1.HEIC", 10), File("IMG_3.MOV", 50), File("IMG_4.MOV", 60), File("IMG_1937.HEIC", 624870, edited)],
            4,
            Day2);

        Assert.Equal(new IPhoneFolderSaved(Files: 4, New: 2, Gone: 2, Changed: 1), saved);
        var files = (await store.ListFilesAsync(device.Id)).ToDictionary(file => file.Facts.Name);
        Assert.Equal(["IMG_1.HEIC", "IMG_1937.HEIC", "IMG_3.MOV", "IMG_4.MOV"], files.Keys.Order());
        Assert.Equal(Day1, files["IMG_1.HEIC"].FirstSeenUtc);
        Assert.Equal(Day2, files["IMG_1.HEIC"].LastSeenUtc);
        Assert.Equal(Day2, files["IMG_3.MOV"].FirstSeenUtc);
        Assert.Null(files["IMG_3.MOV"].ChangedOnPhoneUtc);
        Assert.Equal(Day2, files["IMG_1937.HEIC"].ChangedOnPhoneUtc);
        var gone = (await store.ListFilesAsync(device.Id, includeGone: true)).Where(file => file.GoneSinceUtc is not null).Select(file => file.Facts.Name);
        Assert.Equal(["IMG_1937.JPG", "IMG_2.JPG"], gone.Order());

        // Back on the phone later: no longer gone, and still first seen on day 1.
        await store.SaveFolderAsync(device.Id, folder, [File("IMG_1.HEIC", 10), File("IMG_2.JPG", 30)], 2, Day2.AddHours(1));
        var back = (await store.ListFilesAsync(device.Id)).Single(file => file.Facts.Name == "IMG_2.JPG");
        Assert.Equal(Day1, back.FirstSeenUtc);
    }

    [Fact]
    public async Task Unknown_sizes_and_dates_round_trip_and_imports_are_linked()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var store = new IPhoneMemoryStore(library.Paths);
        var device = await store.BeginVisitAsync("iphone-a", "Apple iPhone", null, Day1);
        var facts = new IPhoneFileFacts("Internal Storage/DCIM/100APPLE", "IMG_0001.JPG", null, null, null, "Photo");
        await store.SaveFolderAsync(device.Id, facts.FolderPath, [facts], 1, Day1);

        await store.MarkImportedAsync("iphone-a", facts, "asset-1");

        var file = Assert.Single(await store.ListFilesAsync(device.Id));
        Assert.Equal(facts, file.Facts);
        Assert.Equal("asset-1", file.AssetId);
    }

    [Fact]
    public async Task Forgetting_an_iphone_deletes_only_what_was_saved_about_it()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var store = new IPhoneMemoryStore(library.Paths);
        var forgotten = await store.BeginVisitAsync("iphone-a", "Apple iPhone", null, Day1);
        var kept = await store.BeginVisitAsync("iphone-b", "Apple iPhone", null, Day1);
        foreach (var device in new[] { forgotten, kept })
        {
            await store.SaveListingAsync(device.Id, new Dictionary<string, int> { ["Internal Storage/202501__"] = 1 }, Day1);
            await store.SaveFolderAsync(device.Id, "Internal Storage/202501__", [File("IMG_1.HEIC", 10)], 1, Day1);
        }

        await store.ForgetAsync(forgotten.Id);

        Assert.Null(await store.FindDeviceAsync("iphone-a"));
        Assert.Empty(await store.ListFilesAsync(forgotten.Id, includeGone: true));
        Assert.Empty(await store.ListFoldersAsync(forgotten.Id));
        Assert.Single(await store.ListFilesAsync(kept.Id));
        Assert.Single(await store.ListFoldersAsync(kept.Id));
    }

    private static IPhoneFileFacts File(string name, long size, DateTimeOffset? created = null)
        => new("Internal Storage/202501__", name, size, created ?? Day1.AddDays(-1), null, name.EndsWith(".MOV", StringComparison.Ordinal) ? "Video" : "Photo");
}
