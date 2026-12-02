using System.Windows;
using PearlPhotos.Desktop;

namespace PearlPhotos.Tests;

[CollectionDefinition("WPF design captures", DisableParallelization = true)]
public sealed class WpfDesignCaptureCollection
{
}

/// <summary>Settings reflows at compact widths: the side column goes, the sections stay (T26).</summary>
public sealed class SettingsLayoutTests
{
    [Fact]
    public void Settings_reflows_at_compact_widths()
    {
        var root = FindRepositoryRoot();
        var xaml = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        var codeBehind = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "MainWindow.xaml.cs"));

        Assert.Contains("SizeChanged=\"SettingsLayoutGrid_SizeChanged\"", xaml);
        Assert.Contains("SettingsSideColumn.Width = isCompact ? new GridLength(0)", codeBehind);
        Assert.Contains("SettingsSidebar.Visibility = isCompact ? Visibility.Collapsed : Visibility.Visible;", codeBehind);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PearlPhotos.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }
}
