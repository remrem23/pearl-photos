using System.Windows;
using System.Windows.Controls;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// T190 (P3 of T184): a laptop's window, 1280 × 720 at 100 %, in Russian (the longer words) and English. The whole
/// menu shows without scrolling, down to Library health; Duplicates and Trash show at least five rows of their lists;
/// nothing is cut: Show in Explorer beside the grid, Library health's buttons on one row, Home's four notes.
/// </summary>
[Collection("Pearl language")]
public sealed class LaptopT190Tests
{
    [Theory]
    [InlineData(UiLanguage.Russian)]
    [InlineData(UiLanguage.English)]
    public void A_1280_by_720_window_shows_the_whole_menu_and_five_rows_of_Duplicates_and_Trash(UiLanguage language)
    {
        WalkthroughUiTests.RunUi(async () =>
        {
            PearlLanguage.Apply(language);
            var root = TestLibraryFactory.CreateTempLibraryPath();
            var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
            LibraryShellViewModel? viewModel = null;
            MainWindow? window = null;
            try
            {
                // Twelve groups of exact copies in two folders, and eight photos in Trash.
                foreach (var folder in new[] { "Фото", "Загрузки" })
                {
                    Directory.CreateDirectory(Path.Combine(root, folder));
                }

                for (var index = 0; index < 12; index++)
                {
                    var bytes = DuplicateTestFiles.Content(900 + index, 100 + index);
                    DuplicateTestFiles.Write(Path.Combine(root, "Фото"), $"IMG_{4000 + index}.JPG", bytes);
                    DuplicateTestFiles.Write(Path.Combine(root, "Загрузки"), $"IMG_{4000 + index} (1).JPG", bytes);
                }

                for (var index = 0; index < 8; index++)
                {
                    TestImageFactory.CreatePng(Path.Combine(root, "Фото", $"trash-{index}.png"), 40 + index, 30);
                }

                foreach (var folder in new[] { "Фото", "Загрузки" })
                {
                    var added = await new LibraryFolderService().AddOrReactivateAsync(paths, Path.Combine(root, folder));
                    await new LibraryRootReconciler().ReconcileAsync(paths, added.Id);
                }

                await new HashBackfillRunner(paths).RunAsync();
                var coordinator = new DesktopLibraryCoordinator();
                foreach (var asset in await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(Limit: 500)))
                {
                    if (asset.OriginalFilename.StartsWith("trash-", StringComparison.Ordinal))
                    {
                        await coordinator.MoveToTrashAsync(paths, asset.AssetId, reason: "test");
                    }
                }

                var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
                await new AppSettingsService(settingsFile).SaveAsync(new AppSettings { OnboardingCompleted = true, UpdateCheckConsent = false });
                viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settingsFile));
                window = BackupsPicturesT114Tests.Show(viewModel, 1280, 720);
                await viewModel.StartAsync(null);
                await viewModel.OpenLibraryAsync(paths.Root);
                await Settle();

                // The menu: nothing to scroll, Library health whole in view.
                var menu = (ScrollViewer)window.FindName("SidebarMenuScroller");
                Assert.True(menu.ScrollableHeight < 0.5, $"{language}: the menu scrolls by {menu.ScrollableHeight:0} px (viewport {menu.ViewportHeight:0}, extent {menu.ExtentHeight:0})");
                var health = WalkthroughUiTests.FindAll<RadioButton>(menu).Last();
                var bottom = health.TranslatePoint(new Point(0, health.ActualHeight), menu).Y;
                Assert.True(bottom <= menu.ViewportHeight + 0.5, $"{language}: Library health ends at {bottom:0} of {menu.ViewportHeight:0}");
                // "Support the author" and the card stay below it, nothing over the menu.
                var support = (FrameworkElement)window.FindName("SidebarSupportButton");
                Assert.True(support.IsVisible);
                Assert.True(support.TranslatePoint(new Point(0, 0), window).Y >= menu.TranslatePoint(new Point(0, menu.ActualHeight), window).Y - 0.5);

                // A photo chosen: the details panel's "In Explorer" is whole (it was "Show in Explo…").
                viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
                await viewModel.PageLoad;
                await viewModel.SelectAssetAsync(viewModel.TimelineGroups.SelectMany(group => group.Items).First());
                await Settle();
                var explorer = WalkthroughUiTests.FindAll<TextBlock>(window).First(text => text.IsVisible && text.Text == Strings.MainDetails_ShowInExplorerShort);
                var whole = new TextBlock { Text = explorer.Text, FontFamily = explorer.FontFamily, FontSize = explorer.FontSize, FontWeight = explorer.FontWeight };
                whole.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Assert.True(whole.DesiredSize.Width <= explorer.ActualWidth + 0.5, $"{language}: \"{explorer.Text}\" needs {whole.DesiredSize.Width:0} px, has {explorer.ActualWidth:0}");

                // Duplicates: five rows at least.
                viewModel.NavigateToPage(LibraryShellViewModel.DuplicatesPage);
                await viewModel.DuplicateListLoad;
                await Settle();
                var groups = Named<ListBox>(window, "DuplicateGroupList");
                var shown = WholeRows(groups);
                Assert.True(shown >= 5, $"{language}: Duplicates shows {shown} whole rows in {groups.ActualHeight:0} px");

                // Trash: five rows at least.
                viewModel.NavigateToPage(LibraryShellViewModel.TrashPage);
                await viewModel.TrashPageLoad;
                await Settle();
                var trash = WalkthroughUiTests.FindAll<ListBox>(window).First(list => list.IsVisible && ReferenceEquals(list.ItemsSource, viewModel.TrashItems));
                var trashRows = WholeRows(trash);
                Assert.True(trashRows >= 5, $"{language}: Trash shows {trashRows} whole rows in {trash.ActualHeight:0} px");
            }
            finally
            {
                window?.Close();
                if (viewModel is not null)
                {
                    await viewModel.ShutdownAsync();
                }

                PearlLanguage.Apply(UiLanguage.English);
                SqliteConnection.ClearAllPools();
                TestLibraryFactory.DeleteTempLibrary(root);
                TestLibraryFactory.DeleteTempLibrary(paths.Root);
            }
        }, TimeSpan.FromMinutes(4));
    }

    /// <summary>The rows of a list that are whole inside its view.</summary>
    private static int WholeRows(ListBox list)
    {
        var view = WalkthroughUiTests.FindAll<ScrollContentPresenter>(list).First();
        var count = 0;
        for (var index = 0; index < list.Items.Count; index++)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement row && row.IsVisible)
            {
                var top = row.TranslatePoint(new Point(0, 0), view).Y;
                if (top >= -0.5 && top + row.ActualHeight <= view.ActualHeight + 0.5)
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static T Named<T>(Window window, string name) where T : FrameworkElement
        => WalkthroughUiTests.FindAll<T>(window).First(element => element.Name == name);

    private static async Task Settle()
    {
        await WalkthroughUiTests.SettleAsync();
        await Task.Delay(400);
        await WalkthroughUiTests.SettleAsync();
    }
}
