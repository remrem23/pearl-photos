using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T54: the viewer's video player after the owner's mock-up (D21) — the first frame and a big Play, nothing plays by
/// itself, the controls over the video hide while it plays, Space / Left / Right / M / F / Esc, a portrait video stays
/// portrait, a codec Windows lacks is said in the frame — and P11: the strip holds the collection, Fit never enlarges a
/// small photo, the details panel says Live once, folds away on an empty page, and pictures are read into memory.
/// </summary>
[Collection("WPF design captures")]
[Trait("Category", "Slow")]
public sealed class ViewerVideoAndPanelTests
{
    private static string VideoFixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Video", name);

    // The player's state (no window) ------------------------------------------------------------------------------

    [Fact]
    public async Task A_video_opens_paused_and_its_keys_play_seek_mute_and_go_full_screen()
    {
        await WithLibraryAsync(async (paths, ids) =>
        {
            var viewer = new ViewerViewModel(new DesktopLibraryCoordinator(), paths, new LibraryCatalogQuery());
            await viewer.LoadAsync(ids.Video);
            Assert.True(viewer.IsVideoMode);
            Assert.False(viewer.IsPlaying);
            Assert.True(viewer.ShowVideoBigPlay);
            Assert.True(viewer.AreVideoControlsVisible);
            viewer.SetVideoDuration(TimeSpan.FromSeconds(6));
            Assert.Equal("0:00 / 0:06", viewer.VideoTimeLabel);

            // Shift+arrows move 5 s; plain arrows are the viewer's (previous / next item), as on a photo (T56).
            Assert.True(viewer.HandleVideoKey(Key.Right, ModifierKeys.Shift));
            Assert.Equal(TimeSpan.FromSeconds(5), viewer.VideoPosition);
            Assert.Equal("0:05 / 0:06", viewer.VideoTimeLabel);
            Assert.True(viewer.HandleVideoKey(Key.Right, ModifierKeys.Shift));
            Assert.Equal(TimeSpan.FromSeconds(6), viewer.VideoPosition);
            Assert.True(viewer.HandleVideoKey(Key.Left, ModifierKeys.Shift));
            Assert.Equal(TimeSpan.FromSeconds(1), viewer.VideoPosition);
            Assert.False(viewer.HandleVideoKey(Key.Right, ModifierKeys.None));
            Assert.False(viewer.HandleVideoKey(Key.Left, ModifierKeys.None));

            Assert.True(viewer.HandleVideoKey(Key.Space, ModifierKeys.None));
            Assert.True(viewer.IsPlaying);
            Assert.False(viewer.ShowVideoBigPlay);
            Assert.True(viewer.HandleVideoKey(Key.Space, ModifierKeys.None));
            Assert.False(viewer.IsPlaying);

            Assert.True(viewer.HandleVideoKey(Key.M, ModifierKeys.None));
            Assert.True(viewer.IsMuted);
            Assert.False(viewer.IsSoundOn);
            // F is the favorite everywhere; F11 is full screen.
            Assert.False(viewer.HandleVideoKey(Key.F, ModifierKeys.None));
            Assert.False(viewer.IsFullScreen);
            Assert.True(viewer.HandleVideoKey(Key.F11, ModifierKeys.None));
            Assert.True(viewer.IsFullScreen);
            Assert.True(viewer.HandleVideoKey(Key.Escape, ModifierKeys.None));
            Assert.False(viewer.IsFullScreen);
            // Esc outside full screen is the viewer's own (it closes): not taken here.
            Assert.False(viewer.HandleVideoKey(Key.Escape, ModifierKeys.None));

            // A photo keeps its keys (arrows go to the next item, Space does nothing to a video).
            await viewer.LoadAsync(ids.SmallPhoto);
            Assert.False(viewer.HandleVideoKey(Key.Space, ModifierKeys.None));
            Assert.False(viewer.HandleVideoKey(Key.Right, ModifierKeys.None));
        });
    }

    [Fact]
    public async Task The_controls_hide_two_seconds_after_the_mouse_rests_while_playing_and_stay_while_paused()
    {
        await WithLibraryAsync(async (paths, ids) =>
        {
            var viewer = new ViewerViewModel(new DesktopLibraryCoordinator(), paths, new LibraryCatalogQuery());
            await viewer.LoadAsync(ids.Video);
            var now = DateTime.UtcNow;

            // Paused: always there.
            viewer.UpdateVideoControlsIdle(now.AddSeconds(30));
            Assert.True(viewer.AreVideoControlsVisible);

            viewer.TogglePlaybackCommand.Execute(null);
            viewer.WakeVideoControls(now);
            viewer.UpdateVideoControlsIdle(now.AddSeconds(1.5));
            Assert.True(viewer.AreVideoControlsVisible);
            viewer.UpdateVideoControlsIdle(now.Add(ViewerViewModel.VideoControlsIdleDelay).AddMilliseconds(100));
            Assert.False(viewer.AreVideoControlsVisible);

            // The mouse moves: back.
            viewer.WakeVideoControls(now.AddSeconds(3));
            Assert.True(viewer.AreVideoControlsVisible);

            // Paused again: shown, and they stay.
            viewer.TogglePlaybackCommand.Execute(null);
            viewer.UpdateVideoControlsIdle(now.AddSeconds(60));
            Assert.True(viewer.AreVideoControlsVisible);
        });
    }

    [Fact]
    public async Task A_portrait_video_stays_portrait_and_fits_without_stretching()
    {
        await WithLibraryAsync(async (paths, ids) =>
        {
            var viewer = new ViewerViewModel(new DesktopLibraryCoordinator(), paths, new LibraryCatalogQuery());
            viewer.SetViewportSize(1200, 700);
            await viewer.LoadAsync(ids.Video);

            // 1080 × 1920 (an iPhone held upright).
            viewer.SetVideoNaturalSize(1080, 1920);
            Assert.Equal(700, viewer.VideoFrameHeight, precision: 0);
            Assert.Equal(1080d / 1920d, viewer.VideoFrameWidth / viewer.VideoFrameHeight, precision: 2);
            Assert.True(viewer.IsVideoFrameNarrow);
            Assert.False(viewer.IsVideoVolumeSliderVisible);

            // A landscape track turned a quarter in its header (the iPhone way): upright, so portrait on screen.
            await viewer.LoadAsync(ids.RotatedVideo);
            Assert.True(viewer.VideoRotationDegrees is 90 or 270, $"rotation {viewer.VideoRotationDegrees}");
            viewer.SetVideoNaturalSize(320, 180);
            Assert.True(viewer.VideoFrameHeight > viewer.VideoFrameWidth);
            Assert.Equal(180d / 320d, viewer.VideoFrameWidth / viewer.VideoFrameHeight, precision: 2);
        });
    }

    [Fact]
    public async Task A_codec_Windows_lacks_is_said_in_the_frame()
    {
        await WithLibraryAsync(async (paths, ids) =>
        {
            var viewer = new ViewerViewModel(new DesktopLibraryCoordinator(), paths, new LibraryCatalogQuery());
            await viewer.LoadAsync(ids.UnplayableVideo);
            await viewer.NotifyVideoPlaybackFailedAsync("0xC00D5212: no decoder");
            Assert.True(viewer.IsVideoFailed);
            Assert.Equal("Windows can't play this video", viewer.VideoFailureTitle);
            Assert.Contains("Install HEVC Video Extensions", viewer.VideoFailureMessage, StringComparison.Ordinal);
            Assert.False(viewer.ShowVideoBigPlay);
            Assert.False(viewer.AreVideoControlsVisible);
            Assert.True(viewer.HandleVideoKey(Key.Space, ModifierKeys.None));
            Assert.False(viewer.IsPlaying);

            // The next video starts clean.
            await viewer.LoadAsync(ids.Video);
            Assert.False(viewer.IsVideoFailed);
            Assert.True(viewer.ShowVideoBigPlay);
        });
    }

    [Fact]
    public async Task The_strip_holds_the_collection_and_the_counter_is_readable()
    {
        await WithLibraryAsync(async (paths, ids) =>
        {
            var viewer = new ViewerViewModel(new DesktopLibraryCoordinator(), paths, new LibraryCatalogQuery());
            var all = await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery());
            Assert.Equal(13, all.Count);
            await viewer.LoadAsync(all[0].AssetId);
            Assert.Equal("1 of 13", viewer.NavigationLabel);
            Assert.Equal(13, viewer.FilmstripItems.Count);
            Assert.Single(viewer.FilmstripItems, item => item.IsCurrent);

            // Stepping on keeps the strip (only the current item moves).
            var first = viewer.FilmstripItems[5];
            await viewer.LoadAsync(all[1].AssetId);
            Assert.Equal(13, viewer.FilmstripItems.Count);
            Assert.Same(first, viewer.FilmstripItems[5]);
            Assert.True(viewer.FilmstripItems[1].IsCurrent);
            Assert.Equal(60, LibraryCatalogService.ViewerStripRadius);
        });

        // The counter in the title bar is text, not a pale caption.
        var viewerXaml = ReadDesktop("ViewerWindow.xaml");
        Assert.Matches(@"x:Name=""ViewerCounter"" Style=""\{StaticResource PearlUiStrongTextStyle\}"" Text=""\{Binding NavigationLabel\}""\s+Foreground=""\{DynamicResource TextBrush\}""", viewerXaml);
    }

    // The window ---------------------------------------------------------------------------------------------------

    [Fact]
    public void The_window_shows_a_video_paused_with_Play_in_the_middle_and_Fit_keeps_a_small_photo_at_its_size()
        => RunViewer(async (window, viewer, ids) =>
        {
            await viewer.LoadAsync(ids.Video);
            await SettleAsync();
            Assert.False(viewer.IsPlaying);
            Assert.True(window.VideoBigPlayButton.IsVisible);
            Assert.True(window.VideoControls.IsVisible);
            var frame = window.VideoFrame;
            var play = window.VideoBigPlayButton.TransformToVisual(frame).TransformBounds(new Rect(window.VideoBigPlayButton.RenderSize));
            Assert.Equal(frame.ActualWidth / 2, (play.Left + play.Right) / 2, tolerance: 1);
            Assert.Equal(frame.ActualHeight / 2, (play.Top + play.Bottom) / 2, tolerance: 1);
            // The controls lie over the bottom edge of the video.
            var bar = window.VideoControls.TransformToVisual(frame).TransformBounds(new Rect(window.VideoControls.RenderSize));
            Assert.Equal(frame.ActualHeight, bar.Bottom, tolerance: 1);

            // Space in the window plays and pauses (the player follows).
            Press(window, Key.Space);
            await SettleAsync();
            Assert.True(viewer.IsPlaying);
            Assert.False(window.VideoBigPlayButton.IsVisible);
            Press(window, Key.Space);
            await SettleAsync();
            Assert.False(viewer.IsPlaying);

            // F11: full screen, the title bar and the strip go; Esc: back.
            Press(window, Key.F11);
            await SettleAsync();
            Assert.True(viewer.IsFullScreen);
            Assert.Equal(0, window.TitleRow.ActualHeight);
            Assert.False(window.Filmstrip.IsVisible);
            Press(window, Key.Escape);
            await SettleAsync();
            Assert.False(viewer.IsFullScreen);
            Assert.True(window.IsVisible);
            Assert.True(window.Filmstrip.IsVisible);

            // A 40 × 30 photo at Fit: shown at its size, not blown up to the window.
            await viewer.LoadAsync(ids.SmallPhoto);
            await SettleAsync();
            Assert.Equal("Fit", viewer.ZoomLabel);
            Assert.True(window.ViewerImage.ActualWidth <= 40.5, $"{window.ViewerImage.ActualWidth}");
        });

    [Fact]
    public void The_window_says_when_Windows_cannot_play_a_video()
        => RunViewer(async (window, viewer, ids) =>
        {
            await viewer.LoadAsync(ids.UnplayableVideo);
            for (var wait = 0; wait < 100 && !viewer.IsVideoFailed; wait++)
            {
                await SettleAsync();
            }

            Assert.True(viewer.IsVideoFailed, "ProRes is not a codec Windows plays");
            Assert.True(window.VideoFailure.IsVisible);
            Assert.False(window.VideoBigPlayButton.IsVisible);
        });

    // The details panel, the list and the pictures in memory ---------------------------------------------------------

    [Fact]
    public void The_details_panel_says_Live_once_has_no_link_colour_on_values_and_keeps_its_close_button_off_the_photo()
    {
        var main = ReadDesktop("MainWindow.xaml");
        var live = Between(main, "<StackPanel x:Name=\"DetailsLiveSection\"", "Text=\"Actions\"");
        Assert.Single(Regex.Matches(live, "LivePhotoSummary"));
        foreach (var gone in new[] { "LivePhotoDescription", "LivePhotoResourceSummary", "PearlDetailsLocationLinkTextBrush", "Text=\"Live Photo\" Style=\"{StaticResource PearlEyebrowTextStyle}\"" })
        {
            Assert.DoesNotContain(gone, main, StringComparison.Ordinal);
        }

        // The close button is in the title line; nothing sits on the preview.
        var preview = Between(main, "x:Name=\"DetailsPreviewImage\"", "<Border Background=\"{DynamicResource PearlDetailsCardBrush}\"");
        Assert.DoesNotContain("ClearAssetSelectionCommand", preview, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"CloseDetailsButton\"", main, StringComparison.Ordinal);

        // Technical lines (and which metadata readers this PC has) only under Technical details.
        var technical = Between(main, "<Expander Header=\"Technical details\"", "</Expander>");
        Assert.Contains("MetadataProviderHint", technical, StringComparison.Ordinal);
        Assert.Contains("Sha256Short", technical, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(main, "MetadataProviderHint"));

        // The viewer's details: no service values, the location in words.
        var viewer = ReadDesktop("ViewerWindow.xaml");
        Assert.DoesNotContain("Metadata confidence", viewer, StringComparison.Ordinal);
        Assert.DoesNotContain("Relative path", viewer, StringComparison.Ordinal);
        Assert.Contains("Text=\"Location in library\"", viewer, StringComparison.Ordinal);

        // A Live Photo: "Live Photo · 2 s of motion" and one hint.
        var row = AssetDetailsPanelViewModel.Empty;
        Assert.False(row.ShowMediaBadge);
        Assert.Equal("2 s", DesktopMetadataFormatter.FormatMotionSeconds(2000));
    }

    [Fact]
    public async Task An_empty_page_folds_the_details_panel_and_the_list_shows_the_tiles_badge()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var viewModel = new LibraryShellViewModel();
            await viewModel.OpenLibraryAsync(paths.Root);
            Assert.True(viewModel.IsCatalogEmptyStateVisible);
            Assert.False(viewModel.IsDetailsPanelShown);
            await viewModel.ShutdownAsync();
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }

        var main = ReadDesktop("MainWindow.xaml");
        Assert.Contains("x:Name=\"DetailsPanel\" Grid.Column=\"1\" Visibility=\"{Binding IsDetailsPanelShown", main, StringComparison.Ordinal);
        var list = Between(main, "<DataTemplate x:Key=\"PhotoGridListRowTemplate\"", "</DataTemplate>");
        Assert.Contains("x:Name=\"ListMediaBadge\"", list, StringComparison.Ordinal);
        Assert.Contains("Visibility=\"{Binding ShowMediaBadge", list, StringComparison.Ordinal);
        Assert.DoesNotContain("Text=\"{Binding MediaTypeLabel}\" Foreground=\"{StaticResource PearlTileBadgeTextBrush}\" Margin=\"6\"", list, StringComparison.Ordinal);
    }

    [Fact]
    public void Covers_previews_and_strip_thumbnails_do_not_hold_their_file()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var cover = Path.Combine(folder, "cover.png");
            TestImageFactory.CreatePng(cover, 64, 48);
            var card = new AlbumCardViewModel(new AlbumSummary("a", "Trip", 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow), cover);
            Assert.NotNull(card.CoverImage);
            var strip = new ViewerFilmstripItemViewModel("1", "x.png", cover, "PHOTO", IsCurrent: true);
            Assert.NotNull(strip.PreviewImage);
            Assert.NotNull(FileFreeImage.Load(cover));
            // Shown, and the file can go at once (Trash, a thumbnail made again, a folder renamed).
            File.Delete(cover);
            Assert.False(File.Exists(cover));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }

        var main = ReadDesktop("MainWindow.xaml");
        Assert.Contains("Source=\"{Binding CoverImage}\"", main, StringComparison.Ordinal);
        Assert.Contains("Source=\"{Binding AssetDetails.PreviewImage}\"", main, StringComparison.Ordinal);
        Assert.DoesNotContain("Source=\"{Binding CoverThumbnailPath}\"", main, StringComparison.Ordinal);
        Assert.Contains("Source=\"{Binding PreviewImage}\"", ReadDesktop("ViewerWindow.xaml"), StringComparison.Ordinal);
    }

    // Helpers ------------------------------------------------------------------------------------------------------

    private sealed record LibraryIds(string Video, string RotatedVideo, string UnplayableVideo, string SmallPhoto);

    /// <summary>13 items: 10 photos (one of them 40 × 30), an H.264 video, a turned one, and a ProRes one Windows can't play.</summary>
    private static async Task<(LibraryPaths Paths, LibraryIds Ids, string Source)> CreateLibraryAsync()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(source);
        TestImageFactory.CreatePng(Path.Combine(source, "small.png"), 40, 30);
        for (var index = 0; index < 9; index++)
        {
            TestImageFactory.CreatePng(Path.Combine(source, $"photo-{index}.png"), 300 + index, 200);
        }

        File.Copy(VideoFixture("black-start-h264.mp4"), Path.Combine(source, "clip.mp4"));
        File.Copy(VideoFixture("rotated-h264.mov"), Path.Combine(source, "portrait.mov"));
        File.Copy(VideoFixture("prores-unsupported.mov"), Path.Combine(source, "studio.mov"));
        await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);
        var assets = await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery());
        string Id(string name) => assets.Single(asset => asset.OriginalFilename == name).AssetId;
        return (paths, new LibraryIds(Id("clip.mp4"), Id("portrait.mov"), Id("studio.mov"), Id("small.png")), source);
    }

    private static async Task WithLibraryAsync(Func<LibraryPaths, LibraryIds, Task> test)
    {
        var (paths, ids, source) = await CreateLibraryAsync();
        try
        {
            await test(paths, ids);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    private static void RunViewer(Func<ViewerWindow, ViewerViewModel, LibraryIds, Task> test)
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
                string? source = null;
                try
                {
                    EnsureApplicationResources();
                    (paths, var ids, source) = await CreateLibraryAsync();
                    var viewer = new ViewerViewModel(new DesktopLibraryCoordinator(), paths, new LibraryCatalogQuery());
                    await viewer.LoadAsync(ids.SmallPhoto);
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
                    await test(window, viewer, ids);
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

                    if (source is not null)
                    {
                        TestLibraryFactory.DeleteTempLibrary(source);
                    }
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

    private static async Task SettleAsync()
    {
        for (var pass = 0; pass < 3; pass++)
        {
            await Task.Delay(40);
            await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }

    // The viewer's key handling with no modifier held: Keyboard.Modifiers is the real keyboard's, and someone typing
    // with Shift during the test run made a plain F or I read as Shift+F (T54).
    private static void Press(ViewerWindow window, Key key) => window.HandleKey(key, ModifierKeys.None);

    private static void EnsureApplicationResources()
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

    private static string Between(string text, string start, string end)
    {
        var from = text.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, $"not found: {start}");
        var to = text.IndexOf(end, from + 1, StringComparison.Ordinal);
        Assert.True(to > from, $"not found after it: {end}");
        return text[from..to];
    }

    private static string ReadDesktop(params string[] parts)
        => SourceText.Read(Path.Combine([FindRepositoryRoot(), "src", "PearlPhotos.Desktop", .. parts]));

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PearlPhotos.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }
}
