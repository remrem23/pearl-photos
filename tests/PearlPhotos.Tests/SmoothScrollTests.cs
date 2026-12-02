using System.Windows;
using System.Windows.Controls;
using PearlPhotos.Core;
using PearlPhotos.Desktop;

namespace PearlPhotos.Tests;

/// <summary>
/// Smooth pixel scrolling of the photo grid (T37): pixel ↔ catalog position through day headers and short rows, the
/// sticky day header and its push, "1 item", wheel notches building one target, the year scrubber's drag moving the
/// grid to the pixel, and no repeated work while the view moves (the row geometry is not rebuilt, the realized rows stay
/// a few screens).
/// </summary>
public sealed class SmoothScrollTests
{
    // Day 1: header + rows of 4, 4 and 2 photos (a short last row); day 2: header + a row of 3.
    private static PhotoGridGeometry TwoDays()
        => PhotoGridGeometry.Build(
            isHeader: [true, false, false, false, true, false],
            starts: [0, 0, 4, 8, 10, 10],
            counts: [0, 4, 4, 2, 0, 3],
            rowHeight: 100,
            headerHeight: 42);

    [Fact]
    public void Pixels_map_to_catalog_positions_and_back_through_headers_and_short_rows()
    {
        var geometry = TwoDays();

        Assert.Equal([0d, 42, 142, 242, 342, 384, 484], geometry.Tops);
        Assert.Equal(484, geometry.Height);
        // The day header belongs to the span of the day's first row: 0..142 is photos 0..4.
        Assert.Equal(0, geometry.PositionAt(0), 6);
        Assert.Equal(2, geometry.PositionAt(71), 6);
        Assert.Equal(4, geometry.PositionAt(142), 6);
        Assert.Equal(6, geometry.PositionAt(192), 6);
        // A short row: 2 photos over its 100 px.
        Assert.Equal(9, geometry.PositionAt(292), 6);
        Assert.Equal(10, geometry.PositionAt(342), 6);
        Assert.Equal(11.5, geometry.PositionAt(413), 6);

        Assert.Equal(71, geometry.OffsetOfPosition(2), 6);
        Assert.Equal(292, geometry.OffsetOfPosition(9), 6);
        Assert.Equal(413, geometry.OffsetOfPosition(11.5), 6);
        Assert.Equal(0, geometry.OffsetOfPosition(-5), 6);

        // Every pixel has its own position, and back.
        for (var y = 0d; y < geometry.Height - 1; y += 3.5)
        {
            Assert.Equal(y, geometry.OffsetOfPosition(geometry.PositionAt(y)), 6);
        }

        Assert.Equal(0, geometry.RowAt(-10));
        Assert.Equal(1, geometry.RowAt(42));
        Assert.Equal(3, geometry.RowAt(341.9));
        Assert.Equal(5, geometry.RowAt(10_000));
    }

    [Fact]
    public void The_sticky_header_shows_the_day_at_the_top_and_the_next_day_pushes_it_up()
    {
        var geometry = TwoDays();
        const double sticky = 42;

        // The day's own header still fully on screen (or the page above the grid): no sticky header.
        Assert.False(geometry.StickyAt(0, sticky).IsVisible);
        Assert.False(geometry.StickyAt(-200, sticky).IsVisible);

        // Inside day 1: its header sticks, not pushed.
        Assert.Equal(new StickyHeaderState(0, 0), geometry.StickyAt(1, sticky));
        Assert.Equal(new StickyHeaderState(0, 0), geometry.StickyAt(299, sticky));

        // Day 2's header (at 342) comes within 42 px: it pushes day 1's up pixel by pixel.
        Assert.Equal(new StickyHeaderState(0, -1), geometry.StickyAt(301, sticky));
        Assert.Equal(new StickyHeaderState(0, -20), geometry.StickyAt(320, sticky));
        Assert.Equal(new StickyHeaderState(0, -42), geometry.StickyAt(342, sticky));

        // Then day 2's header sticks.
        Assert.Equal(new StickyHeaderState(4, 0), geometry.StickyAt(343, sticky));
        Assert.Equal(new StickyHeaderState(4, 0), geometry.StickyAt(450, sticky));
        Assert.False(PhotoGridGeometry.Empty.StickyAt(100, sticky).IsVisible);
    }

    [Fact]
    public void Day_headers_say_1_item_and_N_items()
    {
        Assert.Equal("1 item", PhotoGridDateRow.FormatCount(1));
        Assert.Equal("2 items", PhotoGridDateRow.FormatCount(2));
        Assert.Equal("0 items", PhotoGridDateRow.FormatCount(0));
        Assert.Equal(PearlPhotos.Core.Localization.PearlFormat.Number(1200) + " items", PhotoGridDateRow.FormatCount(1200));

        var row = new PhotoGridDateRow { DateKey = "2024-05-01", Label = "01.05.2024", Count = 1 };
        var changed = new List<string?>();
        row.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.Equal("1 item", row.CountText);
        row.Count = 3;
        Assert.Equal("3 items", row.CountText);
        Assert.Contains(nameof(PhotoGridDateRow.CountText), changed);

        var main = SourceText.Read(Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        Assert.DoesNotContain("{0} items", main, StringComparison.Ordinal);
        Assert.Contains("Text=\"{Binding CountText}\"", main, StringComparison.Ordinal);
    }

    [Fact]
    public void Quick_wheel_notches_build_one_target_and_the_speed_never_jumps()
    {
        var motion = new ScrollMotion(SmoothScrollViewer.WheelLeadMs, SmoothScrollViewer.WheelFollowMs);
        motion.AddStep(current: 0, step: 99, minimum: 0, maximum: 10_000);
        Assert.True(motion.IsRunning);
        Assert.Equal(99, motion.Target);

        // Two more notches while moving, 40 ms apart: one target; the view goes on from where it is at its speed.
        var positions = new List<double>();
        var speeds = new List<double>();
        for (var t = 0d; t < 1000; t += 5.6)
        {
            if (Math.Abs(t - 39.2) < 0.01 || Math.Abs(t - 78.4) < 0.01)
            {
                var (position, speed) = (motion.Position, motion.Velocity);
                motion.AddStep(current: 0, step: 99, minimum: 0, maximum: 10_000);
                Assert.Equal(position, motion.Position);
                Assert.Equal(speed, motion.Velocity, 9);
            }

            motion.Advance(5.6);
            positions.Add(motion.Position);
            speeds.Add(motion.Velocity);
        }

        Assert.Equal(297, motion.Target);
        Assert.Equal(297, positions[^1]);
        Assert.False(motion.IsRunning);
        // Never back, never past the target; the speed changes by little from frame to frame (no kick at a notch).
        Assert.All(positions.Zip(positions.Skip(1)), pair => Assert.True(pair.Second >= pair.First - 1e-9));
        Assert.All(positions, position => Assert.True(position <= 297 + 1e-9));
        var largestChange = speeds.Zip(speeds.Skip(1), (a, b) => Math.Abs(b - a)).Max();
        Assert.True(largestChange < 0.25 * speeds.Max(), $"speed changed by {largestChange:0.000} px/ms in one frame");
    }

    [Fact]
    public void A_notch_glides_about_a_third_of_a_second_and_lands_on_the_pixel_whatever_the_frame_rate()
    {
        static List<(double Time, double Position)> Glide(double frameMs)
        {
            var motion = new ScrollMotion(SmoothScrollViewer.WheelLeadMs, SmoothScrollViewer.WheelFollowMs);
            motion.AddStep(current: 500, step: 99, minimum: 0, maximum: 10_000);
            var samples = new List<(double Time, double Position)>();
            for (var t = frameMs; motion.IsRunning && t < 2000; t += frameMs)
            {
                motion.Advance(frameMs);
                samples.Add((t, motion.Position));
            }

            return samples;
        }

        // Frames every refresh at 179 Hz or every third: the same place at the same moment (the motion is exact in time;
        // compared over the glide itself, before its last pixels at the minimum speed).
        var fine = new ScrollMotion(SmoothScrollViewer.WheelLeadMs, SmoothScrollViewer.WheelFollowMs);
        var coarse = new ScrollMotion(SmoothScrollViewer.WheelLeadMs, SmoothScrollViewer.WheelFollowMs);
        fine.AddStep(500, 99, 0, 10_000);
        coarse.AddStep(500, 99, 0, 10_000);
        for (var frame = 0; frame < 9; frame++)
        {
            for (var refresh = 0; refresh < 3; refresh++)
            {
                fine.Advance(1000d / 179);
            }

            coarse.Advance(3000d / 179);
            Assert.Equal(fine.Position, coarse.Position, 6);
        }

        var fast = Glide(1000d / 179);
        // Half way in about 60 ms, 90 % in about 175, at rest within 220 to 400 ms, exactly on the target; the last
        // pixels at the minimum speed (no tail of steps too small to show).
        Assert.InRange(fast.First(sample => sample.Position >= 549.5).Time, 40, 90);
        Assert.InRange(fast.First(sample => sample.Position >= 589).Time, 130, 210);
        Assert.InRange(fast[^1].Time, 220, 400);
        var lastSteps = fast.Zip(fast.Skip(1), (a, b) => (b.Position - a.Position) / (b.Time - a.Time)).TakeLast(5).SkipLast(1).ToList(); // the very last step lands on the target
        Assert.All(lastSteps, speed => Assert.True(speed >= ScrollMotion.MinimumSpeed * 0.9 || speed == 0, $"{speed:0.000} px/ms at the end"));
        Assert.Equal(599, fast[^1].Position);
        // The first frame shows a step (a pixel or two), not a jump.
        Assert.InRange(fast[0].Position - 500, 1, 3);
    }

    [Fact]
    public void The_glide_stays_within_what_is_loaded_and_moves_with_rows_added_above()
    {
        // A notch past the end of what is loaded: the glide ends at that end, it does not wait there for a page.
        var motion = new ScrollMotion(SmoothScrollViewer.WheelLeadMs, SmoothScrollViewer.WheelFollowMs);
        motion.AddStep(current: 900, step: 300, minimum: 0, maximum: 1_000);
        Assert.Equal(1_000, motion.Target);
        var frames = 0;
        while (motion.IsRunning && frames++ < 200)
        {
            motion.Advance(5.6);
        }

        Assert.False(motion.IsRunning);
        Assert.Equal(1_000, motion.ShownOffset());

        // Rows added above while gliding: everything moves by the same amount, and the glide ends there.
        motion.AddStep(current: 1_000, step: -99, minimum: 0, maximum: 1_000);
        motion.Advance(30);
        var before = motion.Position;
        motion.Shift(50);
        Assert.Equal(before + 50, motion.Position);
        Assert.Equal(951, motion.Target);
        while (motion.IsRunning)
        {
            motion.Advance(5.6);
        }

        Assert.Equal(951, motion.ShownOffset());
        // Never past the start.
        motion.AddStep(current: 120, step: -500, minimum: 0, maximum: 1_000);
        Assert.Equal(0, motion.Target);
    }

    [Fact]
    public void Every_frame_is_on_the_device_pixel_grid_and_coming_to_rest_moves_nothing()
    {
        foreach (var scale in new[] { 1.0, 1.25, 1.5 })
        {
            var motion = new ScrollMotion(SmoothScrollViewer.WheelLeadMs, SmoothScrollViewer.WheelFollowMs) { PixelScale = scale };
            var shown = new List<double>();
            var frame = 0;
            motion.AddStep(current: 500, step: 99, minimum: 0, maximum: 100_000);
            // The target is a whole device pixel from the start.
            Assert.Equal(Math.Round(motion.Target * scale), motion.Target * scale, 9);
            while (motion.IsRunning && frame < 1000)
            {
                // Three notches 40 ms apart, then the glide to its end; frames of 5.6 or 11.2 ms (WPF skips refreshes).
                if (frame is 7 or 14)
                {
                    motion.AddStep(current: 0, step: 99, minimum: 0, maximum: 100_000);
                }

                motion.Advance(frame % 3 == 2 ? 11.2 : 5.6);
                shown.Add(motion.ShownOffset());
                frame++;
            }

            Assert.False(motion.IsRunning);
            // On the grid, towards the target only, never past it.
            Assert.All(shown, value => Assert.Equal(Math.Round(value * scale), value * scale, 6));
            Assert.All(shown.Zip(shown.Skip(1)), pair => Assert.True(pair.Second >= pair.First, $"back from {pair.First} to {pair.Second} at {scale}"));
            Assert.All(shown, value => Assert.True(value <= motion.Target));
            // The last frame is the target itself, and at rest it stays: no correction after the motion.
            Assert.Equal(motion.Target, shown[^1]);
            Assert.Equal(shown[^1], motion.ShownOffset());
            // The landing is no jump: the last step is no bigger than the steps just before it (plus a device pixel).
            var steps = shown.Zip(shown.Skip(1), (a, b) => (b - a) * scale).ToList();
            Assert.True(steps[^1] <= steps.SkipLast(1).TakeLast(3).Max() + 1, $"landing step {steps[^1]} px at {scale}");
        }
    }

    [Fact]
    public void The_grid_catches_up_with_a_dragged_target_softly_without_overshoot()
    {
        // The scrubber's glide: exponential (95 ms), at rest in 0.35-0.6 s, never past the target, never back.
        foreach (var distance in new[] { 100d, 300, 600 })
        {
            var motion = new ScrollMotion(SmoothScrollViewer.FollowLeadMs, SmoothScrollViewer.FollowFollowMs)
            {
                PixelScale = 1.25,
                FinishSpeed = SmoothScrollViewer.FollowFinishSpeed
            };
            motion.MoveTo(10_000, 10_000 + distance);
            var time = 0d;
            var previous = 10_000d;
            var atHalf = double.NaN;
            while (motion.IsRunning && time < 2_000)
            {
                motion.Advance(5.6);
                time += 5.6;
                var shown = motion.ShownOffset();
                Assert.True(shown >= previous && shown <= motion.Target, $"{distance}: {shown} after {previous}");
                if (double.IsNaN(atHalf) && shown - 10_000 >= distance / 2)
                {
                    atHalf = time;
                }

                previous = shown;
            }

            Assert.InRange(time, 350, 600);
            // Exponential with a time constant of ~95 ms: half way in ~66 ms (ln 2 × 95).
            Assert.InRange(atHalf, 55, 85);
            Assert.Equal(motion.Target, previous);
        }

        // The drag goes on while the grid glides (and after the release the grid finishes to the last target): a new
        // target keeps the speed, the grid never goes back.
        var follow = new ScrollMotion(SmoothScrollViewer.FollowLeadMs, SmoothScrollViewer.FollowFollowMs) { PixelScale = 1.25, FinishSpeed = SmoothScrollViewer.FollowFinishSpeed };
        var shownBefore = 0d;
        follow.MoveTo(0, 50);
        for (var frame = 0; frame < 200; frame++)
        {
            if (frame < 40)
            {
                follow.MoveTo(0, 50 + (frame * 10));
            }

            follow.Advance(5.6);
            var shown = follow.ShownOffset();
            Assert.True(shown >= shownBefore, $"back at frame {frame}");
            shownBefore = shown;
        }

        Assert.Equal(follow.Target, shownBefore);
    }

    [Fact]
    public void A_recycled_row_element_builds_each_kind_of_row_once()
    {
        PearlProgressTests.RunOnSta(() =>
        {
            static DataTemplate Template() => new() { VisualTree = new FrameworkElementFactory(typeof(Border)) };
            var rows = BuildRows(days: 3, photosPerDay: 9, columns: 4);
            var presenter = new PhotoGridRowPresenter { HeaderTemplate = Template(), TileTemplate = Template(), ListRowTemplate = Template() };

            // Header, tiles, header, tiles, ...: the element shows another part each time, and builds none again.
            foreach (var row in rows.Concat(rows))
            {
                presenter.DataContext = row;
                presenter.Measure(new Size(900, 100));
            }

            Assert.Equal(2, presenter.PartsBuilt);
            var shown = presenter.Children.Cast<UIElement>().Where(child => child.Visibility == Visibility.Visible).ToList();
            Assert.Single(shown);
            Assert.IsType<PhotoTileRowPanel>(shown[0]);
            Assert.Same(((PhotoGridTileRow)rows[^1]).Tiles, ((PhotoTileRowPanel)shown[0]).Tiles);

            var main = SourceText.Read(Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
            var grid = main[main.IndexOf("x:Name=\"TimelineGroupsControl\"", StringComparison.Ordinal)..];
            grid = grid[..grid.IndexOf("</ItemsControl>", StringComparison.Ordinal)];
            Assert.Contains("<desktop:PhotoGridRowPresenter", grid, StringComparison.Ordinal);
            // No template chosen by the row's type (that rebuilt a row's whole tree when its element was recycled).
            Assert.DoesNotMatch(@"<DataTemplate DataType=""\{x:Type desktop:PhotoGrid(Date|Tile|List)Row\}"">", grid);
        });
    }

    [Fact]
    public void Scrolling_reuses_the_row_geometry_keeps_a_few_screens_of_rows_and_wheels_move_by_pixels()
    {
        PearlProgressTests.RunOnSta(() =>
        {
            SmoothScrollViewer.MotionAllowed = () => false;
            var rows = BuildRows(days: 120, photosPerDay: 9, columns: 4);
            var panelFactory = new FrameworkElementFactory(typeof(PhotoRowsPanel));
            panelFactory.SetValue(PhotoRowsPanel.RowHeightProperty, 100d);
            panelFactory.SetValue(PhotoRowsPanel.DateRowHeightProperty, 42d);
            var grid = new ItemsControl { ItemsSource = rows, ItemsPanel = new ItemsPanelTemplate(panelFactory) };
            var content = new StackPanel();
            content.Children.Add(new Border { Height = 160 });
            content.Children.Add(grid);
            var scroller = new SmoothScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
            var window = new Window { Width = 900, Height = 700, Left = -20_000, Top = -20_000, ShowActivated = false, ShowInTaskbar = false, Content = scroller };
            try
            {
                window.Show();
                window.UpdateLayout();
                var panel = FindChild<PhotoRowsPanel>(grid)!;
                var geometry = panel.Geometry;
                var builds = panel.GeometryBuilds;
                Assert.Equal(rows.Count, geometry.RowCount);
                Assert.Equal(160, panel.GridTopInScroller!.Value, 1);

                // 400 offsets, not on row boundaries: the same geometry, a bounded number of row elements.
                var maximumRealized = 0;
                for (var step = 0; step < 400; step++)
                {
                    scroller.JumpTo(step * 37.3);
                    window.UpdateLayout();
                    maximumRealized = Math.Max(maximumRealized, panel.RealizedRowCount);
                }

                Assert.Equal(builds, panel.GeometryBuilds);
                Assert.Same(geometry, panel.Geometry);
                Assert.InRange(maximumRealized, 1, 40);
                Assert.Equal(399 * 37.3, scroller.VerticalOffset, 3);

                // A wheel notch (animations off): exactly one step; a precision delta: its share, at once.
                var before = scroller.VerticalOffset;
                scroller.ScrollByWheel(-SmoothScrollViewer.NotchDelta);
                window.UpdateLayout();
                // (On the device-pixel grid: within one device pixel of the step.)
                Assert.InRange(scroller.VerticalOffset - (before + scroller.WheelStep), -1, 1);
                before = scroller.VerticalOffset;
                scroller.ScrollByWheel(-15);
                window.UpdateLayout();
                Assert.InRange(scroller.VerticalOffset - (before + (scroller.WheelStep * 15 / SmoothScrollViewer.NotchDelta)), -1, 1);
                Assert.Equal(0, scroller.AnimationFrames);
                Assert.False(scroller.IsAnimating);

                // At the end of what is loaded a notch down asks for the next page and starts no glide past the end.
                var edges = new List<bool>();
                scroller.EdgeReached += (_, atEnd) => edges.Add(atEnd);
                scroller.JumpTo(scroller.ScrollableHeight);
                window.UpdateLayout();
                SmoothScrollViewer.MotionAllowed = () => true;
                scroller.ScrollByWheel(-SmoothScrollViewer.NotchDelta);
                Assert.Equal([true], edges);
                Assert.False(scroller.IsAnimating);
                Assert.Equal(scroller.ScrollableHeight, scroller.TargetOffset, 3);
                SmoothScrollViewer.MotionAllowed = () => false;

                // A move of a few rows eases only with animations on; a far one lands at once either way.
                SmoothScrollViewer.MotionAllowed = () => true;
                Assert.True(scroller.ScrollSmoothlyTo(scroller.VerticalOffset - 300));
                Assert.True(scroller.IsAnimating);
                Assert.False(scroller.ScrollSmoothlyTo(scroller.VerticalOffset - (10 * scroller.ViewportHeight)));
                Assert.False(scroller.IsAnimating);
            }
            finally
            {
                SmoothScrollViewer.MotionAllowed = () => SystemParameters.ClientAreaAnimation;
                window.Close();
            }
        });
    }

    [Fact]
    public void The_window_uses_the_smooth_scroller_and_a_sticky_header_of_theme_resources()
    {
        var root = FindRepositoryRoot();
        var main = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        var code = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "MainWindow.xaml.cs"));

        Assert.Contains("<desktop:SmoothScrollViewer x:Name=\"LibraryScrollViewer\"", main, StringComparison.Ordinal);
        var sticky = System.Text.RegularExpressions.Regex.Match(main, @"<Border x:Name=""StickyDayHeader"".*?</Border>", System.Text.RegularExpressions.RegexOptions.Singleline).Value;
        Assert.NotEmpty(sticky);
        Assert.DoesNotMatch("#[0-9A-Fa-f]{6,8}", sticky);
        Assert.DoesNotContain("Effect", sticky, StringComparison.Ordinal);
        Assert.Contains("IsHitTestVisible=\"False\"", sticky, StringComparison.Ordinal);
        // Under the capsule (T44): the day as a glass pill over the photos, its count inside.
        Assert.Contains("x:Name=\"StickyDayPill\"", sticky, StringComparison.Ordinal);
        Assert.Contains("PearlUiStrongTextStyle", sticky, StringComparison.Ordinal);
        Assert.Contains("{Binding CountText}", sticky, StringComparison.Ordinal);

        var scrollChanged = System.Text.RegularExpressions.Regex.Match(code, @"private void LibraryScrollViewer_ScrollChanged\(.*?
    }", System.Text.RegularExpressions.RegexOptions.Singleline).Value;
        Assert.Contains("YearScrubber.ShowPosition(GetCurrentCatalogPosition(viewModel, gridTop)", scrollChanged, StringComparison.Ordinal);
        Assert.Contains("UpdateStickyDayHeader(viewModel, gridTop)", scrollChanged, StringComparison.Ordinal);
    }

    private static List<PhotoGridRow> BuildRows(int days, int photosPerDay, int columns)
    {
        var paths = LibraryPaths.FromRoot(Path.Combine(Path.GetTempPath(), "pearl-smooth-scroll-tests"));
        var rows = new List<PhotoGridRow>();
        var index = 0;
        for (var day = 0; day < days; day++)
        {
            rows.Add(new PhotoGridDateRow { DateKey = $"d{day}", Label = $"Day {day}", Count = photosPerDay, StartIndex = index });
            for (var offset = 0; offset < photosPerDay; offset += columns)
            {
                var count = Math.Min(columns, photosPerDay - offset);
                rows.Add(new PhotoGridTileRow
                {
                    DateKey = $"d{day}",
                    StartIndex = index,
                    Tiles = Enumerable.Range(0, count).Select(slot => Tile(paths, $"a{index + slot}")).ToArray()
                });
                index += count;
            }
        }

        return rows;
    }

    private static LibraryAssetTileViewModel Tile(LibraryPaths paths, string id)
    {
        var date = new DateTimeOffset(2024, 5, 1, 12, 0, 0, TimeSpan.Zero);
        var asset = new LibraryAssetView(
            id, MediaType.Photo, $"{id}.jpg", $"{id}.jpg", $"Originals/{id}.jpg", null, 1024, date, date, 100, 100, null,
            null, null, null, null, null, null, null, null, null, false, false, false, null,
            ThumbnailStatus.Pending, null, ThumbnailStatus.Pending, null, date);
        return new LibraryAssetTileViewModel(asset, paths);
    }

    private static T? FindChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                return match;
            }

            if (FindChild<T>(child) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "PearlPhotos.sln")))
        {
            current = current.Parent;
        }

        return current?.FullName ?? throw new InvalidOperationException("Could not locate PearlPhotos.sln.");
    }
}
