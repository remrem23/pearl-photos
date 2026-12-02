using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using PearlPhotos.Core;
using PearlPhotos.Desktop;

namespace PearlPhotos.Tests;

/// <summary>
/// The year scrubber at the right of the photo grid (T25, "Pearl Pill"): periods and years by binary search on data
/// sorted once, the year labels (spacing, the active/first/last kept, none for one year), click and drag to a catalog
/// index, no repeated work per scroll tick, and its markup (no old timeline scrollbar, labels at least 11 px, theme
/// resources only, no shadow effect on the bubble).
/// </summary>
public sealed class YearScrubberTests
{
    private static LibraryDateTimelineEntry[] Years(int newest, int oldest, int itemsPerYear, int monthsPerYear = 1)
    {
        var count = newest - oldest + 1;
        var total = count * itemsPerYear;
        var perMonth = itemsPerYear / monthsPerYear;
        return Enumerable.Range(0, count)
            .SelectMany(year => Enumerable.Range(0, monthsPerYear).Select(month => new LibraryDateTimelineEntry(
                newest - year,
                12 - month,
                (year * itemsPerYear) + (month * perMonth),
                perMonth,
                total)))
            .ToArray();
    }

    [Fact]
    public void Periods_and_years_are_found_by_binary_search_on_runs_sorted_once()
    {
        // Out of order on purpose: the timeline sorts once.
        var timeline = new PhotoYearTimeline(
        [
            new LibraryDateTimelineEntry(2024, 11, 100, 100, 300),
            new LibraryDateTimelineEntry(2025, 12, 0, 50, 300),
            new LibraryDateTimelineEntry(2023, 4, 200, 100, 300),
            new LibraryDateTimelineEntry(2025, 6, 50, 50, 300)
        ]);

        Assert.Equal(300, timeline.TotalCount);
        Assert.Equal([2025, 2024, 2023], timeline.Years);
        Assert.Equal((2025, 12), Period(0));
        Assert.Equal((2025, 12), Period(49));
        Assert.Equal((2025, 6), Period(50));
        Assert.Equal((2025, 6), Period(75));
        Assert.Equal((2024, 11), Period(180));
        Assert.Equal((2023, 4), Period(299));
        Assert.Equal((2023, 4), Period(5_000));
        Assert.Equal((2025, 12), Period(-3));
        Assert.Equal("May 2024", PhotoYearTimeline.FormatPeriod(new LibraryDateTimelineEntry(2024, 5, 0, 1, 1)));
        Assert.Equal("No date", PhotoYearTimeline.FormatPeriod(new LibraryDateTimelineEntry(0, 0, 0, 1, 1)));
        Assert.Equal(0d, timeline.RatioOf(0));
        Assert.Equal(1d, timeline.RatioOf(299));
        Assert.Equal(150, timeline.IndexAt(150d / 299d));
        Assert.Equal(299, timeline.IndexAt(2));

        (int, int) Period(long index) => timeline.PeriodAt(index) is { } period ? (period.Year, period.Month) : default;
    }

    [Fact]
    public void Labels_keep_their_distance_and_always_show_the_first_last_and_active_year()
    {
        var timeline = new PhotoYearTimeline(Years(2025, 1995, 100));

        var tall = timeline.LayoutLabels(18, 900, activeYear: null);
        var compact = timeline.LayoutLabels(18, 420, activeYear: 2010);

        Assert.Equal(31, tall.Count);
        Assert.Equal(2025, compact[0].Year);
        Assert.Equal(1995, compact[^1].Year);
        Assert.Contains(compact, label => label.Year == 2010);
        Assert.True(compact.Count < 31);
        Assert.All(compact.Zip(compact.Skip(1)), pair => Assert.True(pair.Second.Y - pair.First.Y >= PhotoYearTimeline.MinimumLabelSpacing));
        // Each year where it starts along the track.
        Assert.Equal(18 + (timeline.RatioOf(1500) * 900), tall.Single(label => label.Year == 2010).Y, 6);

        // The active year next to the first: the active one wins, the first gives way.
        var nearFirst = timeline.LayoutLabels(18, 420, activeYear: 2024);
        Assert.Contains(nearFirst, label => label.Year == 2024);
        Assert.DoesNotContain(nearFirst, label => label.Year == 2025);
        Assert.Contains(nearFirst, label => label.Year == 1995);
    }

    [Fact]
    public void One_year_has_no_labels_and_an_empty_catalog_has_nothing()
    {
        var single = new PhotoYearTimeline(Years(2024, 2024, 120, monthsPerYear: 12));
        Assert.True(single.IsSingleYear);
        Assert.Empty(single.LayoutLabels(18, 600, 2024));
        Assert.Equal("October 2024", PhotoYearTimeline.FormatPeriod(single.PeriodAt(25)));

        Assert.True(PhotoYearTimeline.Empty.IsEmpty);
        Assert.Null(PhotoYearTimeline.Empty.PeriodAt(0));
        Assert.Empty(PhotoYearTimeline.Empty.LayoutLabels(18, 600, null));
        Assert.Equal("", PhotoYearTimeline.FormatPeriod(null));
    }

    [Fact]
    public void Everything_on_screen_hides_the_scrubber()
    {
        Assert.True(MainWindow.EverythingFits(loadedCount: 12, totalCount: 12, scrollableHeight: 0));
        Assert.False(MainWindow.EverythingFits(loadedCount: 12, totalCount: 12, scrollableHeight: 240));
        Assert.False(MainWindow.EverythingFits(loadedCount: 600, totalCount: 9_000, scrollableHeight: 0));
    }

    [Fact]
    public void Loaded_page_scroll_maps_to_the_full_catalog_index()
    {
        Assert.Equal(0, PhotoYearTimelineCalculator.MapPagePositionToCatalogIndex(0, 200, 10_000, 0));
        Assert.Equal(100, PhotoYearTimelineCalculator.MapPagePositionToCatalogIndex(0, 200, 10_000, 0.5));
        Assert.Equal(5_199, PhotoYearTimelineCalculator.MapPagePositionToCatalogIndex(5_000, 200, 10_000, 1));
        Assert.Equal(0, PhotoYearTimelineCalculator.MapPagePositionToCatalogIndex(0, 0, 0, 1));
    }

    [Fact]
    public void A_scroll_tick_costs_one_lookup_and_redraws_nothing_until_the_month_or_year_changes()
    {
        PearlProgressTests.RunOnSta(() =>
        {
            var scrubber = Arrange(new PhotoYearTimeline(Years(2025, 2016, 1200, monthsPerYear: 12)));
            scrubber.ShowPosition(0, byUser: false);
            var layouts = scrubber.LabelLayouts;
            var texts = scrubber.BubbleTextChanges;
            var lookups = scrubber.Timeline.PeriodLookups;

            // 90 ticks inside one month (2025 December: items 0..99).
            for (var index = 0L; index < 90; index++)
            {
                scrubber.ShowPosition(index, byUser: true);
            }

            Assert.Equal(layouts, scrubber.LabelLayouts);
            Assert.Equal(texts, scrubber.BubbleTextChanges);
            Assert.True(scrubber.Timeline.PeriodLookups - lookups <= 90);

            // The same position again: no work at all.
            var before = scrubber.Timeline.PeriodLookups;
            scrubber.ShowPosition(89, byUser: true);
            Assert.Equal(before, scrubber.Timeline.PeriodLookups);

            // Next month: a new bubble text, the same labels; next year: the labels once.
            scrubber.ShowPosition(150, byUser: true);
            Assert.Equal(texts + 1, scrubber.BubbleTextChanges);
            Assert.Equal(layouts, scrubber.LabelLayouts);
            Assert.Equal("November 2025", scrubber.BubbleText);
            scrubber.ShowPosition(1300, byUser: true);
            Assert.Equal(layouts + 1, scrubber.LabelLayouts);
            Assert.Equal(2024, scrubber.ActiveYear);
            Assert.True(scrubber.IsAwake);
        });
    }

    [Fact]
    public void Clicking_a_year_or_the_track_and_dragging_ask_for_that_catalog_position()
    {
        PearlProgressTests.RunOnSta(() =>
        {
            var timeline = new PhotoYearTimeline(Years(2025, 2016, 100));
            var scrubber = Arrange(timeline);
            var requested = new List<YearScrubberNavigation>();
            scrubber.NavigationRequested += (_, navigation) => requested.Add(navigation);

            // Asleep, the labels can't be clicked (they aren't shown).
            var label2020 = timeline.LayoutLabels(PearlYearScrubber.TrackInset, scrubber.ActualHeight - (2 * PearlYearScrubber.TrackInset), null).Single(label => label.Year == 2020);
            Assert.Null(scrubber.ClickAt(10, label2020.Y));

            // Awake: a year label jumps to where the year starts (the capsule moves when the grid gets there).
            scrubber.SetHovered(true);
            Assert.Equal(500, scrubber.ClickAt(10, scrubber.Labels.Single(label => label.Year == 2020).Y));
            Assert.NotEqual(2020, scrubber.ActiveYear);
            scrubber.ShowPosition(500, byUser: true);
            Assert.Equal(2020, scrubber.ActiveYear);

            // The track (the 24 px at the edge) jumps proportionally.
            var middle = PearlYearScrubber.TrackInset + ((scrubber.ActualHeight - (2 * PearlYearScrubber.TrackInset)) / 2);
            Assert.Equal(timeline.PositionAt(0.5), scrubber.ClickAt(scrubber.ActualWidth - 6, middle));

            // Dragging the capsule: each move asks for the position under it (proportional); the capsule and the bubble
            // show the grid, so they change when the grid gets there.
            scrubber.DragTo(PearlYearScrubber.TrackInset);
            Assert.True(scrubber.IsDragging);
            Assert.Equal(0, requested[^1].Position);
            scrubber.ShowPosition(0, byUser: true);
            Assert.Equal("December 2025", scrubber.BubbleText);
            scrubber.DragTo(scrubber.ActualHeight - PearlYearScrubber.TrackInset);
            Assert.Equal(999, requested[^1].Position);
            Assert.Equal("December 2025", scrubber.BubbleText);
            scrubber.ShowPosition(999, byUser: true);
            Assert.Equal("December 2016", scrubber.BubbleText);
            Assert.Equal(2016, scrubber.ActiveYear);
            scrubber.EndDrag();
            Assert.False(scrubber.IsDragging);
            // Clicks are jumps; drags follow continuously (T37).
            Assert.Equal([500, timeline.PositionAt(0.5), 0, 999], requested.Select(navigation => navigation.Position));
            Assert.Equal([false, false, true, true], requested.Select(navigation => navigation.IsDrag));
        });
    }

    [Fact]
    public void One_year_shows_only_the_capsule_and_the_month()
    {
        PearlProgressTests.RunOnSta(() =>
        {
            var scrubber = Arrange(new PhotoYearTimeline(Years(2024, 2024, 240, monthsPerYear: 12)));
            scrubber.ShowPosition(200, byUser: true);

            Assert.Empty(scrubber.Labels);
            Assert.Equal("February 2024", scrubber.BubbleText);
            Assert.True(scrubber.IsAwake);
        });
    }

    [Fact]
    public void Main_window_has_the_new_scrubber_and_no_old_timeline_scrollbar_or_per_tick_work()
    {
        var root = FindRepositoryRoot();
        var xaml = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        var code = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "MainWindow.xaml.cs"));
        var components = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "Themes", "PearlComponents.xaml"));
        var document = XDocument.Parse(xaml);
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        Assert.Contains("<desktop:PearlYearScrubber x:Name=\"YearScrubber\"", xaml, StringComparison.Ordinal);
        // The grid's scroller (a SmoothScrollViewer since T37) shows no bar of its own.
        Assert.Equal("Hidden", (string?)document.Descendants()
            .Single(element => (string?)element.Attribute(x + "Name") == "LibraryScrollViewer").Attribute("VerticalScrollBarVisibility"));
        foreach (var gone in new[] { "PhotoTimelineGutter", "PhotoTimelineScrollBar", "PearlTimelineScrollBarStyle", "ScrollDateOverlay", "PhotoYearTimelineMarkers" })
        {
            Assert.DoesNotContain(gone, xaml, StringComparison.Ordinal);
            Assert.DoesNotContain(gone, code, StringComparison.Ordinal);
            Assert.DoesNotContain(gone, components, StringComparison.Ordinal);
        }

        // The scroll handler gives the scrubber one position; nothing else of the timeline runs per tick.
        var scrollChanged = Regex.Match(code, @"private void LibraryScrollViewer_ScrollChanged\(.*?\n    }", RegexOptions.Singleline).Value;
        Assert.Single(Regex.Matches(scrollChanged, "YearScrubber\\."));
        Assert.DoesNotContain("UpdateActivePhotoYear", code, StringComparison.Ordinal);
        Assert.DoesNotContain("OrderBy", scrollChanged, StringComparison.Ordinal);
    }

    [Fact]
    public void The_scrubbers_template_uses_theme_resources_labels_of_11_px_or_more_and_no_shadow_effect()
    {
        var root = FindRepositoryRoot();
        var components = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "Themes", "PearlComponents.xaml"));
        var style = Regex.Match(components, @"<Style TargetType=""\{x:Type desktop:PearlYearScrubber\}"">.*?</Style>", RegexOptions.Singleline).Value;

        Assert.NotEmpty(style);
        Assert.DoesNotMatch("#[0-9A-Fa-f]{6,8}", style);
        Assert.DoesNotContain("Effect", style, StringComparison.Ordinal);
        Assert.DoesNotContain("FontSize=\"9", style, StringComparison.Ordinal);
        Assert.Contains("FontSize=\"{StaticResource PearlFontSizeCaption}\"", style, StringComparison.Ordinal);
        Assert.Contains("Typography.NumeralAlignment=\"Tabular\"", style, StringComparison.Ordinal);
        Assert.Contains("PART_Bubble", style, StringComparison.Ordinal);

        var typography = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "Themes", "PearlTypography.xaml"));
        var caption = Regex.Match(typography, @"<sys:Double x:Key=""PearlFontSizeCaption"">([0-9.]+)</sys:Double>");
        Assert.True(double.Parse(caption.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) >= 11d);
    }

    [Fact]
    public void The_drag_goes_finer_left_of_the_scrubber()
    {
        // Left of the scrubber's left edge, DIP: ×1 within 56, ×¼ up to 170, ×1/12 beyond; over or right of it ×1.
        Assert.Equal(1, PearlYearScrubber.GainFor(0));
        Assert.Equal(1, PearlYearScrubber.GainFor(55));
        Assert.Equal(0.25, PearlYearScrubber.GainFor(57));
        Assert.Equal(0.25, PearlYearScrubber.GainFor(169));
        Assert.Equal(1d / 12, PearlYearScrubber.GainFor(171));
        Assert.Equal(1, PearlYearScrubber.GainFor(-20));
        Assert.Equal(1, PearlYearScrubber.GainFor(-300));
    }

    [Fact]
    public void The_capsule_shows_the_grid_while_dragged_and_stays_under_the_hand_at_x1()
    {
        PearlProgressTests.RunOnSta(() =>
        {
            var timeline = new PhotoYearTimeline(Years(2025, 2016, 240)); // 2 400 photos
            var scrubber = Arrange(timeline);
            var last = timeline.TotalCount - 1;
            var track = scrubber.ActualHeight - (2 * PearlYearScrubber.TrackInset);
            double PlaceOf(double position) => PearlYearScrubber.TrackInset + (position / last * track);
            scrubber.ShowPosition(1_000, byUser: false);
            var requested = new List<double>();
            scrubber.NavigationRequested += (_, navigation) => requested.Add(navigation.Position);

            // Grab the capsule 5 px below its centre and move the hand 40 px down, over the scrubber (×1).
            var grab = scrubber.ThumbCenter + 5;
            scrubber.BeginDragAt(grab);
            Assert.True(scrubber.AreZonesShown);
            var grid = 1_000d;
            for (var move = 1; move <= 40; move++)
            {
                scrubber.DragMoveTo(grab + move, 20);
                // The capsule has not moved by itself: it is where the grid is.
                Assert.InRange(scrubber.DrawnThumbCenter - PlaceOf(grid), -1, 1);
                // The grid catches up part of the way each frame here; the capsule moves with it, never ahead of it.
                grid += (requested[^1] - grid) / 3;
                scrubber.ShowPosition(grid, byUser: true);
                Assert.InRange(scrubber.DrawnThumbCenter - PlaceOf(grid), -1, 1);
            }

            // The grid lands on the last target; the capsule with it, under the hand as it was grabbed (±1 px of track).
            scrubber.ShowPosition(requested[^1], byUser: true);
            Assert.InRange(scrubber.DrawnThumbCenter - (grab + 40 - 5), -1, 1);

            // Let go: the bands go, nothing moves (the grid would finish its glide; the capsule only with it).
            var drawn = scrubber.DrawnThumbCenter;
            scrubber.EndDrag();
            scrubber.FlushThumbMove();
            Assert.Equal(drawn, scrubber.DrawnThumbCenter);
            Assert.False(scrubber.IsDragging);
            Assert.False(scrubber.AreZonesShown);
        });
    }

    [Fact]
    public void Fine_bands_move_the_target_less_and_coming_back_to_x1_jumps_nowhere()
    {
        PearlProgressTests.RunOnSta(() =>
        {
            var timeline = new PhotoYearTimeline(Years(2025, 2016, 240)); // 2 400 photos
            var scrubber = Arrange(timeline);
            var last = timeline.TotalCount - 1;
            var track = scrubber.ActualHeight - (2 * PearlYearScrubber.TrackInset);
            scrubber.ShowPosition(1_000, byUser: false);
            var requested = new List<double>();
            scrubber.NavigationRequested += (_, navigation) => requested.Add(navigation.Position);
            var perPixel = last / track; // catalog positions per pixel of track at ×1

            var y = scrubber.ThumbCenter;
            scrubber.BeginDragAt(y);
            // 24 px down in the ×1/12 band (300 DIP left): 2 px of track.
            for (var move = 1; move <= 24; move++)
            {
                scrubber.DragMoveTo(++y, -300);
            }

            Assert.Equal(1_000 + (2 * perPixel), requested[^1], 3);
            // 24 px in the ×¼ band: 6 px of track more.
            for (var move = 1; move <= 24; move++)
            {
                scrubber.DragMoveTo(++y, -100);
            }

            Assert.Equal(1_000 + (8 * perPixel), requested[^1], 3);
            // Back over the scrubber (moving sideways only): the target does not move; then on at ×1 from there.
            var before = requested[^1];
            scrubber.DragMoveTo(y, -30);
            scrubber.DragMoveTo(y, 20);
            Assert.Equal(before, requested[^1], 9);
            scrubber.DragMoveTo(++y, 20);
            Assert.Equal(before + perPixel, requested[^1], 3);
            // No step of the target bigger than one pixel of the hand at ×1, anywhere in the drag.
            Assert.All(requested.Zip(requested.Skip(1), (a, b) => Math.Abs(b - a)), step => Assert.True(step <= perPixel + 1e-6));

            // The capsule moves only with the grid: still where the grid was told to be last (1 000).
            Assert.InRange(scrubber.DrawnThumbCenter - (PearlYearScrubber.TrackInset + (1_000d / last * track)), -1, 1);
            scrubber.EndDrag();
        });
    }

    [Fact]
    public void The_month_bubble_keeps_below_the_sticky_header_band()
    {
        PearlProgressTests.RunOnSta(() =>
        {
            var scrubber = Arrange(new PhotoYearTimeline(Years(2025, 2016, 100)));
            var scale = VisualTreeHelper.GetDpi(scrubber).DpiScaleY;
            scrubber.ShowPosition(0, byUser: true);
            scrubber.FlushThumbMove();
            // Beside the capsule (only rounded onto the device-pixel grid, T43).
            Assert.InRange(Math.Abs(scrubber.BubbleShift), 0, 1 / scale);
            AssertOnDevicePixels(scrubber.BubbleTop, scale);

            // At the top, with the sticky header on screen (its band ends 38 px into the scrubber): the bubble slides
            // down beside the capsule, below the band.
            scrubber.BubbleTopLimit = 38;
            scrubber.FlushThumbMove();
            Assert.True(scrubber.BubbleShift > 0);
            Assert.InRange(scrubber.BubbleTop, 38, 38 + (1 / scale));
            AssertOnDevicePixels(scrubber.BubbleTop, scale);
            // Further down the track: nothing to avoid.
            scrubber.ShowPosition(500, byUser: true);
            scrubber.FlushThumbMove();
            Assert.InRange(Math.Abs(scrubber.BubbleShift), 0, 1 / scale);
            scrubber.ShowPosition(0, byUser: true);
            scrubber.BubbleTopLimit = 0;
            scrubber.FlushThumbMove();
            Assert.InRange(Math.Abs(scrubber.BubbleShift), 0, 1 / scale);

            var grid = SourceText.Read(Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop", "MainWindow.Grid.cs"));
            // Under the stuck gallery toolbar and the sticky header, off the day headers (T41, T43).
            Assert.Contains("UpdateBubbleKeepOut(gridTop, stickyBottom: StickyDayHeaderOffset.Y + StickyDayHeader.Height)", grid, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void The_month_bubble_keeps_off_the_day_headers_and_hides_without_room()
    {
        PearlProgressTests.RunOnSta(() =>
        {
            var scrubber = Arrange(new PhotoYearTimeline(Years(2025, 2016, 100)));
            var scale = VisualTreeHelper.GetDpi(scrubber).DpiScaleY;
            scrubber.ShowPosition(300, byUser: true);
            scrubber.FlushThumbMove();
            var natural = scrubber.BubbleTop;

            // A day header's band right where the bubble would be: it goes to the nearest free place, off the band.
            scrubber.BubbleKeepOut = [(natural + 10, natural + 52)];
            scrubber.RefreshBubble();
            Assert.False(scrubber.IsBubbleHidden);
            Assert.True(scrubber.BubbleTop + 30 <= natural + 10 || scrubber.BubbleTop >= natural + 52, $"bubble at {scrubber.BubbleTop:0.0}");
            AssertOnDevicePixels(scrubber.BubbleTop, scale);

            // Everything above the scrubber's bottom is kept out (the hero fills the view): no bubble at all.
            scrubber.BubbleKeepOut = [];
            scrubber.BubbleTopLimit = 640;
            Assert.True(scrubber.IsBubbleHidden);
            scrubber.BubbleTopLimit = 0;
            Assert.False(scrubber.IsBubbleHidden);
        });
    }

    [Theory]
    [InlineData(100, 0, 100)]       // free: beside the capsule
    [InlineData(100, 120, 120)]     // under a limit: at the limit
    [InlineData(100, 0, 76, 110, 150)] // a band in its lower part: just above the band
    [InlineData(100, 0, 114, 70, 110)] // a band in its upper part: just below the band
    public void The_bubble_goes_to_the_nearest_free_place(double natural, double limit, double expected, double bandTop = -1, double bandBottom = -1)
    {
        IReadOnlyList<(double Top, double Bottom)> bands = bandTop < 0 ? [] : [(bandTop, bandBottom)];
        Assert.Equal(expected, PearlYearScrubber.PlaceBubble(natural, 30, limit, bands, 600));
        Assert.Null(PearlYearScrubber.PlaceBubble(natural, 30, 580, bands, 600));
    }

    private static void AssertOnDevicePixels(double value, double scale)
        => Assert.True(Math.Abs((value * scale) - Math.Round(value * scale)) < 0.01, $"{value} is not on the device-pixel grid at {scale}");

    /// <summary>A scrubber laid out at 50 × 620 with its style from Themes/PearlComponents.xaml (no Application needed).</summary>
    private static PearlYearScrubber Arrange(PhotoYearTimeline timeline)
    {
        PearlYearScrubber.MotionAllowed = () => false;
        var scrubber = new PearlYearScrubber { Width = 50, Height = 620, Style = (Style)LoadStyle()[typeof(PearlYearScrubber)] };
        scrubber.ApplyTemplate();
        scrubber.Measure(new Size(50, 620));
        scrubber.Arrange(new Rect(0, 0, 50, 620));
        scrubber.Timeline = timeline;
        return scrubber;
    }

    private static ResourceDictionary LoadStyle()
    {
        var components = SourceText.Read(Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop", "Themes", "PearlComponents.xaml"));
        var from = components.IndexOf("<Style TargetType=\"{x:Type desktop:PearlYearScrubber}\">", StringComparison.Ordinal);
        var to = components.IndexOf("\n    </Style>", from, StringComparison.Ordinal) + "\n    </Style>".Length;
        _ = System.IO.Packaging.PackUriHelper.UriSchemePack;
        const string theme = "pack://application:,,,/PearlPhotos.Desktop;component/Themes/";
        return (ResourceDictionary)System.Windows.Markup.XamlReader.Parse($"""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:desktop="clr-namespace:PearlPhotos.Desktop;assembly=PearlPhotos.Desktop">
                <ResourceDictionary.MergedDictionaries>
                    <ResourceDictionary Source="{theme}PearlGlassBrushes.xaml" />
                    <ResourceDictionary Source="{theme}PearlTypography.xaml" />
                </ResourceDictionary.MergedDictionaries>
                {components[from..to]}
            </ResourceDictionary>
            """);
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
