using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// An import after the iPhone was unplugged and plugged in again never copies another file under a scanned name (T75).
/// The iPhone numbers its files anew on each connection, and an old number often names another file afterwards (T73a,
/// iPhone XS: 166 of 177). The fake iPhone does that on <see cref="RealisticFakeIPhone.Reconnect"/>: sessions opened
/// before stop answering, most old numbers move to other files, some files get new numbers.
/// </summary>
[Trait("Category", "Slow")]
public sealed class IPhoneReconnectSafetyTests
{
    [Fact]
    public async Task Import_on_the_old_list_after_a_reconnect_copies_each_file_under_its_own_name()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = TwoFolders();
        var (scan, chosen) = await ScanAndChooseAllAsync(library, phone);

        phone.Reconnect();
        var result = await ImportAsync(library, phone, scan, chosen);

        Assert.False(result.Stopped);
        Assert.Equal(30, result.ImportedCount);
        AssertEveryCopyIsItsOwnFile(library, phone, expected: 30);
        // Each scanned folder was listed once in the new connection to find its files again.
        Assert.Equal(2, phone.FolderListings);
    }

    [Fact]
    public async Task Without_a_reconnect_each_file_costs_one_property_read_and_no_listing()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = TwoFolders();
        var (scan, chosen) = await ScanAndChooseAllAsync(library, phone);
        var readsBefore = phone.InfoReads;

        var result = await ImportAsync(library, phone, scan, chosen);

        Assert.Equal(30, result.ImportedCount);
        Assert.Equal(30, phone.InfoReads - readsBefore);
        Assert.Equal(0, phone.FolderListings);
        AssertEveryCopyIsItsOwnFile(library, phone, expected: 30);
    }

    [Fact]
    public async Task A_file_gone_or_not_told_apart_after_a_reconnect_is_not_read_and_the_others_go_on()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = TwoFolders();
        var (scan, chosen) = await ScanAndChooseAllAsync(library, phone);

        // On the phone after the scan: one photo deleted, and another file with the same name, size and date as a
        // second one, so Pearl can't tell which it was.
        phone.Remove("IMG_0003.JPG");
        var twin = phone.Items.Single(item => item.Name == "IMG_0005.JPG");
        phone.Add(twin.Folder, twin.Name, twin.Bytes, twin.Created);
        phone.Reconnect();
        var result = await ImportAsync(library, phone, scan, chosen);

        Assert.False(result.Stopped);
        Assert.Equal(28, result.ImportedCount);
        Assert.Equal(2, result.FailedCount);
        Assert.All(
            result.ItemResults.Where(item => item.Status is IPhoneImportItemStatus.Failed),
            item => Assert.Equal(IPhoneImportErrorCodes.FileChangedOnIPhone, item.ErrorCode));
        Assert.Equal(["IMG_0003.JPG", "IMG_0005.JPG"], result.ItemResults.Where(item => item.Status is IPhoneImportItemStatus.Failed).Select(item => item.OriginalFilename).Order());
        Assert.DoesNotContain("IMG_0005.JPG", phone.Read);
        AssertEveryCopyIsItsOwnFile(library, phone, expected: 28);
    }

    [Fact]
    public async Task Stop_reconnect_and_continue_copies_the_rest_under_their_own_names()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = TwoFolders();
        var (scan, chosen) = await ScanAndChooseAllAsync(library, phone);

        var first = await ImportAsync(library, phone, scan, chosen.Take(10).ToArray());
        Assert.Equal(10, first.ImportedCount);

        // Stopped after ten; unplugged and plugged in; Continue with what is left of the same scan.
        phone.Reconnect();
        var rest = await ImportAsync(library, phone, scan, chosen.Skip(10).ToArray());

        Assert.Equal(20, rest.ImportedCount);
        AssertEveryCopyIsItsOwnFile(library, phone, expected: 30);
    }

    [Fact]
    public async Task A_reconnect_in_the_middle_of_an_import_is_caught_on_the_next_file()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = TwoFolders();
        var (scan, chosen) = await ScanAndChooseAllAsync(library, phone);

        // Plugged straight back in after the 7th copy: the session kept since the first file no longer answers, the
        // next file finds the iPhone again (T71) and is checked in the new connection like every file.
        phone.ReconnectAfterCopies = 7;
        var result = await ImportAsync(library, phone, scan, chosen);

        Assert.False(result.Stopped);
        Assert.Equal(30, result.ImportedCount);
        AssertEveryCopyIsItsOwnFile(library, phone, expected: 30);
    }

    [Fact]
    public async Task The_first_file_is_checked_too_and_a_scan_without_its_folder_refuses_rather_than_guesses()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = TwoFolders();
        var (scan, chosen) = await ScanAndChooseAllAsync(library, phone);

        // A scan saved before the folder was kept (catalog v15): nothing to search by after a reconnect.
        var items = new ImportSessionItemRepository(library.Paths);
        foreach (var item in await items.ListBySessionIdAsync(scan.ImportSessionId!))
        {
            await items.UpdateAsync(item with { SourceFolder = null });
        }

        phone.Reconnect();
        var result = await ImportAsync(library, phone, scan, chosen);

        var copied = Directory.GetFiles(library.Destination);
        Assert.Equal(result.ImportedCount, copied.Length);
        // Only files whose old number still names them were read; every other one was refused, the first included.
        Assert.True(result.FailedCount > 20, $"{result.FailedCount} refused");
        Assert.All(result.ItemResults.Where(item => item.Status is IPhoneImportItemStatus.Failed), item => Assert.Equal(IPhoneImportErrorCodes.FileChangedOnIPhone, item.ErrorCode));
        AssertEveryCopyIsItsOwnFile(library, phone, expected: copied.Length);
    }

    [Fact]
    public async Task Another_iphone_is_still_stopped_at_once()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = TwoFolders();
        var (scan, chosen) = await ScanAndChooseAllAsync(library, phone);

        phone.SwapForAnotherIPhone();
        var result = await ImportAsync(library, phone, scan, chosen);

        Assert.True(result.Stopped);
        Assert.Equal(IPhoneImportStopReasons.DeviceChanged, result.StopReason);
        Assert.Empty(phone.Read);
    }

    [Fact]
    public async Task The_scan_keeps_each_files_folder()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = TwoFolders();
        var (scan, _) = await ScanAndChooseAllAsync(library, phone);

        var items = await new ImportSessionItemRepository(library.Paths).ListBySessionIdAsync(scan.ImportSessionId!);

        Assert.Equal(["Internal Storage/202409__", "Internal Storage/202501__"], items.Select(item => item.SourceFolder).Distinct().Order());
    }

    /// <summary>30 photos in two iOS 18 month folders.</summary>
    private static RealisticFakeIPhone TwoFolders()
    {
        var phone = new RealisticFakeIPhone { MonthFolders = true };
        phone.AddPhotos(12, startNumber: 1, folder: "202409__", from: new DateTimeOffset(2024, 9, 1, 10, 0, 0, TimeSpan.Zero));
        phone.AddPhotos(18, startNumber: 13, folder: "202501__", from: new DateTimeOffset(2025, 1, 1, 10, 0, 0, TimeSpan.Zero));
        return phone;
    }

    private static async Task<(IPhoneMediaScanResult Scan, string[] Chosen)> ScanAndChooseAllAsync(IPhoneCampaignStageATests.TestLibrary library, RealisticFakeIPhone phone)
    {
        var scan = await phone.Pipeline().Scanner.ScanFirstAvailableAsync(library.Paths);
        var chosen = scan.Candidates.OrderBy(candidate => candidate.OriginalFilename, StringComparer.Ordinal).Select(candidate => candidate.CandidateId).ToArray();
        await new ImportSessionItemRepository(library.Paths).SetSelectionAsync(scan.ImportSessionId!, chosen, selected: true);
        return (scan, chosen);
    }

    private static Task<IPhoneImportExecutionResult> ImportAsync(IPhoneCampaignStageATests.TestLibrary library, RealisticFakeIPhone phone, IPhoneMediaScanResult scan, string[] chosen)
    {
        var options = ImportOptions.Default with { DestinationFolderPath = library.Destination };
        return phone.Pipeline().Executor.ExecuteAsync(library.Paths, new IPhoneImportRequest(
            scan.ImportSessionId!, chosen, options, ConfirmedDestinationFolderPath: library.Destination, ConfirmedSkipExactDuplicates: true));
    }

    /// <summary>Every copy in the destination holds the bytes of the phone's file with that name: none under another's name.</summary>
    private static void AssertEveryCopyIsItsOwnFile(IPhoneCampaignStageATests.TestLibrary library, RealisticFakeIPhone phone, int expected)
    {
        var copies = Directory.GetFiles(library.Destination);
        Assert.Equal(expected, copies.Length);
        Assert.All(copies, path =>
        {
            var name = Path.GetFileName(path);
            Assert.Contains(phone.Items.Where(item => item.Name == name), item => item.Bytes.AsSpan().SequenceEqual(File.ReadAllBytes(path)));
        });
    }
}
