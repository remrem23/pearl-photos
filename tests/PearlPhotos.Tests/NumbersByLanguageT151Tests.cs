using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;

namespace PearlPhotos.Tests;

/// <summary>
/// T151: numbers, sizes and times on every page are written as Pearl's language writes them, from one place
/// (<see cref="PearlFormat"/>), whatever Windows' region says: "48 189", "1,5 ГБ" in Russian; "48,189",
/// "1.5 GB" in English (the time: Windows' clock, D50). Before, the left menu wrote by the language and the pages by the region.
/// </summary>
[Collection("Pearl language")]
public sealed class NumbersByLanguageT151Tests
{
    private static string Repo([System.Runtime.CompilerServices.CallerFilePath] string here = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    /// <summary>Russian's group separator, a no-break space ("48 189").</summary>
    private static readonly string RussianGroup = PearlLanguage.Russian.NumberFormat.NumberGroupSeparator;

    /// <summary>Runs with Windows' region the other way round from the language, as on the owner's computer.</summary>
    private static void InLanguage(UiLanguage language, Action check)
    {
        var region = CultureInfo.CurrentCulture;
        try
        {
            PearlLanguage.Apply(language);
            CultureInfo.CurrentCulture = language == UiLanguage.Russian ? PearlLanguage.English : PearlLanguage.Russian;
            check();
        }
        finally
        {
            CultureInfo.CurrentCulture = region;
            PearlLanguage.Apply(UiLanguage.English);
        }
    }

    [Fact]
    public void Numbers_sizes_and_times_follow_the_language_not_the_region()
    {
        var evening = new DateTime(2026, 11, 12, 21, 21, 0);
        InLanguage(UiLanguage.Russian, () =>
        {
            Assert.Equal($"48{RussianGroup}189", PearlFormat.Number(48_189));
            Assert.Equal("1,5 ГБ", PearlFormat.Size(1_610_612_736));
            Assert.Equal("512 Б", PearlFormat.Size(512));
            Assert.False(string.IsNullOrEmpty(PearlFormat.Time(evening))); // The clock: Windows' (D50), see ClockT161Tests.
            Assert.Equal($"48{RussianGroup}189", PearlNumber.Format(48_189));
            Assert.Equal("1,5 ГБ", DesktopMetadataFormatter.FormatFileSize(1_610_612_736));
            Assert.Equal("2,1 с", DesktopMetadataFormatter.FormatMotionSeconds(2_100));
            // Words with a number: the resources' {0:N0}.
            Assert.Equal($"48{RussianGroup}189", PearlText.Format("{0:N0}", 48_189));
            Assert.StartsWith($"48{RussianGroup}189 ", PearlText.Plural(Strings.Count_Photos, 48_189));
        });

        InLanguage(UiLanguage.English, () =>
        {
            Assert.Equal("48,189", PearlFormat.Number(48_189));
            Assert.Equal("1.5 GB", PearlFormat.Size(1_610_612_736));
            Assert.False(string.IsNullOrEmpty(PearlFormat.Time(evening))); // The clock: Windows' (D50), see ClockT161Tests.
            Assert.Equal("48,189", PearlNumber.Format(48_189));
            Assert.Equal("2.1 s", DesktopMetadataFormatter.FormatMotionSeconds(2_100));
            Assert.Equal("48,189", PearlText.Format("{0:N0}", 48_189));
            Assert.StartsWith("48,189 ", PearlText.Plural(Strings.Count_Photos, 48_189));
        });
    }

    [Fact]
    public void No_page_writes_a_number_or_a_time_by_the_region()
    {
        // The pages' code and the health page's words: no number or time by Windows' region, no {0:N0} in a binding.
        var roots = new[] { Path.Combine(Repo(), "src", "PearlPhotos.Desktop", "ViewModels"), Path.Combine(Repo(), "src", "PearlPhotos.Import", "Health") };
        var byRegion = new Regex(@"ToString\(""[NFtgdG][0-9]?"", (System\.Globalization\.)?CultureInfo\.CurrentCulture\)|\.ToString\(""N0""\)");
        foreach (var file in roots.SelectMany(root => Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)))
        {
            var code = File.ReadAllText(file);
            Assert.False(byRegion.IsMatch(code), $"{Path.GetFileName(file)}: {byRegion.Match(code).Value}");
        }

        foreach (var file in Directory.EnumerateFiles(Path.Combine(Repo(), "src", "PearlPhotos.Desktop"), "*.xaml", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain("StringFormat={}{0:N0}", File.ReadAllText(file), StringComparison.Ordinal);
        }

        // PearlText writes in the language's culture, the elements take it at start, after the language.
        Assert.Contains("string.Format(PearlFormat.Culture, format, values)", File.ReadAllText(Path.Combine(Repo(), "src", "PearlPhotos.Core", "Localization", "PearlText.cs")), StringComparison.Ordinal);
        var app = File.ReadAllText(Path.Combine(Repo(), "src", "PearlPhotos.Desktop", "App.xaml.cs"));
        Assert.True(app.IndexOf("PearlLanguage.Apply(language);", StringComparison.Ordinal) < app.IndexOf("RegionalSettings.Apply();", StringComparison.Ordinal));
    }

    [Fact]
    public void Home_and_Trash_write_their_numbers_in_the_language()
        => WalkthroughUiTests.RunUi(async () =>
        {
            var region = CultureInfo.CurrentCulture;
            try
            {
                PearlLanguage.Apply(UiLanguage.Russian);
                CultureInfo.CurrentCulture = PearlLanguage.English;
                await using var screen = await BackupsScreenT114Tests.Screen.CreateAsync();
                var viewModel = screen.ViewModel;
                var window = BackupsPicturesT114Tests.Show(viewModel, 1440, 900);
                try
                {
                    // The page and the library's own counts first (they come in the background), then the numbers to show.
                    viewModel.NavigateToPage(LibraryShellViewModel.TrashPage);
                    await viewModel.PageLoad;
                    await WalkthroughUiTests.SettleAsync();
                    await Task.Delay(200);
                    await WalkthroughUiTests.SettleAsync();
                    // The library's own counts can still land late (the real "2" photos): the numbers are set again until
                    // the window shows them; what is checked is how they are written.
                    var texts = new List<string>();
                    for (var attempt = 0; attempt < 20 && !texts.Contains($"48{RussianGroup}189"); attempt++)
                    {
                        viewModel.ShowLibraryCountsForCapture(48_189, 1_500, 3, 12_345);
                        await WalkthroughUiTests.SettleAsync();
                        texts = Texts(window);
                    }

                    Assert.Contains($"12{RussianGroup}345", texts);
                    Assert.DoesNotContain("12,345", texts);
                    Assert.Contains($"48{RussianGroup}189", texts);
                    Assert.DoesNotContain("48,189", texts);
                }
                finally
                {
                    window.Close();
                }
            }
            finally
            {
                CultureInfo.CurrentCulture = region;
                PearlLanguage.Apply(UiLanguage.English);
            }
        });

    private static List<string> Texts(DependencyObject root)
    {
        var found = new List<string>();
        void Walk(DependencyObject node)
        {
            for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); index++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(node, index);
                if (child is TextBlock { IsVisible: true } text)
                {
                    found.Add(text.Text);
                }

                Walk(child);
            }
        }

        Walk(root);
        return found;
    }
}
