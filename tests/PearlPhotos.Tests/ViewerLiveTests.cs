using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Indexing;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T44: the viewer. A Live Photo's LIVE badge is on the photo (only on a Live Photo); a click or Space plays the motion from
/// its start (T70); there is no Play card; the details panel shows by default, its info button hides and shows it and the choice
/// is remembered; the panel has no second picture of the photo; fitted, the zoom says "Fit".
/// </summary>
[Collection("WPF design captures")]
[Trait("Category", "Slow")]
public sealed class ViewerLiveTests
{
    [Fact]
    public void The_LIVE_badge_is_on_a_Live_Photo_only_and_a_click_or_Space_plays_it()
        => RunViewer(async (window, viewer, library) =>
        {
            Assert.True(viewer.IsLivePhotoMode);
            Assert.True(window.LiveBadge.IsVisible);
            Assert.Equal("Click or press Space to play", window.LiveBadge.ToolTip);
            Assert.Equal("Fit", viewer.ZoomLabel);
            Assert.StartsWith("Live Photo · ", viewer.LiveMotionSummary, StringComparison.Ordinal);

            // On the photo: inside the still's frame, 12 px into its top left corner.
            var stage = (FrameworkElement)VisualTreeHelper.GetParent(window.LiveBadge);
            var badge = window.LiveBadge.TransformToVisual(stage).TransformBounds(new Rect(window.LiveBadge.RenderSize));
            Assert.Equal(12, badge.Left, tolerance: 0.5);
            Assert.Equal(12, badge.Top, tolerance: 0.5);
            Assert.True(badge.Right < stage.ActualWidth && badge.Bottom < stage.ActualHeight);

            // A click plays; Space the same; the badge stays while it plays.
            window.LiveBadge.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await SettleAsync();
            Assert.True(viewer.IsPlaying);
            Assert.True(viewer.ShowLiveMotionPlayer);
            Assert.True(window.LiveBadge.IsVisible);
            Assert.Equal("Click or press Space to play", window.LiveBadge.ToolTip);
            viewer.LiveMotionEnded();
            await SettleAsync();
            Assert.False(viewer.IsPlaying);
            Press(window, Key.Space);
            await SettleAsync();
            Assert.True(viewer.IsPlaying);

            // The motion played to its end: the still again.
            viewer.LiveMotionEnded();
            await SettleAsync();
            Assert.False(viewer.IsPlaying);
            Assert.True(viewer.ShowImage);

            // A plain photo has no badge.
            viewer.NavigateToAssetCommand.Execute(library.PhotoId);
            for (var wait = 0; wait < 100 && viewer.IsLivePhotoMode; wait++)
            {
                await SettleAsync();
            }

            Assert.False(viewer.IsLivePhotoMode);
            Assert.False(window.LiveBadge.IsVisible);
            Assert.Equal("", viewer.LiveMotionSummary);
        });

    [Fact]
    public void The_details_panel_shows_by_default_without_a_picture_or_a_Play_card_and_its_button_hides_it()
        => RunViewer(async (window, viewer, _) =>
        {
            Assert.True(viewer.IsInfoPanelVisible);
            Assert.True(window.InfoPanel.IsVisible);
            Assert.True(window.InfoPanelToggle.IsChecked);
            // No second picture of the photo and no Play button in the panel; the Live Photo's one line instead.
            Assert.Empty(FindAll<Image>(window.InfoPanel));
            Assert.DoesNotContain(FindAll<Button>(window.InfoPanel), button => Equals(button.Content, viewer.PlayPauseLabel));
            Assert.True(window.LiveSummary.IsVisible);

            // The info button (its command is the click).
            window.InfoPanelToggle.Command.Execute(null);
            await SettleAsync();
            Assert.False(viewer.IsInfoPanelVisible);
            Assert.False(window.InfoPanel.IsVisible);
            Press(window, Key.I);
            await SettleAsync();
            Assert.True(viewer.IsInfoPanelVisible);
        });

    [Fact]
    public async Task Hiding_the_details_panel_is_remembered_for_the_next_viewer_and_the_next_start()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreateJpeg(Path.Combine(source, "photo.jpg"));
            var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
            await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);

            var settings = new AppSettingsService(settingsFile);
            var viewers = new RecordingViewerService();
            var shell = new LibraryShellViewModel(appSettingsService: settings, viewerWindowService: viewers);
            await shell.OpenLibraryAsync(paths.Root);
            var asset = shell.TimelineGroups.SelectMany(group => group.Items).Single();

            await shell.OpenViewerAsync(asset);
            Assert.True(viewers.Shown[^1].IsInfoPanelVisible);
            viewers.Shown[^1].ToggleInfoPanelCommand.Execute(null);
            await Task.Delay(300);
            Assert.False((await settings.LoadAsync()).ViewerInfoPanelVisible);

            await shell.OpenViewerAsync(asset);
            Assert.False(viewers.Shown[^1].IsInfoPanelVisible);

            // After a restart too.
            var restarted = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settingsFile), viewerWindowService: viewers);
            await restarted.StartAsync(paths.Root);
            await restarted.OpenViewerAsync(restarted.TimelineGroups.SelectMany(group => group.Items).Single());
            Assert.False(viewers.Shown[^1].IsInfoPanelVisible);
            viewers.Shown[^1].ToggleInfoPanelCommand.Execute(null);
            await Task.Delay(300);
            Assert.True((await new AppSettingsService(settingsFile).LoadAsync()).ViewerInfoPanelVisible);
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(source);
            TestLibraryFactory.DeleteTempLibrary(Path.GetDirectoryName(settingsFile)!);
        }
    }

    internal sealed record LiveLibrary(LibraryPaths Paths, string LiveId, string PhotoId);

    /// <param name="largePhoto">The plain photo is 1 600 x 1 200 (a PNG) instead of the tiny JPEG: larger than the window.</param>
    internal static void RunViewer(Func<ViewerWindow, ViewerViewModel, LiveLibrary, Task> test, bool largePhoto = false)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var frame = new DispatcherFrame();
            _ = RunAsync().ContinueWith(_ => frame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext());
            Dispatcher.PushFrame(frame);
            dispatcher.InvokeShutdown();

            async Task RunAsync()
            {
                ViewerWindow? window = null;
                LibraryPaths? paths = null;
                var source = TestLibraryFactory.CreateTempLibraryPath();
                try
                {
                    EnsureApplicationResources();
                    paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
                    Directory.CreateDirectory(source);
                    var id = LivePhotoFixtures.NewIdentifier();
                    LivePhotoFixtures.CreateStill(Path.Combine(source, "IMG_0001.JPG"), id);
                    LivePhotoFixtures.CreateMotion(Path.Combine(source, "IMG_0001.MOV"), id);
                    if (largePhoto)
                    {
                        TestImageFactory.CreatePng(Path.Combine(source, "plain.png"), 1600, 1200);
                    }
                    else
                    {
                        TestImageFactory.CreateJpeg(Path.Combine(source, "plain.jpg"));
                    }

                    await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);
                    await new LivePhotoLinker().LinkAsync(paths);
                    var assets = await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery());
                    var live = assets.Single(asset => asset.IsLivePhoto);
                    var photo = assets.Single(asset => !asset.IsLivePhoto);
                    var library = new LiveLibrary(paths, live.AssetId, photo.AssetId);

                    var viewer = new ViewerViewModel(new DesktopLibraryCoordinator(), paths, new LibraryCatalogQuery());
                    await viewer.LoadAsync(live.AssetId);
                    window = new ViewerWindow
                    {
                        DataContext = viewer,
                        Width = 1400,
                        Height = 860,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -20_000,
                        Top = -20_000,
                        ShowActivated = false,
                        ShowInTaskbar = false
                    };
                    window.Show();
                    await SettleAsync();
                    await test(window, viewer, library);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    window?.Close();
                    if (paths is not null)
                    {
                        TestLibraryFactory.DeleteTempLibrary(paths.Root);
                    }

                    TestLibraryFactory.DeleteTempLibrary(source);
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(3)), "the viewer test did not finish");
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }

    internal static async Task SettleAsync()
    {
        for (var pass = 0; pass < 3; pass++)
        {
            await Task.Delay(40);
            await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }

    // The viewer's key handling with no modifier held: Keyboard.Modifiers is the real keyboard's, and someone typing
    // with Shift during the test run made a plain F or I read as Shift+F (T54).
    internal static void Press(ViewerWindow window, Key key) => window.HandleKey(key, ModifierKeys.None);

    private static List<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        var found = new List<T>();
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match && (child is not UIElement element || element.IsVisible))
            {
                found.Add(match);
            }

            found.AddRange(FindAll<T>(child));
        }

        return found;
    }

    internal static void EnsureApplicationResources()
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (var (key, source) in new[]
                 {
                     ("HighTextBrush", "Themes/PearlGlassBrushes.xaml"),
                     ("PearlFontFamily", "Themes/PearlTypography.xaml"),
                     ("PearlLightCardStyle", "Themes/PearlComponents.xaml")
                 })
        {
            if (app.TryFindResource(key) is null)
            {
                app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/PearlPhotos.Desktop;component/{source}", UriKind.Relative) });
            }
        }

        app.Resources["BoolToVisibility"] = app.TryFindResource("BoolToVisibility") ?? new BooleanToVisibilityConverter();
        app.Resources["PageEqualsConverter"] = app.TryFindResource("PageEqualsConverter") ?? new PageEqualsConverter();
        app.Resources["PhotoTileWidthConverter"] = app.TryFindResource("PhotoTileWidthConverter") ?? new PhotoTileWidthConverter();
        app.Resources["FillWhenTrue"] = app.TryFindResource("FillWhenTrue") ?? new IconVariantConverter();
    }

    private sealed class RecordingViewerService : IViewerWindowService
    {
        public List<ViewerViewModel> Shown { get; } = [];

        public void ShowViewer(ViewerViewModel viewModel) => Shown.Add(viewModel);
    }
}
