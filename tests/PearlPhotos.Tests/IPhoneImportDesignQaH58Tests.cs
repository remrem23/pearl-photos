using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Desktop.Views;

namespace PearlPhotos.Tests;

/// <summary>
/// iPhone Import's tiles, drawn from the page's own tile template and the page's own item model in Pearl Light and Pearl
/// Dark. T69: this file held a hand-made stand-in of the whole window's model from before the T58 redesign; its captures
/// no longer opened (the window asks for resources and bindings that stand-in never had). The page's design captures are
/// made from the real model by scripts/capture-design.ps1 (-Only iphone, picker, import, health).
/// </summary>
[Collection("WPF design captures")]
public sealed class IPhoneImportDesignQaH58Tests
{
    private const int TileSize = 150;
    private const int Gap = 20;

    [Fact]
    public void In_library_tiles_are_clearly_paler_than_new_ones_in_Light_and_in_Dark()
        => RunUi(async () =>
        {
            EnsureApplicationResources();
            var themes = new ThemeManager(Application.Current.Resources, new FixedSystemTheme());
            var view = new IPhoneImportView();
            var style = (Style)view.FindResource("IPhoneTileStyle");
            var picture = Picture();
            var fresh = Row("IMG_0001.JPG", IPhoneMediaPlanningStatus.New, picture);
            var inLibrary = Row("IMG_0002.JPG", IPhoneMediaPlanningStatus.LikelyExisting, picture);
            Assert.Equal(IPhoneCandidateCategory.InLibrary, inLibrary.Category);
            Assert.Equal(IPhoneCandidateCategory.New, fresh.Category);

            var tiles = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var row in new[] { fresh, inLibrary })
            {
                tiles.Children.Add(new Button { Style = style, DataContext = row, Width = TileSize, Height = TileSize, Margin = new Thickness(0, 0, Gap, 0) });
            }

            // The page's card behind the tiles, as on the page (a faded photo shows it through).
            var card = new Border { Child = tiles };
            card.SetResourceReference(Border.BackgroundProperty, "PearlPickerCardBrush");
            var window = new Window
            {
                Content = card,
                Width = 400,
                Height = 260,
                Left = -20_000,
                Top = -20_000,
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None
            };
            window.Show();
            try
            {
                foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
                {
                    themes.Apply(theme);
                    await SettleAsync();
                    var (newContrast, newColour) = Measure(window, 0);
                    var (inContrast, inColour) = Measure(window, TileSize + Gap);
                    var newBlack = Brightness(window, 0);
                    var inBlack = Brightness(window, TileSize + Gap);
                    // A paler photo has less contrast and colour, and its black is no longer black: in Pearl Light the
                    // white card shows through it. Before T69 Pearl Dark only darkened the photo (its black stayed black,
                    // 4 levels up), and it looked almost like a new one; the grey wash lifts it as Light does.
                    Assert.True(inContrast < newContrast * 0.65, $"{theme}: contrast {inContrast:0} of {newContrast:0}");
                    Assert.True(inColour < newColour * 0.65, $"{theme}: colour {inColour:0} of {newColour:0}");
                    Assert.True(inBlack - newBlack >= 25, $"{theme}: the black part only went from {newBlack:0} to {inBlack:0}");
                }
            }
            finally
            {
                window.Close();
                themes.Apply(AppTheme.Light);
            }
        });

    private static IPhoneMediaCandidateRowViewModel Row(string name, IPhoneMediaPlanningStatus planning, ImageSource picture)
        => new(new IPhoneMediaCandidate(name, "device", "iPhone", name, ".JPG", MediaType.Photo, "", planning, IPhoneMediaAccessStatus.Readable))
        {
            Thumbnail = picture
        };

    /// <summary>A photo with strong colour and contrast: red, blue, white and black quarters.</summary>
    private static BitmapSource Picture()
    {
        const int size = 120;
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                (byte R, byte G, byte B) colour = (x < size / 2, y < size / 2) switch
                {
                    (true, true) => (220, 40, 40),
                    (false, true) => (40, 60, 220),
                    (true, false) => (245, 245, 245),
                    _ => (20, 20, 25)
                };
                var index = ((y * size) + x) * 4;
                (pixels[index], pixels[index + 1], pixels[index + 2], pixels[index + 3]) = (colour.B, colour.G, colour.R, 255);
            }
        }

        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>The spread of brightness and the mean colourfulness of the tile at <paramref name="left"/> (its middle part).</summary>
    private static (double Contrast, double Colour) Measure(Window window, int left)
    {
        var content = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var stride = bitmap.PixelWidth * 4;
        var pixels = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);
        double sum = 0, squares = 0, colour = 0;
        var count = 0;
        for (var y = 40; y < TileSize - 40; y++)
        {
            for (var x = left + 40; x < left + TileSize - 40; x++)
            {
                var index = (y * stride) + (x * 4);
                var (b, g, r) = (pixels[index], pixels[index + 1], pixels[index + 2]);
                var light = (0.299 * r) + (0.587 * g) + (0.114 * b);
                sum += light;
                squares += light * light;
                colour += Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
                count++;
            }
        }

        var mean = sum / count;
        return (Math.Sqrt((squares / count) - (mean * mean)), colour / count);
    }

    /// <summary>The mean brightness of the black quarter (bottom right) of the tile at <paramref name="left"/>.</summary>
    private static double Brightness(Window window, int left)
    {
        var content = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var stride = bitmap.PixelWidth * 4;
        var pixels = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);
        double sum = 0;
        var count = 0;
        for (var y = (TileSize / 2) + 15; y < TileSize - 15; y++)
        {
            for (var x = left + (TileSize / 2) + 15; x < left + TileSize - 15; x++)
            {
                var index = (y * stride) + (x * 4);
                sum += (0.299 * pixels[index + 2]) + (0.587 * pixels[index + 1]) + (0.114 * pixels[index]);
                count++;
            }
        }

        return sum / count;
    }

    private static void RunUi(Func<Task> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var frame = new DispatcherFrame();
            _ = RunAsync().ContinueWith(_ => frame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext());
            Dispatcher.PushFrame(frame);

            async Task RunAsync()
            {
                try
                {
                    await test();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "the UI test did not finish");
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }

    private static async Task SettleAsync()
    {
        for (var pass = 0; pass < 3; pass++)
        {
            await Task.Delay(30);
            await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }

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

    private sealed class FixedSystemTheme : ISystemThemeSource
    {
        public bool AppsUseDarkTheme => false;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }
    }
}
