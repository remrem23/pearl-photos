using System.Diagnostics;
using ImageMagick;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Media.Similar;
using PearlPhotos.Storage;
using PearlPhotos.Workers;
using Xunit.Abstractions;

namespace PearlPhotos.Tests;

/// <summary>
/// T158 end to end on a test library: the pass makes fingerprints from the small thumbnails (never the originals), finds a
/// series and a copy, keeps "these are different" and "remove this frame" across a new search, waits for a missing
/// thumbnail, and counts months gone through. All pictures are made here.
/// </summary>
public sealed class SimilarPhotosServiceTests(ITestOutputHelper output)
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

    internal sealed class Library : IAsyncDisposable
    {
        private Library(LibraryPaths paths) => Paths = paths;

        public LibraryPaths Paths { get; }

        public static async Task<Library> CreateAsync() => new(await TestLibraryFactory.CreateInitializedDatabaseAsync());

        /// <summary>A photo in the catalog with its small thumbnail made from <paramref name="picture"/> (null: thumbnail still pending).</summary>
        public async Task<string> AddAsync(MagickImage? picture, DateTimeOffset? taken, string? camera = "Apple|iPhone 15 Pro", string extension = ".jpg",
            int width = 4032, int height = 3024, string? sha = null, string mediaType = "Photo", string? name = null)
        {
            var id = AssetId.New().Value;
            string? small = null;
            if (picture is not null)
            {
                small = $"Cache/Thumbnails/v3/small/{id[..2]}/{id}.jpg";
                var file = Path.Combine(Paths.Root, small);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                using var thumbnail = (MagickImage)picture.Clone();
                thumbnail.Resize(new MagickGeometry(256, 256));
                thumbnail.Quality = 82;
                await thumbnail.WriteAsync(file, MagickFormat.Jpeg);
            }

            await using var connection = new SqliteConnection($"Data Source={Paths.DatabaseFile}");
            await connection.OpenAsync();
            async Task Run(string sql, params (string Name, object? Value)[] values)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = sql;
                foreach (var (key, value) in values)
                {
                    command.Parameters.AddWithValue(key, value ?? DBNull.Value);
                }

                await command.ExecuteNonQueryAsync();
            }

            var now = Utc(DateTimeOffset.UtcNow);
            await Run(
                """
                INSERT INTO assets (id, media_type, library_path, original_filename, library_filename, extension, file_size, taken_at_utc, imported_at_utc, width, height)
                VALUES ($id, $type, $path, $name, $name, $ext, 123456, $taken, $now, $w, $h);
                """,
                ("$id", id), ("$type", mediaType), ("$path", $"Originals/{id}{extension}"), ("$name", name ?? $"IMG_{id[..6]}{extension}"), ("$ext", extension),
                ("$taken", taken is { } t ? Utc(t) : null), ("$now", now), ("$w", width), ("$h", height));
            if (camera is not null)
            {
                var parts = camera.Split('|');
                await Run("INSERT INTO asset_metadata (asset_id, camera_make, camera_model) VALUES ($id, $make, $model);", ("$id", id), ("$make", parts[0]), ("$model", parts[1]));
            }

            await Run(
                "INSERT INTO thumbnail_status (asset_id, small_status, small_path, updated_at_utc) VALUES ($id, $status, $path, $now);",
                ("$id", id), ("$status", small is null ? "Pending" : "Completed"), ("$path", small), ("$now", now));
            await Run("INSERT INTO asset_hashes (asset_id, hash_type, hash_value, created_at_utc) VALUES ($id, 'SHA256', $sha, $now);", ("$id", id), ("$sha", sha ?? id), ("$now", now));
            return id;
        }

        /// <summary>The photos are files in a folder added to the library (<paramref name="root"/>, in <paramref name="subfolder"/>).</summary>
        public async Task PutInFolderAsync(string root, string subfolder, params string[] ids)
        {
            await using var connection = new SqliteConnection($"Data Source={Paths.DatabaseFile}");
            await connection.OpenAsync();
            var folderId = AssetId.New().Value;
            await using (var folder = connection.CreateCommand())
            {
                folder.CommandText = """
                    INSERT INTO library_folders (id, display_name, root_path, kind, is_active, created_at_utc, updated_at_utc)
                    VALUES ($id, $name, $root, 'UserMedia', 1, $now, $now);
                    """;
                folder.Parameters.AddWithValue("$id", folderId);
                folder.Parameters.AddWithValue("$name", Path.GetFileName(root));
                folder.Parameters.AddWithValue("$root", root);
                folder.Parameters.AddWithValue("$now", Utc(DateTimeOffset.UtcNow));
                await folder.ExecuteNonQueryAsync();
            }

            foreach (var id in ids)
            {
                await using var move = connection.CreateCommand();
                move.CommandText = "UPDATE assets SET storage_folder_id = $folder, relative_path_within_folder = $relative, source_mtime_ticks = 1 WHERE id = $id;";
                move.Parameters.AddWithValue("$folder", folderId);
                move.Parameters.AddWithValue("$relative", Path.Combine(subfolder, $"IMG_{id[..6]}.JPG"));
                move.Parameters.AddWithValue("$id", id);
                await move.ExecuteNonQueryAsync();
            }
        }

        /// <summary>The thumbnail of a photo that was waiting is made now.</summary>
        public async Task MakeThumbnailAsync(string id, MagickImage picture)
        {
            var small = $"Cache/Thumbnails/v3/small/{id[..2]}/{id}.jpg";
            var file = Path.Combine(Paths.Root, small);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var thumbnail = (MagickImage)picture.Clone();
            thumbnail.Resize(new MagickGeometry(256, 256));
            await thumbnail.WriteAsync(file, MagickFormat.Jpeg);
            await using var connection = new SqliteConnection($"Data Source={Paths.DatabaseFile}");
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE thumbnail_status SET small_status = 'Completed', small_path = $path WHERE asset_id = $id;";
            command.Parameters.AddWithValue("$path", small);
            command.Parameters.AddWithValue("$id", id);
            await command.ExecuteNonQueryAsync();
        }

        private static string Utc(DateTimeOffset value) => value.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture);

        public ValueTask DisposeAsync()
        {
            SqliteConnection.ClearAllPools();
            TestLibraryFactory.DeleteTempLibrary(Paths.Root);
            return ValueTask.CompletedTask;
        }
    }

    private static SimilarPhotosService NewService() => new(cacheFor: TimeSpan.Zero) { TimeZone = Utc };

    private static async Task SearchAsync(SimilarPhotosService service, LibraryPaths paths)
    {
        await service.StartSearchAsync(paths);
        await service.CurrentPass;
    }

    [Fact]
    public async Task The_search_finds_a_series_and_a_copy_month_by_month_and_leaves_out_what_it_should()
    {
        await using var library = await Library.CreateAsync();
        var november = new DateTimeOffset(2026, 11, 14, 18, 42, 5, TimeSpan.Zero);
        using var scene = SimilarScenes.Scene(1);
        using var second = SimilarScenes.Frame(scene, 7, 0.01);
        using var third = SimilarScenes.Frame(scene, 8, 0.02);
        var burst = new[]
        {
            await library.AddAsync(scene, november),
            await library.AddAsync(second, november.AddSeconds(1)),
            await library.AddAsync(third, november.AddSeconds(3)),
        };

        using var beach = SimilarScenes.Scene(2);
        using var messenger = SimilarScenes.Copy(beach, 1600, 60);
        var march = new DateTimeOffset(2026, 3, 2, 9, 0, 0, TimeSpan.Zero);
        var original = await library.AddAsync(beach, march);
        var copy = await library.AddAsync(messenger, march.AddMonths(5), camera: null, width: 1600, height: 1200);

        // Left out: a screenshot, a video, a panorama, the same file twice (Duplicates'), an unrelated photo stays alone.
        using var other = SimilarScenes.Scene(3);
        await library.AddAsync(other, november.AddSeconds(1), camera: null, extension: ".png", width: 1179, height: 2556);
        await library.AddAsync(scene, november.AddSeconds(2), mediaType: "Video", extension: ".mov");
        await library.AddAsync(scene, november.AddSeconds(2), width: 16000, height: 4000);
        await library.AddAsync(beach, march.AddDays(1), sha: original);
        await library.AddAsync(other, november.AddDays(3));

        var service = NewService();
        Assert.Equal(SimilarSearchState.NotStarted, (await service.GetProgressAsync(library.Paths)).State);
        var reports = new List<SimilarSearchProgress>();
        service.ProgressChanged += (_, progress) => { lock (reports) { reports.Add(progress); } };
        await SearchAsync(service, library.Paths);

        var overview = await service.GetOverviewAsync(library.Paths);
        Assert.Equal(SimilarSearchState.Done, overview.Progress.State);
        Assert.Equal(overview.Progress.Total, overview.Progress.Done);
        Assert.Equal(["2026-11", "2026-03"], overview.Months.Select(month => month.MonthKey));
        Assert.Equal(["2026-11", "2026-03"], overview.Progress.ReadyMonths);
        Assert.NotEmpty(reports);

        var nov = overview.Months[0];
        Assert.Equal((1, 1, 0, 3, 1), (nov.GroupCount, nov.SeriesCount, nov.CopyCount, nov.FrameCount, nov.EstimatedMinutes));
        var series = Assert.Single(await service.GetMonthGroupsAsync(library.Paths, "2026-11"));
        Assert.Equal(SimilarGroupKind.Series, series.Kind);
        Assert.Equal(burst, series.Frames.Select(frame => frame.AssetId));
        Assert.Equal("Apple iPhone 15 Pro", series.CameraName);
        Assert.Equal(november, series.StartedAt);
        Assert.Equal(november.AddSeconds(3), series.EndedAt);
        Assert.All(series.Frames, frame => Assert.True(File.Exists(frame.ThumbnailPath)));
        Assert.Equal("JPEG", series.Frames[0].Format);

        var copies = Assert.Single(await service.GetMonthGroupsAsync(library.Paths, "2026-03"));
        Assert.Equal(SimilarGroupKind.Copy, copies.Kind);
        Assert.Equal([original, copy], copies.Frames.Select(frame => frame.AssetId));
    }

    [Fact]
    public async Task A_messenger_s_copy_of_a_series_frame_is_in_the_series_marked_as_a_copy_of_that_frame()
    {
        await using var library = await Library.CreateAsync();
        var november = new DateTimeOffset(2026, 11, 14, 18, 42, 5, TimeSpan.Zero);
        using var scene = SimilarScenes.Scene(41);
        using var second = SimilarScenes.Frame(scene, 9, 0.01);
        using var whatsapp = SimilarScenes.Copy(second, 1600, 60);
        var first = await library.AddAsync(scene, november);
        var middle = await library.AddAsync(second, november.AddSeconds(1));
        var copy = await library.AddAsync(whatsapp, november.AddDays(2), camera: null, width: 1600, height: 1200);

        var service = NewService();
        await SearchAsync(service, library.Paths);
        var series = Assert.Single(await service.GetMonthGroupsAsync(library.Paths, "2026-11"));
        Assert.Equal(SimilarGroupKind.Series, series.Kind);
        Assert.Equal([first, middle, copy], series.Frames.Select(frame => frame.AssetId));
        var copied = series.Frames[2];
        Assert.Equal((middle, 2), (copied.CopyOfAssetId, copied.CopyOfFrameNumber));
        Assert.Equal((1600, 1200), (copied.Width, copied.Height));
        Assert.All(series.Frames.Take(2), frame => Assert.Null(frame.CopyOfAssetId));
        var month = (await service.GetOverviewAsync(library.Paths)).Months.Single();
        Assert.Equal((1, 1, 0, 3), (month.GroupCount, month.SeriesCount, month.CopyCount, month.FrameCount));

        // Taken out of the group, the copy doesn't come back.
        await service.RemoveFrameFromGroupAsync(library.Paths, series.GroupId, copy);
        Assert.Equal([first, middle], Assert.Single(await service.GetMonthGroupsAsync(library.Paths, "2026-11")).Frames.Select(frame => frame.AssetId));
    }

    [Fact]
    public async Task A_frame_names_its_RAW_pair_and_a_group_names_its_folder()
    {
        await using var library = await Library.CreateAsync();
        var at = new DateTimeOffset(2026, 11, 14, 18, 42, 5, TimeSpan.Zero);
        using var scene = SimilarScenes.Scene(51);
        using var second = SimilarScenes.Frame(scene, 4, 0.01);
        var first = await library.AddAsync(scene, at, name: "DSC_0101.JPG");
        var next = await library.AddAsync(second, at.AddSeconds(1), name: "DSC_0102.JPG");
        // The RAW shot with the first JPEG (same name, same second); a RAW of another name pairs with nothing.
        var raw = await library.AddAsync(scene, at, extension: ".nef", name: "DSC_0101.NEF");
        await library.AddAsync(second, at.AddSeconds(1), extension: ".nef", name: "DSC_9999.NEF");
        await library.PutInFolderAsync(@"D:\Photo", "Dacha 2026", first, next, raw);

        var service = NewService();
        await SearchAsync(service, library.Paths);
        var group = Assert.Single(await service.GetMonthGroupsAsync(library.Paths, "2026-11"), group => group.Frames.Any(frame => frame.AssetId == first));
        Assert.Equal("Dacha 2026", group.FolderName);
        Assert.Equal(raw, group.Frames.Single(frame => frame.AssetId == first).RawPairAssetId);
        Assert.Null(group.Frames.Single(frame => frame.AssetId == next).RawPairAssetId);
        Assert.DoesNotContain(group.Frames, frame => frame.AssetId == raw);

        Assert.Equal("Dacha 2026", SimilarPhotosService.FolderName(@"D:\Photo\Dacha 2026\"));
        Assert.Equal("Apple iPhone", SimilarPhotosService.FolderName("Apple iPhone"));
        Assert.Null(SimilarPhotosService.FolderName(null));
    }

    [Fact]
    public async Task A_month_s_mark_can_be_taken_back_after_the_whole_portion_is_undone()
    {
        await using var library = await Library.CreateAsync();
        var at = new DateTimeOffset(2026, 7, 7, 7, 0, 0, TimeSpan.Zero);
        using var scene = SimilarScenes.Scene(61);
        using var frame = SimilarScenes.Frame(scene, 6, 0.005);
        await library.AddAsync(scene, at);
        await library.AddAsync(frame, at.AddSeconds(1));
        var service = NewService();
        await SearchAsync(service, library.Paths);

        await service.MarkMonthReviewedAsync(library.Paths, "2026-07", kept: 1, trashed: 1);
        Assert.True((await service.GetOverviewAsync(library.Paths)).Months.Single().IsReviewed);

        await service.UnmarkMonthReviewedAsync(library.Paths, "2026-07");
        var overview = await service.GetOverviewAsync(library.Paths);
        var month = overview.Months.Single();
        Assert.False(month.IsReviewed);
        Assert.Equal((0, 0), (month.KeptCount, month.TrashedCount));
        Assert.Equal((0, 0), (overview.MonthsReviewed, overview.TotalTrashed));
        Assert.Equal(1, month.GroupCount);

        // Taking back a mark that isn't there is nothing.
        await service.UnmarkMonthReviewedAsync(library.Paths, "2026-07");
    }

    [Fact]
    public async Task Different_and_a_removed_frame_are_kept_through_a_new_search_and_can_be_given_back()
    {
        await using var library = await Library.CreateAsync();
        var at = new DateTimeOffset(2026, 10, 3, 10, 0, 0, TimeSpan.Zero);
        using var scene = SimilarScenes.Scene(11);
        using var b = SimilarScenes.Frame(scene, 1, 0.005);
        using var c = SimilarScenes.Frame(scene, 2, 0.01);
        using var other = SimilarScenes.Scene(12);
        using var e = SimilarScenes.Frame(other, 3, 0.005);
        var first = new[] { await library.AddAsync(scene, at), await library.AddAsync(b, at.AddSeconds(1)), await library.AddAsync(c, at.AddSeconds(2)) };
        var second = new[] { await library.AddAsync(other, at.AddHours(1)), await library.AddAsync(e, at.AddHours(1).AddSeconds(1)) };

        var service = NewService();
        await SearchAsync(service, library.Paths);
        var groups = await service.GetMonthGroupsAsync(library.Paths, "2026-10");
        Assert.Equal(2, groups.Count);

        // Remove the middle frame of the first; mark the second "these are different".
        await service.RemoveFrameFromGroupAsync(library.Paths, groups[0].GroupId, first[1]);
        await service.MarkDifferentAsync(library.Paths, groups[1].GroupId);

        // A new search (another start of Pearl): the decisions hold.
        var again = NewService();
        await SearchAsync(again, library.Paths);
        var left = Assert.Single(await again.GetMonthGroupsAsync(library.Paths, "2026-10"));
        Assert.Equal([first[0], first[2]], left.Frames.Select(frame => frame.AssetId));
        var overview = await again.GetOverviewAsync(library.Paths);
        Assert.Equal(1, overview.Months.Single().DifferentCount);

        // Given back: the second group is there again.
        var dismissals = await again.ListDismissalsAsync(library.Paths);
        Assert.Equal(2, dismissals.Count);
        var different = dismissals.Single(dismissal => dismissal.Kind == SimilarDismissalKind.Different);
        Assert.Equal(second.Order(StringComparer.Ordinal), different.AssetIds.Order(StringComparer.Ordinal));
        await again.RestoreDismissalAsync(library.Paths, different.DismissalId);
        Assert.Equal(2, (await again.GetMonthGroupsAsync(library.Paths, "2026-10")).Count);
    }

    [Fact]
    public async Task A_photo_waits_for_its_thumbnail_and_joins_when_it_is_made_and_a_month_gone_through_is_counted()
    {
        await using var library = await Library.CreateAsync();
        var at = new DateTimeOffset(2026, 9, 9, 9, 0, 0, TimeSpan.Zero);
        using var scene = SimilarScenes.Scene(21);
        using var frame = SimilarScenes.Frame(scene, 5, 0.005);
        await library.AddAsync(scene, at);
        var late = await library.AddAsync(null, at.AddSeconds(1));

        var service = NewService();
        await SearchAsync(service, library.Paths);
        var waiting = await service.GetProgressAsync(library.Paths);
        Assert.Equal(SimilarSearchState.WaitingForThumbnails, waiting.State);
        Assert.Equal(1, waiting.WaitingForThumbnails);
        Assert.Empty(waiting.ReadyMonths);
        Assert.Empty((await service.GetOverviewAsync(library.Paths)).Months);

        // Its thumbnail is made: looking again takes it in by itself.
        await library.MakeThumbnailAsync(late, frame);
        await service.GetOverviewAsync(library.Paths);
        await service.CurrentPass;
        var overview = await service.GetOverviewAsync(library.Paths);
        Assert.Equal(SimilarSearchState.Done, overview.Progress.State);
        Assert.Equal(2, overview.Months.Single().FrameCount);

        await service.MarkMonthReviewedAsync(library.Paths, "2026-09", kept: 1, trashed: 1);
        overview = await service.GetOverviewAsync(library.Paths);
        var month = overview.Months.Single();
        Assert.True(month.IsReviewed);
        Assert.False(month.HasNewSinceReview);
        Assert.Equal((1, 1), (month.KeptCount, month.TrashedCount));
        Assert.Equal((1, 1), (overview.MonthsReviewed, overview.TotalTrashed));
    }

    [Fact]
    public async Task Paused_the_search_waits_and_goes_on_when_resumed()
    {
        await using var library = await Library.CreateAsync();
        using var scene = SimilarScenes.Scene(31);
        await library.AddAsync(scene, new DateTimeOffset(2026, 8, 1, 8, 0, 0, TimeSpan.Zero));
        var service = NewService();
        service.PauseSearch();
        await service.StartSearchAsync(library.Paths);
        await Task.Delay(400);
        Assert.False(service.CurrentPass.IsCompleted);
        Assert.Equal(SimilarSearchState.Paused, (await service.GetProgressAsync(library.Paths)).State);
        service.ResumeSearch();
        await service.CurrentPass;
        Assert.Equal(SimilarSearchState.Done, (await service.GetProgressAsync(library.Paths)).State);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public async Task How_long_fingerprints_take_on_1_500_thumbnails()
    {
        await using var library = await Library.CreateAsync();
        var at = new DateTimeOffset(2025, 1, 1, 9, 0, 0, TimeSpan.Zero);
        var random = new Random(5);
        var made = Stopwatch.StartNew();
        for (var sceneIndex = 0; sceneIndex < 60; sceneIndex++)
        {
            using var scene = SimilarScenes.Scene(1000 + sceneIndex, 400, 300);
            for (var variant = 0; variant < 25; variant++)
            {
                using var picture = variant == 0 ? (MagickImage)scene.Clone() : SimilarScenes.Frame(scene, variant, 0.002 + random.NextDouble() * 0.1);
                // Each scene a burst of 5 frames, then 20 spread over the year.
                var when = variant < 5 ? at.AddDays(sceneIndex * 6).AddSeconds(variant) : at.AddDays(sceneIndex * 6 + variant).AddHours(variant);
                await library.AddAsync(picture, when);
            }
        }

        output.WriteLine($"1,500 thumbnails made in {made.Elapsed.TotalSeconds:0} s");

        // One thumbnail alone, warm.
        var one = Directory.EnumerateFiles(Path.Combine(library.Paths.Root, "Cache"), "*.jpg", SearchOption.AllDirectories).First();
        PhotoFingerprints.FromFile(one);
        var single = Stopwatch.StartNew();
        for (var index = 0; index < 50; index++)
        {
            PhotoFingerprints.FromFile(one);
        }

        var perThumbnail = single.Elapsed.TotalMilliseconds / 50;
        var files = Directory.EnumerateFiles(Path.Combine(library.Paths.Root, "Cache"), "*.jpg", SearchOption.AllDirectories).ToList();
        foreach (var threads in new[] { 1, 2, 4 })
        {
            var clock = Stopwatch.StartNew();
            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = threads }, file => PhotoFingerprints.FromFile(file));
            output.WriteLine($"{files.Count} fingerprints on {threads} thread(s): {clock.Elapsed.TotalSeconds:0.00} s = {clock.Elapsed.TotalMilliseconds / files.Count:0.00} ms each");
        }

        var service = NewService();
        var pass = Stopwatch.StartNew();
        await SearchAsync(service, library.Paths);
        var passTime = pass.Elapsed;
        var group = Stopwatch.StartNew();
        var overview = await service.GetOverviewAsync(library.Paths);
        var groupTime = group.Elapsed;
        output.WriteLine($"one fingerprint: {perThumbnail:0.00} ms; whole pass of 1,500 (2 low-priority workers, saving): {passTime.TotalSeconds:0.00} s = {passTime.TotalMilliseconds / 1500:0.00} ms a photo");
        output.WriteLine($"groups again from the catalog: {groupTime.TotalMilliseconds:0} ms; {overview.Months.Sum(month => month.GroupCount)} groups in {overview.Months.Count} months");
        output.WriteLine($"98,536 photos at that pace: about {passTime.TotalSeconds / 1500 * 98_536 / 60:0.0} min");
        Assert.Equal(SimilarSearchState.Done, overview.Progress.State);
        Assert.True(overview.Months.Sum(month => month.SeriesCount) >= 50, "the bursts are found");
    }
}
