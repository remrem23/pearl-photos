using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PearlPhotos.Desktop;

/// <summary>
/// Developer-only mode (--design-capture &lt;dir&gt;) that renders each main page and the viewer
/// to PNG files so the UI can be compared with the reference designs in Pages/. It also renders an
/// album (it creates one in the throwaway capture library when there is none), the album dialogs, and
/// close-ups of the Home heading and the sidebar at 100 % and 150 % scale for typography review.
/// Captures stay on the local machine; nothing is uploaded by the app.
/// </summary>
public static partial class DesignCaptureRunner
{
    // The reference designs are 1672x941 images of a 1642x908 window placed 16px from the top-left.
    public const double CanvasWidth = 1672;
    public const double CanvasHeight = 941;
    public const double CaptureWidth = 1642;
    public const double CaptureHeight = 908;
    private const double WindowOffset = 16;
    private const double WindowCornerRadius = 12;

    /// <summary>The desk around the captured window: light for Pearl Light, a dark grey for Pearl Dark.</summary>
    private static Brush CanvasBrush => new SolidColorBrush(ThemeManager.Current?.IsDark == true ? Color.FromRgb(0x2B, 0x2B, 0x31) : Color.FromRgb(0xF1, 0xF1, 0xF8));

    private static readonly (string Name, string Navigation)[] Pages =
    [
        ("home", LibraryShellViewModel.HomeNavigation),
        ("all-photos", LibraryShellViewModel.AllPhotosNavigation),
        ("folder-import", LibraryShellViewModel.ImportFolderPage),
        ("iphone-import", LibraryShellViewModel.ImportIPhonePage),
        ("settings", LibraryShellViewModel.SettingsPage),
        ("trash", LibraryShellViewModel.TrashPage),
        ("albums", LibraryShellViewModel.AlbumsNavigation),
        ("library-health", LibraryShellViewModel.LibraryHealthPage),
        ("recent-imports", LibraryShellViewModel.RecentImportsPage)
    ];

    /// <summary>Close-up of the Home heading and the sidebar (window coordinates), for type review.</summary>
    private static readonly Rect HomeCloseUp = new(0, 0, 980, 470);

    /// <summary>
    /// Close-up of the photo grid's toolbar (view toggles, sort, filters): the row of the Filters toggle, from 560 px
    /// left of its right edge, with a margin.
    /// </summary>
    private static Rect? GridToolbarCloseUp(Window window, FrameworkElement root)
    {
        if (window.FindName("GalleryFiltersButton") is not FrameworkElement toggle || !root.IsAncestorOf(toggle))
        {
            return null;
        }

        var bounds = toggle.TransformToAncestor(root).TransformBounds(new Rect(toggle.RenderSize));
        return new Rect(bounds.Right - 560, bounds.Top - 14, 580, bounds.Height + 28);
    }

    public static async Task<int> RunAsync(DesktopStartupOptions options)
    {
        var outputDirectory = Path.GetFullPath(options.DesignCaptureDirectory!);
        Directory.CreateDirectory(outputDirectory);

        // Copying a folder asks for confirmation; the capture accepts (a throwaway library and copies of its photos)
        // and keeps what was asked, for review. iPhone Import talks to a pretend iPhone: no real device is touched.
        var confirmations = new AcceptingConfirmationService();
        var phone = new DesignCaptureIPhone();
        var phoneScanner = phone.CreateScanner();
        // Duplicates use a pretend Windows Recycle Bin next to the capture library (only synthetic copies go there), and
        // the duplicate confirmation is rendered, not waited for.
        // It takes only files in the capture's own synthetic folder, and nothing at all when this isn't the capture's
        // temporary library (see DesignCaptureLibrary).
        var captureRoot = DesignCaptureLibrary.TryGetWorkRoot(options.LibraryPath);
        var recycleBin = new DesignCaptureRecycleBin(
            captureRoot is null ? null : DesignCaptureLibrary.SyntheticRoot(captureRoot),
            captureRoot is null ? null : Path.Combine(captureRoot, "Pretend Recycle Bin"));
        var duplicateDialogs = new DesignCaptureDuplicateDialog();
        var coordinator = new DesktopLibraryCoordinator(
            iphoneDeviceDetector: phone,
            iphoneMediaScanner: phoneScanner,
            iphoneImportExecutor: new PearlPhotos.Import.IPhoneImportExecutor(phoneScanner, phone),
            iphoneThumbnailReader: phone,
            duplicateRecycleBin: recycleBin);
        var viewModel = new LibraryShellViewModel(coordinator: coordinator, confirmationService: confirmations, duplicateRemovalDialogService: duplicateDialogs);
        var window = new MainWindow
        {
            DataContext = viewModel,
            Width = CaptureWidth,
            Height = CaptureHeight,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 0,
            Top = 0,
            ShowActivated = false
        };
        Application.Current.MainWindow = window;
        window.Show();

        // T119: the pages as a person who answered the update question sees them (no card on every capture); the
        // "update" capture shows the card itself.
        var captureOnly = Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_ONLY");
        if (!string.Equals(captureOnly, "update", StringComparison.OrdinalIgnoreCase))
        {
            var settingsService = new PearlPhotos.Storage.AppSettingsService();
            var stored = await settingsService.LoadAsync().ConfigureAwait(true);
            if (stored.UpdateCheckConsent is null)
            {
                await settingsService.SaveAsync(stored with { UpdateCheckConsent = false }).ConfigureAwait(true);
            }
        }

        await viewModel.StartAsync(options.LibraryPath).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        if (string.Equals(captureOnly, "update", StringComparison.OrdinalIgnoreCase))
        {
            await CaptureUpdatesAsync(window, viewModel, outputDirectory).ConfigureAwait(true);
            window.Close();
            return 0;
        }

        // The theme captured is also the one Settings shows (saved in the capture's temporary settings).
        if (ThemeManager.Current?.ForcedChoice is { } capturedTheme && viewModel.SelectedTheme != capturedTheme)
        {
            viewModel.SelectedTheme = capturedTheme;
            await viewModel.SettingsSave.ConfigureAwait(true);
        }
        if (string.Equals(Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_ONLY"), "walkthrough", StringComparison.OrdinalIgnoreCase))
        {
            // T116, T117, T123: the tray, the library's place and the first run's free space.
            await CaptureWalkthroughPlatformAsync(window, viewModel, captureRoot, outputDirectory).ConfigureAwait(true);
            window.Close();
            return 0;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_ONLY"), "history", StringComparison.OrdinalIgnoreCase))
        {
            await CaptureImportHistoryAsync(window, viewModel, phone, phoneScanner, options.LibraryPath!, outputDirectory).ConfigureAwait(true);
            window.Close();
            return 0;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_ONLY"), "smooth-scroll", StringComparison.OrdinalIgnoreCase))
        {
            await CaptureSmoothScrollAsync(window, viewModel, coordinator, options.LibraryPath!, outputDirectory).ConfigureAwait(true);
            window.Close();
            return 0;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_ONLY"), "text", StringComparison.OrdinalIgnoreCase))
        {
            await CaptureTextAsync(window, viewModel, coordinator, options.LibraryPath!, outputDirectory).ConfigureAwait(true);
            window.Close();
            return 0;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_ONLY"), "health", StringComparison.OrdinalIgnoreCase))
        {
            await CaptureLibraryHealthAsync(window, viewModel, outputDirectory).ConfigureAwait(true);
            window.Close();
            return 0;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_ONLY"), "settings", StringComparison.OrdinalIgnoreCase))
        {
            await CaptureSettingsAsync(window, viewModel, outputDirectory).ConfigureAwait(true);
            await CaptureFirstRunAsync(captureRoot, outputDirectory).ConfigureAwait(true);
            window.Close();
            return 0;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_ONLY"), "quickview", StringComparison.OrdinalIgnoreCase))
        {
            await CaptureQuickViewAsync(window, viewModel, options.LibraryPath!, outputDirectory).ConfigureAwait(true);
            window.Close();
            return 0;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_ONLY"), "gallery", StringComparison.OrdinalIgnoreCase))
        {
            await CaptureGalleryAsync(window, viewModel, coordinator, options.LibraryPath!, outputDirectory).ConfigureAwait(true);
            window.Close();
            return 0;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_ONLY"), "scrubber", StringComparison.OrdinalIgnoreCase))
        {
            await CaptureScrubberAsync(window, viewModel, coordinator, options.LibraryPath!, outputDirectory).ConfigureAwait(true);
            window.Close();
            return 0;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_ONLY"), "duplicates", StringComparison.OrdinalIgnoreCase))
        {
            await CaptureDuplicatesAsync(window, viewModel, coordinator, recycleBin, duplicateDialogs, options.LibraryPath!, outputDirectory).ConfigureAwait(true);
            window.Close();
            return 0;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_ONLY"), "controls", StringComparison.OrdinalIgnoreCase))
        {
            await CaptureControlsAsync(window, viewModel, outputDirectory).ConfigureAwait(true);
            await CaptureAlbumsAndTrashAsync(window, viewModel, coordinator, options.LibraryPath!, outputDirectory).ConfigureAwait(true);
            window.Close();
            return 0;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_ONLY"), "longnames", StringComparison.OrdinalIgnoreCase))
        {
            await CaptureLongNamesAsync(window, viewModel, phone, options.LibraryPath!, outputDirectory).ConfigureAwait(true);
            window.Close();
            return 0;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_ONLY"), "viewer", StringComparison.OrdinalIgnoreCase))
        {
            await CaptureViewerVideoAndPanelAsync(window, viewModel, outputDirectory).ConfigureAwait(true);
            window.Close();
            return 0;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_ONLY"), "dialogs", StringComparison.OrdinalIgnoreCase))
        {
            // T66: Pearl's questions in its own dialog.
            await CaptureDialogsAsync(window, viewModel, coordinator, phone, confirmations, options.LibraryPath!, outputDirectory).ConfigureAwait(true);
            window.Close();
            return 0;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_ONLY"), "import", StringComparison.OrdinalIgnoreCase))
        {
            // T55: both import pages, with every state they can say.
            await CaptureFolderImportAsync(window, viewModel, options.LibraryPath!, outputDirectory).ConfigureAwait(true);
            await CaptureIPhoneImportAsync(window, viewModel, phone, phoneScanner, confirmations, options.LibraryPath!, outputDirectory).ConfigureAwait(true);
            window.Close();
            return 0;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_ONLY"), "checkbar", StringComparison.OrdinalIgnoreCase))
        {
            // T73d: the check's bar in its five states, and what is locked meanwhile.
            await CaptureIPhoneCheckBarAsync(window, viewModel, phone, phoneScanner, options.LibraryPath!, outputDirectory).ConfigureAwait(true);
            window.Close();
            return 0;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_ONLY"), "picker", StringComparison.OrdinalIgnoreCase))
        {
            // T68: iPhone Import's picker by month and day, and at 30 000 items.
            await CaptureIPhonePickerAsync(window, viewModel, phone, options.LibraryPath!, outputDirectory).ConfigureAwait(true);
            window.Close();
            return 0;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_ONLY"), "iphone", StringComparison.OrdinalIgnoreCase))
        {
            await CaptureIPhoneImportAsync(window, viewModel, phone, phoneScanner, confirmations, options.LibraryPath!, outputDirectory).ConfigureAwait(true);
            window.Close();
            return 0;
        }

        await EnsureCaptureAlbumAsync(options.LibraryPath!, viewModel).ConfigureAwait(true);

        foreach (var (name, navigation) in Pages)
        {
            viewModel.NavigateToPage(navigation);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);

            if (navigation == LibraryShellViewModel.TrashPage)
            {
                await ExecuteAsync(viewModel, viewModel.RefreshTrashCommand).ConfigureAwait(true);
                viewModel.SelectedTrashItem ??= viewModel.TrashItems.FirstOrDefault();
            }
            else if (navigation == LibraryShellViewModel.HomeNavigation)
            {
                var first = viewModel.TimelineGroups.SelectMany(group => group.Items).FirstOrDefault();
                if (first is not null)
                {
                    await viewModel.SelectAssetAsync(first).ConfigureAwait(true);
                }
            }

            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            Save(window, Path.Combine(outputDirectory, $"{name}.png"));
            Console.WriteLine($"Design capture saved: {name}.png");

            if (navigation == LibraryShellViewModel.AllPhotosNavigation)
            {
                foreach (var scale in new[] { 1.0, 1.5 })
                {
                    var closeUp = $"closeup-grid-toolbar-{scale * 100:0}.png";
                    SaveCloseUp(window, root => GridToolbarCloseUp(window, root), scale, Path.Combine(outputDirectory, closeUp));
                    Console.WriteLine($"Design capture saved: {closeUp}");
                }

                await CaptureTilesAsync(window, viewModel, options.LibraryPath!, outputDirectory).ConfigureAwait(true);
                await CaptureTileStatesAsync(window, viewModel, options.LibraryPath!, outputDirectory).ConfigureAwait(true);
            }
        }

        await CaptureSettingsAsync(window, viewModel, outputDirectory).ConfigureAwait(true);
        await CaptureFirstRunAsync(captureRoot, outputDirectory).ConfigureAwait(true);
        await CaptureLibraryHealthAsync(window, viewModel, outputDirectory).ConfigureAwait(true);

        viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        foreach (var scale in new[] { 1.0, 1.5 })
        {
            var name = $"closeup-home-sidebar-{scale * 100:0}.png";
            SaveCloseUp(window, HomeCloseUp, scale, Path.Combine(outputDirectory, name));
            Console.WriteLine($"Design capture saved: {name}");
        }

        await CaptureAlbumAsync(window, viewModel, outputDirectory).ConfigureAwait(true);
        viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        var viewerAsset = viewModel.TimelineGroups.SelectMany(group => group.Items).FirstOrDefault();
        if (viewerAsset is not null)
        {
            await viewModel.OpenViewerAsync(viewerAsset).ConfigureAwait(true);
            var viewer = Application.Current.Windows.OfType<ViewerWindow>().FirstOrDefault();
            if (viewer is not null)
            {
                viewer.WindowState = WindowState.Normal;
                viewer.WindowStartupLocation = WindowStartupLocation.Manual;
                viewer.Left = 0;
                viewer.Top = 0;
                viewer.Width = CaptureWidth;
                viewer.Height = CaptureHeight;
                await WaitForIdleAsync(viewModel).ConfigureAwait(true);
                Save(viewer, Path.Combine(outputDirectory, "viewer.png"));
                Console.WriteLine("Design capture saved: viewer.png");
                viewer.Close();
            }
        }

        await CaptureFolderImportAsync(window, viewModel, options.LibraryPath!, outputDirectory).ConfigureAwait(true);
        await CaptureIPhoneImportAsync(window, viewModel, phone, phoneScanner, confirmations, options.LibraryPath!, outputDirectory).ConfigureAwait(true);
        await CaptureEmptyStatesAsync(window, viewModel, options.LibraryPath!, outputDirectory).ConfigureAwait(true);
        await CaptureControlsAsync(window, viewModel, outputDirectory).ConfigureAwait(true);
        SaveIconSheet(window, outputDirectory);
        window.Close();
        return 0;
    }

    /// <summary>
    /// Folder Import in its states (folder-import-*): nothing chosen, a folder inside the library (error), a folder
    /// scanned and ready, after Add to Library, and after Copy into Pearl Library. The sources are sibling folders of
    /// the capture library (removed with it) holding copies of its photos plus one file that is not a photo.
    /// </summary>
    private static async Task CaptureFolderImportAsync(MainWindow window, LibraryShellViewModel viewModel, string libraryPath, string outputDirectory)
    {
        void SaveAs(string name)
        {
            Save(window, Path.Combine(outputDirectory, $"folder-import-{name}.png"));
            Console.WriteLine($"Design capture saved: folder-import-{name}.png");
        }

        var root = Path.GetDirectoryName(Path.GetFullPath(libraryPath))!;
        var photos = Directory.EnumerateFiles(Path.Combine(libraryPath, "Originals"), "*.jpg", SearchOption.AllDirectories)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        // The first `unique` copies get a few bytes after the picture's end (it still opens) so they are new files
        // to the library; the rest are exact duplicates of photos already in it.
        string MakeSource(string name, int count, int unique)
        {
            var folder = Path.Combine(root, name);
            Directory.CreateDirectory(folder);
            for (var index = 0; index < count; index++)
            {
                var photo = photos[index % photos.Count];
                var target = Path.Combine(folder, $"{name.Replace(' ', '_')}_{index + 1:00}.jpg");
                File.Copy(photo, target, overwrite: true);
                // The first `unique` and the second round (repeats of the first) are new files; the rest are photos
                // already in the library.
                if (index < unique || index >= photos.Count)
                {
                    using var stream = new FileStream(target, FileMode.Append);
                    stream.Write([0, (byte)index, (byte)name.Length, (byte)name[0]]);
                }
            }

            File.WriteAllText(Path.Combine(folder, "notes.txt"), "Not a photo.");
            return folder;
        }

        var addSource = MakeSource("Summer 2024", 24, unique: 24);
        var copySource = MakeSource("Camera Card", 30, unique: 14);

        viewModel.NavigateToPage(LibraryShellViewModel.ImportFolderPage);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("empty");
        ExecuteNow(viewModel.ToggleTypeImportPathCommand);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("empty-type-path");
        ExecuteNow(viewModel.ToggleTypeImportPathCommand);

        viewModel.ImportSourcePath = Path.Combine(libraryPath, "Originals");
        await ExecuteAsync(viewModel, viewModel.ScanImportFolderPreviewCommand).ConfigureAwait(true);
        SaveAs("error");

        viewModel.ImportSourcePath = addSource;
        viewModel.ShowFolderImportScanningForCapture(1204);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("scanning");

        await ExecuteAsync(viewModel, viewModel.ScanImportFolderPreviewCommand).ConfigureAwait(true);
        SaveAs("ready");
        viewModel.IsCopyMethod = true;
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("ready-copy");
        viewModel.IsAddInPlaceMethod = true;

        // Working, part way: the progress glides and the shimmer travels; four frames 0.3 s apart show the motion.
        var recent = Directory.EnumerateFiles(addSource, "*.jpg").Order(StringComparer.OrdinalIgnoreCase).ToList();
        viewModel.ShowFolderImportWorkingForCapture(FolderImportMethod.AddInPlace, 640, 1329, 0, recent.Take(6).ToList());
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("working-add");
        viewModel.ShowFolderImportWorkingForCapture(FolderImportMethod.Copy, 120, 1329, 4, recent);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("working-copy");
        for (var frame = 1; frame <= 4; frame++)
        {
            viewModel.ShowFolderImportWorkingForCapture(FolderImportMethod.Copy, 120 + (frame * 90), 1329, 4 + frame, recent);
            await Task.Delay(300).ConfigureAwait(true);
            var name = $"folder-import-animation-frame-{frame}.png";
            if (window.FindName("FolderImportProgressPanel") is FrameworkElement panel)
            {
                // Rendered live (in the window), so the glide and the shimmer are caught where they are.
                SaveLiveElement(panel, 1.5, Path.Combine(outputDirectory, name));
                Console.WriteLine($"Design capture saved: {name}");
            }
        }

        viewModel.EndFolderImportCaptureState();

        await ExecuteAsync(viewModel, viewModel.AddFolderInPlaceCommand).ConfigureAwait(true);
        await WaitUntilAsync(() => !viewModel.IsLibraryIndexing).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("add-done");

        // Back to the start: the library's folders now include the one just added.
        ExecuteNow(viewModel.FolderImportSecondaryCommand);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("empty-with-folders");

        viewModel.ImportSourcePath = copySource;
        await ExecuteAsync(viewModel, viewModel.ScanImportFolderPreviewCommand).ConfigureAwait(true);
        // One file is held open by another program during the copy: it fails, so the result shows a Failed figure.
        using (new FileStream(Path.Combine(copySource, "Camera_Card_03.jpg"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await ExecuteAsync(viewModel, viewModel.ImportFolderCommand).ConfigureAwait(true);
        }

        SaveAs("copy-done");
        ExecuteNow(viewModel.ToggleFolderImportDetailsCommand);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("copy-done-details");

        // The same card again (T55, I16): before anything is copied, the page says how many are in the library already
        // (by where they came from, or name and size; renamed copies are found only by the copy's exact check).
        viewModel.ImportSourcePath = "";
        viewModel.ImportSourcePath = copySource;
        await ExecuteAsync(viewModel, viewModel.ScanImportFolderPreviewCommand).ConfigureAwait(true);
        viewModel.IsCopyMethod = true;
        await WaitUntilAsync(() => viewModel.FolderImportAlreadyInLibraryCount > 0).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("ready-in-library");
    }

    /// <summary>An element by name anywhere in the window (a view's names are in its own namescope, not the window's).</summary>
    private static FrameworkElement? FindNamed(DependencyObject root, string name)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is FrameworkElement { Name: var childName } element && childName == name)
            {
                return element;
            }

            if (FindNamed(child, name) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// Import history (history-*): the capture library's own two folder imports, then two folder copies (one with a file
    /// that can't be read), an iPhone import with failures, an iPhone import stopped part way, and an iPhone scan with no
    /// import (which the history leaves out); one copy is moved to the month before, so the months show. Then the grid
    /// filtered to one import, and the history of a new, empty library.
    /// </summary>
    private static async Task CaptureImportHistoryAsync(
        MainWindow window,
        LibraryShellViewModel viewModel,
        DesignCaptureIPhone phone,
        DesignCaptureIPhoneMediaScanner scanner,
        string libraryPath,
        string outputDirectory)
    {
        void SaveAs(string name)
        {
            Save(window, Path.Combine(outputDirectory, $"history-{name}.png"));
            Console.WriteLine($"Design capture saved: history-{name}.png");
        }

        var root = Path.GetDirectoryName(Path.GetFullPath(libraryPath))!;
        var paths = PearlPhotos.Core.LibraryPaths.FromRoot(libraryPath);
        var photos = (await new PearlPhotos.Storage.AssetRepository(paths).ListAsync().ConfigureAwait(true))
            .Where(asset => asset.MediaType == PearlPhotos.Core.MediaType.Photo && !asset.IsDeleted)
            .Select(asset => (
                Path: PearlPhotos.Core.AssetOriginalPathResolver.ResolveAbsolutePath(paths, asset) ?? "",
                asset.OriginalFilename,
                Date: asset.ModifiedAtUtc ?? asset.TakenAtUtc ?? asset.ImportedAtUtc))
            .Where(photo => File.Exists(photo.Path))
            .OrderBy(photo => photo.OriginalFilename, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Folder copies: every file new (a few bytes after each picture's end), the second with one file held open.
        string MakeSource(string name, int count)
        {
            var folder = Path.Combine(root, name);
            Directory.CreateDirectory(folder);
            for (var index = 0; index < count; index++)
            {
                var target = Path.Combine(folder, $"{name.Replace(' ', '_')}_{index + 1:00}.jpg");
                File.Copy(photos[index % photos.Count].Path, target, overwrite: true);
                using var stream = new FileStream(target, FileMode.Append);
                stream.Write([0, (byte)index, (byte)name.Length, (byte)name[0], 9]);
            }

            return folder;
        }

        async Task CopyFolderAsync(string folder, string? lockedFile = null)
        {
            viewModel.NavigateToPage(LibraryShellViewModel.ImportFolderPage);
            viewModel.ImportSourcePath = folder;
            await ExecuteAsync(viewModel, viewModel.ScanImportFolderPreviewCommand).ConfigureAwait(true);
            viewModel.IsCopyMethod = true;
            using var held = lockedFile is null ? null : new FileStream(Path.Combine(folder, lockedFile), FileMode.Open, FileAccess.Read, FileShare.None);
            await ExecuteAsync(viewModel, viewModel.ImportFolderCommand).ConfigureAwait(true);
        }

        await CopyFolderAsync(MakeSource("Summer 2024", 18)).ConfigureAwait(true);
        await CopyFolderAsync(MakeSource("Camera Card", 12), "Camera_Card_03.jpg").ConfigureAwait(true);
        // Folder Import's result of a copy that was partly done: the green check with the amber mark (T35).
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("folder-result-partial");

        // The pretend iPhone: an import with failures, an import stopped part way, and a scan with no import.
        phone.Load(photos, Path.Combine(root, "Pretend iPhone"), count: 40, known: 4);
        var destination = Path.Combine(root, "Photos", "iPhone");
        Directory.CreateDirectory(destination);
        phone.State = DesignCaptureIPhone.Connection.Ready;
        await viewModel.RefreshIPhoneDevicesAsync().ConfigureAwait(true);
        viewModel.IPhoneDestinationFolderPath = destination;
        await viewModel.ScanIPhoneAsync().ConfigureAwait(true);
        Console.WriteLine($"History capture, iPhone scan: {viewModel.StatusMessage}");
        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems).ConfigureAwait(true);
        Console.WriteLine($"History capture, selected {viewModel.IPhoneSelectedCount}, can import {viewModel.CanImportIPhone}: {viewModel.StatusMessage}");
        phone.CopyDelay = TimeSpan.FromMilliseconds(250);
        var stopped = viewModel.ImportIPhoneAsync();
        await Task.Delay(1800).ConfigureAwait(true);
        ExecuteNow(viewModel.StopIPhoneCommand);
        await stopped.ConfigureAwait(true);
        phone.CopyDelay = TimeSpan.FromMilliseconds(20);
        await viewModel.ScanIPhoneAsync().ConfigureAwait(true);
        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems).ConfigureAwait(true);
        await viewModel.ImportIPhoneAsync().ConfigureAwait(true);
        await viewModel.ScanIPhoneAsync().ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);

        // One copy happened the month before (the history groups by month).
        var sessions = new PearlPhotos.Storage.ImportSessionRepository(paths);
        var recent = await new PearlPhotos.Storage.LibraryCatalogService().ListRecentImportsAsync(paths, 50).ConfigureAwait(true);
        if (recent.FirstOrDefault(session => session.SourceName?.Contains("Summer 2024", StringComparison.Ordinal) == true
                                             || session.SourcePath?.EndsWith("Summer 2024", StringComparison.Ordinal) == true) is { } summer
            && await sessions.GetByIdAsync(summer.SessionId).ConfigureAwait(true) is { } summerSession)
        {
            var earlier = summerSession.StartedAtUtc.AddDays(-32);
            await sessions.UpdateAsync(summerSession with { StartedAtUtc = earlier, FinishedAtUtc = earlier.AddMinutes(2) }).ConfigureAwait(true);
        }

        viewModel.NavigateToPage(LibraryShellViewModel.RecentImportsPage);
        await ExecuteAsync(viewModel, viewModel.RefreshCommand).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("list");
        await CaptureImportHistoryDetailsAsync(window, viewModel, outputDirectory, SaveAs).ConfigureAwait(true);

        // The grid filtered to the last iPhone import.
        await ShowLastImportForCaptureAsync(viewModel).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("grid-filtered");

        // A new library: no imports yet.
        await viewModel.OpenLibraryAsync(Path.Combine(root, "EmptyHistoryLibrary")).ConfigureAwait(true);
        viewModel.NavigateToPage(LibraryShellViewModel.RecentImportsPage);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("empty");
    }

    /// <summary>The history's Details of the newest import with failures (⋯ › Details).</summary>
    private static async Task CaptureImportHistoryDetailsAsync(MainWindow window, LibraryShellViewModel viewModel, string outputDirectory, Action<string> saveAs)
    {
        if (viewModel.ImportHistoryItems.OfType<ImportHistoryCardViewModel>().FirstOrDefault(card => card.HasFailed) is not { } failed)
        {
            return;
        }

        viewModel.ToggleImportDetailsCommand.Execute(failed);
        await WaitUntilAsync(() => failed.IsDetailsOpen).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        saveAs("details");
        viewModel.ToggleImportDetailsCommand.Execute(failed);
        await WaitUntilAsync(() => !failed.IsDetailsOpen).ConfigureAwait(true);
    }

    /// <summary>Show photos of the newest iPhone import: All Photos filtered to it, with the banner.</summary>
    private static async Task ShowLastImportForCaptureAsync(LibraryShellViewModel viewModel)
    {
        var card = viewModel.ImportHistoryItems.OfType<ImportHistoryCardViewModel>().FirstOrDefault(item => item.IsIPhone && item.CanShowPhotos)
                   ?? viewModel.ImportHistoryItems.OfType<ImportHistoryCardViewModel>().First(item => item.CanShowPhotos);
        viewModel.ShowImportSessionPhotosCommand.Execute(card);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
    }

    /// <summary>Renders an element as it is on screen now, animations included (a VisualBrush of the live element).</summary>
    private static void SaveLiveElement(FrameworkElement element, double scale, string path)
    {
        var size = new Size(element.ActualWidth, element.ActualHeight);
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.DrawRectangle(Application.Current.MainWindow?.Background, null, new Rect(size));
            context.DrawRectangle(
                new VisualBrush(element) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top },
                null,
                new Rect(size));
        }

        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(size.Width * scale),
            (int)Math.Ceiling(size.Height * scale),
            96 * scale,
            96 * scale,
            PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        WritePng(bitmap, path);
    }

    private static void ExecuteNow(ICommand command)
    {
        if (command.CanExecute(null))
        {
            command.Execute(null);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100).ConfigureAwait(true);
        }
    }

    /// <summary>The capture's answers: yes, or Cancel when a dialog is only shown (T66); each question is kept as asked.</summary>
    private sealed class AcceptingConfirmationService : IUserConfirmationService
    {
        public bool Answer { get; set; } = true;

        public List<PearlDialogViewModel> Asked { get; } = [];

        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null)
        {
            Asked.Add(new PearlDialogViewModel(title, message, confirmText, kind, icon, lines));
            return Answer;
        }
    }

    /// <summary>
    /// iPhone Import in its states (iphone-*), with a pretend iPhone (<see cref="DesignCaptureIPhone"/>): not
    /// connected, locked, ready, scanning, scanned (nothing selected, then a selection), an incomplete scan before and
    /// after "I understand", importing (and frames of its progress), done with failures (and its details), import more,
    /// stopping and stopped, and a scan that failed (and "Having trouble?"). The confirmations Pearl asked are saved next
    /// to the pictures (iphone-confirmations.txt).
    /// </summary>
    private static async Task CaptureIPhoneImportAsync(
        MainWindow window,
        LibraryShellViewModel viewModel,
        DesignCaptureIPhone phone,
        DesignCaptureIPhoneMediaScanner scanner,
        AcceptingConfirmationService confirmations,
        string libraryPath,
        string outputDirectory)
    {
        void SaveAs(string name)
        {
            Save(window, Path.Combine(outputDirectory, $"iphone-{name}.png"));
            Console.WriteLine($"Design capture saved: iphone-{name}.png");
        }

        async Task SettleAsync()
        {
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        }

        // The grid's tiles on screen ask for their thumbnails (T34): give them time to be read and decoded.
        async Task SettleGridAsync()
        {
            await SettleAsync().ConfigureAwait(true);
            for (var pass = 0; pass < 3; pass++)
            {
                await Task.Delay(500).ConfigureAwait(true);
                await viewModel.IPhoneThumbnails.WhenIdleAsync().ConfigureAwait(true);
            }

            await Task.Delay(300).ConfigureAwait(true);
            Console.WriteLine($"iPhone thumbnails asked so far: {viewModel.IPhoneThumbnails.RequestedIds.Distinct().Count()} (found {viewModel.IPhoneFoundCount}; only tiles on screen ask).");
        }

        // The phone's photos: copies of the library's own, the first few exact copies of photos already in it.
        var paths = PearlPhotos.Core.LibraryPaths.FromRoot(libraryPath);
        var photos = (await new PearlPhotos.Storage.AssetRepository(paths).ListAsync().ConfigureAwait(true))
            .Where(asset => asset.MediaType == PearlPhotos.Core.MediaType.Photo && !asset.IsDeleted)
            .Select(asset => (
                Path: PearlPhotos.Core.AssetOriginalPathResolver.ResolveAbsolutePath(paths, asset) ?? "",
                asset.OriginalFilename,
                Date: asset.ModifiedAtUtc ?? asset.TakenAtUtc ?? asset.ImportedAtUtc))
            .Where(photo => File.Exists(photo.Path))
            .OrderBy(photo => photo.OriginalFilename, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var root = Path.GetDirectoryName(Path.GetFullPath(libraryPath))!;
        phone.Load(photos, Path.Combine(root, "Pretend iPhone"), count: 96, known: 6);
        var destination = Path.Combine(root, "Photos", "iPhone");
        Directory.CreateDirectory(destination);

        // The page's look for a pulled cable would end the pictured waits at once (it sees the pretend iPhone back).
        viewModel.IPhonePresenceInterval = TimeSpan.FromHours(1);
        viewModel.NavigateToPage(LibraryShellViewModel.ImportIPhonePage);
        phone.State = DesignCaptureIPhone.Connection.None;
        await viewModel.RefreshIPhoneDevicesAsync().ConfigureAwait(true);
        await SettleAsync().ConfigureAwait(true);
        SaveAs("not-connected");

        phone.State = DesignCaptureIPhone.Connection.Locked;
        await viewModel.RefreshIPhoneDevicesAsync().ConfigureAwait(true);
        await SettleAsync().ConfigureAwait(true);
        SaveAs("not-ready");

        phone.State = DesignCaptureIPhone.Connection.Ready;
        await viewModel.RefreshIPhoneDevicesAsync().ConfigureAwait(true);
        await SettleAsync().ConfigureAwait(true);
        SaveAs("ready");

        // Scanning: held a little over two seconds, so the elapsed time and the moving bar show.
        scanner.Hold = new TaskCompletionSource();
        var scan = viewModel.ScanIPhoneAsync();
        await Task.Delay(2300).ConfigureAwait(true);

        // The count a large iPhone reports part way (T64); the pretend phone's scanner runs in this process.
        viewModel.ReportIPhoneScanFound(1234);
        await SettleAsync().ConfigureAwait(true);
        SaveAs("scanning");
        scanner.Hold.SetResult();
        scanner.Hold = null;
        await scan.ConfigureAwait(true);
        await SettleGridAsync().ConfigureAwait(true);
        SaveAs("reviewed");


        // The fast rescan (T73b): a known iPhone's list while Pearl reads on, with "New since last time", nothing ticked as
        // in life; and locked.
        var found = viewModel.IPhoneFoundCount;
        var newest = viewModel.IPhoneMediaCandidates.OrderByDescending(row => row.Candidate.CreatedAtUtc).Take(3).Select(row => row.OriginalFilename).ToArray();
        viewModel.ShowIPhoneCheckForCapture(IPhoneCheckPhase.None, 0, 0, 0, 0, newest);
        await SettleGridAsync().ConfigureAwait(true);
        SaveAs("checking-new-since");
        viewModel.ShowIPhoneCheckForCapture(IPhoneCheckPhase.Reading, found / 3, found, 0, 2, []);
        await SettleGridAsync().ConfigureAwait(true);
        SaveAs("reading-on");
        viewModel.ShowIPhoneCheckForCapture(IPhoneCheckPhase.Waiting, found / 3, found, 0, 2, []);
        await SettleGridAsync().ConfigureAwait(true);
        SaveAs("locked-saved");
        viewModel.ShowIPhoneCheckForCapture(IPhoneCheckPhase.None, 0, 0, 0, 0, []);
        await SettleGridAsync().ConfigureAwait(true);

        // The iPhone doesn't show all the folders Pearl has seen (T73c): the line, the marked tiles, Remove from the list;
        // and read in full: what to compare with the iPhone's own count.
        var hiddenFolder = viewModel.IPhoneMediaCandidates.Select(row => row.Candidate.ParentPath).OfType<string>().Distinct().OrderBy(folder => folder, StringComparer.Ordinal).Take(1).ToArray();
        viewModel.ShowIPhoneHiddenForCapture(hiddenFolder, shown: 17);
        await SettleGridAsync().ConfigureAwait(true);
        SaveAs("not-all-shown");
        viewModel.ShowIPhoneHiddenForCapture([], shown: 0);
        await SettleGridAsync().ConfigureAwait(true);
        SaveAs("compare-with-iphone");

        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems).ConfigureAwait(true);
        await SettleGridAsync().ConfigureAwait(true);
        SaveAs("reviewed-no-destination");
        viewModel.IPhoneDestinationFolderPath = destination;
        await SettleGridAsync().ConfigureAwait(true);
        SaveAs("reviewed-selected");

        // An incomplete scan: import waits for "I understand".
        phone.Partial = true;
        await viewModel.ScanIPhoneAsync().ConfigureAwait(true);
        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems).ConfigureAwait(true);
        await SettleGridAsync().ConfigureAwait(true);
        SaveAs("partial");
        await ExecuteAsync(viewModel, viewModel.AcknowledgePartialIPhoneScanCommand).ConfigureAwait(true);
        SaveAs("partial-acknowledged");
        phone.Partial = false;

        // Stop part way: the stopping moment, then the result of a stopped import; Import more goes back to the grid
        // with what was imported in the library.
        await viewModel.ScanIPhoneAsync().ConfigureAwait(true);
        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems).ConfigureAwait(true);
        await SettleAsync().ConfigureAwait(true);
        phone.CopyDelay = TimeSpan.FromMilliseconds(250);
        var stopped = viewModel.ImportIPhoneAsync();
        await Task.Delay(2600).ConfigureAwait(true);
        ExecuteNow(viewModel.StopIPhoneCommand);
        await Task.Delay(60).ConfigureAwait(true);
        SaveAs("stopping");
        await stopped.ConfigureAwait(true);
        await SettleAsync().ConfigureAwait(true);
        SaveAs("done-stopped");
        ExecuteNow(viewModel.IPhoneImportMoreCommand);
        await SettleGridAsync().ConfigureAwait(true);
        SaveAs("import-more");

        // Importing the rest, slowly enough to watch: the page part way, then four frames 0.3 s apart.
        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems).ConfigureAwait(true);
        await SettleAsync().ConfigureAwait(true);
        phone.CopyDelay = TimeSpan.FromMilliseconds(160);
        var import = viewModel.ImportIPhoneAsync();
        await Task.Delay(4000).ConfigureAwait(true);
        SaveAs("importing");
        // Cut off while copying (T73b, E): it waits for the iPhone and goes on by itself; Stop stays.
        viewModel.ShowIPhoneImportWaitingForCapture(waiting: true, copied: (int)Math.Round(viewModel.IPhoneImportProgressValue * viewModel.IPhoneSelectedCount));
        await Task.Delay(200).ConfigureAwait(true);
        SaveAs("importing-waiting");
        viewModel.ShowIPhoneImportWaitingForCapture(waiting: false, copied: 0);
        for (var frame = 1; frame <= 4; frame++)
        {
            await Task.Delay(300).ConfigureAwait(true);
            var name = $"iphone-importing-frame-{frame}.png";
            if (FindNamed(window, "IPhoneImportProgressPanel") is { IsVisible: true } panel)
            {
                // Rendered live (in the window), so the glide and the shimmer are caught where they are.
                SaveLiveElement(panel, 1.5, Path.Combine(outputDirectory, name));
            }
            else
            {
                Save(window, Path.Combine(outputDirectory, name));
            }

            Console.WriteLine($"Design capture saved: {name}");
        }

        await import.ConfigureAwait(true);
        phone.CopyDelay = TimeSpan.FromMilliseconds(40);
        await SettleAsync().ConfigureAwait(true);
        SaveAs("done");
        ExecuteNow(viewModel.ToggleIPhoneResultDetailsCommand);
        await SettleAsync().ConfigureAwait(true);
        SaveAs("done-details");
        ExecuteNow(viewModel.ToggleIPhoneResultDetailsCommand);

        // A scan that failed (the phone stopped answering), and "Having trouble?" opened.
        scanner.Fail = true;
        await viewModel.ScanIPhoneAsync().ConfigureAwait(true);
        scanner.Fail = false;
        await SettleAsync().ConfigureAwait(true);
        SaveAs("scan-failed");
        viewModel.IsIPhoneTroubleOpen = true;
        await SettleAsync().ConfigureAwait(true);
        SaveAs("scan-failed-trouble");
        viewModel.IsIPhoneTroubleOpen = false;

        // Ready again after the imports: a scan stopped by the person (nothing copied), and the last import from this
        // iPhone under "Ready to look at your iPhone".
        scanner.Hold = new TaskCompletionSource();
        var stoppedScan = viewModel.ScanIPhoneAsync();
        await Task.Delay(300).ConfigureAwait(true);
        ExecuteNow(viewModel.StopIPhoneCommand);
        scanner.Hold.TrySetResult();
        scanner.Hold = null;
        await stoppedScan.ConfigureAwait(true);
        await viewModel.RefreshIPhoneDevicesAsync().ConfigureAwait(true);
        await SettleAsync().ConfigureAwait(true);
        SaveAs("ready-last-import");

        File.WriteAllLines(
            Path.Combine(outputDirectory, "iphone-confirmations.txt"),
            confirmations.Asked.SelectMany(asked => new[] { $"## {asked.Title} [{asked.ConfirmText} / {asked.CancelText}]", asked.Message }
                .Concat(asked.Lines.Select(line => $"- {line.Text}")).Append("")));
        // The two questions of iPhone Import, in the real Pearl dialog: before copying, and before copying from an incomplete list.
        foreach (var (name, title) in new[] { ("iphone-confirmation.png", "Import "), ("iphone-confirmation-incomplete.png", "Copy from an incomplete list") })
        {
            if (confirmations.Asked.FirstOrDefault(asked => asked.Title.StartsWith(title, StringComparison.Ordinal)) is { } question)
            {
                SavePearlDialog(window, question, Path.Combine(outputDirectory, name));
            }
        }
    }

    /// <summary>
    /// Empty states: a search without results and an empty album in the capture library, then a new, empty library
    /// (a sibling folder of the capture library, removed with it) for empty All Photos, Favorites, Albums and Trash.
    /// Folder Import before a folder is chosen and iPhone Import without a device are the regular page captures.
    /// </summary>
    private static async Task CaptureEmptyStatesAsync(MainWindow window, LibraryShellViewModel viewModel, string libraryPath, string outputDirectory)
    {
        void SaveAs(string name)
        {
            Save(window, Path.Combine(outputDirectory, $"{name}.png"));
            Console.WriteLine($"Design capture saved: {name}.png");
        }

        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        viewModel.SearchText = "no-photo-has-this-name";
        await ExecuteAsync(viewModel, viewModel.ApplyFiltersCommand).ConfigureAwait(true);
        SaveAs("empty-search");
        await ExecuteAsync(viewModel, viewModel.ClearFiltersCommand).ConfigureAwait(true);

        viewModel.NavigateToPage(LibraryShellViewModel.AlbumsNavigation);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        var emptyAlbum = viewModel.Albums.FirstOrDefault(album => album.AssetCount == 0);
        if (emptyAlbum is not null)
        {
            await viewModel.OpenAlbumAsync(emptyAlbum).ConfigureAwait(true);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            SaveAs("empty-album");
        }

        var emptyLibrary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(libraryPath))!, "EmptyLibrary");
        await viewModel.OpenLibraryAsync(emptyLibrary).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        foreach (var (name, navigation) in new[]
                 {
                     ("empty-library-all-photos", LibraryShellViewModel.AllPhotosNavigation),
                     ("empty-favorites", LibraryShellViewModel.FavoritesNavigation),
                     ("empty-albums", LibraryShellViewModel.AlbumsNavigation),
                     ("empty-trash", LibraryShellViewModel.TrashPage)
                 })
        {
            viewModel.NavigateToPage(navigation);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            if (navigation == LibraryShellViewModel.TrashPage)
            {
                await ExecuteAsync(viewModel, viewModel.RefreshTrashCommand).ConfigureAwait(true);
            }

            SaveAs(name);
        }
    }

    /// <summary>
    /// Every icon of the set (PearlIconKind) at 16, 20 and 24 px, plus its Fill and Duotone variants when it has them,
    /// at 100 % and 150 %: the reference for icon review.
    /// </summary>
    private static void SaveIconSheet(Window window, string outputDirectory)
    {
        var kinds = Enum.GetValues<PearlIconKind>();
        const int columns = 3;
        var sheet = new Grid { Margin = new Thickness(20) };
        for (var column = 0; column < columns; column++)
        {
            sheet.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(400) });
        }

        var rows = (kinds.Length + columns - 1) / columns;
        for (var row = 0; row < rows; row++)
        {
            sheet.RowDefinitions.Add(new RowDefinition { Height = new GridLength(52) });
        }

        var iconBrush = window.TryFindResource("PearlIconBrush") as Brush ?? Brushes.DimGray;
        for (var index = 0; index < kinds.Length; index++)
        {
            var kind = kinds[index];
            var cell = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            cell.Children.Add(new TextBlock { Text = kind.ToString(), Width = 110, VerticalAlignment = VerticalAlignment.Center });
            void Add(PearlIconVariant variant, int size)
            {
                if (PearlIconGeometries.Has(kind, variant, size))
                {
                    cell.Children.Add(new PearlIcon
                    {
                        Kind = kind,
                        Variant = variant,
                        Size = size,
                        Foreground = iconBrush,
                        Margin = new Thickness(0, 0, 14, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }
            }

            Add(PearlIconVariant.Regular, 16);
            Add(PearlIconVariant.Regular, 20);
            Add(PearlIconVariant.Regular, 24);
            Add(PearlIconVariant.Fill, 20);
            Add(PearlIconVariant.Duotone, 24);
            Add(PearlIconVariant.Duotone, 40);
            Grid.SetRow(cell, index / columns);
            Grid.SetColumn(cell, index % columns);
            sheet.Children.Add(cell);
        }

        var host = new Border { Background = Brushes.White, Child = sheet };
        CopyInheritedProperties(window, host);
        host.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        host.Arrange(new Rect(host.DesiredSize));
        host.UpdateLayout();
        foreach (var scale in new[] { 1.0, 1.5 })
        {
            var bitmap = new RenderTargetBitmap(
                (int)Math.Ceiling(host.ActualWidth * scale),
                (int)Math.Ceiling(host.ActualHeight * scale),
                96 * scale,
                96 * scale,
                PixelFormats.Pbgra32);
            bitmap.Render(host);
            var name = $"icons-sheet-{scale * 100:0}.png";
            WritePng(bitmap, Path.Combine(outputDirectory, name));
            Console.WriteLine($"Design capture saved: {name}");
        }
    }

    /// <summary>The capture library is seeded without albums: give it one so the album pages show real content.</summary>
    private static async Task EnsureCaptureAlbumAsync(string libraryPath, LibraryShellViewModel viewModel)
    {
        var albums = new PearlPhotos.Storage.AlbumRepository(PearlPhotos.Core.LibraryPaths.FromRoot(libraryPath));
        if ((await albums.ListAsync().ConfigureAwait(true)).Count > 0)
        {
            return;
        }

        var photos = viewModel.TimelineGroups.SelectMany(group => group.Items).Take(8).Select(tile => tile.AssetId).ToArray();
        if (photos.Length == 0)
        {
            return;
        }

        var album = await albums.CreateAsync("Summer 2024").ConfigureAwait(true);
        await albums.AddAssetsAsync(album.AlbumId, photos).ConfigureAwait(true);
        await albums.CreateAsync("Trip").ConfigureAwait(true);
    }

    /// <summary>The open album and the two album dialogs.</summary>
    private static async Task CaptureAlbumAsync(MainWindow window, LibraryShellViewModel viewModel, string outputDirectory)
    {
        viewModel.NavigateToPage(LibraryShellViewModel.AlbumsNavigation);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        var album = viewModel.Albums.OrderByDescending(candidate => candidate.AssetCount).FirstOrDefault();
        if (album is not null)
        {
            await viewModel.OpenAlbumAsync(album).ConfigureAwait(true);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            Save(window, Path.Combine(outputDirectory, "album-open.png"));
            Console.WriteLine("Design capture saved: album-open.png");
        }

        var summaries = viewModel.Albums.Select(card => card.Album).ToArray();
        SaveDialog(new AlbumPickerWindow(summaries), Path.Combine(outputDirectory, "dialog-add-to-album.png"));
        var rename = new AlbumRenameViewModel("Summer 2024", ["Trip"]) { Name = "trip" };
        SaveDialog(new AlbumRenameWindow(rename, _ => Task.FromResult<string?>(null)), Path.Combine(outputDirectory, "dialog-rename-album.png"));
        Console.WriteLine("Design capture saved: dialog-add-to-album.png, dialog-rename-album.png");
    }

    private static void SaveDialog(Window dialog, string path)
    {
        dialog.WindowStartupLocation = WindowStartupLocation.Manual;
        dialog.Left = -20000;
        dialog.Top = -20000;
        dialog.ShowActivated = false;
        dialog.Show();
        try
        {
            if (dialog.Content is not FrameworkElement root)
            {
                return;
            }

            root.UpdateLayout();
            var width = (int)Math.Ceiling(root.ActualWidth + root.Margin.Left + root.Margin.Right);
            var height = (int)Math.Ceiling(root.ActualHeight + root.Margin.Top + root.Margin.Bottom);
            var content = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            content.Render(root);
            var canvas = new DrawingVisual();
            using (var context = canvas.RenderOpen())
            {
                context.DrawRectangle(CanvasBrush, null, new Rect(0, 0, width, height));
                context.DrawImage(content, new Rect(0, 0, width, height));
            }

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(canvas);
            WritePng(bitmap, path);
        }
        finally
        {
            dialog.Close();
        }
    }

    /// <summary>A region of the window rendered at <paramref name="scale"/> (1.5 = a 150 % display).</summary>
    private static void SaveCloseUp(Window window, Rect region, double scale, string path)
        => SaveCloseUp(window, _ => region, scale, path);

    /// <summary>A region found after layout (in window coordinates), rendered at <paramref name="scale"/>.</summary>
    private static void SaveCloseUp(Window window, Func<FrameworkElement, Rect?> resolveRegion, double scale, string path)
    {
        Rect? found = null;
        var full = RenderWindow(window, scale, root => found = resolveRegion(root));
        if (full is null || found is not { } region)
        {
            return;
        }

        var x = Math.Max(0, region.X * scale);
        var y = Math.Max(0, region.Y * scale);
        var crop = new Int32Rect(
            (int)x,
            (int)y,
            (int)Math.Min(region.Width * scale, full.PixelWidth - x),
            (int)Math.Min(region.Height * scale, full.PixelHeight - y));
        WritePng(new CroppedBitmap(full, crop), path);
    }

    /// <summary>
    /// Four grid tiles side by side, at 100 % and 150 %: a favorite, a Live Photo, a video with its duration and a
    /// selected photo. They use the grid's own tile template with copies of loaded photos (the capture library has no
    /// standalone video), so the badges, the heart and the selection mark can be reviewed together.
    /// </summary>
    private static async Task CaptureTilesAsync(MainWindow window, LibraryShellViewModel viewModel, string libraryPath, string outputDirectory)
    {
        if (FindTileTemplate(window) is not { } template)
        {
            return;
        }

        var loaded = viewModel.TimelineGroups.SelectMany(group => group.Items).ToList();
        var live = loaded.FirstOrDefault(tile => tile.Asset.IsLivePhoto && tile.Asset.IsLivePhotoStillComponent);
        var photos = loaded.Where(tile => tile != live && tile.HasThumbnail && !tile.IsVideo).ToList();
        if (live is null || photos.Count < 3)
        {
            return;
        }

        var paths = PearlPhotos.Core.LibraryPaths.FromRoot(libraryPath);
        var samples = new[]
        {
            new LibraryAssetTileViewModel(photos[0].Asset with { IsFavorite = true }, paths),
            new LibraryAssetTileViewModel(live.Asset with { IsFavorite = false }, paths),
            new LibraryAssetTileViewModel(photos[1].Asset with { MediaType = PearlPhotos.Core.MediaType.Video, DurationMs = 12_000, IsFavorite = false }, paths),
            new LibraryAssetTileViewModel(photos[2].Asset with { IsFavorite = false }, paths) { IsSelected = true, IsMultiSelected = true }
        };

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16) };
        foreach (var sample in samples)
        {
            row.Children.Add(new ContentPresenter { Content = sample, ContentTemplate = template });
        }

        await SaveHostAsync(window, viewModel, row, "closeup-tiles", outputDirectory).ConfigureAwait(true);
    }

    /// <summary>The grid's tile template (the grid and Home share it).</summary>
    private static DataTemplate? FindTileTemplate(MainWindow window)
        => (window.FindName("TimelineGroupsControl") as FrameworkElement)?.TryFindResource("PhotoTileTemplate") as DataTemplate;

    /// <summary>
    /// Renders <paramref name="content"/> off screen on the window background at 100 % and 150 % (name-100.png,
    /// name-150.png), after the thumbnails it asked for have loaded.
    /// </summary>
    private static async Task SaveHostAsync(MainWindow window, LibraryShellViewModel viewModel, FrameworkElement content, string name, string outputDirectory)
    {
        var host = new Border { Background = window.Background, Child = content };
        CopyInheritedProperties(window, host);
        void Layout()
        {
            host.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            host.Arrange(new Rect(host.DesiredSize));
            host.UpdateLayout();
        }

        // The first layout asks the thumbnail cache for the pictures; they decode in the background.
        Layout();
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        Layout();
        foreach (var scale in new[] { 1.0, 1.5 })
        {
            var bitmap = new RenderTargetBitmap(
                (int)Math.Ceiling(host.ActualWidth * scale),
                (int)Math.Ceiling(host.ActualHeight * scale),
                96 * scale,
                96 * scale,
                PixelFormats.Pbgra32);
            bitmap.Render(host);
            var file = $"{name}-{scale * 100:0}.png";
            WritePng(bitmap, Path.Combine(outputDirectory, file));
            Console.WriteLine($"Design capture saved: {file}");
        }
    }

    /// <summary>
    /// Tile states (T31): one tile per state, labelled, for large and compact tiles at 100 % and 150 %
    /// (closeup-tile-states-large/compact-*); the grid in selection mode, compact tiles and the list as whole pages and
    /// as a 150 % close-up of the grid's top-left corner; Home's recent photos close up. The tiles are the grid's own
    /// template with copies of loaded photos; hover is shown with PhotoTile.ShowHoverState (the mouse cannot be faked
    /// off screen).
    /// </summary>
    private static async Task CaptureTileStatesAsync(MainWindow window, LibraryShellViewModel viewModel, string libraryPath, string outputDirectory)
    {
        var photos = viewModel.TimelineGroups.SelectMany(group => group.Items)
            .Where(tile => tile.HasThumbnail && !tile.IsVideo && !tile.ShowMediaBadge)
            .ToList();
        if (photos.Count < 8)
        {
            return;
        }

        var paths = PearlPhotos.Core.LibraryPaths.FromRoot(libraryPath);
        var labelBrush = window.TryFindResource("MutedBrush") as Brush ?? Brushes.DimGray;
        var captionStyle = window.TryFindResource("PearlCaptionTextStyle") as Style;
        LibraryAssetTileViewModel Copy(int index, bool favorite = false)
            => new(photos[index].Asset with { IsFavorite = favorite }, paths);
        var states = new (string Label, Func<LibraryAssetTileViewModel> Create, bool Hover)[]
        {
            ("Idle", () => Copy(0), false),
            ("Hover", () => Copy(1), true),
            ("Current", () => { var tile = Copy(2); tile.IsSelected = true; return tile; }, false),
            ("Selected", () => { var tile = Copy(3); tile.IsSelected = true; tile.IsMultiSelected = true; return tile; }, false),
            ("Selected + hover", () => { var tile = Copy(4); tile.IsSelected = true; tile.IsMultiSelected = true; return tile; }, true),
            ("Focus", () => { var tile = Copy(5); tile.IsFocusRingVisible = true; return tile; }, false),
            ("Focus + selected", () => { var tile = Copy(6); tile.IsSelected = true; tile.IsMultiSelected = true; tile.IsFocusRingVisible = true; return tile; }, false),
            ("Favorite", () => Copy(7, favorite: true), false)
        };

        async Task SaveStatesAsync(string size)
        {
            if (FindTileTemplate(window) is not { } template)
            {
                return;
            }

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16) };
            PhotoTile.SetIsCompact(row, viewModel.IsCompactGridDisplayMode);
            foreach (var (label, create, hover) in states)
            {
                var cell = new StackPanel { Margin = new Thickness(0, 0, 14, 0) };
                var presenter = new ContentPresenter { Content = create(), ContentTemplate = template, HorizontalAlignment = HorizontalAlignment.Left };
                PhotoTile.SetShowHoverState(presenter, hover);
                cell.Children.Add(presenter);
                cell.Children.Add(new TextBlock { Text = label, Style = captionStyle, Foreground = labelBrush, Margin = new Thickness(4, 6, 0, 0) });
                row.Children.Add(cell);
            }

            await SaveHostAsync(window, viewModel, row, $"closeup-tile-states-{size}", outputDirectory).ConfigureAwait(true);
        }

        void SavePage(string name)
        {
            Save(window, Path.Combine(outputDirectory, $"{name}.png"));
            Console.WriteLine($"Design capture saved: {name}.png");
            var closeUp = $"closeup-{name}-150.png";
            SaveCloseUp(window, root => GridCornerCloseUp(window, root), 1.5, Path.Combine(outputDirectory, closeUp));
            Console.WriteLine($"Design capture saved: {closeUp}");
        }

        await SaveStatesAsync("large").ConfigureAwait(true);

        // Selection mode: two photos selected (one a favorite), the first one focused.
        var loaded = viewModel.TimelineGroups.SelectMany(group => group.Items).ToList();
        await viewModel.HandleAssetClickAsync(loaded[1], controlPressed: true, shiftPressed: false).ConfigureAwait(true);
        await viewModel.HandleAssetClickAsync(loaded[3], controlPressed: true, shiftPressed: false).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SavePage("all-photos-selection-mode");

        foreach (var (mode, name) in new[] { (LibraryDisplayModes.CompactGrid, "compact"), (LibraryDisplayModes.List, "list") })
        {
            await ExecuteAsync(viewModel, viewModel.SetLibraryDisplayModeCommand, mode).ConfigureAwait(true);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            SavePage($"all-photos-{name}");
            if (mode == LibraryDisplayModes.CompactGrid)
            {
                await SaveStatesAsync("compact").ConfigureAwait(true);
            }
        }

        await ExecuteAsync(viewModel, viewModel.SetLibraryDisplayModeCommand, LibraryDisplayModes.LargeGrid).ConfigureAwait(true);
        await ExecuteAsync(viewModel, viewModel.ClearAssetSelectionCommand).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);

        viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        foreach (var scale in new[] { 1.0, 1.5 })
        {
            var name = $"closeup-home-tiles-{scale * 100:0}.png";
            SaveCloseUp(window, root => ElementCloseUp(window, root, "TimelineGroupsControl", 12), scale, Path.Combine(outputDirectory, name));
            Console.WriteLine($"Design capture saved: {name}");
        }

        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
    }

    /// <summary>The top-left corner of the photo grid (its first rows), with a margin.</summary>
    private static Rect? GridCornerCloseUp(Window window, FrameworkElement root)
    {
        if (window.FindName("LibraryScrollViewer") is not FrameworkElement scroller || !root.IsAncestorOf(scroller))
        {
            return null;
        }

        var bounds = scroller.TransformToAncestor(root).TransformBounds(new Rect(scroller.RenderSize));
        return new Rect(bounds.Left - 12, bounds.Top - 12, Math.Min(760, bounds.Width + 24), Math.Min(470, bounds.Height + 24));
    }

    /// <summary>A named element's bounds, with a margin.</summary>
    private static Rect? ElementCloseUp(Window window, FrameworkElement root, string elementName, double margin)
    {
        if (window.FindName(elementName) is not FrameworkElement element || !root.IsAncestorOf(element) || element.ActualHeight <= 0)
        {
            return null;
        }

        var bounds = element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));
        bounds.Inflate(margin, margin);
        return bounds;
    }

    private static void WritePng(BitmapSource bitmap, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static async Task ExecuteAsync(LibraryShellViewModel viewModel, ICommand command, object? parameter)
    {
        if (command.CanExecute(parameter))
        {
            command.Execute(parameter);
        }

        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
    }

    private static async Task ExecuteAsync(LibraryShellViewModel viewModel, ICommand command)
    {
        if (command.CanExecute(null))
        {
            command.Execute(null);
        }

        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
    }

    private static async Task WaitForIdleAsync(LibraryShellViewModel viewModel)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        do
        {
            await Task.Delay(250).ConfigureAwait(true);
            await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
        while (viewModel.IsBusy && DateTime.UtcNow < deadline);

        // Give bitmap decoders and deferred layout a moment to settle.
        await Task.Delay(1200).ConfigureAwait(true);
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static void Save(Window window, string path)
    {
        var windowBitmap = RenderWindow(window, 1.0);
        if (windowBitmap is null)
        {
            return;
        }

        var canvas = new DrawingVisual();
        using (var context = canvas.RenderOpen())
        {
            context.DrawRectangle(
                CanvasBrush,
                null,
                new Rect(0, 0, CanvasWidth, CanvasHeight));
            var windowRect = new Rect(WindowOffset, WindowOffset, CaptureWidth, CaptureHeight);
            context.PushClip(new RectangleGeometry(windowRect, WindowCornerRadius, WindowCornerRadius));
            context.DrawImage(windowBitmap, windowRect);
            context.Pop();
        }

        var bitmap = new RenderTargetBitmap((int)CanvasWidth, (int)CanvasHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(canvas);
        WritePng(bitmap, path);
    }

    /// <summary>The window's content laid out at the design size and rendered at <paramref name="scale"/>.</summary>
    private static RenderTargetBitmap? RenderWindow(Window window, double scale, Action<FrameworkElement>? afterLayout = null)
    {
        if (window.Content is not FrameworkElement root)
        {
            return null;
        }

        // CI screens are smaller than the reference designs and Windows clamps the window,
        // so lay the content out detached from the window at exactly the design size.
        var size = new Size(CaptureWidth, CaptureHeight);
        window.Content = null;
        var host = new Border
        {
            Width = CaptureWidth,
            Height = CaptureHeight,
            Background = window.Background,
            DataContext = window.DataContext,
            Child = root
        };
        CopyInheritedProperties(window, host);
        try
        {
            host.Measure(size);
            host.Arrange(new Rect(size));
            host.UpdateLayout();
            afterLayout?.Invoke(root);

            var windowBitmap = new RenderTargetBitmap(
                (int)Math.Round(CaptureWidth * scale),
                (int)Math.Round(CaptureHeight * scale),
                96 * scale,
                96 * scale,
                PixelFormats.Pbgra32);
            windowBitmap.Render(host);
            return windowBitmap;
        }
        finally
        {
            host.Child = null;
            window.Content = root;
        }
    }

    private static void CopyInheritedProperties(Window window, FrameworkElement host)
    {
        host.SetValue(TextElement.FontFamilyProperty, window.FontFamily);
        host.SetValue(TextElement.ForegroundProperty, window.Foreground);
        host.SetValue(TextOptions.TextFormattingModeProperty, TextOptions.GetTextFormattingMode(window));
        host.SetValue(TextOptions.TextRenderingModeProperty, TextOptions.GetTextRenderingMode(window));
        host.SetValue(TextOptions.TextHintingModeProperty, TextOptions.GetTextHintingMode(window));
        host.SetValue(RenderOptions.BitmapScalingModeProperty, RenderOptions.GetBitmapScalingMode(window));
        host.UseLayoutRounding = window.UseLayoutRounding;
        host.SnapsToDevicePixels = window.SnapsToDevicePixels;
        foreach (var key in window.Resources.Keys)
        {
            host.Resources[key] = window.Resources[key];
        }
    }
}
