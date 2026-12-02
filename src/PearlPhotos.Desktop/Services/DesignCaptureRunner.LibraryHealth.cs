using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

public static partial class DesignCaptureRunner
{
    /// <summary>
    /// Library Health (health-*, T27): the five states of the status (synthetic results worded by the real status
    /// builder), the cards with a folder that can't be reached, no catalog backup and background work running, every
    /// check opened, For support opened, and the report dialog. The sidebar's dot shows in the attention and problem
    /// states.
    /// </summary>
    private static async Task CaptureLibraryHealthAsync(MainWindow window, LibraryShellViewModel viewModel, string outputDirectory)
    {
        viewModel.NavigateToPage(LibraryShellViewModel.LibraryHealthPage);
        await viewModel.LibraryHealthPageLoad.ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        var scroller = (ScrollViewer)window.FindName("HealthScroller");

        async Task ShotAsync(string name, LibraryHealthSnapshot snapshot, IReadOnlyList<LibraryFolder> folders, DateTimeOffset? backup, int backups, Action? arrange = null, bool live = false)
        {
            void Apply()
            {
                viewModel.ShowLibraryHealthSample(snapshot);
                viewModel.ShowLibraryFoldersSample(folders);
                viewModel.ShowCatalogBackupSample(backup, backups);
            }

            Apply();
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            // Background work may have published the library's own status meanwhile: the sample again, then the shot.
            Apply();
            window.UpdateLayout();
            arrange?.Invoke();
            window.UpdateLayout();
            // Opened rows live in the window's own items: a shot of the live window keeps them (the canvas shot re-hosts
            // the page, and its rows are made anew).
            if (live)
            {
                SaveLiveWindow(window, null, 1.0, Path.Combine(outputDirectory, $"health-{name}.png"));
            }
            else
            {
                Save(window, Path.Combine(outputDirectory, $"health-{name}.png"));
            }

            Console.WriteLine($"Design capture saved: health-{name}.png  state {viewModel.LibraryHealth.State}, '{viewModel.HealthStatusTitle}', dot {viewModel.IsLibraryHealthAlert}, fix {viewModel.CanFixLibraryHealthSafely}");
        }

        var twoDaysAgo = DateTimeOffset.UtcNow.AddDays(-2);
        var allFound = LibraryHealthSamples.FoldersAllFound;
        await ShotAsync("not-checked", LibraryHealthSamples.NotChecked(LibraryHealthSamples.Done), allFound, twoDaysAgo, 4).ConfigureAwait(true);
        await ShotAsync("checking", LibraryHealthSamples.Checking(), allFound, twoDaysAgo, 4).ConfigureAwait(true);
        await ShotAsync("healthy", LibraryHealthSamples.Healthy(), allFound, twoDaysAgo, 4).ConfigureAwait(true);
        await ShotAsync("needs-attention", LibraryHealthSamples.NeedsAttention(), allFound, twoDaysAgo, 4).ConfigureAwait(true);
        await ShotAsync("problem", LibraryHealthSamples.Problem(), allFound, twoDaysAgo, 4).ConfigureAwait(true);
        await ShotAsync("first-backup-to-come", LibraryHealthSamples.NoCatalogBackup(), allFound, null, 0).ConfigureAwait(true);

        // The cards' other side: a folder that can't be reached, no catalog backup, background work running.
        await ShotAsync("cards", LibraryHealthSamples.FolderAndBackupNeedALook(), LibraryHealthSamples.FoldersWithOneUnavailable, null, 0,
            () =>
            {
                if (!viewModel.IsBackgroundDetailsVisible)
                {
                    viewModel.ToggleBackgroundDetailsCommand.Execute(null);
                }
            }).ConfigureAwait(true);
        viewModel.ToggleBackgroundDetailsCommand.Execute(null);

        // Every check, two of them opened.
        await ShotAsync("all-checks", LibraryHealthSamples.NeedsAttention(), allFound, twoDaysAgo, 4, () =>
        {
            window.UpdateLayout();
            var rows = FindAll<ToggleButton>((FrameworkElement)window.FindName("HealthAllChecks")).Where(toggle => toggle.Name == "CheckRow").ToList();
            foreach (var row in rows.Skip(2).Take(2))
            {
                row.IsChecked = true;
            }

            Console.WriteLine($"All checks: {rows.Count} rows, {rows.Count(row => row.IsChecked == true)} opened");

            window.UpdateLayout();
            scroller.ScrollToVerticalOffset(330);
        }, live: true).ConfigureAwait(true);

        // For support, opened.
        await ShotAsync("for-support", LibraryHealthSamples.Healthy(), allFound, twoDaysAgo, 4, () =>
        {
            ((Expander)window.FindName("HealthForSupport")).IsExpanded = true;
            window.UpdateLayout();
            scroller.ScrollToVerticalOffset(scroller.ScrollableHeight);
        }).ConfigureAwait(true);

        // For support's buttons (Open logs folder, T110; T113): the top of the opened section.
        await ShotAsync("for-support-buttons", LibraryHealthSamples.Healthy(), allFound, twoDaysAgo, 4, () =>
        {
            var support = (Expander)window.FindName("HealthForSupport");
            support.IsExpanded = true;
            window.UpdateLayout();
            var top = support.TranslatePoint(new Point(0, 0), scroller).Y + scroller.VerticalOffset;
            scroller.ScrollToVerticalOffset(Math.Max(0, top - 24));
        }).ConfigureAwait(true);
        ((Expander)window.FindName("HealthForSupport")).IsExpanded = false;
        scroller.ScrollToVerticalOffset(0);

        SaveDialog(new DiagnosticExportWindow(new DiagnosticExportDialogViewModel()), Path.Combine(outputDirectory, "health-export-dialog.png"));
        Console.WriteLine("Design capture saved: health-export-dialog.png");

        await CaptureMissingItemsAsync(window, viewModel, outputDirectory, ShotAsync, allFound, twoDaysAgo).ConfigureAwait(true);
    }

    /// <summary>
    /// Records of files that are gone (health-missing-*, T21): the Library folders row with "Review missing items…" (and
    /// the same action beside Fix safe issues), then the "Missing items" dialog with a sample list.
    /// </summary>
    private static async Task CaptureMissingItemsAsync(
        MainWindow window,
        LibraryShellViewModel viewModel,
        string outputDirectory,
        Func<string, LibraryHealthSnapshot, IReadOnlyList<LibraryFolder>, DateTimeOffset?, int, Action?, bool, Task> shotAsync,
        IReadOnlyList<LibraryFolder> folders,
        DateTimeOffset backup)
    {
        // Worded by the real status builder, so the status, the cards and the rows agree (T53).
        var withMissing = LibraryHealthSamples.NeedsAttentionWithMissingFiles();
        var scroller = (ScrollViewer)window.FindName("HealthScroller");
        await shotAsync("missing-row", withMissing, folders, backup, 4, () =>
        {
            window.UpdateLayout();
            scroller.ScrollToVerticalOffset(330);
        }, true).ConfigureAwait(true);
        scroller.ScrollToVerticalOffset(0);
        await shotAsync("missing-hero", withMissing, folders, backup, 4, null, false).ConfigureAwait(true);

        var thumbnails = viewModel.CurrentLibraryPath is { } library && Directory.Exists(Path.Combine(library, "Cache", "Thumbnails"))
            ? Directory.EnumerateFiles(Path.Combine(library, "Cache", "Thumbnails"), "*.jpg", SearchOption.AllDirectories).Take(3).ToList()
            : [];
        MissingItem Item(int index, string name, string folder, string place, int days, bool favorite, string[] albums, MissingItemLiveRole live = MissingItemLiveRole.None)
            => new($"sample-{index}", name, Path.Combine(@"D:\Photos", folder, name), DateTimeOffset.UtcNow.AddDays(-days), place, place == "Pearl Originals", false,
                favorite, albums, true, index < thumbnails.Count ? thumbnails[index] : null, live);
        var dialog = new MissingItemsDialogViewModel(
        [
            Item(0, "IMG_2041.HEIC", "2023 Summer", "Photos", 12, true, ["Summer 2023"]),
            Item(1, "IMG_2042.MOV", "2023 Summer", "Photos", 12, false, [], MissingItemLiveRole.Movie),
            Item(2, "DSC_0198.JPG", "Camera", "Camera", 30, false, ["Family", "Trip"]),
            Item(3, "Scan 14.png", "Scans", "Pearl Originals", 4, false, []),
            Item(4, "IMG_5531.JPG", "2024 Winter", "Photos", 2, false, [])
        ]);
        dialog.Rows[4].IsSelected = false;
        SaveDialog(new MissingItemsWindow(dialog), Path.Combine(outputDirectory, "health-missing-dialog.png"));
        Console.WriteLine($"Design capture saved: health-missing-dialog.png  '{dialog.ConfirmText}'");

        await CaptureMissingItemsAtScaleAsync(outputDirectory, thumbnails).ConfigureAwait(true);
    }

    /// <summary>
    /// "Missing items" with 10 000 records (T50, P13): how long the dialog takes to open (model, window, first layout)
    /// and to choose none and all again; the numbers go next to the picture (health-missing-10000.txt).
    /// </summary>
    private static async Task CaptureMissingItemsAtScaleAsync(string outputDirectory, IReadOnlyList<string> thumbnails)
    {
        const int count = 10_000;
        var albums = new[] { "Summer 2023", "Family", "Trip" };
        var items = Enumerable.Range(0, count)
            .Select(index => new MissingItem(
                $"scale-{index}",
                $"IMG_{index:00000}.JPG",
                Path.Combine(@"D:\Photos", $"{2010 + index % 15}", $"IMG_{index:00000}.JPG"),
                DateTimeOffset.UtcNow.AddDays(-(index % 400)),
                index % 7 == 0 ? "Pearl Originals" : "Photos",
                index % 7 == 0,
                false,
                index % 11 == 0,
                index % 5 == 0 ? [albums[index % 3]] : [],
                index % 2 == 0,
                thumbnails.Count > 0 ? thumbnails[index % thumbnails.Count] : null,
                MissingItemLiveRole.None))
            .ToList();

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var model = new MissingItemsDialogViewModel(items);
        var modelMs = clock.Elapsed.TotalMilliseconds;
        var window = new MissingItemsWindow(model)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
            ShowActivated = false
        };
        clock.Restart();
        window.Show();
        window.UpdateLayout();
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var openMs = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        model.SelectNoneCommand.Execute(null);
        window.UpdateLayout();
        var noneMs = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        model.SelectAllCommand.Execute(null);
        window.UpdateLayout();
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var allMs = clock.Elapsed.TotalMilliseconds;
        var realized = FindAll<CheckBox>(window).Count();
        window.Close();

        var report = string.Join(Environment.NewLine,
            $"Missing items, {count:N0} records ({DateTimeOffset.Now:yyyy-MM-dd HH:mm}, design capture, one run):",
            $"- model (rows, counts): {modelMs:0} ms",
            $"- window open and first layout: {openMs:0} ms",
            $"- Choose none (with layout): {noneMs:0} ms",
            $"- Choose all (with layout): {allMs:0} ms",
            $"- lines that exist in the window (virtualized): {realized:N0}",
            $"- selected after Choose all: {model.SelectedCount:N0}; button '{model.ConfirmText}'");
        File.WriteAllText(Path.Combine(outputDirectory, "health-missing-10000.txt"), report);
        Console.WriteLine(report);

        var shown = new MissingItemsDialogViewModel(items);
        shown.Rows[1].IsSelected = false;
        SaveDialog(new MissingItemsWindow(shown), Path.Combine(outputDirectory, "health-missing-10000.png"));
        Console.WriteLine("Design capture saved: health-missing-10000.png");
    }

    private static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var descendant in FindAll<T>(child))
            {
                yield return descendant;
            }
        }
    }
}
