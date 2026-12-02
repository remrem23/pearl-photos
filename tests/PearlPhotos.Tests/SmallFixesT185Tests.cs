using System.Windows;
using System.Windows.Controls;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T185: Duplicates sends similar shots to Similar photos (no more "will come later"), with a link that opens it; the
/// first run's library path loses its middle to fit its box, the drive and the last folder kept, the whole in the tooltip.
/// </summary>
[Collection("Pearl language")]
public sealed class SmallFixesT185Tests
{
    [Fact]
    public void Duplicates_points_to_Similar_photos_and_its_link_opens_it()
    {
        foreach (var language in new[] { UiLanguage.English, UiLanguage.Russian })
        {
            PearlLanguage.Apply(language);
            try
            {
                foreach (var text in new[] { Strings.Duplicates_Subtitle, Strings.Duplicates_OnlyExactNote, Strings.Duplicates_EmptyCompared, Strings.Duplicates_EmptyNoSameSize })
                {
                    Assert.DoesNotContain("будущем", text, StringComparison.Ordinal);
                    Assert.DoesNotContain("later", text, StringComparison.Ordinal);
                    Assert.DoesNotContain("не проверяются", text, StringComparison.Ordinal);
                    Assert.DoesNotContain("aren't checked", text, StringComparison.Ordinal);
                }

                Assert.Contains(language == UiLanguage.Russian ? "«Похожие снимки»" : "Similar photos", Strings.Duplicates_Subtitle, StringComparison.Ordinal);
            }
            finally
            {
                PearlLanguage.Apply(UiLanguage.English);
            }
        }

        WalkthroughUiTests.RunUi(async () =>
        {
            var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
            await new AppSettingsService(settingsFile).SaveAsync(new AppSettings { OnboardingCompleted = true, UpdateCheckConsent = false });
            var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settingsFile));
            var window = BackupsPicturesT114Tests.Show(viewModel, 1440, 960);
            try
            {
                await WalkthroughUiTests.SettleAsync();
                var link = WalkthroughUiTests.FindAll<Button>(window).First(button => button.Name == "DuplicatesSimilarLink");
                Assert.Same(viewModel.NavigateCommand, link.Command);
                Assert.Equal(LibraryShellViewModel.SimilarPage, link.CommandParameter);
                Assert.Equal(Strings.Similar_Nav, WalkthroughUiTests.FindAll<TextBlock>(link).Single().Text);
                // The note and its link sit together under the list.
                var note = (FrameworkElement)VisualParentNamed(link, "DuplicatesOnlyExactNote")!;
                Assert.Contains(Strings.Duplicates_OnlyExactNote, WalkthroughUiTests.FindAll<TextBlock>(note).Select(text => text.Text));
            }
            finally
            {
                window.Close();
                await viewModel.ShutdownAsync();
            }
        });
    }

    [Fact]
    public void A_long_library_path_loses_its_middle_and_keeps_the_drive_and_the_last_folder()
    {
        WalkthroughUiTests.RunUi(() =>
        {
            const string path = @"G:\PearlPhotos-iPhoneTests\t185\work\Семейный архив 2003–2026\Отсканированные альбомы\Pearl Library";
            var text = new PathText { FontSize = 14, Path = path };
            Fit(text, 260);
            Assert.Contains("…", text.Text, StringComparison.Ordinal);
            Assert.StartsWith(@"G:\", text.Text, StringComparison.Ordinal);
            Assert.EndsWith(@"\Pearl Library", text.Text, StringComparison.Ordinal);
            Assert.Equal(path, text.ToolTip);
            Assert.True(Width(text) <= 260, $"\"{text.Text}\" is {Width(text):0} px");

            // Room for the whole: the whole, no tooltip.
            Fit(text, 2000);
            Assert.Equal(path, text.Text);
            Assert.Null(text.ToolTip);

            // A short path never changes.
            text.Path = @"D:\Pearl Library";
            Fit(text, 260);
            Assert.Equal(@"D:\Pearl Library", text.Text);
            return Task.CompletedTask;
        });

        // The first run's box shows it so when the box is not being typed in.
        var main = File.ReadAllText(Path.Combine(WalkthroughUiTests.RepositoryRoot(), "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        var template = main[main.IndexOf("<DataTemplate x:Key=\"SetupLibraryFolderTemplate\">", StringComparison.Ordinal)..];
        template = template[..template.IndexOf("</DataTemplate>", StringComparison.Ordinal)];
        Assert.Contains("<desktop:PathText x:Name=\"LibraryPathShort\" Path=\"{Binding OnboardingLibraryPath}\"", template, StringComparison.Ordinal);
        Assert.Contains("<Trigger SourceName=\"LibraryPathBox\" Property=\"IsKeyboardFocusWithin\" Value=\"False\">", template, StringComparison.Ordinal);
    }

    private static void Fit(PathText text, double width)
    {
        text.Measure(new Size(width, 40));
        text.Arrange(new Rect(0, 0, width, 40));
        text.UpdateLayout();
    }

    private static double Width(PathText text)
        => new System.Windows.Media.FormattedText(
            text.Text,
            System.Globalization.CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new System.Windows.Media.Typeface(text.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            text.FontSize,
            System.Windows.Media.Brushes.Black,
            1.0).WidthIncludingTrailingWhitespace;

    private static DependencyObject? VisualParentNamed(DependencyObject child, string name)
    {
        for (var node = System.Windows.Media.VisualTreeHelper.GetParent(child); node is not null; node = System.Windows.Media.VisualTreeHelper.GetParent(node))
        {
            if (node is FrameworkElement { Name: var found } && found == name)
            {
                return node;
            }
        }

        return null;
    }
}
