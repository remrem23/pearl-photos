using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;
using PearlPhotos.Desktop;

namespace PearlPhotos.Tests;

/// <summary>
/// The import pages' progress bar (T32a): the fill follows the value (gliding there when motion is allowed), the shimmer
/// runs only while the bar is on screen and motion is allowed, and reduced motion shows values at once without shimmer.
/// </summary>
[Collection("WPF design captures")]
[Trait("Category", "Slow")]
public sealed class PearlProgressTests
{
    [Fact]
    public void The_shimmer_runs_on_screen_and_stops_off_screen_or_with_reduced_motion()
    {
        RunOnSta(() =>
        {
            var previous = PearlProgress.MotionAllowed;
            try
            {
                PearlProgress.MotionAllowed = () => true;
                var (window, progress) = Show(value: 0.4);
                Assert.True(progress.IsShimmering);
                Pump(TimeSpan.FromMilliseconds(500));
                Assert.Equal(0.4, progress.ShownFill, 2);

                progress.Visibility = Visibility.Collapsed;
                Pump(TimeSpan.FromMilliseconds(50));
                Assert.False(progress.IsShimmering);
                progress.Visibility = Visibility.Visible;
                Pump(TimeSpan.FromMilliseconds(100));
                Assert.True(progress.IsShimmering);

                // Done: nothing left to shimmer over.
                progress.Value = 1;
                Pump(TimeSpan.FromMilliseconds(500));
                Assert.False(progress.IsShimmering);
                window.Close();

                // Reduced motion: no shimmer, and a new value is shown at once.
                PearlProgress.MotionAllowed = () => false;
                (window, progress) = Show(value: 0.25);
                Assert.False(progress.IsShimmering);
                progress.Value = 0.75;
                Assert.Equal(0.75, progress.ShownFill, 3);
                progress.IsIndeterminate = true;
                Assert.False(progress.IsShimmering);
                Assert.Equal(0, progress.ShownFill, 3);
                window.Close();
            }
            finally
            {
                PearlProgress.MotionAllowed = previous;
            }
        });
    }

    [Fact]
    public void A_held_bar_stays_where_it_is_and_nothing_moves_on_it()
    {
        RunOnSta(() =>
        {
            var previous = PearlProgress.MotionAllowed;
            try
            {
                PearlProgress.MotionAllowed = () => true;
                var (window, progress) = Show(value: 0.77);
                Pump(TimeSpan.FromMilliseconds(500));
                Assert.True(progress.IsShimmering);

                // T73d: the iPhone locked: the fill stays, the shimmer rests; unlocked, it goes on.
                progress.IsHeld = true;
                Assert.False(progress.IsShimmering);
                Assert.Equal(0.77, progress.ShownFill, 2);

                // T80: with no figures yet, the empty bar itself is in the warning colour, not the plain track's.
                var track = (System.Windows.Controls.Border)progress.Template.FindName("PART_Track", progress);
                Assert.Same(progress.FindResource("PearlWarningChipBorderBrush"), track.Background);
                progress.IsHeld = false;
                Assert.Same(progress.FindResource("PearlProgressTrackBrush"), track.Background);
                Assert.True(progress.IsShimmering);
                window.Close();
            }
            finally
            {
                PearlProgress.MotionAllowed = previous;
            }
        });
    }

    [Fact]
    public void An_unknown_amount_fills_nothing_and_a_segment_travels_along_the_track()
    {
        RunOnSta(() =>
        {
            var previous = PearlProgress.MotionAllowed;
            try
            {
                PearlProgress.MotionAllowed = () => true;
                // T55 (I7): a scan's bar never looks done; the moving segment says work goes on.
                var (window, progress) = Show(value: 0, indeterminate: true);
                Assert.True(progress.IsShimmering);
                Assert.Equal(0, progress.ShownFill, 3);
                var segment = Assert.IsAssignableFrom<System.Windows.Shapes.Rectangle>(progress.Template.FindName("PART_Shimmer", progress));
                Assert.Equal(Visibility.Visible, segment.Visibility);
                Assert.True(segment.Width < progress.ActualWidth / 2);
                window.Close();
            }
            finally
            {
                PearlProgress.MotionAllowed = previous;
            }
        });
    }

    [Fact]
    public void A_running_bar_s_segment_really_moves_along_the_track()
    {
        RunOnSta(() =>
        {
            var previous = PearlProgress.MotionAllowed;
            try
            {
                PearlProgress.MotionAllowed = () => true;
                var (window, progress) = Show(value: 0, indeterminate: true);
                var segment = (System.Windows.Shapes.Rectangle)progress.Template.FindName("PART_Shimmer", progress);
                var offset = Assert.IsType<System.Windows.Media.TranslateTransform>(segment.RenderTransform);
                var places = new HashSet<int>();
                for (var look = 0; look < 16; look++)
                {
                    Pump(TimeSpan.FromMilliseconds(200));
                    places.Add((int)offset.X / 20);
                }

                window.Close();
                Assert.True(places.Count >= 3, $"The segment was seen at {places.Count} places.");
                Assert.Contains(places, place => place * 20 is >= 0 and < 400);
            }
            finally
            {
                PearlProgress.MotionAllowed = previous;
            }
        });
    }

    private static (Window Window, PearlProgress Progress) Show(double value, bool indeterminate = false)
    {
        var progress = new PearlProgress { Value = value, IsIndeterminate = indeterminate, Width = 400 };
        var window = new Window
        {
            Width = 500,
            Height = 120,
            Left = -20_000,
            Top = -20_000,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStyle = WindowStyle.None,
            Content = new Grid { Children = { progress } }
        };
        window.Resources.MergedDictionaries.Add(LoadThemes());
        window.Show();
        Pump(TimeSpan.FromMilliseconds(100));
        return (window, progress);
    }

    /// <summary>The bar's style from Themes/PearlComponents.xaml itself, with the theme brushes (no Application needed).</summary>
    internal static ResourceDictionary LoadThemes()
    {
        var components = SourceText.Read(Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop", "Themes", "PearlComponents.xaml"));
        var start = components.IndexOf("<Style TargetType=\"{x:Type desktop:PearlProgress}\">", StringComparison.Ordinal);
        var end = components.IndexOf("</Style>", start, StringComparison.Ordinal) + "</Style>".Length;
        _ = System.IO.Packaging.PackUriHelper.UriSchemePack;
        const string theme = "pack://application:,,,/PearlPhotos.Desktop;component/Themes/";
        return (ResourceDictionary)XamlReader.Parse($"""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:desktop="clr-namespace:PearlPhotos.Desktop;assembly=PearlPhotos.Desktop">
                <ResourceDictionary.MergedDictionaries>
                    <ResourceDictionary Source="{theme}PearlGlassBrushes.xaml" />
                </ResourceDictionary.MergedDictionaries>
                {components[start..end]}
            </ResourceDictionary>
            """);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PearlPhotos.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }

    internal static void Pump(TimeSpan duration)
    {
        var until = DateTime.UtcNow + duration;
        do
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Thread.Sleep(10);
        }
        while (DateTime.UtcNow < until);
    }

    internal static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }
}
