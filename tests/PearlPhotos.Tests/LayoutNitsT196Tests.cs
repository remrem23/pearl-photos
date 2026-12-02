using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Desktop.Views;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T196 (after T190's pictures): two small things of the layout. Similar photos' strip: a tile's tags ("copy of shot 3",
/// the heart, "album") never run under the "keep" circle, in either language, at any window size; a tag too long ends in
/// "…" and the tile's tooltip says it whole. The sidebar card: "Свободно 357 ГБ на G:" is one line in Russian and
/// English at 1280 × 720 and 1920 × 1080; a long drive name (a network folder) moves to the next line whole, with its
/// word ("на \\NAS\Фото"), never "G:" alone.
/// </summary>
[Collection("Pearl language")]
public sealed class LayoutNitsT196Tests
{
    private const long GiB = 1L << 30;

    private static readonly string Pictures = Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests", "similar-pictures");

    [Theory]
    [InlineData(UiLanguage.Russian)]
    [InlineData(UiLanguage.English)]
    public void The_cards_size_has_at_most_three_digits_and_the_line_parts_only_between_the_size_and_the_drive(UiLanguage language)
    {
        try
        {
            PearlLanguage.Apply(language);
            var ru = language == UiLanguage.Russian;
            string Glued(string text) => text.Replace(' ', '\u00A0');
            // Whole from 100 up, a decimal below, the next unit from 1000 (as Explorer writes it); never four digits.
            Assert.Equal(Glued(ru ? "357 ГБ" : "357 GB"), PearlFormat.ShortSize(357 * GiB + 400L * 1024 * 1024));
            Assert.Equal(Glued(ru ? "99,5 ГБ" : "99.5 GB"), PearlFormat.ShortSize(99 * GiB + GiB / 2));
            Assert.Equal(Glued(ru ? "1,0 ТБ" : "1.0 TB"), PearlFormat.ShortSize(1023 * GiB + 900L * 1024 * 1024));
            Assert.Equal(Glued(ru ? "1,0 ТБ" : "1.0 TB"), PearlFormat.ShortSize(999 * GiB + 800L * 1024 * 1024));
            Assert.Equal(Glued(ru ? "7,0 ТБ" : "7.0 TB"), PearlFormat.ShortSize(7 * 1024 * GiB));
            // The long form elsewhere (Settings, Health) is as it was.
            Assert.Equal(ru ? "1 023,9 ГБ" : "1,023.9 GB", PearlFormat.Size(1023 * GiB + 900L * 1024 * 1024).Replace('\u00A0', ' '));

            // The size and the drive with its word glued: the only place to part is between them.
            Assert.Equal(ru ? "Свободно 357\u00A0ГБ на\u00A0G:" : "357\u00A0GB free on\u00A0G:", LibraryShellViewModel.FreeOnDriveLine(357 * GiB, "G:"));
            Assert.Equal(ru ? "Свободно 357\u00A0ГБ на\u00A0\\\\NAS\\Фото" : "357\u00A0GB free on\u00A0\\\\NAS\\Фото", LibraryShellViewModel.FreeOnDriveLine(357 * GiB, @"\\NAS\Фото"));
        }
        finally
        {
            PearlLanguage.Apply(UiLanguage.English);
        }
    }

    [Theory]
    [InlineData(UiLanguage.Russian, 1920, 1080)]
    [InlineData(UiLanguage.Russian, 1280, 720)]
    [InlineData(UiLanguage.English, 1920, 1080)]
    [InlineData(UiLanguage.English, 1280, 720)]
    public void The_cards_free_space_is_one_line_and_a_long_drive_name_moves_down_whole(UiLanguage language, int width, int height)
    {
        WalkthroughUiTests.RunUi(async () =>
        {
            PearlLanguage.Apply(language);
            var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
            LibraryShellViewModel? viewModel = null;
            Window? window = null;
            try
            {
                var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
                await new AppSettingsService(settingsFile).SaveAsync(new AppSettings { OnboardingCompleted = true, UpdateCheckConsent = false });
                viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settingsFile)) { ReadDriveSpace = _ => (999 * GiB, 2000 * GiB) };
                window = BackupsPicturesT114Tests.Show(viewModel, width, height);
                await viewModel.StartAsync(null);
                await viewModel.OpenLibraryAsync(paths.Root);
                await viewModel.RefreshPhotosDriveAsync();
                await Settle();

                // The card's own line, "Свободно 999 ГБ на G:" (the widest size it can have), is one line.
                var label = (TextBlock)window.FindName("SidebarLibraryStatusLabel");
                Assert.False(viewModel.Activity.HasActivity);
                Assert.Equal(viewModel.LibraryStorageUsageText, label.Text);
                Assert.True(label.ActualHeight < label.LineHeight * 1.5, $"{language} {width}×{height}: \"{label.Text}\" takes {label.ActualHeight:0} px in {label.ActualWidth:0} px");

                // Every drive letter fits with the widest size ("W:", "M:" are the widest letters).
                foreach (var drive in new[] { "W:", "M:", "D:" })
                {
                    var line = LibraryShellViewModel.FreeOnDriveLine(999 * GiB, drive);
                    Assert.True(Needs(label, line) <= label.ActualWidth + 0.5, $"{language} {width}×{height}: \"{line}\" needs {Needs(label, line):0.0} of {label.ActualWidth:0.0} px");
                }

                // A network folder's long name: two lines, the size on the first, the name with its word on the second.
                var network = LibraryShellViewModel.FreeOnDriveLine(357 * GiB, @"\\FAMILY-NAS\Фото");
                var wrapped = new TextBlock { Text = network, Style = label.Style, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, Width = label.ActualWidth };
                wrapped.Measure(new Size(label.ActualWidth, double.PositiveInfinity));
                Assert.InRange(wrapped.DesiredSize.Height, label.LineHeight * 1.5, label.LineHeight * 2.5);
                var cut = network.LastIndexOf(' ');
                Assert.True(Needs(label, network[(cut + 1)..]) <= label.ActualWidth, $"\"{network[(cut + 1)..]}\" fits a line of its own");
                Assert.True(Needs(label, network[..cut]) <= label.ActualWidth, $"\"{network[..cut]}\" fits the first line");
                Assert.DoesNotContain(' ', network[(cut + 1)..]);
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
                TestLibraryFactory.DeleteTempLibrary(paths.Root);
            }
        }, TimeSpan.FromMinutes(2));
    }

    [Theory]
    [InlineData(UiLanguage.Russian)]
    [InlineData(UiLanguage.English)]
    public void A_tiles_tags_never_run_under_the_keep_circle_and_a_long_one_ends_in_an_ellipsis(UiLanguage language)
    {
        WalkthroughUiTests.RunUi(async () =>
        {
            try
            {
                PearlLanguage.Apply(language);
                // The copy of shot 3 alone (its tag on the top row), then a favorite in an album too (the tag below).
                foreach (var flagged in new[] { false, true })
                {
                    foreach (var (width, height) in new[] { (1280.0, 720.0), (1920.0, 1080.0), (900.0, 640.0) })
                    {
                        var (root, screen) = await ShowAsync(flagged, width, height);
                        var tile = Tiles(root).Single(grid => ((SimilarFrameViewModel)grid.DataContext).IsCopyOf);
                        var frame = (SimilarFrameViewModel)tile.DataContext;
                        Assert.Equal(flagged, frame.IsFavorite && frame.HasAlbum);
                        var what = $"{language}, {(flagged ? "favorite in an album" : "alone")}, {width}×{height}";
                        AssertClearOfTheCircle(tile, what);

                        // The tag is whole here; the tile's tooltip begins with it.
                        var text = (TextBlock)tile.FindName("CopyOfTagText");
                        Assert.True(Needs(text, text.Text) <= text.ActualWidth + 0.5, $"{what}: \"{text.Text}\" needs {Needs(text, text.Text):0} of {text.ActualWidth:0} px");
                        Assert.StartsWith(frame.CopyOfText + " · ", frame.Tip, StringComparison.Ordinal);

                        // A much longer tag (another language, a big number): cut with "…", still clear of the circle.
                        text.Text = frame.CopyOfText + " " + frame.CopyOfText + " 1 234 567";
                        await Settle(root);
                        Assert.True(Needs(text, text.Text) > text.ActualWidth + 0.5, $"{what}: the long tag is cut");
                        Assert.Equal(TextTrimming.CharacterEllipsis, text.TextTrimming);
                        AssertClearOfTheCircle(tile, what + ", long tag");
                        root.Child = null;
                        GC.KeepAlive(screen);
                    }
                }
            }
            finally
            {
                PearlLanguage.Apply(UiLanguage.English);
            }
        }, TimeSpan.FromMinutes(2));
    }

    private static void AssertClearOfTheCircle(Grid tile, string what)
    {
        var circle = Bounds((FrameworkElement)tile.FindName("Keep"), tile);
        var size = Bounds((FrameworkElement)tile.FindName("StripLabelPill"), tile);
        var whole = new Rect(tile.RenderSize);
        foreach (var name in new[] { "FavoriteTag", "AlbumTag", "CopyOfTag" })
        {
            var tag = (FrameworkElement)tile.FindName(name);
            if (!tag.IsVisible)
            {
                continue;
            }

            var bounds = Bounds(tag, tile);
            var under = Rect.Intersect(bounds, circle);
            Assert.True(under.IsEmpty || under.Width * under.Height < 0.5, $"{what}: {name} {bounds} runs under the circle {circle}");
            var onSize = Rect.Intersect(bounds, size);
            Assert.True(onSize.IsEmpty || onSize.Width * onSize.Height < 0.5, $"{what}: {name} {bounds} runs over the size {size}");
            Assert.True(whole.Contains(bounds), $"{what}: {name} {bounds} stays on the tile {whole}");
        }
    }

    private static async Task<(Border Root, SimilarPhotosViewModel Screen)> ShowAsync(bool flagged, double width, double height)
    {
        var search = FakeSimilarService.Mock(Pictures);
        if (flagged)
        {
            var groups = search.Groups["2026-11"];
            var series = groups[0];
            groups[0] = series with
            {
                Frames = series.Frames.Select(frame => frame.CopyOfAssetId is null ? frame : frame with { IsFavorite = true, AlbumNames = ["Лето на даче"] }).ToList()
            };
        }

        var library = LibraryPaths.FromRoot(Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests", "similar-library"));
        var screen = new SimilarPhotosViewModel(search, () => library,
            (_, groups) =>
            {
                var trashed = groups.SelectMany(group => group.Trash).ToList();
                return Task.FromResult(new KeepAndTrashAction("a-1", DateTimeOffset.UtcNow, trashed, trashed, [], [], [], []));
            },
            (_, action) => Task.FromResult(new KeepAndTrashUndoResult(action.TrashedAssets.Count, 0, 0, [])));
        await screen.OpenAsync();
        await screen.OpenMonthAsync(screen.StartMonth);
        var root = new Border { Width = width, Height = height, Child = new SimilarPhotosView { DataContext = screen } };
        root.SetResourceReference(Border.BackgroundProperty, "WindowBackgroundBrush");
        await Settle(root);
        return (root, screen);
    }

    private static List<Grid> Tiles(Border root)
        => WalkthroughUiTests.FindAll<Grid>(root).Where(grid => grid.Name == "Tile").ToList();

    private static Rect Bounds(FrameworkElement element, Visual ancestor)
        => element.TransformToAncestor(ancestor).TransformBounds(new Rect(element.RenderSize));

    /// <summary>The width a text needs on one line in the element's font.</summary>
    private static double Needs(TextBlock like, string text)
    {
        var probe = new TextBlock { Text = text, FontFamily = like.FontFamily, FontSize = like.FontSize, FontWeight = like.FontWeight, FontStyle = like.FontStyle, FontStretch = like.FontStretch };
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return probe.DesiredSize.Width;
    }

    private static async Task Settle(Border root)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            root.Measure(new Size(root.Width, root.Height));
            root.Arrange(new Rect(0, 0, root.Width, root.Height));
            root.UpdateLayout();
            await WalkthroughUiTests.SettleAsync();
        }
    }

    private static async Task Settle()
    {
        await WalkthroughUiTests.SettleAsync();
        await Task.Delay(300);
        await WalkthroughUiTests.SettleAsync();
    }
}
