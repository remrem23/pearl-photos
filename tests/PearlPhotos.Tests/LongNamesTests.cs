using System.Globalization;
using System.IO;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T56 (P12 of the pre-beta review, and what T53 and T54 left): long names and paths are cut in the middle without
/// breaking an emoji or a network path, a camera's maker is said once, "1 file" and "No files", the viewer's keys are
/// the same for photos and videos, zoom and turn are a photo's, "Imported today", and the Catalog backups row knows of a
/// backup made just now.
/// </summary>
[Collection("WPF design captures")]
public sealed class LongNamesTests
{
    // Names and paths ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(@"C:\Users\anna\Pictures\Archive\2019\Family\Отпуск 2024", 40, @"C:\Users\…\Family\Отпуск 2024")]
    [InlineData(@"\\nas\photos\Archive\2019\Family\Holidays\Summer at the sea", 44, @"\\nas\photos\Archive\…\Summer at the sea")]
    public void A_path_loses_its_middle_and_keeps_its_start_and_its_folder(string path, int max, string expected)
    {
        var shown = TextFit.ShortenPath(path, max);
        Assert.Equal(expected, shown);
        Assert.True(TextFit.Length(shown) <= max);
    }

    [Fact]
    public void A_network_path_keeps_its_two_backslashes_and_an_emoji_is_never_cut_in_half()
    {
        var network = TextFit.ShortenPath(@"\\server\share\" + new string('x', 120) + @"\Отпуск 🏖", 40);
        Assert.StartsWith(@"\\server\share\", network, StringComparison.Ordinal);
        Assert.EndsWith(@"\Отпуск 🏖", network, StringComparison.Ordinal);

        // Emoji everywhere, every cut length: never a lone half of a pair, never the replacement character.
        var name = "Мой 📱 iPhone 15 Pro Max 🏖🏖🏖 очень длинное имя 👨‍👩‍👧 конец";
        var path = @"D:\Фото 📷\" + string.Join('\\', Enumerable.Repeat("Папка 🏖 с эмодзи", 8)) + @"\Последняя 🐶";
        for (var max = 4; max < 70; max++)
        {
            foreach (var shown in new[] { TextFit.ShortenMiddle(name, max), TextFit.ShortenEnd(name, max), TextFit.ShortenPath(path, max) })
            {
                Assert.DoesNotContain('\uFFFD', shown);
                for (var index = 0; index < shown.Length; index++)
                {
                    if (char.IsHighSurrogate(shown[index]))
                    {
                        Assert.True(index + 1 < shown.Length && char.IsLowSurrogate(shown[index + 1]), $"{max}: {shown}");
                    }
                    else
                    {
                        Assert.False(char.IsLowSurrogate(shown[index]) && (index == 0 || !char.IsHighSurrogate(shown[index - 1])), $"{max}: {shown}");
                    }
                }

                Assert.True(TextFit.Length(shown) <= max, $"{max}: {shown}");
            }
        }

        // The family emoji (several characters joined) is one character as read: kept whole or not at all.
        Assert.DoesNotContain("👨‍👩", TextFit.ShortenMiddle("ab👨‍👩‍👧cd", 4).Replace("👨‍👩‍👧", ""), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Canon", "Canon EOS 5D", "Canon EOS 5D")]
    [InlineData("NIKON CORPORATION", "NIKON D750", "Nikon D750")]
    [InlineData("OLYMPUS IMAGING CORP.", "E-M10MarkII", "Olympus E-M10MarkII")]
    [InlineData("OLYMPUS IMAGING CORP.", "OLYMPUS E-M5", "Olympus E-M5")]
    [InlineData("Apple", "iPhone 15 Pro", "Apple iPhone 15 Pro")]
    [InlineData("SONY", "ILCE-7M3", "Sony ILCE-7M3")]
    [InlineData(null, "Pixel 8", "Pixel 8")]
    [InlineData("FUJIFILM", null, "Fujifilm")]
    public void A_camera_says_its_maker_once(string? make, string? model, string expected)
        => Assert.Equal(expected, CameraName.Format(make, model));

    [Fact]
    public void A_camera_with_nothing_known_says_so()
    {
        Assert.Null(CameraName.Format(null, " "));
        Assert.Equal("Camera info unavailable", DesktopMetadataFormatter.FormatCamera(null, null));
        Assert.Equal("Nikon D750", DesktopMetadataFormatter.FormatCamera("NIKON CORPORATION", "NIKON D750"));
    }

    [Fact]
    public void A_folder_counts_one_file_no_files_and_many()
    {
        LibraryFolderRowViewModel Row(int files)
            => new(new LibraryFolder("f", "Holidays", @"D:\Holidays", LibraryFolderKind.UserMedia, true, false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, FileCount: files), null);

        Assert.Equal("No files", Row(0).FileCountLabel);
        Assert.Equal("1 file", Row(1).FileCountLabel);
        Assert.Equal($"{PearlPhotos.Core.Localization.PearlFormat.Number(1204)} files", Row(1204).FileCountLabel);
    }

    [Fact]
    public void Long_names_are_cut_beside_their_numbers_and_badges_never_pushed_out()
    {
        var main = ReadDesktop("MainWindow.xaml");
        // Settings → Library folders: the name shrinks, the count stays after it.
        var folderTitle = Between(main, "<Grid x:Name=\"LibraryFolderTitle\" HorizontalAlignment=\"Left\">", "</Grid>");
        Assert.Contains("TextTrimming=\"CharacterEllipsis\"", folderTitle, StringComparison.Ordinal);
        Assert.Contains("Text=\"{Binding FileCountLabel}\"", folderTitle, StringComparison.Ordinal);
        // The sidebar: the words whole, wrapped (T120); the progress count on its own line, never cut.
        var sidebar = Between(main, "<StackPanel x:Name=\"SidebarLibraryStatus\"", "</WrapPanel>");
        Assert.Contains("Text=\"{Binding CardCount}\"", sidebar, StringComparison.Ordinal);
        Assert.Contains("TextWrapping=\"Wrap\" TextTrimming=\"None\"", sidebar, StringComparison.Ordinal);
        // The import result: cut, whole in the tooltip.
        Assert.Contains("ToolTip=\"{Binding FolderImportRunningName}\"", main, StringComparison.Ordinal);
        // The Source list: the import's name first, the date after it, a list that scrolls and keeps its width.
        var source = Between(main, "<ComboBox x:Name=\"GallerySourceBox\"", "</ComboBox>");
        Assert.Contains("<VirtualizingStackPanel />", source, StringComparison.Ordinal);
        Assert.Contains("Text=\"{Binding DisplayName}\" TextTrimming=\"CharacterEllipsis\"", source, StringComparison.Ordinal);
        Assert.Contains("MaxWidth=\"320\"", source, StringComparison.Ordinal);
        // The iPhone's name: cut, whole in the tooltip.
        var iphone = ReadDesktop("Views", "IPhoneImportView.xaml");
        Assert.Matches(@"x:Name=""IPhoneShowcaseName""[^>]*ToolTip=""\{Binding IPhoneShowcaseName\}""[^>]*TextTrimming=""CharacterEllipsis""", iphone.Replace("\r\n", " ").Replace("\n", " "));

        var viewModel = new LibraryShellViewModel();
        viewModel.UpdatePhotoDetailsProgress(1_240_000);
        viewModel.UpdatePhotoDetailsProgress(1_000_000);
        Assert.Equal("Pearl is finishing dates and previews:", viewModel.SidebarLibraryStatusLabel);
        Assert.Equal($"{PearlPhotos.Core.Localization.PearlFormat.Number(240_000)} of {PearlPhotos.Core.Localization.PearlFormat.Number(1_240_000)}", viewModel.SidebarLibraryStatusCount);
        viewModel.UpdatePhotoDetailsProgress(0);
        Assert.Equal("", viewModel.SidebarLibraryStatusCount);
    }

    // The viewer -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task On_a_video_arrows_step_shift_arrows_seek_F_is_a_favorite_and_F11_is_full_screen()
    {
        var (paths, source) = await CreateLibraryAsync();
        try
        {
            var viewer = new ViewerViewModel(new DesktopLibraryCoordinator(), paths, new LibraryCatalogQuery());
            var assets = await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery());
            var video = assets.Single(asset => asset.MediaType == MediaType.Video);
            await viewer.LoadAsync(video.AssetId);
            viewer.SetVideoDuration(TimeSpan.FromSeconds(6));

            // Zoom and turn are a photo's: resting on a video (T186: in their places, so the bar keeps its width).
            Assert.False(viewer.IsPhotoLike);
            Assert.False(viewer.ZoomInCommand.CanExecute(null));
            Assert.False(viewer.RotateRightCommand.CanExecute(null));
            Assert.Matches(@"x:Name=""PhotoTools""[^>]*IsEnabled=""\{Binding IsPhotoLike\}""", ReadDesktop("ViewerWindow.xaml"));

            Assert.True(viewer.HandleVideoKey(Key.Right, ModifierKeys.Shift));
            Assert.Equal(TimeSpan.FromSeconds(5), viewer.VideoPosition);
            Assert.False(viewer.HandleVideoKey(Key.Right, ModifierKeys.None));
            Assert.False(viewer.HandleVideoKey(Key.F, ModifierKeys.None));
            Assert.True(viewer.HandleVideoKey(Key.F11, ModifierKeys.None));
            Assert.True(viewer.IsFullScreen);
            Assert.True(viewer.HandleVideoKey(Key.Escape, ModifierKeys.None));
            Assert.False(viewer.IsFullScreen);

            // The player's buttons say their keys.
            Assert.Contains("F11", viewer.FullScreenToolTip, StringComparison.Ordinal);
            Assert.Contains("Space", viewer.PlayPauseToolTip, StringComparison.Ordinal);
            Assert.Contains("(M)", viewer.MuteToolTip, StringComparison.Ordinal);
            var window = ReadDesktop("ViewerWindow.xaml");
            Assert.Contains("ToolTip=\"Seek (Shift+Left and Shift+Right: 5 s)\"", window, StringComparison.Ordinal);
            Assert.Contains("MouseLeftButtonDown=\"VideoSurface_MouseLeftButtonDown\"", window, StringComparison.Ordinal);

            // "Imported today", inside the sentence (the grid's day header stays "Today").
            Assert.StartsWith("Imported today · ", viewer.DisplayDateLabel, StringComparison.Ordinal);
            Assert.Equal("Today", DesktopMetadataFormatter.FormatCalendarDay(2026, 10, 28, new DateTime(2026, 10, 28)));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    // Library health ----------------------------------------------------------------------------------------------

    [Trait("Category", "Slow")]
    [Fact]
    public async Task The_Catalog_backups_row_knows_of_a_backup_made_just_now()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(Path.Combine(folder, "settings.json")));
            await viewModel.OpenLibraryAsync(Path.Combine(folder, "Library"));
            await viewModel.LibraryHealthLoad;
            await viewModel.RunLibraryHealthCheckAsync(HealthCheckDepth.Quick);
            var monitor = viewModel.LibraryHealthMonitor!;
            Assert.StartsWith("No catalog copy yet.", viewModel.LibraryHealth.Area(LibraryHealthReportService.BackupsKey)!.Sentence, StringComparison.Ordinal);
            var checks = monitor.ChecksStarted;

            await viewModel.BackupDatabaseAsync();
            var backups = viewModel.LibraryHealth.Area(LibraryHealthReportService.BackupsKey)!;
            Assert.Equal(HealthAreaState.Healthy, backups.State);
            Assert.StartsWith("Last copy today at ", backups.Sentence, StringComparison.Ordinal);
            Assert.Equal(checks, monitor.ChecksStarted);
            Assert.False(viewModel.IsHealthBackupsAttention);
            await viewModel.ShutdownAsync();
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    // Helpers -----------------------------------------------------------------------------------------------------

    private static async Task<(LibraryPaths Paths, string Source)> CreateLibraryAsync()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(source);
        TestImageFactory.CreatePng(Path.Combine(source, "photo.png"), 64, 48);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Video", "black-start-h264.mp4"), Path.Combine(source, "clip.mp4"));
        await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);
        return (paths, source);
    }

    private static string Between(string text, string start, string end)
    {
        var from = text.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, $"not found: {start}");
        var to = text.IndexOf(end, from + 1, StringComparison.Ordinal);
        Assert.True(to > from, $"not found after it: {end}");
        return text[from..to];
    }

    private static string ReadDesktop(params string[] parts)
        => SourceText.Read(Path.Combine([FindRepositoryRoot(), "src", "PearlPhotos.Desktop", .. parts]));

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
