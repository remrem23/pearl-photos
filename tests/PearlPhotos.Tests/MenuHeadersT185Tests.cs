using System.Collections;
using System.Windows;
using System.Windows.Controls;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T185: every item of every menu of the main window (the "?" menu, the photo and album menus, the import history's,
/// the Duplicates and Backups pages' menus) shows its words, never the name of a type. After T175 the "?" menu's
/// "Support the author" read "System.Windows.Controls.StackPanel": the shared menu item style drew its icon-and-text
/// header with a text template.
/// </summary>
public sealed class MenuHeadersT185Tests
{
    [Fact]
    public void No_menu_item_of_the_main_window_shows_a_type_name()
    {
        WalkthroughUiTests.RunUi(async () =>
        {
            var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
            await new AppSettingsService(settingsFile).SaveAsync(new AppSettings { OnboardingCompleted = true, UpdateCheckConsent = false });
            var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settingsFile));
            var window = BackupsPicturesT114Tests.Show(viewModel, 1440, 960);
            try
            {
                await WalkthroughUiTests.SettleAsync();
                var menus = MenusOf(window);
                Assert.Contains(menus, menu => ReferenceEquals(menu, ((Button)window.FindName("HelpButton")).ContextMenu));
                Assert.True(menus.Count >= 6, $"only {menus.Count} menus were found");

                var items = 0;
                foreach (var menu in menus)
                {
                    menu.DataContext ??= viewModel;
                    menu.ApplyTemplate();
                    menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    menu.Arrange(new Rect(menu.DesiredSize));
                    menu.UpdateLayout();
                    foreach (var item in menu.Items.OfType<MenuItem>())
                    {
                        items++;
                        var texts = WalkthroughUiTests.FindAll<TextBlock>(item).Select(text => text.Text).ToList();
                        var name = item.Name is { Length: > 0 } ? item.Name : item.Header?.ToString() ?? "?";
                        Assert.DoesNotContain(texts, text => text.StartsWith("System.", StringComparison.Ordinal));
                        switch (item.Header)
                        {
                            case string { Length: > 0 } header:
                                Assert.Contains(header, texts);
                                break;
                            case UIElement:
                                Assert.True(texts.Any(text => text.Length > 0), $"{name} shows no words");
                                break;
                        }
                    }
                }

                Assert.True(items >= 30, $"only {items} menu items were looked at");
                // A menu inside a list's template was found too: the Backups place's ⋯ menu.
                Assert.Contains(menus, menu => menu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, PearlPhotos.Core.Localization.Strings.BackupsScreen_ForgetMenu)));

                // The "?" menu: the guide, then "Support the author" with its icon, in the colour of the item above it.
                var help = ((Button)window.FindName("HelpButton")).ContextMenu!;
                var support = (MenuItem)help.Items[1]!;
                var supportText = WalkthroughUiTests.FindAll<TextBlock>(support).Single(text => text.Text.Length > 0);
                Assert.Equal(PearlPhotos.Core.Localization.Strings.Support_Button, supportText.Text);
                Assert.Equal(((MenuItem)help.Items[0]!).Foreground.ToString(), supportText.Foreground.ToString());
                Assert.Single(WalkthroughUiTests.FindAll<PearlIcon>(support));
            }
            finally
            {
                window.Close();
                await viewModel.ShutdownAsync();
            }
        });
    }

    /// <summary>
    /// The menus of the window and of everything in it: menus kept as resources, menus of its buttons, and menus inside
    /// the templates of its lists (each template is made once to find them).
    /// </summary>
    private static List<ContextMenu> MenusOf(Window window)
    {
        var menus = new List<ContextMenu>();
        var seenTemplates = new HashSet<FrameworkTemplate>();
        var seen = new HashSet<DependencyObject>();
        var pending = new Stack<DependencyObject>();
        pending.Push(window);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (!seen.Add(node))
            {
                continue;
            }

            if (node is FrameworkElement element)
            {
                Add(element.ContextMenu);
                foreach (var value in element.Resources.Values)
                {
                    Look(value);
                }

                switch (element)
                {
                    case ItemsControl list:
                        Look(list.ItemTemplate);
                        break;
                    case ContentControl content:
                        Look(content.ContentTemplate);
                        break;
                    case ContentPresenter presenter:
                        Look(presenter.ContentTemplate);
                        break;
                }
            }

            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            {
                pending.Push(child);
            }
        }

        return menus;

        void Look(object? value)
        {
            switch (value)
            {
                case ContextMenu menu:
                    Add(menu);
                    pending.Push(menu);
                    break;
                case DataTemplate template when seenTemplates.Add(template):
                    try
                    {
                        if (template.LoadContent() is DependencyObject made)
                        {
                            pending.Push(made);
                        }
                    }
                    catch (System.Windows.Markup.XamlParseException)
                    {
                        // A template that needs resources of the place it is used in (none of these hold a menu; the
                        // Backups place's menu, which is in a template, is checked to be found).
                    }

                    break;
                case ResourceDictionary dictionary:
                    foreach (var inner in ((IDictionary)dictionary).Values)
                    {
                        Look(inner);
                    }

                    break;
            }
        }

        void Add(ContextMenu? menu)
        {
            if (menu is not null && !menus.Contains(menu))
            {
                menus.Add(menu);
            }
        }
    }
}
