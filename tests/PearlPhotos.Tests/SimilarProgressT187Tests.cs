using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// T187: while the search runs, the page shows how far it is ("Checked 3,200 of 10,000 photos" and a bar), groups show as
/// they are found, and only a search that has ended says "No similar photos found". Progress goes out a few times a
/// second at most.
/// </summary>
public sealed class SimilarProgressT187Tests
{
    private static (SimilarPhotosViewModel Screen, FakeSimilarService Search) Empty()
    {
        var search = new FakeSimilarService { Progress = new SimilarSearchProgress(SimilarSearchState.Running, 3_200, 10_000, 0, TimeSpan.FromMinutes(3), []) };
        var library = LibraryPaths.FromRoot(Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests", "similar-t187"));
        var screen = new SimilarPhotosViewModel(search, () => library, (_, _) => throw new NotSupportedException(), (_, _) => throw new NotSupportedException());
        return (screen, search);
    }

    private static void InRussian(Func<Task> test)
        => WalkthroughUiTests.RunUi(async () =>
        {
            try
            {
                PearlLanguage.Apply(UiLanguage.Russian);
                await test();
            }
            finally
            {
                PearlLanguage.Apply(UiLanguage.English);
            }
        });

    private static string Space => PearlLanguage.Russian.NumberFormat.NumberGroupSeparator;

    [Fact]
    public void While_the_search_runs_the_page_says_how_far_it_is_and_never_that_nothing_was_found()
        => InRussian(async () =>
        {
            var (screen, search) = Empty();
            await screen.OpenAsync();
            Assert.True(screen.IsSearchVisible);
            Assert.False(screen.IsSearchStarting);
            Assert.StartsWith($"Проверено 3{Space}200 из 10{Space}000 снимков", screen.SearchText);
            Assert.Equal(0.32, screen.SearchValue, 3);
            Assert.Equal("Пока ничего не найдено", screen.HeroTitle);

            // Photos waiting for their thumbnails: still looking, not "nothing found".
            search.Raise(new SimilarSearchProgress(SimilarSearchState.WaitingForThumbnails, 9_800, 10_000, 200, null, []));
            Assert.True(screen.IsSearchVisible);
            Assert.False(screen.IsSearchDone);
            Assert.Equal("Пока ничего не найдено", screen.HeroTitle);

            // The search has ended and found nothing: said honestly, the card goes.
            search.Raise(new SimilarSearchProgress(SimilarSearchState.Done, 10_000, 10_000, 0, TimeSpan.Zero, []));
            Assert.False(screen.IsSearchVisible);
            Assert.True(screen.IsSearchDone);
            Assert.Equal("Похожих снимков не нашлось", screen.HeroTitle);
        });

    [Fact]
    public void Before_the_first_news_the_card_is_there_counting()
        => InRussian(async () =>
        {
            var (screen, _) = Empty();
            screen.ApplyProgress(null);
            Assert.True(screen.IsSearchVisible);
            Assert.True(screen.IsSearchStarting);
            Assert.Equal("Pearl считает, сколько снимков проверить…", screen.SearchText);
            screen.ApplyProgress(new SimilarSearchProgress(SimilarSearchState.NotStarted, 0, 0, 0, null, []));
            Assert.True(screen.IsSearchStarting);
            await Task.CompletedTask;
        });

    [Fact]
    public void Groups_found_while_the_search_runs_show_without_waiting_for_its_end()
        => InRussian(async () =>
        {
            var (screen, search) = Empty();
            await screen.OpenAsync();
            Assert.Empty(screen.Months);

            search.Months.Add(new SimilarMonth("2026-11", 2026, 11, 2, 2, 0, 6, 1, false, null, 0, 0, 0, false));
            search.Raise(new SimilarSearchProgress(SimilarSearchState.Running, 5_000, 10_000, 0, TimeSpan.FromMinutes(2), [], GroupsFound: 2));
            for (var wait = 0; wait < 100 && screen.Months.Count == 0; wait++)
            {
                await Task.Delay(20);
            }

            Assert.Single(screen.Months);
            Assert.True(screen.IsSearchVisible);
        });

    [Fact]
    public async Task The_engine_tells_its_groups_as_it_goes_and_at_most_a_few_times_a_second()
    {
        await using var library = await SimilarPhotosServiceTests.Library.CreateAsync();
        var at = new DateTimeOffset(2026, 3, 3, 9, 0, 0, TimeSpan.Zero);
        for (var seed = 0; seed < 12; seed++)
        {
            using var scene = SimilarScenes.Scene(300 + seed, 400, 300);
            using var frame = SimilarScenes.Frame(scene, seed, 0.005);
            await library.AddAsync(scene, at.AddDays(seed));
            await library.AddAsync(frame, at.AddDays(seed).AddSeconds(1));
        }

        // Every batch says how far it is and finds the groups again: groups are told before the end.
        var eager = new SimilarPhotosService(batchSize: 4, cacheFor: TimeSpan.Zero) { TimeZone = TimeZoneInfo.Utc, ProgressInterval = TimeSpan.Zero, RegroupInterval = TimeSpan.Zero };
        var told = new List<SimilarSearchProgress>();
        eager.ProgressChanged += (_, progress) => { lock (told) { told.Add(progress); } };
        await eager.StartSearchAsync(library.Paths);
        await eager.CurrentPass;
        Assert.Contains(told, progress => progress.State == SimilarSearchState.Running && progress.GroupsFound > 0 && progress.Done < progress.Total);
        Assert.Equal(12, told[^1].GroupsFound);

        // As it ships: a quarter of a second between two pieces of news at least (the last one always goes).
        Assert.Equal(TimeSpan.FromMilliseconds(250), SimilarPhotosService.ProgressEvery);
        await using var second = await SimilarPhotosServiceTests.Library.CreateAsync();
        for (var index = 0; index < 60; index++)
        {
            using var scene = SimilarScenes.Scene(500 + index, 200, 150);
            await second.AddAsync(scene, at.AddDays(index));
        }

        var calm = new SimilarPhotosService(batchSize: 1, cacheFor: TimeSpan.Zero) { TimeZone = TimeZoneInfo.Utc };
        var times = new List<long>();
        var clock = Stopwatch.StartNew();
        calm.ProgressChanged += (_, _) => { lock (times) { times.Add(clock.ElapsedMilliseconds); } };
        await calm.StartSearchAsync(second.Paths);
        await calm.CurrentPass;
        var gaps = times.Zip(times.Skip(1), (a, b) => b - a).ToList();
        // Batches of one photo (about 2 ms each): without the limit there would be 60 pieces of news. The last batch's news
        // and "done" always go, right after each other.
        Assert.True(times.Count < 60 / 2, $"{times.Count} pieces of news");
        Assert.True(gaps.SkipLast(2).All(gap => gap >= 200), string.Join(", ", gaps));
    }

    [Fact]
    public void A_picture_of_the_page_while_it_searches()
    {
        if (Environment.GetEnvironmentVariable("PEARL_T187_SHOTS") is not { Length: > 0 } folder)
        {
            return;
        }

        WalkthroughUiTests.RunUi(async () =>
        {
            Directory.CreateDirectory(folder);
            PearlLanguage.Apply(UiLanguage.Russian);
            try
            {
                var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
                await new AppSettingsService(settingsFile).SaveAsync(new AppSettings { OnboardingCompleted = true, UpdateCheckConsent = false });
                await using var shell = await BackupsScreenT114Tests.Screen.CreateAsync(settingsFile);
                var viewModel = shell.ViewModel;
                // A 98k library a third of the way, no group yet.
                var (_, search) = Empty();
                search.Progress = new SimilarSearchProgress(SimilarSearchState.Running, 34_120, 98_536, 0, TimeSpan.FromSeconds(150), []);
                viewModel.SimilarServiceOverride = search;
                var window = BackupsPicturesT114Tests.Show(viewModel, 1920, 1080);
                try
                {
                    await viewModel.StartAsync(null);
                    viewModel.NavigateToPage(LibraryShellViewModel.SimilarPage);
                    await viewModel.SimilarPageLoad;
                    await WalkthroughUiTests.SettleAsync();
                    await Task.Delay(600);
                    await WalkthroughUiTests.SettleAsync();
                    BackupsPicturesT114Tests.Save(window, Path.Combine(folder, "similar-searching-ru-light-1920.png"), 0);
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
}
