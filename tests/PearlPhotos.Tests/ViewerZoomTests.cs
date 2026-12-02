using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Desktop.QuickView;
using PearlPhotos.Storage;
using PearlPhotos.Media;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// T70: the viewer's zoom stops at Fit on every path; it glides towards the pointer and ends on its goal, with nothing after
/// the wheel (T37); the first picture has the photo's place; every press on LIVE plays from the start, and quick presses
/// neither hang nor move the photo.
/// </summary>
[Collection("WPF design captures")]
[Trait("Category", "Slow")]
public sealed class ViewerZoomTests
{
    private static void RunAtOnce(Func<ViewerWindow, ViewerViewModel, ViewerLiveTests.LiveLibrary, Task> test, bool largePhoto = false)
    {
        var allowed = ViewerWindow.MotionAllowed;
        ViewerWindow.MotionAllowed = () => false;
        try
        {
            ViewerLiveTests.RunViewer(test, largePhoto);
        }
        finally
        {
            ViewerWindow.MotionAllowed = allowed;
        }
    }

    private static void AssertFit(ViewerViewModel viewer)
    {
        Assert.Equal(1.0, viewer.ZoomLevel);
        Assert.Equal("Fit", viewer.ZoomLabel);
        Assert.False(viewer.IsZoomedBeyondFit);
    }

    [Fact]
    public void The_wheel_the_buttons_and_the_keys_all_stop_at_Fit()
        => RunAtOnce(async (window, viewer, _) =>
        {
            var middle = new Point(window.ImageScrollViewer.ViewportWidth / 2, window.ImageScrollViewer.ViewportHeight / 2);

            // Out from Fit, however many times.
            for (var notch = 0; notch < 30; notch++)
            {
                window.ZoomWheelAt(-120, middle);
                viewer.ZoomOutCommand.Execute(null);
                ViewerLiveTests.Press(window, Key.OemMinus);
            }

            await ViewerLiveTests.SettleAsync();
            AssertFit(viewer);

            // In and all the way back: back on Fit exactly, and the next step in is one step from there.
            for (var notch = 0; notch < 6; notch++)
            {
                window.ZoomWheelAt(120, middle);
            }

            Assert.True(viewer.IsZoomedBeyondFit);
            for (var notch = 0; notch < 40; notch++)
            {
                window.ZoomWheelAt(-120, middle);
            }

            AssertFit(viewer);
            window.ZoomWheelAt(120, middle);
            Assert.Equal(ViewerViewModel.ZoomStep, viewer.ZoomLevel, 6);
            viewer.FitToWindowCommand.Execute(null);
            AssertFit(viewer);
        });

    /// <summary>T122: larger than the window, the photo is dragged under a hand and stops at its edges; a double-click goes Fit and 100 %.</summary>
    [Fact]
    public void The_photo_is_dragged_under_a_hand_up_to_its_edges_and_a_double_click_goes_Fit_and_100_percent()
        => RunAtOnce(async (window, viewer, library) =>
        {
            viewer.NavigateToAssetCommand.Execute(library.PhotoId);
            for (var wait = 0; wait < 200 && (viewer.IsLivePhotoMode || !viewer.IsFinalImageShown); wait++)
            {
                await ViewerLiveTests.SettleAsync();
            }

            // The photo (1 600 x 1 200) is larger than the window, so 100 % is past Fit.
            await ViewerLiveTests.SettleAsync();
            AssertFit(viewer);
            Assert.Null(window.PanCursor);
            var scroller = window.ImageScrollViewer;
            var middle = new Point(scroller.ViewportWidth / 2, scroller.ViewportHeight / 2);

            // Double-click at Fit: 100 %, the open hand over it.
            window.ToggleFitActualAt(middle);
            await ViewerLiveTests.SettleAsync();
            Assert.Equal("100%", viewer.ZoomLabel);
            Assert.True(viewer.IsZoomedBeyondFit);
            Assert.NotNull(window.PanCursor);
            Assert.NotEqual(Cursors.SizeAll, window.PanCursor);

            // The photo follows the mouse…
            window.PanBy(new Vector(-40, -30));
            window.PanBy(new Vector(25, 10));
            var (x, y) = (scroller.HorizontalOffset, scroller.VerticalOffset);
            window.PanBy(new Vector(10, 5));
            Assert.Equal(x - 10, scroller.HorizontalOffset, 1);
            Assert.Equal(y - 5, scroller.VerticalOffset, 1);

            // …and stops at its edges: no gap beside it.
            window.PanBy(new Vector(100_000, 100_000));
            Assert.Equal(0, scroller.HorizontalOffset);
            Assert.Equal(0, scroller.VerticalOffset);
            window.PanBy(new Vector(-100_000, -100_000));
            Assert.Equal(scroller.ScrollableWidth, scroller.HorizontalOffset, 1);
            Assert.Equal(scroller.ScrollableHeight, scroller.VerticalOffset, 1);
            Assert.True(scroller.ScrollableWidth > 0 && scroller.ScrollableHeight > 0);

            // Double-click past Fit: back to Fit, the arrow again.
            window.ToggleFitActualAt(middle);
            await ViewerLiveTests.SettleAsync();
            AssertFit(viewer);
            Assert.Null(window.PanCursor);
        }, largePhoto: true);

    [Fact]
    public void The_hands_are_cursors_Windows_takes()
    {
        var open = HandCursors.Cur(Render(HandCursors.Shape(closed: false)), 16, 16);
        Assert.Equal(2, BitConverter.ToInt16(open, 2));
        Assert.Equal(16, BitConverter.ToInt16(open, 10));
        using var cursor = new Cursor(new MemoryStream(open));
        using var closed = new Cursor(new MemoryStream(HandCursors.Cur(Render(HandCursors.Shape(closed: true)), 16, 16)));
        Assert.NotNull(cursor);

        static BitmapSource Render(Geometry shape)
        {
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.DrawGeometry(Brushes.White, new Pen(Brushes.Black, 1), shape);
            }

            var bitmap = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            return bitmap;
        }
    }

    [Fact]
    public void Each_notch_is_the_same_step_with_no_speeding_up_and_small_movements_are_small_steps()
        => RunAtOnce(async (window, viewer, _) =>
        {
            var middle = new Point(100, 100);
            window.ZoomWheelAt(120, middle);
            var one = viewer.ZoomLevel;
            window.ZoomWheelAt(120, middle);
            window.ZoomWheelAt(120, middle);
            Assert.Equal(one * one * one, viewer.ZoomLevel, 6);

            viewer.FitToWindowCommand.Execute(null);
            for (var movement = 0; movement < 4; movement++)
            {
                window.ZoomWheelAt(30, middle);
            }

            Assert.Equal(one, viewer.ZoomLevel, 6);
            await Task.CompletedTask;
        });

    [Fact]
    public void Turning_the_photo_changing_the_window_and_the_next_photo_never_take_it_below_Fit()
        => RunAtOnce(async (window, viewer, library) =>
        {
            viewer.ZoomOutCommand.Execute(null);
            viewer.RotateRightCommand.Execute(null);
            await ViewerLiveTests.SettleAsync();
            AssertFit(viewer);

            window.Width = 900;
            window.Height = 600;
            await ViewerLiveTests.SettleAsync();
            AssertFit(viewer);

            // 100 % of a photo smaller than Fit's size can't be below Fit either, also when the window grows.
            viewer.ActualSizeCommand.Execute(null);
            window.Width = 1500;
            window.Height = 900;
            await ViewerLiveTests.SettleAsync();
            Assert.True(viewer.ZoomLevel >= 1.0);

            viewer.ZoomInCommand.Execute(null);
            viewer.NavigateToAssetCommand.Execute(library.PhotoId);
            for (var wait = 0; wait < 100 && viewer.IsLivePhotoMode; wait++)
            {
                await ViewerLiveTests.SettleAsync();
            }

            AssertFit(viewer);
            viewer.ZoomOutCommand.Execute(null);
            AssertFit(viewer);
        });

    [Fact]
    public void The_point_under_the_pointer_stays_under_it_while_zooming()
        => RunAtOnce(async (window, viewer, _) =>
        {
            viewer.ZoomInCommand.Execute(null);
            viewer.ZoomInCommand.Execute(null);
            viewer.ZoomInCommand.Execute(null);
            viewer.ZoomInCommand.Execute(null);
            await ViewerLiveTests.SettleAsync();

            var scroller = window.ImageScrollViewer;
            var image = window.ViewerImage;
            var pointer = new Point(scroller.ViewportWidth * 0.5 + 30, scroller.ViewportHeight * 0.5 - 20);
            var onPhoto = scroller.TranslatePoint(pointer, image);
            window.ZoomWheelAt(120, pointer);
            await ViewerLiveTests.SettleAsync();

            var now = image.TranslatePoint(onPhoto, scroller);
            Assert.Equal(pointer.X, now.X, 1.0);
            Assert.Equal(pointer.Y, now.Y, 1.0);
        });

    [Fact]
    public void The_glide_goes_only_towards_its_goal_stops_on_it_and_nothing_moves_after()
        => ViewerLiveTests.RunViewer(async (window, viewer, _) =>
        {
            var allowed = ViewerWindow.MotionAllowed;
            ViewerWindow.MotionAllowed = () => true;
            try
            {
                var levels = new List<double>();
                viewer.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(ViewerViewModel.ZoomLevel))
                    {
                        levels.Add(viewer.ZoomLevel);
                    }
                };

                var middle = new Point(window.ImageScrollViewer.ViewportWidth / 2, window.ImageScrollViewer.ViewportHeight / 2);
                window.ZoomWheelAt(120, middle);
                window.ZoomWheelAt(120, middle);
                var goal = ViewerViewModel.ZoomStep * ViewerViewModel.ZoomStep;
                for (var wait = 0; wait < 100 && Math.Abs(viewer.ZoomLevel - goal) > 1e-9; wait++)
                {
                    await Task.Delay(20);
                }

                Assert.Equal(goal, viewer.ZoomLevel, 9);
                Assert.True(levels.Count > 1, "the zoom jumped to its goal at one step");
                Assert.Equal(levels.OrderBy(level => level), levels);
                Assert.All(levels, level => Assert.True(level <= goal + 1e-9, "it went past its goal"));

                // Nothing after the wheel: no inertia, no snapping to a round figure.
                var count = levels.Count;
                await Task.Delay(300);
                Assert.Equal(count, levels.Count);

                // The other way, it stops on Fit and not past it.
                viewer.FitToWindowCommand.Execute(null);
                for (var wait = 0; wait < 100 && viewer.IsZoomedBeyondFit; wait++)
                {
                    await Task.Delay(20);
                }

                AssertFit(viewer);
            }
            finally
            {
                ViewerWindow.MotionAllowed = allowed;
            }
        });

    [Fact]
    public void Without_animation_effects_in_Windows_the_zoom_is_at_once()
        => RunAtOnce(async (window, viewer, _) =>
        {
            window.ZoomWheelAt(120, new Point(100, 100));
            Assert.Equal(ViewerViewModel.ZoomStep, viewer.ZoomLevel, 6);
            await Task.CompletedTask;
        });

    [Fact]
    public void The_first_picture_takes_the_place_of_the_photo_and_the_photo_follows_by_itself()
        => ViewerLiveTests.RunViewer(async (window, _, library) =>
        {
            // A large photo with a small thumbnail of the same shape, held back while its first picture shows.
            await using (var thumbnails = new ThumbnailService(library.Paths, options: new ThumbnailServiceOptions { EnableBacklog = false }))
            {
                await thumbnails.StartAsync();
                await thumbnails.RequestAsync(library.PhotoId, ThumbnailVariant.Medium, ThumbnailPriority.Visible).WaitAsync(TimeSpan.FromSeconds(60));
            }

            var probe = new ViewerViewModel(new DesktopLibraryCoordinator(), library.Paths, new LibraryCatalogQuery());
            await probe.LoadAsync(library.PhotoId);
            TestImageFactory.CreatePng(probe.Asset!.MediumThumbnailPath!, 400, 300);
            var large = Path.Combine(library.Paths.Root, "large.png");
            TestImageFactory.CreatePng(large, 4000, 3000);

            using var release = new ManualResetEventSlim();
            var viewer = new ViewerViewModel(new DesktopLibraryCoordinator(), library.Paths, new LibraryCatalogQuery())
            {
                DecodeForTests = (_, limit) =>
                {
                    release.Wait(TimeSpan.FromSeconds(30));
                    return OrientedImageLoader.LoadForDisplay(large, limit);
                }
            };
            window.DataContext = viewer;
            var loading = viewer.LoadAsync(library.PhotoId);
            for (var wait = 0; wait < 100 && viewer.DisplayImageSource is null; wait++)
            {
                await ViewerLiveTests.SettleAsync();
            }

            await ViewerLiveTests.SettleAsync();
            Assert.NotNull(viewer.DisplayImageSource);
            Assert.False(viewer.IsFinalImageShown);
            var first = new Size(window.ViewerImage.ActualWidth, window.ViewerImage.ActualHeight);
            Assert.Equal(4.0 / 3.0, first.Width / first.Height, 0.02);

            release.Set();
            await loading;
            for (var wait = 0; wait < 100 && !viewer.IsFinalImageShown; wait++)
            {
                await ViewerLiveTests.SettleAsync();
            }

            await ViewerLiveTests.SettleAsync();
            Assert.True(viewer.IsFinalImageShown);
            Assert.True(((BitmapSource)viewer.DisplayImageSource!).PixelWidth > 400, "still the thumbnail");

            // Nothing moves when the photo comes.
            Assert.Equal(first.Width, window.ViewerImage.ActualWidth, 1.0);
            Assert.Equal(first.Height, window.ViewerImage.ActualHeight, 1.0);
        });

    [Fact]
    public void Quick_presses_on_LIVE_and_Space_never_hang_and_each_plays_from_the_start_with_the_photo_where_it_was()
        => RunAtOnce(async (window, viewer, _) =>
        {
            var frame = new Size(window.PhotoFrame.ActualWidth, window.PhotoFrame.ActualHeight);
            var restarts = 0;
            viewer.LiveMotionRestartRequested += (_, _) => restarts++;

            for (var press = 0; press < 40; press++)
            {
                if (press % 2 == 0)
                {
                    window.LiveBadge.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                }
                else
                {
                    ViewerLiveTests.Press(window, Key.Space);
                }

                if (press % 8 == 0)
                {
                    await Task.Delay(5);
                }

                Assert.True(viewer.IsPlaying);
                Assert.True(window.MotionPlayer.Position < TimeSpan.FromMilliseconds(200));
            }

            Assert.Equal(40, restarts);

            // The window still answers, the motion is in the photo's own frame, and the photo hasn't changed size.
            var answered = window.Dispatcher.InvokeAsync(() => true, DispatcherPriority.ApplicationIdle).Task;
            Assert.Same(answered, await Task.WhenAny(answered, Task.Delay(TimeSpan.FromSeconds(10))));
            await ViewerLiveTests.SettleAsync();
            AssertFit(viewer);
            Assert.Equal(frame.Width, window.PhotoFrame.ActualWidth, 0.5);
            Assert.Equal(frame.Height, window.PhotoFrame.ActualHeight, 0.5);
            var motion = (FrameworkElement)VisualTreeHelper.GetParent(window.MotionPlayer);
            Assert.Equal(frame.Width, motion.ActualWidth, 0.5);
            Assert.Equal(frame.Height, motion.ActualHeight, 0.5);

            viewer.LiveMotionEnded();
            await ViewerLiveTests.SettleAsync();
            Assert.False(viewer.IsPlaying);
            AssertFit(viewer);
            Assert.Equal(frame.Width, window.PhotoFrame.ActualWidth, 0.5);
            Assert.Equal(frame.Height, window.PhotoFrame.ActualHeight, 0.5);

            // And again from the still.
            ViewerLiveTests.Press(window, Key.Space);
            Assert.True(viewer.IsPlaying);
            Assert.Equal(41, restarts);
        });

    [Fact]
    public void The_real_motion_goes_forward_a_press_starts_it_over_and_it_ends_by_itself()
        => RunAtOnce(async (window, viewer, _) =>
        {
            viewer.LiveMotionLimit = TimeSpan.FromSeconds(30);
            ViewerLiveTests.Press(window, Key.Space);
            var moved = TimeSpan.Zero;
            for (var wait = 0; wait < 150 && viewer.IsPlaying && moved <= TimeSpan.FromMilliseconds(300); wait++)
            {
                await Task.Delay(20);
                moved = window.MotionPlayer.Position;
            }

            // Only where Windows can play the file; where it can't, the still comes back (the test below).
            if (moved > TimeSpan.FromMilliseconds(300))
            {
                ViewerLiveTests.Press(window, Key.Space);
                Assert.True(window.MotionPlayer.Position < TimeSpan.FromMilliseconds(200), $"went on from {window.MotionPlayer.Position}");
                Assert.True(viewer.IsPlaying);
            }

            for (var wait = 0; wait < 750 && viewer.IsPlaying; wait++)
            {
                await Task.Delay(20);
            }

            Assert.False(viewer.IsPlaying);
            Assert.True(viewer.ShowImage);
        });

    [Fact]
    public void A_motion_that_never_says_it_ended_gives_the_still_back_and_LIVE_works_again()
        => RunAtOnce(async (window, viewer, _) =>
        {
            viewer.LiveMotionLimit = TimeSpan.FromMilliseconds(150);
            ViewerLiveTests.Press(window, Key.Space);
            Assert.True(viewer.IsPlaying);
            for (var wait = 0; wait < 100 && viewer.IsPlaying; wait++)
            {
                await Task.Delay(20);
            }

            Assert.False(viewer.IsPlaying);
            Assert.True(viewer.ShowImage);
            ViewerLiveTests.Press(window, Key.Space);
            Assert.True(viewer.IsPlaying);
        });

    [Fact]
    public void The_quick_viewer_also_goes_from_Fit_to_800_percent_and_no_further()
    {
        var zoom = new QuickViewZoom();
        zoom.SetViewport(1000, 800);
        zoom.SetPhoto(4000, 3000, 0);
        var fit = zoom.FitScale;
        for (var notch = 0; notch < 10; notch++)
        {
            zoom.ZoomBy(1 / QuickViewZoom.Step);
        }

        Assert.True(zoom.IsFit);
        Assert.Equal(fit, zoom.Scale);
        for (var notch = 0; notch < 50; notch++)
        {
            zoom.ZoomBy(QuickViewZoom.Step);
        }

        Assert.Equal(QuickViewZoom.MaxScale, zoom.Scale, 6);
        for (var notch = 0; notch < 80; notch++)
        {
            zoom.ZoomBy(1 / QuickViewZoom.Step);
        }

        Assert.True(zoom.IsFit);
        Assert.Equal(fit, zoom.Scale);
    }
}
