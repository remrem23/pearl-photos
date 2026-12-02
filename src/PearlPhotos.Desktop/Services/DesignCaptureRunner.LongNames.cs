using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

public static partial class DesignCaptureRunner
{
    /// <summary>A folder name with Cyrillic and an emoji, long enough to make its path pass 200 characters (T56).</summary>
    internal const string LongFolderName = "Отпуск на море с семьёй, друзьями и собаками 🏖 очень длинное название папки, которое никуда не помещается";

    /// <summary>An iPhone named the way people name them (T56, W14).</summary>
    internal const string LongIPhoneName = "Мой 📱 iPhone 15 Pro Max очень длинное имя";

    /// <summary>
    /// Long names and unusual characters (longnames-*, T56, P12), on the capture's own library only: a folder whose path
    /// passes 200 characters added in place (its result, Settings → Library folders), the sidebar while photo details are
    /// read (large numbers), 300 imports in the Source list, and an iPhone with a long name with an emoji (the iPhone
    /// page, Import history).
    /// </summary>
    private static async Task CaptureLongNamesAsync(MainWindow window, LibraryShellViewModel viewModel, DesignCaptureIPhone phone, string libraryPath, string outputDirectory)
    {
        if (DesignCaptureLibrary.TryGetWorkRoot(libraryPath) is not { } workRoot)
        {
            Console.WriteLine($"Long names capture skipped: not a capture library ({libraryPath}).");
            return;
        }

        var root = (UIElement)window.Content;
        async Task SaveAsync(string name, FrameworkElement? popup = null, Point at = default)
        {
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            await Task.Delay(500).ConfigureAwait(true);
            ParkPointerOutside(window);
            SaveLiveWindow(window, null, 1.0, Path.Combine(outputDirectory, $"longnames-{name}.png"), popup, at);
            Console.WriteLine($"Design capture saved: longnames-{name}.png");
        }

        var paths = LibraryPaths.FromRoot(libraryPath);

        // A folder whose path passes 200 characters, with photos, added in place.
        var folder = Path.Combine(workRoot, "Фото архив 2024", "Лето", LongFolderName);
        Directory.CreateDirectory(folder);
        var photos = (await new AssetRepository(paths).ListAsync().ConfigureAwait(true))
            .Where(asset => asset.MediaType == MediaType.Photo && !asset.IsDeleted)
            .Take(3)
            .ToList();
        foreach (var photo in photos)
        {
            var original = Path.Combine(libraryPath, photo.LibraryPath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(original))
            {
                File.Copy(original, Path.Combine(folder, "copy-" + Path.GetFileName(original)), overwrite: true);
            }
        }

        Console.WriteLine($"Long names capture: folder path of {folder.Length} characters.");
        viewModel.NavigateToPage(LibraryShellViewModel.ImportFolderPage);
        viewModel.ImportSourcePath = folder;
        await ExecuteAsync(viewModel, viewModel.ScanImportFolderPreviewCommand).ConfigureAwait(true);
        viewModel.IsAddInPlaceMethod = true;
        await ExecuteAsync(viewModel, viewModel.AddFolderInPlaceCommand).ConfigureAwait(true);
        await WaitUntilAsync(() => !viewModel.IsLibraryIndexing).ConfigureAwait(true);
        await SaveAsync("import-result").ConfigureAwait(true);

        viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
        viewModel.SettingsSectionCommand.Execute(LibraryShellViewModel.SettingsLibrarySection);
        await SaveAsync("settings-folders").ConfigureAwait(true);

        // The sidebar while photo details are read: large numbers stay whole.
        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        viewModel.UpdatePhotoDetailsProgress(1_240_000);
        viewModel.UpdatePhotoDetailsProgress(1_000_000);
        await SaveAsync("sidebar-progress").ConfigureAwait(true);
        viewModel.UpdatePhotoDetailsProgress(0);

        // 300 imports, some with long names, and one from the long-named iPhone.
        var sessions = new ImportSessionRepository(paths);
        var start = DateTimeOffset.UtcNow.AddDays(-400);
        for (var index = 0; index < 300; index++)
        {
            var name = index % 7 == 0 ? $"{LongFolderName} {index}" : $"Card {index:000}";
            await sessions.AddAsync(new ImportSession(
                Guid.NewGuid().ToString("N"),
                "Folder",
                ImportSessionStatus.Completed,
                start.AddDays(index),
                SourcePath: Path.Combine(@"D:\Фото", name),
                FinishedAtUtc: start.AddDays(index).AddMinutes(3),
                TotalFound: 12,
                ImportedCount: 12)).ConfigureAwait(true);
        }

        await sessions.AddAsync(new ImportSession(
            Guid.NewGuid().ToString("N"),
            "IPhone",
            ImportSessionStatus.Completed,
            DateTimeOffset.UtcNow.AddMinutes(-30),
            SourceName: LongIPhoneName,
            SourcePath: Path.Combine(libraryPath, "Originals", "iPhone"),
            FinishedAtUtc: DateTimeOffset.UtcNow.AddMinutes(-25),
            TotalFound: 48,
            ImportedCount: 48)).ConfigureAwait(true);

        viewModel.NavigateToPage(LibraryShellViewModel.RecentImportsPage);
        await SaveAsync("import-history").ConfigureAwait(true);

        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        viewModel.IsFilterRowOpen = true;
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        if (window.FindName("GallerySourceBox") is ComboBox source)
        {
            source.IsDropDownOpen = true;
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            await Task.Delay(500).ConfigureAwait(true);
            if (FindAll<Popup>(source).FirstOrDefault() is { Child: FrameworkElement list })
            {
                await SaveAsync("source-filter", list, source.TranslatePoint(new Point(0, source.ActualHeight), root)).ConfigureAwait(true);
            }

            source.IsDropDownOpen = false;
        }

        viewModel.IsFilterRowOpen = false;

        // The iPhone page with the long-named phone connected.
        phone.Name = LongIPhoneName;
        phone.State = DesignCaptureIPhone.Connection.Ready;
        viewModel.NavigateToPage(LibraryShellViewModel.ImportIPhonePage);
        await viewModel.RefreshIPhoneDevicesAsync().ConfigureAwait(true);
        await Task.Delay(800).ConfigureAwait(true);
        await SaveAsync("iphone").ConfigureAwait(true);
        phone.State = DesignCaptureIPhone.Connection.None;
        await viewModel.RefreshIPhoneDevicesAsync().ConfigureAwait(true);
        viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
    }
}
