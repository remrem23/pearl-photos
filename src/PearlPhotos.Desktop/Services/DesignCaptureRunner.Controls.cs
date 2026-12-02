using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace PearlPhotos.Desktop;

public static partial class DesignCaptureRunner
{
    /// <summary>
    /// The shared controls in the theme captured (controls-*, T14c): Recently Added, the sort box's drop-down list open, a
    /// tooltip, the rename dialog, and the recovery screen (a preview in a window of its own without a library; nothing is
    /// opened or changed).
    /// </summary>
    private static async Task CaptureControlsAsync(MainWindow window, LibraryShellViewModel viewModel, string outputDirectory)
    {
        var root = (UIElement)window.Content;

        void SaveAs(string name, FrameworkElement? popup = null, Point at = default)
        {
            ParkPointerOutside(window);
            SaveLiveWindow(window, null, 1.0, Path.Combine(outputDirectory, $"controls-{name}.png"), popup, at);
            Console.WriteLine($"Design capture saved: controls-{name}.png");
        }

        async Task PageAsync(string name, Action open)
        {
            open();
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            await Task.Delay(500).ConfigureAwait(true);
            SaveAs(name);
        }

        // The pages T51 changed (words, dates, numbers): Home, All photos, Trash, Settings → Backups, Library health.
        await PageAsync("home", () => viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation)).ConfigureAwait(true);
        await PageAsync("all-photos", () => viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation)).ConfigureAwait(true);
        viewModel.NavigateToPage(LibraryShellViewModel.TrashPage);
        await ExecuteAsync(viewModel, viewModel.RefreshTrashCommand).ConfigureAwait(true);
        viewModel.SelectedTrashItem ??= viewModel.TrashItems.FirstOrDefault();
        await PageAsync("trash", () => { }).ConfigureAwait(true);
        await PageAsync("backups", () => viewModel.NavigateToPage(LibraryShellViewModel.BackupsPage)).ConfigureAwait(true);
        await PageAsync("library-health", () => viewModel.NavigateToPage(LibraryShellViewModel.LibraryHealthPage)).ConfigureAwait(true);

        // The window's notice bar (T51): a failure (red, stays) and a result, over All photos.
        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        viewModel.ShowError("Moving to Trash failed. The details are in the diagnostics log (Library health → For support).");
        await PageAsync("notice-error", () => { }).ConfigureAwait(true);
        viewModel.ShowResult("Moved 3 items to Trash.");
        await PageAsync("notice-result", () => { }).ConfigureAwait(true);
        viewModel.DismissNotice();

        viewModel.NavigateToPage(LibraryShellViewModel.RecentlyAddedNavigation);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        await Task.Delay(500).ConfigureAwait(true);
        SaveAs("recently-added");

        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        if (window.FindName("GallerySortBox") is ComboBox sort)
        {
            sort.IsDropDownOpen = true;
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            await Task.Delay(400).ConfigureAwait(true);
            if (FindAll<Popup>(sort).FirstOrDefault() is { Child: FrameworkElement list })
            {
                SaveAs("sort-open", list, sort.TranslatePoint(new Point(0, sort.ActualHeight), root));
            }

            sort.IsDropDownOpen = false;
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        }

        // The list view: each row's photo with its media label on it.
        await ExecuteAsync(viewModel, viewModel.SetLibraryDisplayModeCommand, LibraryDisplayModes.List).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        await Task.Delay(500).ConfigureAwait(true);
        SaveAs("all-photos-list");
        await ExecuteAsync(viewModel, viewModel.SetLibraryDisplayModeCommand, LibraryDisplayModes.LargeGrid).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);

        if (window.FindName("GalleryFiltersButton") is FrameworkElement filters && filters.ToolTip is string text)
        {
            var tip = new ToolTip { Content = text, PlacementTarget = filters, Placement = PlacementMode.Bottom, IsOpen = true };
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            await Task.Delay(300).ConfigureAwait(true);
            SaveAs("tooltip", tip, filters.TranslatePoint(new Point(0, filters.ActualHeight + 6), root));
            tip.IsOpen = false;
        }

        var rename = new AlbumRenameViewModel("Summer 2024", ["Trip"]) { Name = "trip" };
        SaveDialog(new AlbumRenameWindow(rename, _ => Task.FromResult<string?>(null)), Path.Combine(outputDirectory, "controls-dialog-rename-album.png"));
        Console.WriteLine("Design capture saved: controls-dialog-rename-album.png");

        var recoveryModel = new LibraryShellViewModel();
        recoveryModel.ShowRecoveryPreview("The catalog file could not be read (a pretend reason for the design capture).");
        var recovery = new MainWindow
        {
            DataContext = recoveryModel,
            Width = CaptureWidth,
            Height = CaptureHeight,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 0,
            Top = 0,
            ShowActivated = false
        };
        recovery.Show();
        await WaitForIdleAsync(recoveryModel).ConfigureAwait(true);
        await Task.Delay(300).ConfigureAwait(true);
        ParkPointerOutside(recovery);
        SaveLiveWindow(recovery, null, 1.0, Path.Combine(outputDirectory, "controls-recovery.png"));
        Console.WriteLine("Design capture saved: controls-recovery.png");
        recovery.Close();
        viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
    }
}
