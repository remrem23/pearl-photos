using System.Text.RegularExpressions;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>Beta 5, the Interface part: T136 (a button stayed pale for good) and the sort's words in the language now.</summary>
public sealed class Beta5UiTests
{
    // T136 ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A command made on first use (<c>field ??= new RelayCommand(..., canExecute)</c>) is asked whether it can run when its
    /// button binds, often before a library is open; unless something asks again, the button stays pale. Every such
    /// command must be asked again somewhere: <c>field.RaiseCanExecuteChanged()</c>, <c>(field as ...)?.Raise...</c>, or a
    /// list of commands raised together.
    /// </summary>
    [Fact]
    public void Every_lazily_made_command_with_a_condition_is_asked_again()
    {
        var folder = Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop", "ViewModels");
        var sources = Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllText);
        var all = string.Join("\n", sources.Values);
        var lazy = new Regex(@"(\w+)\s*\?\?=\s*new\s+(?:Async)?RelayCommand\(", RegexOptions.CultureInvariant);
        var checkedCount = 0;
        var missing = new List<string>();
        foreach (var (path, text) in sources)
        {
            foreach (Match match in lazy.Matches(text))
            {
                if (TopLevelArguments(text, match.Index + match.Length) < 2)
                {
                    continue;
                }

                checkedCount++;
                var field = Regex.Escape(match.Groups[1].Value);
                var raised = Regex.IsMatch(all, $@"\b{field}\b(?:\s+as\s+\w+\))?\??\.RaiseCanExecuteChanged")
                             || Regex.IsMatch(all, $@"\b{field}\b\s*[,}}\]]");
                if (!raised)
                {
                    missing.Add($"{Path.GetFileName(path)}: {match.Groups[1].Value}");
                }
            }
        }

        Assert.True(checkedCount > 20, $"only {checkedCount} lazy commands found: the scan is broken");
        Assert.Empty(missing);
    }

    [Fact]
    public async Task The_buttons_that_wait_for_a_library_come_alive_when_it_opens()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(Path.Combine(Path.GetDirectoryName(root)!, Path.GetFileName(root) + "-settings.json")));
            // Bound before a library is open, as the window does.
            var export = viewModel.ExportDiagnosticReportCommand;
            var missing = viewModel.ReviewMissingItemsCommand;
            Assert.False(export.CanExecute(null));
            Assert.False(missing.CanExecute(null));
            var raised = new List<string>();
            export.CanExecuteChanged += (_, _) => raised.Add("export");
            missing.CanExecuteChanged += (_, _) => raised.Add("missing");

            await viewModel.OpenLibraryAsync(root);

            Assert.True(export.CanExecute(null));
            Assert.True(missing.CanExecute(null));
            Assert.Contains("export", raised);
            Assert.Contains("missing", raised);
            await viewModel.ShutdownAsync();
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    // The sort's words follow the language ----------------------------------------------------------------------------

    [Fact]
    public void Sort_and_filter_words_follow_a_language_applied_after_they_were_made()
    {
        PearlLanguage.Apply(UiLanguage.English);
        var sort = SortFilterOption.Defaults[0];
        var duplicates = DuplicateSortOption.All[0];
        Assert.Equal(Strings.Filter_NewestFirst, sort.Label);
        Assert.Equal("Most space", duplicates.Label);
        try
        {
            PearlLanguage.Apply(UiLanguage.Russian);
            Assert.Equal(Strings.Filter_NewestFirst, sort.Label);
            Assert.Equal(Strings.Duplicates_SortMostSpace, duplicates.Label);
            Assert.NotEqual("Most space", duplicates.Label);
            Assert.Equal(Strings.Filter_All, MediaFilterOption.Defaults[0].Label);
            Assert.Equal(Strings.Filter_AnyTime, DateFilterOption.Defaults[0].Label);
        }
        finally
        {
            PearlLanguage.Apply(UiLanguage.English);
        }

        // Words given without a key stay as given.
        Assert.Equal("Custom", (sort with { Label = "Custom", Key = null }).Label);
    }

    private static int TopLevelArguments(string text, int start)
    {
        int depth = 1, count = 1, index = start;
        for (; index < text.Length && depth > 0; index++)
        {
            switch (text[index])
            {
                case '(' or '[' or '{':
                    depth++;
                    break;
                case ')' or ']' or '}':
                    depth--;
                    break;
                case ',' when depth == 1:
                    count++;
                    break;
            }
        }

        return count;
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "PearlPhotos.sln")))
        {
            current = current.Parent;
        }

        return current?.FullName ?? throw new InvalidOperationException("PearlPhotos.sln not found");
    }
}
