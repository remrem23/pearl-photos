using System.IO;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T174 (the owner, Beta 8): the sidebar card's "Free … on X:" is the drive new photos go to (the import folder, else
/// the library's first folder), not the drive of Pearl's own data; it is read again on request (the window back, an
/// import, a folder removed, Trash emptied, every minute), off the UI thread. Pearl's data drive stays in Settings →
/// Storage, named so.
/// </summary>
[Collection("Pearl language")]
public sealed class PhotosDriveCardT174Tests
{
    private static LibraryFolder Folder(string id, string root, bool imports, LibraryFolderKind kind = LibraryFolderKind.UserMedia)
        => new(id, Path.GetFileName(root), root, kind, true, imports, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    [Fact]
    public void The_card_speaks_of_the_import_folders_drive_else_the_first_folders()
    {
        const string library = @"G:\Pearl Library";
        var originals = Folder("o", "Originals", imports: false, LibraryFolderKind.InternalOriginals);
        var photos = Folder("d", @"D:\Фото", imports: true);
        var archive = Folder("e", @"E:\Archive", imports: false);

        // The import folder on D: while the library (its catalog and previews) is on G:: the card is D:'s.
        Assert.Equal(@"D:\Фото", LibraryShellViewModel.PhotosFolderOf([originals, archive, photos], library));
        // No folder marked for imports: the library's first folder (Pearl Originals lives in the library).
        Assert.Equal(Path.GetFullPath(Path.Combine(library, "Originals")), LibraryShellViewModel.PhotosFolderOf([originals with { IsDefaultImportDestination = false }, archive], library));
        Assert.Equal(@"E:\Archive", LibraryShellViewModel.PhotosFolderOf([archive], library));
        // A removed folder doesn't count; none at all: nothing (the card keeps the library's own line).
        Assert.Equal(@"E:\Archive", LibraryShellViewModel.PhotosFolderOf([photos with { IsActive = false }, archive], library));
        Assert.Null(LibraryShellViewModel.PhotosFolderOf([], library));
    }

    [Fact]
    public void The_free_space_is_read_off_the_ui_thread_and_said_again_when_it_changed()
        => WalkthroughUiTests.RunUi(async () =>
        {
            try
            {
                PearlLanguage.Apply(UiLanguage.Russian);
                await using var screen = await BackupsScreenT114Tests.Screen.CreateAsync();
                var viewModel = screen.ViewModel;
                var ui = Environment.CurrentManagedThreadId;
                var asked = new List<(string Root, int Thread)>();
                long free = 62_400L * 1024 * 1024 * 1024 / 1000;
                viewModel.ReadDriveSpace = root =>
                {
                    lock (asked)
                    {
                        asked.Add((root, Environment.CurrentManagedThreadId));
                    }

                    return (free, 1_000L * 1024 * 1024 * 1024);
                };

                // The card reads the drive of the folder new photos go to (here on the library's drive), not on the UI thread.
                viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
                await viewModel.SettingsPageLoad;
                var root = Path.GetPathRoot(Path.GetFullPath(screen.SourceRoot))!;
                Assert.Contains(asked, call => call.Root == root);
                Assert.All(asked, call => Assert.NotEqual(ui, call.Thread));
                var first = viewModel.LibraryStorageUsageText;
                Assert.StartsWith("Свободно ", first, StringComparison.Ordinal);
                Assert.EndsWith(" на " + root.TrimEnd('\\'), first, StringComparison.Ordinal);
                Assert.Equal("Диск, на который Pearl сохраняет новые фото", viewModel.LibraryStorageUsageTip);
                // The card's line is it when no background work is shown (otherwise the work is).
                var activity = viewModel.Activity;
                Assert.Equal(activity.HasActivity ? null : "Диск, на который Pearl сохраняет новые фото", activity.CardTip);
                if (!activity.HasActivity)
                {
                    Assert.Equal(first, activity.CardLabel);
                }

                // Room freed on the drive (files deleted, Trash emptied): asked again, the card says the new number.
                free /= 2;
                await viewModel.RefreshPhotosDriveAsync();
                Assert.NotEqual(first, viewModel.LibraryStorageUsageText);
                // T196: the size and the drive with its word glued ("31,2 ГБ", "на G:"): the line parts only between them.
                Assert.Equal($"Свободно 31,2 ГБ на {root.TrimEnd('\\')}", viewModel.LibraryStorageUsageText);

                // The drive doesn't answer: the library's own line, no tooltip about a drive.
                viewModel.ReadDriveSpace = _ => null;
                await viewModel.RefreshPhotosDriveAsync();
                Assert.DoesNotContain("Свободно", viewModel.LibraryStorageUsageText, StringComparison.Ordinal);
                Assert.Null(viewModel.Activity.CardTip);
            }
            finally
            {
                PearlLanguage.Apply(UiLanguage.English);
            }
        });

    [Fact]
    public void Settings_storage_names_the_drive_of_pearls_data()
    {
        try
        {
            PearlLanguage.Apply(UiLanguage.Russian);
            Assert.Equal("из 1,8 ТБ на G: — диске с данными Pearl", PearlText.Format(Strings.Storage_FreeSpaceDetail, "1,8 ТБ", "G:"));
            PearlLanguage.Apply(UiLanguage.English);
            Assert.Equal("of 1.8 TB on G:, the drive with Pearl's data", PearlText.Format(Strings.Storage_FreeSpaceDetail, "1.8 TB", "G:"));
        }
        finally
        {
            PearlLanguage.Apply(UiLanguage.English);
        }
    }
}
