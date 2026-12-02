using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

public static partial class DesignCaptureRunner
{
    /// <summary>
    /// Pearl's questions (dialog-*, T66, -Only dialogs): the real dialog of each action, asked by the action itself and
    /// answered Cancel, over the page it is asked from: importing from the pretend iPhone, copying a folder, moving to
    /// Trash, deleting an album, making a new library, restoring a backup, and the crash dialog. Nothing is copied,
    /// moved or deleted.
    /// </summary>
    private static async Task CaptureDialogsAsync(
        MainWindow window,
        LibraryShellViewModel viewModel,
        DesktopLibraryCoordinator coordinator,
        DesignCaptureIPhone phone,
        AcceptingConfirmationService confirmations,
        string libraryPath,
        string outputDirectory)
    {
        var paths = LibraryPaths.FromRoot(libraryPath);
        var root = Path.GetDirectoryName(Path.GetFullPath(libraryPath))!;
        confirmations.Answer = false;

        async Task SaveAskedAsync(string name)
        {
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            if (confirmations.Asked.LastOrDefault() is { } dialog)
            {
                SavePearlDialog(window, dialog, Path.Combine(outputDirectory, $"dialog-{name}.png"));
            }
            else
            {
                Console.WriteLine($"Design capture skipped dialog-{name}.png: nothing was asked.");
            }
        }

        // Import from iPhone: the pretend iPhone, scanned, its new items chosen.
        var photos = (await new AssetRepository(paths).ListAsync().ConfigureAwait(true))
            .Where(asset => asset.MediaType == MediaType.Photo && !asset.IsDeleted)
            .Select(asset => (
                Path: AssetOriginalPathResolver.ResolveAbsolutePath(paths, asset) ?? "",
                asset.OriginalFilename,
                Date: asset.ModifiedAtUtc ?? asset.TakenAtUtc ?? asset.ImportedAtUtc))
            .Where(photo => File.Exists(photo.Path))
            .OrderBy(photo => photo.OriginalFilename, StringComparer.OrdinalIgnoreCase)
            .ToList();
        phone.Load(photos, Path.Combine(root, "Pretend iPhone"), count: 96, known: 6);
        var destination = Path.Combine(root, "Photos", "iPhone");
        Directory.CreateDirectory(destination);
        viewModel.NavigateToPage(LibraryShellViewModel.ImportIPhonePage);
        phone.State = DesignCaptureIPhone.Connection.Ready;
        await viewModel.RefreshIPhoneDevicesAsync().ConfigureAwait(true);
        await viewModel.ScanIPhoneAsync().ConfigureAwait(true);
        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems).ConfigureAwait(true);
        viewModel.IPhoneDestinationFolderPath = destination;
        await viewModel.ImportIPhoneAsync().ConfigureAwait(true);
        await SaveAskedAsync("iphone-import").ConfigureAwait(true);

        // Import from folder: a folder of copies of the library's photos, copied into the library.
        var folder = Path.Combine(root, "Card from the trip");
        Directory.CreateDirectory(folder);
        foreach (var photo in photos.Take(12))
        {
            File.Copy(photo.Path, Path.Combine(folder, Path.GetFileName(photo.Path)), overwrite: true);
        }

        viewModel.NavigateToPage(LibraryShellViewModel.ImportFolderPage);
        viewModel.ImportSourcePath = folder;
        await ExecuteAsync(viewModel, viewModel.ScanImportFolderPreviewCommand).ConfigureAwait(true);
        viewModel.IsCopyMethod = true;
        await viewModel.ImportFolderAsync().ConfigureAwait(true);
        await SaveAskedAsync("folder-copy").ConfigureAwait(true);

        // Move to Trash (destructive): one photo of All photos.
        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        if (viewModel.TimelineGroups.SelectMany(group => group.Items).FirstOrDefault() is { } first)
        {
            await viewModel.SelectAssetAsync(first).ConfigureAwait(true);
            await viewModel.MoveSelectedToTrashAsync().ConfigureAwait(true);
            await SaveAskedAsync("move-to-trash").ConfigureAwait(true);
        }

        // Delete an album (destructive).
        var album = await coordinator.CreateAlbumAsync(paths, "Summer 2024").ConfigureAwait(true);
        foreach (var photo in (await new AssetRepository(paths).ListAsync().ConfigureAwait(true)).Where(asset => !asset.IsDeleted).Take(8))
        {
            await coordinator.AddAssetToAlbumAsync(paths, album.AlbumId, photo.Id).ConfigureAwait(true);
        }

        await viewModel.RefreshAlbumsAsync().ConfigureAwait(true);
        viewModel.NavigateToPage(LibraryShellViewModel.AlbumsNavigation);
        if (viewModel.Albums.FirstOrDefault(card => card.AlbumId == album.AlbumId) is { } card)
        {
            await viewModel.DeleteAlbumAsync(card).ConfigureAwait(true);
            await SaveAskedAsync("delete-album").ConfigureAwait(true);
        }

        // Another library: a new one in an empty folder beside this one.
        viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
        viewModel.SettingsSectionCommand.Execute(LibraryShellViewModel.SettingsLibrarySection);
        var another = Path.Combine(root, "Family library");
        Directory.CreateDirectory(another);
        await viewModel.SwitchToLibraryAsync(another, create: true).ConfigureAwait(true);
        await SaveAskedAsync("new-library").ConfigureAwait(true);

        // Restore a catalog backup (the Backups page, D45): the confirmation of the backup made just now.
        viewModel.NavigateToPage(LibraryShellViewModel.BackupsPage);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        var restore = new RestoreBackupDialogViewModel(
            Path.Combine(libraryPath, "Database", "Backups", "library_20261029_101500.sqlite"), DateTimeOffset.Now.AddHours(-2), "Manual", "340 KB", DateTimeOffset.Now);
        if (SaveOverPage(window, new RestoreBackupWindow(restore), Path.Combine(outputDirectory, "dialog-restore-backup.png")))
        {
            Console.WriteLine($"Design capture saved: dialog-restore-backup.png  '{restore.BackupLine}'");
        }

        // The crash dialog, as Pearl shows it after an error once the theme is there.
        viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SavePearlDialog(window, App.CrashDialog(Path.Combine(libraryPath, "Logs", "DesktopCrashes", "desktop-crash-20261029-101500-123.log")),
            Path.Combine(outputDirectory, "dialog-crash.png"));
        confirmations.Answer = true;
    }

    /// <summary>The real Pearl dialog over the page it is asked from, in the capture's frame.</summary>
    private static void SavePearlDialog(Window window, PearlDialogViewModel dialog, string path)
    {
        if (SaveOverPage(window, new PearlDialogWindow(dialog), path))
        {
            Console.WriteLine($"Design capture saved: {Path.GetFileName(path)}  '{dialog.Title}' [{dialog.ConfirmText} / {dialog.CancelText}, {dialog.Kind}]");
        }
    }

    /// <summary>
    /// A dialog window's card over the page, dimmed as the app dims it while the dialog is open (the theme's
    /// DialogScrimBrush, <see cref="PearlDialogScrim"/>), in the capture's frame.
    /// </summary>
    private static bool SaveOverPage(Window window, Window dialogWindow, string path)
    {
        var page = RenderWindow(window, 1.0);
        if (page is null || dialogWindow.Content is not FrameworkElement content)
        {
            dialogWindow.Close();
            return false;
        }

        dialogWindow.Content = null;
        var host = new Border { Width = dialogWindow.Width, DataContext = dialogWindow.DataContext, Child = content, Resources = dialogWindow.Resources };
        host.SetValue(TextElement.FontFamilyProperty, dialogWindow.FontFamily);
        host.UseLayoutRounding = true;
        host.Measure(new Size(dialogWindow.Width, double.PositiveInfinity));
        host.Arrange(new Rect(host.DesiredSize));
        host.UpdateLayout();
        var dialogBitmap = new RenderTargetBitmap((int)Math.Ceiling(host.ActualWidth), (int)Math.Ceiling(host.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        dialogBitmap.Render(host);
        dialogWindow.Close();

        var canvas = new DrawingVisual();
        using (var context = canvas.RenderOpen())
        {
            context.DrawRectangle(CanvasBrush, null, new Rect(0, 0, CanvasWidth, CanvasHeight));
            var windowRect = new Rect(WindowOffset, WindowOffset, CaptureWidth, CaptureHeight);
            context.PushClip(new RectangleGeometry(windowRect, WindowCornerRadius, WindowCornerRadius));
            context.DrawImage(page, windowRect);
            context.DrawRectangle(window.TryFindResource("DialogScrimBrush") as Brush, null, windowRect);
            context.Pop();
            var left = WindowOffset + (CaptureWidth - dialogBitmap.Width) / 2;
            var top = WindowOffset + Math.Max(0, (CaptureHeight - dialogBitmap.Height) / 2);
            context.DrawImage(dialogBitmap, new Rect(left, top, dialogBitmap.Width, dialogBitmap.Height));
        }

        var bitmap = new RenderTargetBitmap((int)CanvasWidth, (int)CanvasHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(canvas);
        WritePng(bitmap, path);
        return true;
    }
}
