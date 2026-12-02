using System.Windows;
using System.Windows.Controls;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;

namespace PearlPhotos.Tests;

/// <summary>
/// T153: the daily update check and "Check now" are in Settings → General, a group of their own ("Updates"), with the
/// installed version. Privacy keeps its sentence about going online and a link that opens General at Updates. The beta
/// notes send people there.
/// </summary>
public sealed class UpdatesInGeneralT153Tests
{
    private static string Repo([System.Runtime.CompilerServices.CallerFilePath] string here = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    private static string Section(string xaml, string name, string next)
    {
        var start = xaml.IndexOf($"<StackPanel x:Name=\"{name}\"", StringComparison.Ordinal);
        var end = xaml.IndexOf(next, start, StringComparison.Ordinal);
        Assert.True(start > 0 && end > start, name);
        return xaml[start..end];
    }

    [Fact]
    public void The_switch_and_Check_now_are_in_General_and_Privacy_links_to_them()
    {
        var xaml = File.ReadAllText(Path.Combine(Repo(), "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        var general = Section(xaml, "SettingsGeneral", "<!-- Library -->");
        var privacy = Section(xaml, "SettingsPrivacy", "<!-- Advanced -->");

        foreach (var name in new[] { "SettingsUpdates", "UpdateCheckSetting", "CheckForUpdatesNowButton", "UpdateInstalledVersion", "UpdateLastChecked" })
        {
            Assert.Contains($"x:Name=\"{name}\"", general);
            Assert.DoesNotContain($"x:Name=\"{name}\"", privacy);
        }

        Assert.Contains("Strings.Settings_Updates_Group}", general);
        // Updates sits just before About, after the other General groups.
        Assert.True(general.IndexOf("Strings.Settings_Updates_Group}", StringComparison.Ordinal)
                    < general.IndexOf("Strings.MainSettings_About}", StringComparison.Ordinal));
        Assert.True(general.IndexOf("Strings.Settings_Updates_Group}", StringComparison.Ordinal)
                    > general.IndexOf("Strings.MainSettings_OpenWithGroup}", StringComparison.Ordinal));

        Assert.Contains("Strings.Privacy_NetworkOnlyForUpdates}", privacy);
        var link = privacy[privacy.IndexOf("x:Name=\"PrivacyUpdateSettingsLink\"", StringComparison.Ordinal)..];
        link = link[..link.IndexOf("</Button>", StringComparison.Ordinal)];
        Assert.Contains("PearlLinkButtonStyle", link);
        Assert.Contains("Strings.Privacy_UpdateSettingsLink}", link);
        Assert.Contains("OpenUpdateSettingsCommand", link);
        // The link comes right after the sentence about going online.
        Assert.True(privacy.IndexOf("Strings.Privacy_NetworkOnlyForUpdates}", StringComparison.Ordinal)
                    < privacy.IndexOf("x:Name=\"PrivacyUpdateSettingsLink\"", StringComparison.Ordinal));
    }

    [Fact]
    public void The_new_words_in_English_and_Russian()
    {
        try
        {
            PearlLanguage.Apply(UiLanguage.Russian);
            Assert.Equal("Обновления", Strings.Settings_Updates_Group);
            Assert.Equal("Настройки обновлений", Strings.Privacy_UpdateSettingsLink);
            Assert.Equal("Установлена версия 0.9.0 Beta 6", PearlText.Format(Strings.Update_InstalledVersion, "0.9.0 Beta 6"));

            PearlLanguage.Apply(UiLanguage.English);
            Assert.Equal("Updates", Strings.Settings_Updates_Group);
            Assert.Equal("Update settings", Strings.Privacy_UpdateSettingsLink);
            Assert.Equal("Installed: Pearl Photos 0.9.0 Beta 6", PearlText.Format(Strings.Update_InstalledVersion, "0.9.0 Beta 6"));
        }
        finally
        {
            PearlLanguage.Apply(UiLanguage.English);
        }
    }

    [Fact]
    public void The_beta_notes_send_people_to_General_Updates()
    {
        var notes = File.ReadAllText(Path.Combine(Repo(), "docs", "BETA_RELEASE_NOTES.md"));
        Assert.Contains("«Настройки» → «Общие» → «Обновления»", notes);
        Assert.Contains("Settings → General → Updates", notes);
        Assert.DoesNotContain("Передумать можно в «Настройки» → «Конфиденциальность»", notes);
        Assert.DoesNotContain("change your mind in Settings → Privacy", notes);
    }

    [Fact]
    public void Privacys_link_opens_General_at_Updates_with_the_installed_version()
        => WalkthroughUiTests.RunUi(async () =>
        {
            try
            {
                PearlLanguage.Apply(UiLanguage.Russian);
                await using var screen = await BackupsScreenT114Tests.Screen.CreateAsync();
                var viewModel = screen.ViewModel;
                var window = BackupsPicturesT114Tests.Show(viewModel, 1440, 900);
                try
                {
                    viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
                    viewModel.SettingsSectionCommand.Execute(LibraryShellViewModel.SettingsPrivacySection);
                    await WalkthroughUiTests.SettleAsync();
                    var link = (Button)window.FindName("PrivacyUpdateSettingsLink");
                    Assert.True(link.IsVisible);
                    var words = (TextBlock)window.FindName("PrivacyUpdateSettingsLinkText");
                    Assert.Equal("Настройки обновлений", words.Text);
                    // It reads as a link: the accent, not the sentences' colour.
                    Assert.Equal(((System.Windows.Media.SolidColorBrush)window.FindResource("AccentBrush")).Color,
                        ((System.Windows.Media.SolidColorBrush)words.Foreground).Color);
                    Assert.False(((FrameworkElement)window.FindName("UpdateCheckSetting")).IsVisible);

                    link.Command.Execute(link.CommandParameter);
                    await WalkthroughUiTests.SettleAsync();

                    Assert.True(viewModel.IsSettingsGeneralSection);
                    var group = (FrameworkElement)window.FindName("SettingsUpdates");
                    var scroller = (ScrollViewer)window.FindName("SettingsSectionScroller");
                    Assert.True(group.IsVisible);
                    Assert.True(scroller.VerticalOffset > 0, "General is scrolled to Updates");
                    // The whole group is in view.
                    var top = group.TranslatePoint(new Point(0, 0), scroller).Y;
                    var bottom = group.TranslatePoint(new Point(0, group.ActualHeight), scroller).Y;
                    Assert.True(top >= 0 && bottom <= scroller.ViewportHeight + 0.5, $"{top}..{bottom} of {scroller.ViewportHeight}");

                    Assert.True(((FrameworkElement)window.FindName("UpdateCheckSetting")).IsVisible);
                    Assert.True(((FrameworkElement)window.FindName("CheckForUpdatesNowButton")).IsVisible);
                    var version = (TextBlock)window.FindName("UpdateInstalledVersion");
                    Assert.Equal("Установлена версия " + PearlRelease.DisplayVersion, version.Text);
                    // Nothing checked yet in this session: no empty line under "last checked".
                    Assert.False(viewModel.HasUpdateCheckNowResult);
                    Assert.False(((FrameworkElement)window.FindName("UpdateCheckNowResult")).IsVisible);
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
        });
}
