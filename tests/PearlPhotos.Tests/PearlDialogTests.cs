using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using PearlPhotos.Desktop;

namespace PearlPhotos.Tests;

/// <summary>
/// T66: every question Pearl asks before it acts is the Pearl dialog, not Windows' message box — its button names the
/// action, a removal is the danger button with Cancel focused, Esc cancels, Enter presses the action; the crash dialog
/// too once the theme is there.
/// </summary>
[Collection("WPF design captures")]
public sealed class PearlDialogTests
{
    // Every question and its button: (where, the button's words as written, its kind).
    private static readonly (string File, string ConfirmText, ConfirmationKind Kind)[] Questions =
    [
        ("LibraryShellViewModel.Albums.cs", "\"Delete album\"", ConfirmationKind.Destructive),
        ("LibraryShellViewModel.Albums.cs", "PearlText.Plural(\"Remove {0:N0} items|Remove {0:N0} items\", assetIds.Count)", ConfirmationKind.Normal),
        ("LibraryShellViewModel.cs", "\"Remove folder\"", ConfirmationKind.Destructive),
        ("LibraryShellViewModel.cs", "PearlText.Plural(\"Copy {0:N0} item|Copy {0:N0} items\", count)", ConfirmationKind.Normal),
        ("LibraryShellViewModel.cs", "\"Copy from this list\"", ConfirmationKind.Normal),
        ("LibraryShellViewModel.cs", "\"Move to trash\"", ConfirmationKind.Destructive),
        ("LibraryShellViewModel.cs", "\"Remove from Pearl\"", ConfirmationKind.Destructive),
        ("LibraryShellViewModel.cs", "\"Delete permanently\"", ConfirmationKind.Destructive),
        ("LibraryShellViewModel.Health.cs", "FixIssuesLabel", ConfirmationKind.Normal),
        ("LibraryShellViewModel.IPhoneImport.cs", "PearlText.Plural(\"Import {0:N0} item|Import {0:N0} items\", itemCount)", ConfirmationKind.Normal),
        // Forgets only Pearl's saved list of the iPhone (T73b): nothing on the iPhone or in the library goes.
        ("LibraryShellViewModel.IPhoneMemory.cs", "\"Forget this iPhone\"", ConfirmationKind.Normal),
        // Forgets only Pearl's record of months a short listing leaves out (T73c, T77): nothing on the iPhone or this computer goes.
        ("LibraryShellViewModel.IPhoneMemory.cs", "\"Forget\"", ConfirmationKind.Normal),
        ("LibraryShellViewModel.LibrarySwitch.cs", "verb", ConfirmationKind.Normal),
        ("LibraryShellViewModel.OpenInPearl.cs", "\"Add folder\"", ConfirmationKind.Normal),
        ("LibraryShellViewModel.TrashActions.cs", "\"Empty trash\"", ConfirmationKind.Destructive),
        // T114: copies on the photos' own drive are allowed after this warning; nothing is removed.
        ("LibraryShellViewModel.PhotoBackup.cs", "\"Copy here anyway\"", ConfirmationKind.Normal),
        // T114 (D37): the last copies of deleted originals are removed only after this question.
        ("LibraryShellViewModel.PhotoBackup.cs", "\"Remove copies\"", ConfirmationKind.Destructive),
        // T117: a library inside the program folder is allowed after this warning; nothing is removed.
        ("LibraryShellViewModel.FirstRun.cs", "\"Keep it here\"", ConfirmationKind.Normal),
        // T123: Exit from the tray while work runs; the work goes on at the next start.
        ("LibraryShellViewModel.Tray.cs", "\"Exit\"", ConfirmationKind.Normal),
        // T119: Pearl closes and its new version's installer starts; the library and settings stay.
        ("LibraryShellViewModel.Updates.cs", "\"Close and install\"", ConfirmationKind.Normal),
        // T114, the Backups page: forgetting a place stops copying there; the folder and every copy in it stay.
        ("LibraryShellViewModel.BackupsScreen.cs", "\"Forget location\"", ConfirmationKind.Normal),
        // T114 (D37): the last copies of deleted originals, removed from every place after this question.
        ("LibraryShellViewModel.BackupsScreen.cs", "\"Remove copies\"", ConfirmationKind.Destructive),
        // T114 (D44 1A): previous versions cleared only after this question (Recycle Bin on a drive; none on a network folder).
        ("LibraryShellViewModel.BackupsScreen.cs", "\"Clear previous versions\"", ConfirmationKind.Destructive),
        // T206 (D60): People's faces, people, names and answers erased; photos stay; earlier backups still keep names.
        ("LibraryShellViewModel.PeopleSettings.cs", "\"Turn off and erase\"", ConfirmationKind.Destructive)
    ];

    [Fact]
    public void Every_question_names_its_action_and_says_whether_it_removes()
    {
        var calls = ConfirmCalls().ToList();
        Assert.Equal(Questions.Length, calls.Count);
        foreach (var (file, confirmText, kind) in Questions)
        {
            Assert.Contains(calls, call => call.File == file
                && call.Arguments.Contains($"{confirmText},", StringComparison.Ordinal)
                && call.Arguments.EndsWith($"ConfirmationKind.{kind}", StringComparison.Ordinal));
        }

        // The library switch's two verbs.
        var switching = ReadDesktop("ViewModels", "LibraryShellViewModel.LibrarySwitch.cs");
        Assert.Contains("\"Create library\")", switching, StringComparison.Ordinal);
        Assert.Contains("\"Switch library\")", switching, StringComparison.Ordinal);
        // The default service is the Pearl dialog; the message box service is gone.
        Assert.Contains("?? new PearlDialogConfirmationService()", ReadDesktop("ViewModels", "LibraryShellViewModel.cs"), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop", "Services", "MessageBoxConfirmationService.cs")));
    }

    [Fact]
    public void Windows_message_box_is_only_the_crash_fallback()
    {
        var offenders = new List<string>();
        foreach (var file in DesktopSources("*.cs"))
        {
            var count = Regex.Matches(SourceText.Read(file), @"\bMessageBox\.Show\(").Count;
            if (count > 0 && !(Path.GetFileName(file) == "App.xaml.cs" && count == 1))
            {
                offenders.Add($"{Path.GetFileName(file)}: {count}");
            }
        }

        Assert.Empty(offenders);
        // The fallback follows the Pearl dialog, for when the theme is not there or the dialog cannot be shown.
        var app = ReadDesktop("App.xaml.cs");
        Assert.True(app.IndexOf("new PearlDialogWindow(CrashDialog(logPath))", StringComparison.Ordinal)
                    < app.IndexOf("MessageBox.Show(", StringComparison.Ordinal));
    }

    [Fact]
    public void The_questions_and_their_buttons_are_in_sentence_case()
    {
        // Proper names and the names of places (Trash, Pearl's Originals folder), as in ConsistencyTests.
        var proper = new HashSet<string>(StringComparer.Ordinal) { "Pearl", "Pearl's", "iPhone", "Trash", "Windows", "Photos", "Originals", "People" };
        var texts = ConfirmCalls()
            .SelectMany(call => Regex.Matches(WithoutHoles(call.Arguments), @"\$?""((?:[^""\\]|\\.)*)""").Select(match => match.Groups[1].Value))
            .Concat(["Create library", "Switch library", "Cancel", "Close"])
            .Concat(new[] { PearlPhotos.Desktop.App.CrashDialog(@"C:\Logs\desktop-crash.log") }.SelectMany(dialog => new[] { dialog.Title, dialog.Message, dialog.ConfirmText, dialog.CancelText }))
            // A phrase with a number holds its forms one after another (T86): each is read on its own.
            .SelectMany(text => text.Split('|'))
            .Select(text => Regex.Replace(text, @"\{[^{}]*\}", "_"))
            .Where(text => text.Length > 0)
            .ToList();
        var offenders = new List<string>();
        foreach (var text in texts)
        {
            if (Regex.IsMatch(text, @"^[a-z]") && !text.StartsWith("iPhone", StringComparison.Ordinal))
            {
                offenders.Add(text);
            }

            foreach (var sentence in Regex.Split(text, @"(?<=[.?!:])\s+"))
            {
                var words = Regex.Matches(sentence, @"[A-Za-z][A-Za-z0-9'\-]*").Select(word => word.Value).Skip(1);
                offenders.AddRange(words.Where(word => char.IsUpper(word[0]) && word.Any(char.IsLower) && !proper.Contains(word)).Select(word => $"{word} in “{text}”"));
            }
        }

        Assert.Empty(offenders);
        // Verbs, never Yes / No / OK.
        Assert.DoesNotContain(ConfirmCalls(), call => Regex.IsMatch(call.Arguments, @"""(Yes|No|OK)"""));
    }

    [Fact]
    public void The_dialog_buttons_name_the_action_and_a_removal_starts_on_Cancel()
    {
        RunSta(() =>
        {
            EnsureApplicationResources();
            using var normal = Show(new PearlDialogViewModel("Import 93 items from iPhone 15 Pro?", "", "Import 93 items", ConfirmationKind.Normal, PearlIconKind.Phone,
                [new ConfirmationLine(PearlIconKind.Privacy, "Your iPhone is only read, never changed")]));
            Assert.Equal("Import 93 items", Button(normal.Window, "ConfirmButton").Content);
            Assert.Equal("Cancel", Button(normal.Window, "CancelButton").Content);
            Assert.True(Button(normal.Window, "ConfirmButton").IsDefault);
            Assert.True(Button(normal.Window, "CancelButton").IsCancel);
            Assert.Same(Button(normal.Window, "ConfirmButton"), FocusManager.GetFocusedElement(normal.Window));
            Assert.Same(normal.Window.FindResource("PearlAccentButtonStyle"), Button(normal.Window, "ConfirmButton").Style);

            using var removal = Show(new PearlDialogViewModel("Move 1 item to Trash?", "You can restore it from Trash.", "Move to trash", ConfirmationKind.Destructive));
            Assert.Same(removal.Window.FindResource("PearlDangerSolidButtonStyle"), Button(removal.Window, "ConfirmButton").Style);
            Assert.False(Button(removal.Window, "ConfirmButton").IsDefault);
            Assert.Same(Button(removal.Window, "CancelButton"), FocusManager.GetFocusedElement(removal.Window));
            Assert.Equal(PearlIconKind.Trash, removal.Window.ViewModel.Icon);

            using var info = Show(PearlPhotos.Desktop.App.CrashDialog(@"C:\Logs\desktop-crash.log"));
            Assert.Equal("Open crash log folder", Button(info.Window, "ConfirmButton").Content);
            Assert.Equal("Close", Button(info.Window, "CancelButton").Content);
        });
    }

    [Fact]
    public void Esc_cancels_and_Enter_presses_the_action_but_never_a_removal_by_itself()
    {
        RunSta(() =>
        {
            EnsureApplicationResources();
            PearlDialogViewModel Ask(ConfirmationKind kind) => new("Add this folder to your library?", "Pearl adds the photos and videos where they are.", "Add folder", kind);

            using (var shown = Show(Ask(ConfirmationKind.Normal)))
            {
                Assert.True(shown.Window.HandleKey(Key.Escape));
                Assert.False(shown.Window.Confirmed);
                Assert.False(shown.Window.IsVisible);
            }

            using (var shown = Show(Ask(ConfirmationKind.Normal)))
            {
                Assert.True(shown.Window.HandleKey(Key.Enter));
                Assert.True(shown.Window.Confirmed);
                Assert.False(shown.Window.IsVisible);
            }

            using (var shown = Show(Ask(ConfirmationKind.Normal)))
            {
                // Tab to Cancel: Enter presses the button with the focus.
                Button(shown.Window, "CancelButton").Focus();
                Assert.True(shown.Window.HandleKey(Key.Enter));
                Assert.False(shown.Window.Confirmed);
            }

            using (var shown = Show(Ask(ConfirmationKind.Destructive)))
            {
                // A removal opens on Cancel: Enter cancels; Esc too.
                Assert.True(shown.Window.HandleKey(Key.Enter));
                Assert.False(shown.Window.Confirmed);
                Assert.False(shown.Window.IsVisible);
            }

            using (var shown = Show(Ask(ConfirmationKind.Destructive)))
            {
                Button(shown.Window, "ConfirmButton").Focus();
                Assert.True(shown.Window.HandleKey(Key.Enter));
                Assert.True(shown.Window.Confirmed);
            }

            using (var shown = Show(Ask(ConfirmationKind.Destructive)))
            {
                Assert.False(shown.Window.HandleKey(Key.Space));
                Assert.True(shown.Window.IsVisible);
            }
        });
    }

    [Fact]
    public void The_dialog_is_the_theme_s_card_owned_by_the_main_window()
    {
        var dialog = ReadDesktop("PearlDialogWindow.xaml");
        var service = ReadDesktop("Services", "PearlDialogConfirmationService.cs");
        Assert.StartsWith("<Window x:Class=\"PearlPhotos.Desktop.PearlDialogWindow\"", dialog, StringComparison.Ordinal);
        Assert.Contains("CornerRadius=\"24\"", dialog, StringComparison.Ordinal);
        Assert.DoesNotContain("#", Regex.Replace(dialog, @"<!--.*?-->|x:Name=""[^""]*""", "", RegexOptions.Singleline), StringComparison.Ordinal);
        Assert.Contains("PearlDialogScrim.ShowModal(window)", service, StringComparison.Ordinal);
        Assert.Contains("Application.Current?.MainWindow is { IsVisible: true } main", ReadDesktop("Services", "PearlDialogScrim.cs"), StringComparison.Ordinal);
        // Long paths are cut in the middle in the lines; the full path is the line's tooltip.
        Assert.Contains("ToolTip=\"{Binding ToolTip}\"", dialog, StringComparison.Ordinal);
        Assert.Contains("ShortenPathMiddle", ReadDesktop("ViewModels", "LibraryShellViewModel.IPhoneImport.cs"), StringComparison.Ordinal);
    }

    private static readonly string[] DialogWindows =
    [
        "PearlDialogWindow.xaml", "RestoreBackupWindow.xaml", "DuplicateRemovalWindow.xaml", "MissingItemsWindow.xaml",
        "DiagnosticExportWindow.xaml", "AlbumPickerWindow.xaml", "AlbumRenameWindow.xaml"
    ];

    [Fact]
    public void Every_dialog_card_is_opaque_with_its_own_edge_and_shadow()
    {
        foreach (var name in DialogWindows)
        {
            // The card: the window's first Border (Margin 18 leaves room for the shadow).
            var xaml = ReadDesktop(name);
            var card = Regex.Match(xaml, @"<Border\b[^>]*Margin=""18""[^>]*>", RegexOptions.Singleline).Value;
            Assert.Contains("Background=\"{DynamicResource DialogSurfaceBrush}\"", card, StringComparison.Ordinal);
            Assert.Contains("BorderBrush=\"{DynamicResource DialogBorderBrush}\"", card, StringComparison.Ordinal);
            Assert.Contains("Effect=\"{DynamicResource DialogShadow}\"", card, StringComparison.Ordinal);
        }

        // Each dialog opens over the dimmed main window.
        foreach (var service in new[] { "PearlDialogConfirmationService.cs", "IRestoreBackupDialogService.cs", "IDuplicateRemovalDialogService.cs", "IMissingItemsDialogService.cs", "AlbumPickerService.cs" })
        {
            var code = ReadDesktop("Services", service);
            Assert.Contains("PearlDialogScrim.ShowModal(", code, StringComparison.Ordinal);
            Assert.DoesNotContain(".ShowDialog()", code, StringComparison.Ordinal);
        }

        Assert.Contains("PearlDialogScrim.ShowModal(", ReadDesktop("ViewModels", "LibraryHealthSamples.cs"), StringComparison.Ordinal);
        Assert.Contains("PearlDialogScrim.ShowModal(window)", ReadDesktop("App.xaml.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_dialog_fill_has_no_transparency_in_either_theme()
    {
        // The guard (T66): the page never shows through a question again, in Light and in Dark.
        RunSta(() =>
        {
            EnsureApplicationResources();
            foreach (var theme in new[] { "PearlGlassBrushes", "PearlDarkBrushes" })
            {
                var brushes = new ResourceDictionary { Source = new Uri($"/PearlPhotos.Desktop;component/Themes/{theme}.xaml", UriKind.Relative) };
                var fill = Assert.IsType<System.Windows.Media.SolidColorBrush>(brushes["DialogSurfaceBrush"]);
                Assert.True(fill.Color.A == 255, $"{theme}: DialogSurfaceBrush {fill.Color} lets the page through");
                Assert.Equal(255, Assert.IsType<System.Windows.Media.SolidColorBrush>(brushes["DialogBorderBrush"]).Color.A);
                // The page behind steps back: a scrim that is seen (at least a quarter), never a wall.
                var scrim = Assert.IsType<System.Windows.Media.SolidColorBrush>(brushes["DialogScrimBrush"]).Color.A;
                Assert.InRange(scrim, (byte)0x40, (byte)0xC0);
                Assert.IsType<System.Windows.Media.Effects.DropShadowEffect>(brushes["DialogShadow"]);
            }
        });
    }

    private static IEnumerable<(string File, string Arguments)> ConfirmCalls()
    {
        foreach (var file in DesktopSources("*.cs"))
        {
            var text = SourceText.Read(file).Replace("\r\n", "\n", StringComparison.Ordinal);
            foreach (Match match in Regex.Matches(text, @"confirmationService\.Confirm\((.*?ConfirmationKind\.\w+)", RegexOptions.Singleline))
            {
                yield return (Path.GetFileName(file), Regex.Replace(match.Groups[1].Value, @"\s*//[^\n]*", "").Trim());
            }
        }
    }

    /// <summary>The code's text with each interpolation hole (its own quotes and braces too) as "_".</summary>
    private static string WithoutHoles(string code)
    {
        var text = new System.Text.StringBuilder();
        var depth = 0;
        foreach (var c in code)
        {
            if (c == '{')
            {
                depth++;
            }
            else if (c == '}' && depth > 0)
            {
                if (--depth == 0)
                {
                    text.Append('_');
                }
            }
            else if (depth == 0)
            {
                text.Append(c);
            }
        }

        return text.ToString();
    }

    private static IEnumerable<string> DesktopSources(string pattern)
        => Directory.EnumerateFiles(Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop"), pattern, SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private static Button Button(Window window, string name) => (Button)window.FindName(name);

    private static Shown Show(PearlDialogViewModel dialog)
    {
        var window = new PearlDialogWindow(dialog)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20_000,
            Top = -20_000,
            ShowActivated = false,
            ShowInTaskbar = false
        };
        window.Show();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        return new Shown(window);
    }

    private sealed record Shown(PearlDialogWindow Window) : IDisposable
    {
        public void Dispose()
        {
            if (Window.IsVisible)
            {
                Window.Close();
            }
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
    }

    private static void RunSta(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                test();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw failure;
        }
    }

    private static string ReadDesktop(params string[] parts)
        => SourceText.Read(Path.Combine([FindRepositoryRoot(), "src", "PearlPhotos.Desktop", .. parts])).Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PearlPhotos.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root was not found.");
    }
}
