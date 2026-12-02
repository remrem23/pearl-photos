using System.Windows;
using System.Windows.Controls;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T185, Backups: a place on the photos' own drive says on its card that a failing drive takes both (the check the
/// command line warns with); an empty "Deleted in the original" or "Previous versions" block has both its buttons resting,
/// and they look so (a resting link was drawn as pressable).
/// </summary>
public sealed class BackupsCardT185Tests
{
    [Fact]
    public void A_place_on_the_photos_drive_says_so_and_empty_blocks_rest_both_buttons()
    {
        WalkthroughUiTests.RunUi(async () =>
        {
            var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
            await new AppSettingsService(settingsFile).SaveAsync(new AppSettings { OnboardingCompleted = true, UpdateCheckConsent = false });
            await using var screen = await BackupsScreenT114Tests.Screen.CreateAsync(settingsFile);
            var viewModel = screen.ViewModel;
            var window = BackupsPicturesT114Tests.Show(viewModel, 1440, 960);
            try
            {
                await viewModel.StartAsync(null);
                await viewModel.OpenLibraryAsync(screen.Paths.Root);

                // The test's place is a folder beside the photos, on the same drive: the check says so, and so does the card.
                var destination = await screen.AddAndCopyAsync();
                Assert.True((await new PhotoBackupService(screen.Paths).CheckPlaceAsync(destination.RootPath)).SharesDriveWithPhotos);
                viewModel.NavigateToPage(LibraryShellViewModel.BackupsPage);
                await viewModel.RefreshBackupsScreenAsync();
                await viewModel.ReadBackupAmountsAsync();
                await WalkthroughUiTests.SettleAsync();
                var place = Assert.Single(viewModel.BackupPlaces);
                Assert.True(place.SharesDriveWithPhotos);
                var warning = Named(window, "BackupPlaceSameDrive");
                Assert.True(warning.IsVisible);
                Assert.Contains(Strings.BackupsScreen_SameDriveCard, WalkthroughUiTests.FindAll<TextBlock>(warning).Select(text => text.Text));
                // On another drive, no warning.
                Assert.False(new BackupPlaceViewModel(viewModel, place.Status with { SharesDriveWithPhotos = false }).SharesDriveWithPhotos);

                // Nothing deleted, nothing changed: both blocks rest both their buttons, and the links look resting.
                foreach (var name in new[] { "BackupsDeletedListButton", "BackupsDeletedRemoveButton", "BackupsPreviousShowButton", "BackupsPreviousClearButton" })
                {
                    var button = Named<Button>(window, name);
                    Assert.False(button.IsEnabled, $"{name} can be pressed in an empty block");
                    Assert.True(button.Opacity < 1, $"{name} looks pressable in an empty block");
                }

                // A photo deleted since: its block's two buttons work, and look so.
                File.Delete(Path.Combine(screen.SourceRoot, "gone.png"));
                await screen.ReconcileAsync();
                var service = new PhotoBackupService(screen.Paths);
                await new PhotoBackupPass(service).RunAsync((await service.GetDestinationAsync(destination.Id))!);
                await viewModel.RefreshBackupsScreenAsync();
                await viewModel.ReadBackupAmountsAsync();
                await WalkthroughUiTests.SettleAsync();
                foreach (var name in new[] { "BackupsDeletedListButton", "BackupsDeletedRemoveButton" })
                {
                    var button = Named<Button>(window, name);
                    Assert.True(button.IsEnabled, $"{name} rests with a deleted original");
                    Assert.Equal(1, button.Opacity);
                }

                Assert.False(Named<Button>(window, "BackupsPreviousClearButton").IsEnabled);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static FrameworkElement Named(Window window, string name) => Named<FrameworkElement>(window, name);

    private static T Named<T>(Window window, string name) where T : FrameworkElement
        => WalkthroughUiTests.FindAll<T>(window).First(element => element.Name == name);
}
