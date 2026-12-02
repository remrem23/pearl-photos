using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Desktop.Views;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T169 (the owner, Beta 7): the ring around the chosen shot in the strip sits evenly around the photo: the same gap on
/// all four sides at Windows' 100 %, 125 % and 150 %, the photo neither moves nor changes its size when chosen or kept, and
/// the "keep" circle stands in the same place on every tile. The same look at "you're removing N" and at "Compare two".
/// The screen is laid out at each scale (its own DPI), measured in screen pixels. Pictures: PEARL_T169_SHOTS.
/// </summary>
[Collection("Pearl language")]
public sealed class SimilarSelectionRingT169Tests
{
    private static readonly string Pictures = Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests", "similar-pictures");

    private static readonly double[] Scales = [1.0, 1.25, 1.5];

    /// <summary>A rectangle in the screen's pixels (the layout's units times the scale).</summary>
    private static Rect Pixels(FrameworkElement element, Visual root, double scale)
    {
        var bounds = element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));
        return new Rect(bounds.X * scale, bounds.Y * scale, bounds.Width * scale, bounds.Height * scale);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T found)
            {
                yield return found;
            }

            foreach (var deeper in Descendants<T>(child))
            {
                yield return deeper;
            }
        }
    }

    /// <summary>The photo of a tile: the border its picture is painted on.</summary>
    private static Border Photo(DependencyObject tile)
        => Descendants<Border>(tile).First(border => border.Background is ImageBrush);

    private sealed record Host(Border Root, SimilarPhotosView View, SimilarPhotosViewModel Screen, double Scale) : IDisposable
    {
        public async Task SettleAsync()
        {
            for (var pass = 0; pass < 4; pass++)
            {
                // Tiles made from a template after the scale was set take the machine's own scale (outside a window
                // nothing tells them): the scale is set on the whole tree again, by way of another one, and laid out anew.
                VisualTreeHelper.SetRootDpi(Root, new DpiScale(Scale + 0.25, Scale + 0.25));
                VisualTreeHelper.SetRootDpi(Root, new DpiScale(Scale, Scale));
                foreach (var element in Descendants<UIElement>(Root))
                {
                    element.InvalidateMeasure();
                    element.InvalidateArrange();
                }

                Root.Measure(new Size(Root.Width, Root.Height));
                Root.Arrange(new Rect(0, 0, Root.Width, Root.Height));
                Root.UpdateLayout();
                await WalkthroughUiTests.SettleAsync();
            }
        }

        public void Dispose() => Root.Child = null;
    }

    private static async Task<Host> ShowAsync(double scale, double width = 1280, double height = 720)
    {
        var search = FakeSimilarService.Mock(Pictures);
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
        var view = new SimilarPhotosView { DataContext = screen };
        var root = new Border { Width = width, Height = height, Child = view };
        root.SetResourceReference(Border.BackgroundProperty, "WindowBackgroundBrush");
        VisualTreeHelper.SetRootDpi(root, new DpiScale(scale, scale));
        var host = new Host(root, view, screen, scale);
        await host.SettleAsync();
        // The screen really is laid out at this scale (its pixels are what the ring is measured in).
        var ring = Descendants<Border>(view).First(border => border.Name == "Ring");
        Assert.True(Math.Abs(VisualTreeHelper.GetDpi(root).DpiScaleX - scale) < 0.001 && Math.Abs(VisualTreeHelper.GetDpi(ring).DpiScaleX - scale) < 0.001,
            $"laid out at {scale}: the root at {VisualTreeHelper.GetDpi(root).DpiScaleX}, the view at {VisualTreeHelper.GetDpi(view).DpiScaleX}, a ring at {VisualTreeHelper.GetDpi(ring).DpiScaleX}");
        return host;
    }

    private static List<Grid> Tiles(Host host)
        => Descendants<Grid>((ScrollViewer)host.View.FindName("SimilarStrip")).Where(grid => grid.Name == "Tile").ToList();

    /// <summary>The ring's inner edge to the photo's edge, left, top, right, bottom (screen pixels).</summary>
    private static double[] Gaps(Border ring, Border photo, Visual root, double scale)
    {
        var outer = Pixels(ring, root, scale);
        var thickness = ring.BorderThickness.Left * scale;
        var picture = Pixels(photo, root, scale);
        return
        [
            picture.Left - (outer.Left + thickness),
            picture.Top - (outer.Top + thickness),
            outer.Right - thickness - picture.Right,
            outer.Bottom - thickness - picture.Bottom
        ];
    }

    /// <summary>The same place and size on screen (to half a pixel: the sums carry tiny remainders).</summary>
    private static void AssertSame(Rect expected, Rect actual, string what)
        => Assert.True(Math.Abs(expected.X - actual.X) <= 0.5 && Math.Abs(expected.Y - actual.Y) <= 0.5
                       && Math.Abs(expected.Width - actual.Width) <= 0.5 && Math.Abs(expected.Height - actual.Height) <= 0.5,
            $"{what}: {expected} vs {actual}");

    private static void AssertEven(double[] gaps, string what)
        => Assert.True(gaps.Max() - gaps.Min() <= 1.0 && gaps.Min() > 0,
            $"{what}: left {gaps[0]:0.##}, top {gaps[1]:0.##}, right {gaps[2]:0.##}, bottom {gaps[3]:0.##} px");

    [Fact]
    public void The_chosen_shots_ring_has_the_same_gap_on_every_side_and_nothing_jumps_at_every_scale()
        => WalkthroughUiTests.RunUi(async () =>
        {
            foreach (var scale in Scales)
            {
                using var host = await ShowAsync(scale);
                var screen = host.Screen;
                var tiles = Tiles(host);
                Assert.True(tiles.Count >= 4, "the strip has its tiles");
                var chosen = tiles.Single(tile => ((SimilarFrameViewModel)tile.DataContext).IsCurrent);
                var other = tiles.First(tile => !((SimilarFrameViewModel)tile.DataContext).IsCurrent);

                // The purple ring around the chosen shot: the same gap on all four sides, and not cut by the strip's edge.
                var ring = (Border)chosen.FindName("Ring");
                var strip = Pixels((FrameworkElement)host.View.FindName("SimilarStrip"), host.Root, scale);
                var ringPixels = Pixels(ring, host.Root, scale);
                Assert.True(ringPixels.Left >= strip.Left && ringPixels.Top >= strip.Top, $"the first shot's ring is whole at {scale:P0}");
                AssertEven(Gaps(ring, Photo(chosen), host.Root, scale), $"chosen at {scale:P0}");
                // Its corners follow the photo's: the ring's inner radius is the photo's plus the gap (the gap measured
                // on screen, rounded to its pixels: within half a pixel).
                var photoRadius = Photo(chosen).CornerRadius.TopLeft;
                var gap = Gaps(ring, Photo(chosen), host.Root, scale)[0] / scale;
                var inner = ring.CornerRadius.TopLeft - ring.BorderThickness.Left;
                Assert.True(Math.Abs(photoRadius + gap - inner) <= 0.5, $"the ring's corners at {scale:P0}: photo {photoRadius} + gap {gap:0.##} vs {inner}");

                // The photo has the same size on every tile and stays put when chosen and when kept.
                var before = Pixels(Photo(other), host.Root, scale);
                var chosenPhoto = Pixels(Photo(chosen), host.Root, scale);
                Assert.Equal(before.Width, chosenPhoto.Width, 1);
                Assert.Equal(before.Height, chosenPhoto.Height, 1);
                var otherFrame = (SimilarFrameViewModel)other.DataContext;
                screen.ShowFrameCommand.Execute(otherFrame);
                screen.HandleKey(Key.Space, control: false);
                await host.SettleAsync();
                Assert.True(otherFrame.IsKept && otherFrame.IsCurrent);
                var after = Pixels(Photo(other), host.Root, scale);
                AssertSame(before, after, $"the photo when chosen and kept at {scale:P0}");

                // Chosen and kept: the purple ring and the green one, both even around the photo.
                AssertEven(Gaps((Border)other.FindName("Ring"), Photo(other), host.Root, scale), $"chosen and kept at {scale:P0}");
                var green = Descendants<Border>(other).First(border => border.Name == "Frame");
                AssertEven(Gaps(green, Photo(other), host.Root, scale).Select(side => side + 1).ToArray(), $"kept (green) at {scale:P0}");

                // The keep circle: the same place against the photo on a chosen tile and on one that isn't.
                var notChosen = tiles.First(tile => !((SimilarFrameViewModel)tile.DataContext).IsCurrent);
                Rect CircleOnPhoto(Grid tile)
                {
                    var circle = Pixels((FrameworkElement)tile.FindName("Keep"), host.Root, scale);
                    var photo = Pixels(Photo(tile), host.Root, scale);
                    circle.Offset(-photo.Left, -photo.Top);
                    return circle;
                }

                AssertSame(CircleOnPhoto(notChosen), CircleOnPhoto(other), $"the keep circle at {scale:P0}");
                var circleOnPhoto = CircleOnPhoto(other);
                var otherPhoto = Pixels(Photo(other), host.Root, scale);
                Assert.True(circleOnPhoto.Right <= otherPhoto.Width && circleOnPhoto.Top >= 0, $"the circle is on the photo at {scale:P0}");
            }
        });

    [Fact]
    public void Comparing_two_the_panes_are_the_same_size_and_removing_tiles_frame_their_photo_evenly()
        => WalkthroughUiTests.RunUi(async () =>
        {
            foreach (var scale in Scales)
            {
                using var host = await ShowAsync(scale);
                var screen = host.Screen;
                screen.HandleKey(Key.C, control: false);
                await host.SettleAsync();
                var left = Pixels((FrameworkElement)host.View.FindName("LeftPane"), host.Root, scale);
                var right = Pixels((FrameworkElement)host.View.FindName("RightPane"), host.Root, scale);
                Assert.True(Math.Abs(left.Width - right.Width) <= 1, $"compare two at {scale:P0}: left {left.Width:0.##}, right {right.Width:0.##} px");
                Assert.Equal(left.Height, right.Height, 1);
                var stage = Pixels((FrameworkElement)host.View.FindName("SimilarStage"), host.Root, scale);
                Assert.True(Math.Abs((left.Left - stage.Left) - (stage.Right - right.Right)) <= 1, $"the panes sit evenly in the stage at {scale:P0}");
                screen.HandleKey(Key.C, control: false);

                // "You're removing N": every tile's photo evenly inside its frame (and its green ring when given back).
                screen.HandleKey(Key.Space, control: false);
                screen.HandleKey(Key.Enter, control: false);
                while (screen.IsGroup)
                {
                    screen.SkipGroupCommand.Execute(null);
                }

                Assert.True(screen.IsRemoving);
                await host.SettleAsync();
                var tiles = Descendants<Button>((FrameworkElement)host.View.FindName("SimilarRemovalTiles")).ToList();
                Assert.NotEmpty(tiles);
                screen.ToggleReturnCommand.Execute(screen.RemovalTiles[0]);
                await host.SettleAsync();
                foreach (var tile in tiles.Take(4))
                {
                    var frame = Descendants<Border>(tile).First(border => border.Name == "Frame");
                    var photo = Descendants<Border>(tile).First(border => border.Name == "Picture");
                    AssertEven(Gaps(frame, photo, host.Root, scale).Select(side => side + 1).ToArray(), $"removing tile at {scale:P0}");
                }
            }
        });

    // Pictures for the owner (only when PEARL_T169_SHOTS names a folder): the strip, large, at 100 % and 150 % ------------

    [Fact]
    [Trait("Category", "Slow")]
    public void Pictures_of_the_strip_large_at_100_and_150()
    {
        if (Environment.GetEnvironmentVariable("PEARL_T169_SHOTS") is not { Length: > 0 } folder)
        {
            return;
        }

        var tag = Environment.GetEnvironmentVariable("PEARL_T169_TAG") is { Length: > 0 } given ? given : "after";
        WalkthroughUiTests.RunUi(async () =>
        {
            Directory.CreateDirectory(folder);
            try
            {
                PearlLanguage.Apply(UiLanguage.Russian);
                foreach (var scale in new[] { 1.0, 1.5 })
                {
                    using var host = await ShowAsync(scale);
                    // The second shot chosen; the fourth kept (the green ring), the third chosen and kept below.
                    host.Screen.ShowFrameCommand.Execute(host.Screen.CurrentGroup!.Frames[3]);
                    host.Screen.HandleKey(Key.Space, control: false);
                    host.Screen.ShowFrameCommand.Execute(host.Screen.CurrentGroup.Frames[1]);
                    for (var wait = 0; wait < 20; wait++)
                    {
                        await Task.Delay(100);
                        await host.SettleAsync();
                    }

                    var width = (int)Math.Round(host.Root.Width * scale);
                    var height = (int)Math.Round(host.Root.Height * scale);
                    var bitmap = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                    bitmap.Render(host.Root);
                    var strip = Pixels((FrameworkElement)host.View.FindName("SimilarStrip"), host.Root, scale);
                    var tiles = Tiles(host);
                    var last = Pixels(tiles[4], host.Root, scale);
                    var crop = new Int32Rect((int)Math.Max(0, strip.Left - 4 * scale), (int)strip.Top, (int)(last.Right - strip.Left + 12 * scale), (int)strip.Height);
                    var cropped = new CroppedBitmap(bitmap, crop);

                    // Large: every screen pixel drawn as a block of pixels, not smoothed.
                    var zoom = scale == 1.0 ? 4 : 3;
                    var visual = new DrawingVisual();
                    RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
                    using (var drawing = visual.RenderOpen())
                    {
                        drawing.DrawImage(cropped, new Rect(0, 0, crop.Width * zoom, crop.Height * zoom));
                    }

                    var large = new RenderTargetBitmap(crop.Width * zoom, crop.Height * zoom, 96, 96, PixelFormats.Pbgra32);
                    large.Render(visual);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(large));
                    await using var file = File.Create(Path.Combine(folder, $"strip-{tag}-{scale * 100:0}.png"));
                    encoder.Save(file);
                }
            }
            finally
            {
                PearlLanguage.Apply(UiLanguage.English);
            }
        }, TimeSpan.FromMinutes(3));
    }
}
