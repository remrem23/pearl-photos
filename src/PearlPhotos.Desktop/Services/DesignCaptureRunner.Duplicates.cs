using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

public static partial class DesignCaptureRunner
{
    /// <summary>
    /// Duplicates (duplicates-*), on synthetic copies in the capture's temporary folders only: library folders with exact
    /// copies of library photos and of each other, a Live Photo copied with the same movie and one with another movie, a
    /// memory card without a Recycle Bin and a drive that is unplugged. The check before and while it runs, the list,
    /// the offline copy, the Live Photo whose movies differ, the confirmation (with the folder choice, and with the
    /// Recycle Bin unavailable), a result, a refusal and an incident (the pretend Recycle Bin), the keyboard, and a library
    /// without duplicates. The real Windows Recycle Bin is never used.
    /// </summary>
    internal static async Task CaptureDuplicatesAsync(
        MainWindow window,
        LibraryShellViewModel viewModel,
        DesktopLibraryCoordinator coordinator,
        DesignCaptureRecycleBin bin,
        DesignCaptureDuplicateDialog dialogs,
        string libraryPath,
        string outputDirectory)
    {
        // Only on the capture's own temporary library: never create, change or remove files next to another library.
        if (DesignCaptureLibrary.TryGetWorkRoot(libraryPath) is not { } workRoot)
        {
            Console.WriteLine($"Duplicates capture skipped: not a capture library ({libraryPath}).");
            return;
        }

        void SaveAs(string name)
        {
            Save(window, Path.Combine(outputDirectory, $"duplicates-{name}.png"));
            Console.WriteLine($"Design capture saved: duplicates-{name}.png");
        }

        // Every synthetic copy lives in this folder of the capture's work folder; the pretend Recycle Bin takes nothing else.
        var root = DesignCaptureLibrary.SyntheticRoot(workRoot);
        var paths = LibraryPaths.FromRoot(libraryPath);
        // The library's photos in Pearl Originals, with the names they had (copies in folders carry those names).
        var library = (await new AssetRepository(paths).ListAsync().ConfigureAwait(true))
            .Where(asset => asset.MediaType == MediaType.Photo && !asset.IsDeleted)
            .Select(asset => (Path: AssetOriginalPathResolver.ResolveAbsolutePath(paths, asset) ?? "", Name: asset.OriginalFilename))
            .Where(photo => File.Exists(photo.Path))
            .OrderBy(photo => photo.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var photos = library.Select(photo => photo.Path).ToList();

        var phone = Path.Combine(root, "Phone backup");
        var laptop = Path.Combine(root, "Old laptop");
        var card = Path.Combine(root, "Camera card");
        var travel = Path.Combine(root, "Travel drive");

        void Copy(string from, string folder, string relative)
        {
            var target = Path.Combine(folder, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(from, target, overwrite: true);
        }

        // A new file (a few bytes after the picture's end; it still opens), for copies only among the person's folders.
        string Unique(int index)
        {
            var target = Path.Combine(root, "Unique", $"IMG_{5100 + index}.JPG");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(photos[index % photos.Count], target, overwrite: true);
            using var stream = new FileStream(target, FileMode.Append);
            stream.Write([0, (byte)index, 7, 7, (byte)(index * 3)]);
            return target;
        }

        // Exact copies of photos in Pearl Originals (in the phone backup; four also on the old laptop).
        for (var index = 0; index < Math.Min(8, photos.Count); index++)
        {
            Copy(photos[index], phone, Path.Combine("DCIM", "100APPLE", library[index].Name));
            if (index < 4)
            {
                Copy(photos[index], laptop, Path.Combine("Pictures", "2024", library[index].Name));
            }
        }

        // Copies only among the person's folders (two with a third copy).
        for (var index = 8; index < 14; index++)
        {
            var file = Unique(index);
            Copy(file, phone, Path.Combine("Exports", Path.GetFileName(file)));
            Copy(file, laptop, Path.Combine("Backup", Path.GetFileName(file)));
            if (index < 10)
            {
                Copy(file, laptop, Path.Combine("Backup", "Old", Path.GetFileNameWithoutExtension(file) + " copy.JPG"));
            }
        }

        // A memory card (no Recycle Bin) and a drive that will be unplugged.
        for (var index = 14; index < 16; index++)
        {
            var file = Unique(index);
            Copy(file, card, Path.Combine("DCIM", Path.GetFileName(file)));
            Copy(file, phone, Path.Combine("Card import", Path.GetFileName(file)));
        }

        for (var index = 16; index < 18; index++)
        {
            var file = Unique(index);
            Copy(file, travel, Path.GetFileName(file));
            Copy(file, phone, Path.Combine("Travel", Path.GetFileName(file)));
        }

        // Live Photos (from the test fixtures): one copied with its movie, one whose copy has another movie.
        if (Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_LIVE") is { } live
            && File.Exists(Path.Combine(live, "live-still.jpg")) && File.Exists(Path.Combine(live, "live-motion.mov")))
        {
            foreach (var folder in new[] { phone, laptop })
            {
                Copy(Path.Combine(live, "live-still.jpg"), folder, Path.Combine("Live", "IMG_9930.JPG"));
                Copy(Path.Combine(live, "live-motion.mov"), folder, Path.Combine("Live", "IMG_9930.MOV"));
                Copy(Path.Combine(live, "live-still.jpg"), folder, Path.Combine("Live 2", "IMG_9931.JPG"));
                Copy(Path.Combine(live, "live-motion.mov"), folder, Path.Combine("Live 2", "IMG_9931.MOV"));
                using (var still = new FileStream(Path.Combine(folder, "Live 2", "IMG_9931.JPG"), FileMode.Append))
                {
                    still.Write([0, 9, 9, 3, 1]);
                }
            }

            using var movie = new FileStream(Path.Combine(laptop, "Live 2", "IMG_9931.MOV"), FileMode.Append);
            movie.Write([1, 2, 3, 4, 5, 6, 7, 8]);
        }

        bin.NoRecycleBinRoot = card;
        foreach (var folder in new[] { phone, laptop, card, travel })
        {
            await coordinator.AddAndIndexLibraryFolderAsync(paths, folder).ConfigureAwait(true);
        }

        // Photo details, thumbnails and Live Photo pairs of the new files (as the background would).
        await coordinator.RequestLivePhotoLinkAsync(paths).ConfigureAwait(true);
        for (var pass = 0; pass < 6 && await coordinator.RunBackgroundJobsAsync(paths, 500).ConfigureAwait(true) > 0; pass++)
        {
        }

        await ExecuteAsync(viewModel, viewModel.RefreshCommand).ConfigureAwait(true);

        // Before any copy in the folders is compared: the first check.
        viewModel.NavigateToPage(LibraryShellViewModel.DuplicatesPage);
        await viewModel.DuplicateListLoad.ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("checking-first");

        // Part way: the check stops after 26 files (as a slice of the background check would), what it found so far
        // shows, and the page still says it is checking (the pass's own progress reports).
        using (var stop = new CancellationTokenSource())
        {
            var read = 0;
            var runner = new PearlPhotos.Workers.HashBackfillRunner(paths, beforeRead: _ =>
            {
                if (Interlocked.Increment(ref read) > 26)
                {
                    stop.Cancel();
                }

                return Task.CompletedTask;
            }, maxParallel: 1);
            PearlPhotos.Workers.HashBackfillProgress? last = null;
            runner.Progress += (_, progress) => last = progress;
            try
            {
                await Task.Run(() => runner.RunAsync(null, stop.Token)).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
            }

            if (last is { } progress)
            {
                viewModel.ApplyDuplicateHashProgress(progress);
            }
        }

        await viewModel.RefreshDuplicatesCoreAsync(CancellationToken.None).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("checking");

        // Done (the coordinator's pass reports its end to the page).
        await coordinator.RunDuplicateHashingAsync(paths, null).ConfigureAwait(true);
        await coordinator.RunDuplicateHashingAsync(paths, null).ConfigureAwait(true);

        // Then the travel drive is unplugged: its folder is gone; the catalog keeps its copies (offline).
        var travelFolder = (await coordinator.GetLibraryFoldersAsync(paths).ConfigureAwait(true)).Single(folder => folder.RootPath == travel);
        Directory.Move(travel, travel + " (unplugged)");
        await coordinator.ReconcileLibraryFolderAsync(paths, travelFolder.Id).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        await viewModel.RefreshDuplicatesCoreAsync(CancellationToken.None).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("list");
        SaveCloseUp(window, new Rect(0, 0, 330, 908), 1.0, Path.Combine(outputDirectory, "duplicates-sidebar.png"));
        Console.WriteLine("Design capture saved: duplicates-sidebar.png");

        async Task ShowGroupAsync(Func<DuplicateGroupViewModel, bool> which, string name)
        {
            var group = viewModel.DuplicateGroups.FirstOrDefault(which);
            if (group is null)
            {
                Console.WriteLine($"Duplicates capture: no group for {name}.");
                return;
            }

            // With the keys, as the person would: to the top, then down to the group.
            for (var step = 0; step <= viewModel.DuplicateGroups.Count; step++)
            {
                viewModel.HandleDuplicatesKey(Key.Up);
            }

            for (var step = 0; step < viewModel.DuplicateGroups.Count && viewModel.FocusedDuplicateGroup != group; step++)
            {
                viewModel.HandleDuplicatesKey(Key.Down);
            }

            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            SaveAs(name);
        }

        await ShowGroupAsync(group => group.Copies.Any(copy => !copy.Copy.IsRootAvailable), "offline").ConfigureAwait(true);
        await ShowGroupAsync(group => group.IsMotionDifferent, "live-differs").ConfigureAwait(true);
        await ShowGroupAsync(group => group.View.Motion == DuplicateGroupMotion.AllSame, "live-same").ConfigureAwait(true);

        // The keyboard: the second group, its second copy.
        viewModel.NavigateToPage(LibraryShellViewModel.DuplicatesPage);
        await viewModel.DuplicateListLoad.ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        viewModel.HandleDuplicatesKey(Key.Down);
        viewModel.HandleDuplicatesKey(Key.Down);
        viewModel.HandleDuplicatesKey(Key.Right);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("keyboard");

        // The confirmation, with the folder choice: keep the copy in the phone backup, remove the others.
        if (viewModel.DuplicateGroups.FirstOrDefault(group => group.CanKeepSelected && group.Copies.Count >= 3
                && group.Copies.Any(copy => copy.IsInPearlOriginals) && group.Copies.Any(copy => copy.FullPath.StartsWith(phone, StringComparison.OrdinalIgnoreCase))) is { } mixed)
        {
            mixed.SelectKeeper(mixed.Copies.First(copy => copy.FullPath.StartsWith(phone, StringComparison.OrdinalIgnoreCase)));
            dialogs.OnConfirm = dialog =>
            {
                SaveDialog(window, dialog, Path.Combine(outputDirectory, "duplicates-dialog.png"));
                return true;
            };
            await viewModel.KeepSelectedDuplicatesAsync(mixed).ConfigureAwait(true);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            SaveAs("result");
        }

        // The Recycle Bin can't be used (a memory card): the reason, and Remove from Pearl only chosen. Cancelled.
        if (viewModel.DuplicateGroups.FirstOrDefault(group => group.Copies.Any(copy => copy.FullPath.StartsWith(card, StringComparison.OrdinalIgnoreCase))) is { } onCard)
        {
            onCard.SelectKeeper(onCard.Copies.First(copy => !copy.FullPath.StartsWith(card, StringComparison.OrdinalIgnoreCase)));
            dialogs.OnConfirm = dialog =>
            {
                SaveDialog(window, dialog, Path.Combine(outputDirectory, "duplicates-dialog-no-recycle-bin.png"));
                return false;
            };
            await viewModel.KeepSelectedDuplicatesAsync(onCard).ConfigureAwait(true);
        }

        // A refusal: a copy changes after Pearl looked at it (before the action checks it again).
        bool FolderOnly(DuplicateGroupViewModel group)
            => group.CanKeepSelected && !group.IsLive && group.Copies.All(copy => copy.IsInLibraryFolder && copy.Copy.CanUseWindowsRecycleBin);

        var changed = viewModel.DuplicateGroups.FirstOrDefault(FolderOnly);
        if (changed is not null)
        {
            dialogs.OnConfirm = dialog =>
            {
                using (var stream = new FileStream(dialog.Remove[0].FullPath, FileMode.Append))
                {
                    stream.Write([4, 2]);
                }

                return true;
            };
            await viewModel.KeepSelectedDuplicatesAsync(changed).ConfigureAwait(true);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            SaveAs("refusal");
        }

        // An incident: a file leaves its folder without Windows confirming the Recycle Bin (the pretend one says so).
        if (viewModel.DuplicateGroups.FirstOrDefault(group => FolderOnly(group) && group.Sha256 != changed?.Sha256) is { } lost)
        {
            bin.LoseNext = true;
            dialogs.OnConfirm = _ => true;
            await viewModel.KeepSelectedDuplicatesAsync(lost).ConfigureAwait(true);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            SaveAs("incident");
        }

        dialogs.OnConfirm = null;
        Console.WriteLine($"Duplicates capture: {dialogs.Asked.Count} confirmations asked, {bin.Recycled.Count} files in the pretend Recycle Bin.");

        // A library without duplicates: photos of the same size (so they are compared byte for byte), all different.
        var holiday = Path.Combine(root, "Holiday");
        var holidayFiles = Enumerable.Range(0, 4).Select(index => Unique(40 + index)).ToList();
        var sameSize = holidayFiles.Max(file => new FileInfo(file).Length) + 16;
        foreach (var file in holidayFiles)
        {
            Copy(file, holiday, Path.GetFileName(file));
            using var stream = new FileStream(Path.Combine(holiday, Path.GetFileName(file)), FileMode.Append);
            stream.Write(new byte[sameSize - new FileInfo(file).Length]);
        }

        var emptyLibrary = Path.Combine(root, "EmptyDuplicatesLibrary");
        await viewModel.OpenLibraryAsync(emptyLibrary).ConfigureAwait(true);
        await coordinator.AddAndIndexLibraryFolderAsync(LibraryPaths.FromRoot(emptyLibrary), holiday).ConfigureAwait(true);
        await coordinator.RunDuplicateHashingAsync(LibraryPaths.FromRoot(emptyLibrary), null).ConfigureAwait(true);
        await ExecuteAsync(viewModel, viewModel.RefreshCommand).ConfigureAwait(true);
        viewModel.NavigateToPage(LibraryShellViewModel.DuplicatesPage);
        await viewModel.DuplicateListLoad.ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("empty");
    }

    /// <summary>The page with the confirmation over it (dimmed), as the person sees it.</summary>
    private static void SaveDialog(Window window, DuplicateRemovalDialogViewModel dialog, string path)
    {
        if (SaveOverPage(window, new DuplicateRemovalWindow(dialog), path))
        {
            Console.WriteLine($"Design capture saved: {Path.GetFileName(path)}");
        }
    }
}
