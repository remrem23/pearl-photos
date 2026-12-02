using System.Text;
using System.Text.RegularExpressions;

namespace PearlPhotos.Tests;

/// <summary>
/// T131 (a Beta 3 tester's find): no English sentence on screen goes around Strings.resx. The guard reads the Desktop's
/// C# and XAML for English phrases outside the resources. What a person never sees (the work log, diagnostics,
/// exceptions for developers, lock names, support counters, the design capture and benchmark runners) is skipped by rule;
/// the few left are listed, with why, in Fixtures/Localization/english-not-shown.txt. A new phrase fails here: put it in
/// Strings.resx and Strings.ru.resx, or, if nobody reads it, add it to that list with its reason.
/// PEARL_BLESS_ENGLISH=1 rewrites the list from the code (then read every line it adds).
/// </summary>
public sealed partial class EnglishOutsideResourcesTests
{
    private const string ListName = "english-not-shown.txt";

    [Fact]
    public void No_English_sentence_goes_around_the_resources()
    {
        var root = FindRepositoryRoot();
        var found = Find(Path.Combine(root, "src", "PearlPhotos.Desktop")).ToHashSet(StringComparer.Ordinal);
        var listPath = Path.Combine(root, "tests", "PearlPhotos.Tests", "Fixtures", "Localization", ListName);
        if (Environment.GetEnvironmentVariable("PEARL_BLESS_ENGLISH") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(listPath)!);
            var header = File.Exists(listPath) ? File.ReadAllLines(listPath).TakeWhile(line => line.StartsWith('#')).ToList() : [];
            File.WriteAllLines(listPath, header.Concat(found.Order(StringComparer.Ordinal)), new UTF8Encoding(false));
        }

        var known = File.ReadAllLines(listPath)
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);
        var added = found.Where(line => !known.Contains(line)).Order(StringComparer.Ordinal).ToList();
        Assert.True(added.Count == 0,
            "English on screen must come from Strings.resx (and its Russian from Strings.ru.resx). New phrases:\n"
            + string.Join("\n", added)
            + $"\nIf a person never sees one, add the line to tests/PearlPhotos.Tests/Fixtures/Localization/{ListName} with its reason.");
    }

    [Fact]
    public void The_guard_finds_a_phrase_in_code_and_in_XAML()
    {
        Assert.True(IsPhrase("Pearl Photos preserved this file, but Windows could not render its preview."));
        Assert.True(IsPhrase("Report a problem"));
        Assert.False(IsPhrase("PearlPhotos.Desktop.exe"));
        Assert.False(IsPhrase("{0:N0}"));
        Assert.Single(XamlAttribute().Matches("""<TextBlock Text="Choose a folder" />"""));
        Assert.Empty(XamlAttribute().Matches("""<TextBlock Text="{x:Static loc:Strings.Common_Open}" />"""));
    }

    internal static IEnumerable<string> Find(string desktop)
    {
        foreach (var file in Directory.EnumerateFiles(desktop, "*.*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(desktop, file).Replace('\\', '/');
            if (SkippedFile().IsMatch(relative))
            {
                continue;
            }

            if (file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var line in File.ReadLines(file))
                {
                    if (SkippedLine().IsMatch(line))
                    {
                        continue;
                    }

                    foreach (Match literal in Literal().Matches(line))
                    {
                        if (IsPhrase(literal.Groups[1].Value))
                        {
                            // Trimmed: a literal cut at a quote inside an interpolation would end in a space.
                            yield return $"{relative} | {literal.Groups[1].Value.Trim()}";
                        }
                    }
                }
            }
            else if (file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var line in File.ReadLines(file))
                {
                    if (line.Contains("<!--", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    foreach (Match attribute in XamlAttribute().Matches(line))
                    {
                        var value = attribute.Groups[2].Value;
                        if (Regex.IsMatch(value, "[A-Za-z]{3,}") && Regex.IsMatch(value, @"[a-z] [a-zA-Z]|[a-z][.!?…]$|^[A-Z][a-z]+$"))
                        {
                            yield return $"{relative} | {attribute.Groups[1].Value}={value}";
                        }
                    }
                }
            }
        }
    }

    /// <summary>Two or more English words read as a phrase (a format's holes don't count).</summary>
    internal static bool IsPhrase(string text)
    {
        var words = Regex.Replace(text, @"\{[^}]*\}", "");
        return Regex.Matches(words, "[A-Za-z][a-z’']{2,}").Count >= 2
               && Regex.IsMatch(words, @"[A-Z][a-z]+ [a-z]|[a-z]+ [a-z]+ [a-z]|[a-z][.!?…]$");
    }

    // Never seen by a person: the capture, smoke, performance and benchmark runners, the crash log, design sample data.
    [GeneratedRegex(@"(^|/)(obj|bin)/|DesignCapture|PerformanceRunner|WheelBenchmark|DesktopSmokeRunner|FrameProfiler|PerformanceMonitor|DesktopCrashLogger|LibraryHealthSamples|IconGeometries|Brushes\.xaml|PearlIconKind")]
    private static partial Regex SkippedFile();

    // The work log, diagnostics, exceptions, comments, attributes, the window's (unshown) status line, process plumbing.
    [GeneratedRegex(@"PearlLog\.|Console\.|Debug\.|Trace\.|throw new|Exception\(|Diagnostic|nameof\(|^\s*\[|^\s*//|^\s*\*|StatusMessage\s*=|new Thread|ArgumentList|GetEnvironmentVariable|Regex|EventCode|LogAsync|WriteLocal")]
    private static partial Regex SkippedLine();

    [GeneratedRegex(@"\$?@?""((?:[^""\\]|\\.)*)""")]
    private static partial Regex Literal();

    // Words in XAML outside {x:Static loc:Strings…} (a binding or a resource starts with "{").
    [GeneratedRegex(@"\b(Text|Content|ToolTip|Header|Title|ActionText|AutomationProperties\.Name|AutomationProperties\.HelpText|FallbackValue)=""([^""{][^""]*)""")]
    private static partial Regex XamlAttribute();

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
