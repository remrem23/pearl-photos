using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>Pearl in Russian (T86, D23): the resources, the forms of a number, dates and the language setting.</summary>
public sealed partial class LocalizationTests
{
    private static string LocalizationFolder => Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Core", "Localization");

    [Fact]
    public void Every_key_is_in_both_English_and_Russian()
    {
        var english = ReadResx("Strings.resx");
        var russian = ReadResx("Strings.ru.resx");

        Assert.NotEmpty(english);
        Assert.Empty(english.Keys.Except(russian.Keys).Order());
        Assert.Empty(russian.Keys.Except(english.Keys).Order());
        Assert.Empty(english.Where(entry => string.IsNullOrWhiteSpace(entry.Value)).Select(entry => entry.Key));
        Assert.Empty(russian.Where(entry => string.IsNullOrWhiteSpace(entry.Value)).Select(entry => entry.Key));
    }

    [Fact]
    public void A_Russian_text_takes_the_same_values_as_its_English_one()
    {
        var english = ReadResx("Strings.resx");
        var russian = ReadResx("Strings.ru.resx");
        var mismatched = new List<string>();
        foreach (var (key, englishText) in english)
        {
            var russianText = russian[key];
            var englishForms = englishText.Split('|');
            var russianForms = russianText.Split('|');
            // A phrase with a number: English one|other, Russian one|few|many (or one form for both, such as "фото").
            if (englishForms.Length == 2 && russianForms.Length is not (1 or 3))
            {
                mismatched.Add($"{key}: {russianForms.Length} Russian forms for 2 English ones");
                continue;
            }

            var englishValues = englishForms.SelectMany(Values).ToHashSet();
            var russianValues = russianForms.SelectMany(Values).ToHashSet();
            if (!englishValues.SetEquals(russianValues) && !RussianTakesOtherValues.Contains(key))
            {
                mismatched.Add($"{key}: English {{{string.Join(",", englishValues.Order())}}}, Russian {{{string.Join(",", russianValues.Order())}}}");
            }
        }

        Assert.Empty(mismatched);
    }

    [Fact]
    public void Every_text_formats()
    {
        foreach (var file in new[] { "Strings.resx", "Strings.ru.resx" })
        {
            foreach (var (key, text) in ReadResx(file))
            {
                var arguments = Enumerable.Range(0, 10).Select(index => (object)(index + 1)).ToArray();
                foreach (var form in text.Split('|'))
                {
                    var exception = Record.Exception(() => string.Format(CultureInfo.InvariantCulture, form, arguments));
                    Assert.True(exception is null, $"{file} {key}: {exception?.Message}");
                }
            }
        }
    }

    [Theory]
    [InlineData(1, "1 снимок")]
    [InlineData(2, "2 снимка")]
    [InlineData(5, "5 снимков")]
    [InlineData(11, "11 снимков")]
    [InlineData(12, "12 снимков")]
    [InlineData(14, "14 снимков")]
    [InlineData(21, "21 снимок")]
    [InlineData(22, "22 снимка")]
    [InlineData(25, "25 снимков")]
    [InlineData(0, "0 снимков")]
    [InlineData(101, "101 снимок")]
    [InlineData(111, "111 снимков")]
    [InlineData(112, "112 снимков")]
    [InlineData(1002, "1002 снимка")]
    public void Russian_picks_the_form_of_a_number(long count, string expected)
    {
        WithLanguage(UiLanguage.Russian, () =>
            Assert.Equal(expected, PearlText.Plural("{0} снимок|{0} снимка|{0} снимков", count)));
    }

    [Theory]
    [InlineData(1, "1 photo")]
    [InlineData(2, "2 photos")]
    [InlineData(5, "5 photos")]
    [InlineData(11, "11 photos")]
    [InlineData(21, "21 photos")]
    [InlineData(0, "0 photos")]
    public void English_picks_the_form_of_a_number(long count, string expected)
    {
        Assert.Equal(expected, PearlText.Plural("{0} photo|{0} photos", count));
    }

    [Fact]
    public void One_form_serves_every_number_and_other_values_follow_the_count()
    {
        WithLanguage(UiLanguage.Russian, () =>
        {
            Assert.Equal("22 фото", PearlText.Plural("{0} фото", 22));
            Assert.Equal("2 снимка из альбома «Лето»", PearlText.Plural("{0} снимок из альбома «{1}»|{0} снимка из альбома «{1}»|{0} снимков из альбома «{1}»", 2, "Лето"));
        });
    }

    [Fact]
    public void Dates_and_months_follow_the_language()
    {
        var day = new DateTime(2026, 11, 4);
        Assert.Equal("4 November 2026", PearlText.Date(day, "d MMMM yyyy"));
        Assert.Equal("November 2026", PearlText.MonthYear(2026, 11));
        WithLanguage(UiLanguage.Russian, () =>
        {
            Assert.Equal("4 ноября 2026", PearlText.Date(day, "d MMMM yyyy"));
            Assert.Equal("Ноябрь 2026", PearlText.MonthYear(2026, 11));
            Assert.Equal("Среда, 4 ноября", PearlText.Date(day, "dddd, d MMMM"));
        });
    }

    [Fact]
    public void The_resources_speak_the_applied_language()
    {
        Assert.Equal("Match Windows", Strings.Settings_Language_Auto);
        WithLanguage(UiLanguage.Russian, () => Assert.Equal("Как в Windows", Strings.Settings_Language_Auto));
        Assert.Equal("Match Windows", Strings.Settings_Language_Auto);
    }

    [Fact]
    public void Auto_is_Russian_only_on_a_Russian_Windows()
    {
        Assert.Equal(PearlLanguage.Russian, PearlLanguage.Resolve(UiLanguage.Auto, CultureInfo.GetCultureInfo("ru-RU")));
        Assert.Equal(PearlLanguage.English, PearlLanguage.Resolve(UiLanguage.Auto, CultureInfo.GetCultureInfo("en-US")));
        Assert.Equal(PearlLanguage.English, PearlLanguage.Resolve(UiLanguage.Auto, CultureInfo.GetCultureInfo("de-DE")));
        Assert.Equal(PearlLanguage.Russian, PearlLanguage.Resolve(UiLanguage.Russian, CultureInfo.GetCultureInfo("en-US")));
        Assert.Equal(PearlLanguage.English, PearlLanguage.Resolve(UiLanguage.English, CultureInfo.GetCultureInfo("ru-RU")));
    }

    [Fact]
    public async Task The_language_choice_is_saved_and_read_back()
    {
        using var temp = new TempFolder();
        var settingsFile = Path.Combine(temp.Path, "settings.json");
        var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settingsFile));
        await viewModel.StartAsync(null);
        Assert.True(viewModel.IsAutoUiLanguage);

        viewModel.SetUiLanguageCommand.Execute("Russian");
        await viewModel.SettingsSave;
        Assert.True(viewModel.IsRussianUiLanguage);
        Assert.True(viewModel.IsUiLanguageSaved);
        // This run speaks English: Russian comes with the next start.
        Assert.True(viewModel.IsUiLanguageRestartNeeded);
        Assert.Equal(UiLanguage.Russian, (await new AppSettingsService(settingsFile).LoadAsync()).UiLanguage);
        Assert.Contains("\"ui_language\": \"Russian\"", File.ReadAllText(settingsFile), StringComparison.Ordinal);

        var restarted = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settingsFile));
        await restarted.StartAsync(null);
        Assert.Equal(UiLanguage.Russian, restarted.SelectedUiLanguage);

        restarted.SetUiLanguageCommand.Execute("English");
        await restarted.SettingsSave;
        Assert.False(restarted.IsUiLanguageRestartNeeded);
        Assert.Equal(UiLanguage.English, (await new AppSettingsService(settingsFile).LoadAsync()).UiLanguage);
    }

    [Fact]
    public async Task A_settings_file_without_a_language_follows_Windows()
    {
        using var temp = new TempFolder();
        var settingsFile = Path.Combine(temp.Path, "settings.json");
        File.WriteAllText(settingsFile, """{ "schema_version": 1, "onboarding_completed": true, "theme": "Dark" }""");
        var stored = await new AppSettingsService(settingsFile).LoadAsync();
        Assert.Equal(UiLanguage.Auto, stored.UiLanguage);
        Assert.Equal(AppTheme.Dark, stored.Theme);
    }

    [Fact]
    public void Settings_offers_the_language()
    {
        var xaml = SourceText.Read(Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        Assert.Contains("x:Name=\"LanguageChoice\"", xaml, StringComparison.Ordinal);
        Assert.Contains("CommandParameter=\"Russian\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Content=\"Русский\"", xaml, StringComparison.Ordinal);
    }

    /// <summary>
    /// Texts whose code passes both ready English phrases and the bare numbers: Russian takes the numbers ("{3:N0}") so
    /// it never inserts an English-made phrase.
    /// </summary>
    private static readonly HashSet<string> RussianTakesOtherValues = ["Health_LiveSummary", "Missing_LossInAlbums"];

    internal static void WithLanguage(UiLanguage language, Action action)
    {
        PearlLanguage.Apply(language);
        try
        {
            action();
        }
        finally
        {
            PearlLanguage.Apply(UiLanguage.English);
        }
    }

    private static IEnumerable<string> Values(string text)
        => ValuePattern().Matches(text).Select(match => match.Groups[1].Value);

    private static Dictionary<string, string> ReadResx(string file)
        => XDocument.Load(Path.Combine(LocalizationFolder, file)).Root!
            .Elements("data")
            .ToDictionary(data => (string)data.Attribute("name")!, data => (string?)data.Element("value") ?? "");

    [GeneratedRegex(@"(?<!\{)\{(\d+)(?:[:,][^}]*)?\}")]
    private static partial Regex ValuePattern();

    private sealed class TempFolder : IDisposable
    {
        public TempFolder()
        {
            Directory.CreateDirectory(Path);
        }

        public string Path { get; } = TestLibraryFactory.CreateTempLibraryPath();

        public void Dispose() => TestLibraryFactory.DeleteTempLibrary(Path);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PearlPhotos.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("PearlPhotos.sln was not found.");
    }
}
