using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T166: a shot whose preview isn't there. Shot 3 of the November burst never loads ("Loading…" after a second, never
/// before); its copy has no preview at all ("No preview"; it can still be picked, and "This shot" names its file).
/// The pictures for the owner: PEARL_T166_SHOTS.
/// </summary>
[Collection("Pearl language")]
public sealed class SimilarLoadingT166Tests
{
    private static readonly string Pictures = Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests", "similar-pictures");

    /// <summary>Thumbnails for the test: "never-ready" waits (until the test lets it go), a missing file fails.</summary>
    private sealed class Thumbnails : IDisposable
    {
        private readonly ManualResetEventSlim release = new(false);

        public Thumbnails()
            => Cache = new ThumbnailImageCache(64L * 1024 * 1024, path =>
            {
                if (path.Contains("never-ready", StringComparison.OrdinalIgnoreCase))
                {
                    release.Wait(TimeSpan.FromMinutes(2));
                    return null;
                }

                if (!File.Exists(path))
                {
                    return null;
                }

                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 320;
                image.UriSource = new Uri(path);
                image.EndInit();
                image.Freeze();
                return image;
            });

        public ThumbnailImageCache Cache { get; }

        public void Dispose() => release.Set();
    }

    /// <summary>
    /// Shot 3 of the burst waits for ever; its copy's preview file isn't there (or, <paramref name="copyHasNone"/>, the
    /// copy has no preview at all: the window asks for shot 3 more than once, and each ask holds one of the cache's two
    /// readers here, so a file that fails would wait behind them).
    /// </summary>
    private static FakeSimilarService Search(bool copyHasNone = false)
    {
        var search = FakeSimilarService.Mock(Pictures);
        var groups = search.Groups["2026-11"];
        var index = groups.FindIndex(group => group.GroupId == "g-dacha");
        groups[index] = groups[index] with
        {
            Frames = groups[index].Frames.Select(frame => frame.AssetId switch
            {
                "n1-2" => frame with { ThumbnailPath = Path.Combine(Pictures, "never-ready.png") },
                "n1-2-copy" => frame with { ThumbnailPath = copyHasNone ? null : Path.Combine(Pictures, "no-preview-was-made.png") },
                _ => frame
            }).ToList()
        };
        return search;
    }

    private static async Task Until(Func<bool> done, string what)
    {
        for (var wait = 0; wait < 100 && !done(); wait++)
        {
            await Task.Delay(50);
        }

        Assert.True(done(), what);
    }

    [Fact]
    public void A_shot_without_its_preview_shows_a_sign_says_loading_after_a_second_and_still_can_be_picked()
        => WalkthroughUiTests.RunUi(async () =>
        {
            try
            {
                PearlLanguage.Apply(UiLanguage.Russian);
                using var thumbnails = new Thumbnails();
                var library = LibraryPaths.FromRoot(Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests", "similar-library"));
                var screen = new SimilarPhotosViewModel(Search(), () => library,
                    (_, groups) => Task.FromResult(new KeepAndTrashAction("a-1", DateTimeOffset.UtcNow, [], [], [], [], [], [])),
                    (_, action) => Task.FromResult(new KeepAndTrashUndoResult(0, 0, 0, [])),
                    thumbnails: thumbnails.Cache);
                await screen.OpenAsync();
                await screen.OpenMonthAsync(screen.StartMonth);
                var group = screen.CurrentGroup!;
                var shot3 = group.Frames[2];
                var copy = group.Frames[3];
                Assert.Equal("n1-2", shot3.Frame.AssetId);
                Assert.Equal("n1-2-copy", copy.Frame.AssetId);

                // Asked for: no picture, and nothing said in the first second (a quick preview never flashes "Loading…").
                _ = shot3.Thumbnail;
                _ = copy.Thumbnail;
                _ = group.Frames[0].Thumbnail;
                Assert.Equal("", shot3.PreviewText);
                Assert.False(shot3.HasPreviewText);

                // The copy's preview can't be made: "No preview" at once it is known, never "Loading…".
                await Until(() => copy.HasNoPreview, "the copy's preview failed");
                Assert.Equal("Нет превью", copy.PreviewText);
                Assert.Null(copy.Thumbnail);

                // Shot 1 comes: nothing under it.
                await Until(() => group.Frames[0].Thumbnail is not null, "shot 1's preview came");
                Assert.Equal("", group.Frames[0].PreviewText);

                // Over a second: "Loading…" under shot 3's sign.
                await Until(() => shot3.PreviewText.Length > 0, "shot 3 says it is loading");
                Assert.Equal("Загрузка…", shot3.PreviewText);
                Assert.False(shot3.HasNoPreview);

                // Shot 3 picked: the stage has no picture: the sign and "Loading…".
                screen.ShowFrameCommand.Execute(shot3);
                Assert.Same(shot3, screen.CurrentFrame);
                Assert.True(screen.IsCurrentPictureMissing);
                Assert.Equal("Загрузка…", screen.CurrentPlaceholderText);
                Assert.False(Assert.Single(screen.InfoCards).HasNoPreview);

                // The copy picked: it can be, and kept; "This shot" names its file and says "No preview".
                screen.ShowFrameCommand.Execute(copy);
                Assert.Same(copy, screen.CurrentFrame);
                Assert.True(screen.IsCurrentPictureMissing);
                Assert.Equal("Нет превью", screen.CurrentPlaceholderText);
                var info = Assert.Single(screen.InfoCards);
                Assert.True(info.HasNoPreview);
                Assert.Equal(copy.Frame.OriginalFilename, info.NoPreviewName);
                screen.HandleKey(Key.Space, control: false);
                Assert.True(copy.IsKept);

                // Comparing: the contender without a picture has its own sign.
                screen.ShowFrameCommand.Execute(group.Frames[0]);
                screen.HandleKey(Key.C, control: false);
                while (screen.CompareFrame is { } contender && !ReferenceEquals(contender, copy))
                {
                    screen.HandleKey(Key.Right, control: false);
                }

                Assert.True(screen.IsComparePictureMissing);
                Assert.Equal("Нет превью", screen.ComparePlaceholderText);
                Assert.True(screen.InfoCards[1].HasNoPreview);
            }
            finally
            {
                PearlLanguage.Apply(UiLanguage.English);
            }
        });

    // Pictures for the owner (only when PEARL_T166_SHOTS names a folder) -----------------------------------------------

    [Fact]
    [Trait("Category", "Slow")]
    public void Pictures_of_a_group_with_a_shot_not_loaded()
    {
        if (Environment.GetEnvironmentVariable("PEARL_T166_SHOTS") is not { Length: > 0 } folder)
        {
            return;
        }

        WalkthroughUiTests.RunUi(async () =>
        {
            Directory.CreateDirectory(folder);
            var themes = new ThemeManager(Application.Current.Resources, new BackupsPicturesT114Tests.LightSystem());
            try
            {
                foreach (var (language, theme) in new[] { (UiLanguage.Russian, AppTheme.Light), (UiLanguage.English, AppTheme.Dark) })
                {
                    PearlLanguage.Apply(language);
                    themes.Apply(theme);
                    await PicturesAsync(folder, $"{(language == UiLanguage.Russian ? "ru" : "en")}-{theme.ToString().ToLowerInvariant()}");
                }
            }
            finally
            {
                themes.Apply(AppTheme.Light);
                PearlLanguage.Apply(UiLanguage.English);
            }
        }, TimeSpan.FromMinutes(5));
    }

    private static async Task PicturesAsync(string folder, string tag)
    {
        var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        await new AppSettingsService(settingsFile).SaveAsync(new AppSettings { OnboardingCompleted = true, UpdateCheckConsent = false, SimilarPhotosOpened = true });
        await using var screen = await BackupsScreenT114Tests.Screen.CreateAsync(settingsFile);
        using var thumbnails = new Thumbnails();
        var viewModel = screen.ViewModel;
        viewModel.SimilarServiceOverride = Search(copyHasNone: true);
        viewModel.SimilarThumbnailsOverride = thumbnails.Cache;
        var window = BackupsPicturesT114Tests.Show(viewModel, 1920, 1080);
        try
        {
            async Task ShootAsync(string name)
            {
                await WalkthroughUiTests.SettleAsync();
                await Task.Delay(1500);
                await WalkthroughUiTests.SettleAsync();
                BackupsPicturesT114Tests.Save(window, Path.Combine(folder, $"{name}-{tag}-1920.png"), 0);
            }

            await viewModel.StartAsync(null);
            viewModel.NavigateToPage(LibraryShellViewModel.SimilarPage);
            await viewModel.SimilarPageLoad;
            var similar = viewModel.SimilarPhotos;
            await similar.OpenMonthAsync(similar.StartMonth);

            // The copy of shot 3 picked: no preview (the stage and "This shot" say so); shot 3 still loading after a second.
            similar.ShowFrameCommand.Execute(similar.CurrentGroup!.Frames[3]);
            await ShootAsync("1-no-preview");

            // Shot 3 picked: still loading.
            similar.ShowFrameCommand.Execute(similar.CurrentGroup.Frames[2]);
            await ShootAsync("2-loading");
        }
        finally
        {
            window.Close();
        }
    }
}
