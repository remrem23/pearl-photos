using System.IO;
using System.Xml.Linq;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T175: "Support the author" opens the support page on GitHub in the person's browser (Pearl itself goes nowhere): in
/// Russian, its Russian part. A button on Settings' Pearl Photos card and the last item of the "?" menu; nothing in the
/// left menu or in dialogs. Pictures: PEARL_T175_SHOTS.
/// </summary>
[Collection("Pearl language")]
public sealed class SupportAuthorT175Tests
{
    private const string Page = "https://github.com/remrem23/pearl-photos-releases/blob/main/DONATE.md";

    [Fact]
    public void The_address_follows_pearls_language()
    {
        try
        {
            PearlLanguage.Apply(UiLanguage.English);
            Assert.Equal(Page, UpdateChecker.SupportPageFor(PearlLanguage.Current));
            PearlLanguage.Apply(UiLanguage.Russian);
            var russian = UpdateChecker.SupportPageFor(PearlLanguage.Current);
            Assert.Equal(Page + "#%D0%BF%D0%BE%D0%B4%D0%B4%D0%B5%D1%80%D0%B6%D0%B0%D1%82%D1%8C-pearl-photos", russian);
            Assert.Equal(Page + "#поддержать-pearl-photos", Uri.UnescapeDataString(russian));
            // One address, beside the releases'.
            Assert.StartsWith("https://github.com/" + UpdateChecker.ReleasesRepository + "/", UpdateChecker.SupportPageUrl, StringComparison.Ordinal);
        }
        finally
        {
            PearlLanguage.Apply(UiLanguage.English);
        }
    }

    [Fact]
    public void The_button_asks_the_link_opener_for_the_page_in_pearls_language()
    {
        var opened = new List<string>();
        var viewModel = new LibraryShellViewModel { OpenLink = opened.Add };
        try
        {
            PearlLanguage.Apply(UiLanguage.English);
            viewModel.SupportAuthorCommand.Execute(null);
            PearlLanguage.Apply(UiLanguage.Russian);
            viewModel.SupportAuthorCommand.Execute(null);
        }
        finally
        {
            PearlLanguage.Apply(UiLanguage.English);
        }

        Assert.Equal([Page, Page + UpdateChecker.SupportPageRussianAnchor], opened);
    }

    [Fact]
    public void The_words_are_in_both_languages_as_given()
    {
        var folder = Path.Combine(WalkthroughUiTests.RepositoryRoot(), "src", "PearlPhotos.Core", "Localization");
        Dictionary<string, string> Read(string file) => XDocument.Load(Path.Combine(folder, file)).Root!.Elements("data")
            .ToDictionary(data => (string)data.Attribute("name")!, data => (string)data.Element("value")!);
        var english = Read("Strings.resx");
        var russian = Read("Strings.ru.resx");

        Assert.Equal("Support the author", english["Support_Button"]);
        Assert.Equal("Opens a page about supporting Pearl in your browser", english["Support_Tip"]);
        Assert.Equal("Поддержать автора", russian["Support_Button"]);
        Assert.Equal("Откроет в браузере страницу о поддержке Pearl", russian["Support_Tip"]);
        Assert.Equal("Help", english["MainTitleBar_Help"]);
        Assert.Equal("Справка", russian["MainTitleBar_Help"]);
        // Pearl is "он" in Russian (the translator's note); English stays.
        Assert.Equal("Застрял на файле: {0}", russian["Activity_CurrentItem"]);
        Assert.Equal("Stuck on: {0}", english["Activity_CurrentItem"]);
    }

    /// <summary>T175's picture (RU, light, 1920 x 1080): Settings with the button on the Pearl Photos card.</summary>
    [Fact]
    [Trait("Category", "Slow")]
    public void Picture_of_settings_with_the_button()
    {
        if (Environment.GetEnvironmentVariable("PEARL_T175_SHOTS") is not { Length: > 0 } folder)
        {
            return;
        }

        WalkthroughUiTests.RunUi(async () =>
        {
            Directory.CreateDirectory(folder);
            try
            {
                PearlLanguage.Apply(UiLanguage.Russian);
                var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
                await new AppSettingsService(settingsFile).SaveAsync(new AppSettings { OnboardingCompleted = true, UpdateCheckConsent = false, SimilarPhotosOpened = true });
                await using var screen = await BackupsScreenT114Tests.Screen.CreateAsync(settingsFile);
                var viewModel = screen.ViewModel;
                var window = BackupsPicturesT114Tests.Show(viewModel, 1920, 1080);
                try
                {
                    await viewModel.StartAsync(null);
                    viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
                    await viewModel.SettingsPageLoad;
                    await WalkthroughUiTests.SettleAsync();
                    await Task.Delay(400);
                    await WalkthroughUiTests.SettleAsync();
                    BackupsPicturesT114Tests.Save(window, Path.Combine(folder, "settings-support-ru-light-1920.png"), 0);
                }
                finally
                {
                    window.Close();
                }
            }
            finally
            {
                PearlLanguage.Apply(UiLanguage.English);
            }
        }, TimeSpan.FromMinutes(3));
    }
}
