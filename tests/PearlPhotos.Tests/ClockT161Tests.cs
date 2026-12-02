using System.Text.RegularExpressions;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;

namespace PearlPhotos.Tests;

/// <summary>
/// T161: the time of day on Windows' clock (D50: 12 or 24 hours as the person set it; numbers stay by Pearl's language),
/// lists made once follow the language ("Все импорты" on an English page), and iPhone Import keeps its help one line
/// while the red bar says the same steps.
/// </summary>
[Collection("Pearl language")]
public sealed class ClockT161Tests
{
    private static string Repo([System.Runtime.CompilerServices.CallerFilePath] string here = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    private static readonly DateTime Evening = new(2026, 11, 12, 21, 21, 0);

    private static void WithClock(string pattern, UiLanguage language, Action check)
    {
        try
        {
            PearlFormat.ClockOverride = pattern;
            PearlLanguage.Apply(language);
            check();
        }
        finally
        {
            PearlFormat.ClockOverride = null;
            PearlLanguage.Apply(UiLanguage.English);
        }
    }

    [Theory]
    [InlineData("HH:mm", false)]
    [InlineData("H:mm", false)]
    [InlineData("h:mm tt", true)]
    [InlineData("hh:mm tt", true)]
    [InlineData("tt h:mm", true)]
    [InlineData("HH:mm 'h'", false)]
    public void Twelve_or_twenty_four_hours_is_read_from_the_pattern(string pattern, bool twelve)
        => Assert.Equal(twelve, PearlFormat.UsesTwelveHours(pattern));

    [Fact]
    public void The_time_follows_Windows_clock_in_either_language()
    {
        WithClock("HH:mm", UiLanguage.English, () =>
        {
            Assert.Equal("21:21", PearlFormat.Time(Evening));
            Assert.Equal("09:05", PearlFormat.Time(new DateTime(2026, 11, 12, 9, 5, 0)));
        });
        WithClock("HH:mm", UiLanguage.Russian, () => Assert.Equal("21:21", PearlFormat.Time(Evening)));
        WithClock("h:mm tt", UiLanguage.English, () =>
        {
            Assert.Equal("9:21 PM", PearlFormat.Time(Evening));
            Assert.True(PearlFormat.IsTwelveHourClock);
            // The date by the language, the time by the clock.
            Assert.Equal("11/12/2026 9:21 PM", PearlFormat.DateAndTime(Evening));
        });
        WithClock("h:mm tt", UiLanguage.Russian, () =>
        {
            var time = PearlFormat.Time(Evening);
            Assert.StartsWith("9:21 ", time, StringComparison.Ordinal);
            Assert.True(time.Length > "9:21 ".Length, "a 12-hour clock says which half of the day");
            Assert.Equal("12.11.2026 " + time, PearlFormat.DateAndTime(Evening));
        });
        // Numbers stay by the language whatever the clock.
        WithClock("h:mm tt", UiLanguage.Russian, () => Assert.Equal($"48{PearlLanguage.Russian.NumberFormat.NumberGroupSeparator}189", PearlFormat.Number(48_189)));
        // The pages use it: Library health's "today · 21:21", iPhone Import's "today 21:21".
        WithClock("h:mm tt", UiLanguage.English, () =>
        {
            var now = new DateTimeOffset(Evening.AddMinutes(30), TimeZoneInfo.Local.GetUtcOffset(Evening));
            Assert.EndsWith("9:21 PM", LibraryShellViewModel.FormatWhen(new DateTimeOffset(Evening, now.Offset), now), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void All_imports_and_every_list_made_once_speak_the_language_now()
    {
        try
        {
            PearlLanguage.Apply(UiLanguage.Russian);
            Assert.Equal("Все импорты", ImportSessionFilterOption.All.Label);
            PearlLanguage.Apply(UiLanguage.English);
            Assert.Equal("All imports", ImportSessionFilterOption.All.Label);
            Assert.Equal("All imports", ImportSessionFilterOption.All.DisplayName);
            Assert.Equal("All imports", ImportSessionFilterOption.All.ToString());
        }
        finally
        {
            PearlLanguage.Apply(UiLanguage.English);
        }

        // Every list made once from the resources (a static with Strings.X) reads its words again by a Key.
        var made = new Regex(@"\bstatic\b(?![^;{=]*\()[^;{=]*?\b\w+\s*(\{\s*get;\s*\})?\s*=(?!>)([^;]*);");
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Repo(), "src", "PearlPhotos.Desktop", "ViewModels"), "*.cs", SearchOption.AllDirectories))
        {
            foreach (Match match in made.Matches(File.ReadAllText(file)))
            {
                var body = match.Groups[2].Value;
                if (!body.Contains("Strings.", StringComparison.Ordinal))
                {
                    continue;
                }

                var words = Regex.Matches(body, @"new\((?:[^()]|\([^()]*\))*Strings\.\w+").Count;
                var keys = Regex.Matches(body, @"Key = nameof\(Strings\.\w+\)").Count;
                Assert.True(words == keys, $"{Path.GetFileName(file)}: {words} options from the resources, {keys} with a Key");
            }
        }
    }

    [Fact]
    public async Task The_red_bar_keeps_the_help_one_line_and_without_it_the_help_opens_as_before()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 2);
        await using var page = await IPhoneFastRescanPageTests.Page.OpenAsync(library, phone, presence: TimeSpan.Zero);
        var viewModel = page.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        Assert.False(viewModel.IsIPhoneHelpOpen);

        // Likely iCloud: the bar with its steps; the help stays one line, ready on iCloud.
        viewModel.IPhoneICloudSuspected = true;
        Assert.True(viewModel.IsIPhoneProblemBannerVisible);
        Assert.False(viewModel.IsIPhoneHelpOpen);
        Assert.True(viewModel.IPhoneHelpItems.Single(item => item.Key == IPhoneHelpItemViewModel.ICloud).IsExpanded);
        viewModel.ToggleIPhoneHelpCommand.Execute(null);
        Assert.True(viewModel.IsIPhoneHelpOpen);
        viewModel.ToggleIPhoneHelpCommand.Execute(null);

        // No bar (JPEG copies): the help opens by itself on its point, as before.
        viewModel.IPhoneICloudSuspected = false;
        Assert.False(viewModel.IsIPhoneProblemBannerVisible);
        viewModel.IPhoneJpegCopiesSuspected = true;
        Assert.True(viewModel.IsIPhoneHelpOpen);
        Assert.True(viewModel.IPhoneHelpItems.Single(item => item.Key == IPhoneHelpItemViewModel.Copies).IsExpanded);

        // The bar comes back: the help it opened by itself goes back to one line.
        viewModel.IPhoneICloudSuspected = true;
        Assert.False(viewModel.IsIPhoneHelpOpen);
    }
}
