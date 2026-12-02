using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// T129: which exact copy Pearl suggests keeping and why, by the owner's rules in order (albums and Favorites, the main
/// photo folder, the original name, the earliest file date, the longest in the library), after two safety conditions
/// (the copy can be kept; of Live Photos, the one with its movie). And what the screen says about a group, once.
/// </summary>
public sealed class DuplicateKeepRulesTests
{
    private static readonly DateTimeOffset Day = new(2024, 9, 14, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Albums_and_Favorites_come_first_even_against_the_main_folder()
    {
        var inAlbum = Copy("a", "IMG_1.JPG", DuplicatePlaceKind.Downloads) with { AlbumCount = 1, AlbumNames = ["Sea"] };
        var plain = Copy("b", "IMG_1.JPG", DuplicatePlaceKind.PhotoFolder);
        var (keeper, reasons) = DuplicateKeepRules.Choose([plain, inAlbum], filesChecked: true);
        Assert.Equal("a", keeper.AssetId);
        Assert.Equal(DuplicateKeepReason.InAlbumsOrFavorites, reasons[0]);

        var favorite = Copy("c", "IMG_1.JPG", DuplicatePlaceKind.Temporary) with { IsFavorite = true };
        Assert.Equal("c", DuplicateKeepRules.Choose([plain, favorite], filesChecked: true).Keeper.AssetId);
    }

    [Fact]
    public void Then_the_main_photo_folder_your_own_before_Pearls_before_Downloads_Desktop_and_temporary()
    {
        var own = Copy("own", "IMG_1.JPG", DuplicatePlaceKind.PhotoFolder);
        var pearl = Copy("pearl", "IMG_1.JPG", DuplicatePlaceKind.PearlOriginals, DuplicateCopyLocation.PearlOriginals);
        foreach (var passing in new[] { DuplicatePlaceKind.Downloads, DuplicatePlaceKind.Desktop, DuplicatePlaceKind.Temporary })
        {
            var other = Copy("other", "IMG_1.JPG", passing);
            var (keeper, reasons) = DuplicateKeepRules.Choose([other, own], filesChecked: true);
            Assert.Equal("own", keeper.AssetId);
            Assert.Equal([DuplicateKeepReason.InMainPhotoFolder], reasons);
            Assert.Equal("pearl", DuplicateKeepRules.Choose([other, pearl], filesChecked: true).Keeper.AssetId);
        }

        Assert.Equal("own", DuplicateKeepRules.Choose([pearl, own], filesChecked: true).Keeper.AssetId);
    }

    [Theory]
    [InlineData("IMG_1234 - Copy.JPG")]
    [InlineData("IMG_1234 - копия.JPG")]
    [InlineData("IMG_1234 - Копия (2).jpg")]
    [InlineData("IMG_1234 (1).JPG")]
    [InlineData("IMG_1234 copy.jpg")]
    [InlineData("IMG_1234_copy2.jpg")]
    [InlineData("Копия IMG_1234.jpg")]
    [InlineData("Copy of IMG_1234.jpg")]
    public void Then_the_original_name_over_a_copys_name(string copyName)
    {
        Assert.True(DuplicateKeepRules.IsCopyName(copyName));
        var copied = Copy("copy", copyName, DuplicatePlaceKind.PhotoFolder);
        var original = Copy("original", "IMG_1234.JPG", DuplicatePlaceKind.PhotoFolder);
        var (keeper, reasons) = DuplicateKeepRules.Choose([copied, original], filesChecked: true);
        Assert.Equal("original", keeper.AssetId);
        Assert.Equal([DuplicateKeepReason.OriginalName], reasons);
    }

    [Theory]
    [InlineData("IMG_1234.JPG")]
    [InlineData("Copyright 2024.jpg")]
    [InlineData("IMG_20240914_101500.jpg")]
    [InlineData("Family (Sea).jpg")]
    public void Ordinary_names_are_not_copies(string name) => Assert.False(DuplicateKeepRules.IsCopyName(name));

    [Fact]
    public void Then_the_earliest_file_date_then_the_longest_in_the_library()
    {
        var later = Copy("later", "IMG_1.JPG", DuplicatePlaceKind.PhotoFolder) with { FileCreatedUtc = Day.AddDays(3), FileModifiedUtc = Day.AddDays(3) };
        var earlier = Copy("earlier", "IMG_1.JPG", DuplicatePlaceKind.PhotoFolder) with { FileCreatedUtc = Day.AddDays(5), FileModifiedUtc = Day };
        var (keeper, reasons) = DuplicateKeepRules.Choose([later, earlier], filesChecked: true);
        Assert.Equal("earlier", keeper.AssetId);
        Assert.Equal([DuplicateKeepReason.EarliestFileDate], reasons);

        // All alike: the one in Pearl the longest.
        var first = Copy("first", "IMG_1.JPG", DuplicatePlaceKind.PhotoFolder) with { ImportedAtUtc = Day };
        var second = Copy("second", "IMG_1.JPG", DuplicatePlaceKind.PhotoFolder) with { ImportedAtUtc = Day.AddHours(1) };
        (keeper, reasons) = DuplicateKeepRules.Choose([second, first], filesChecked: true);
        Assert.Equal("first", keeper.AssetId);
        Assert.Equal([DuplicateKeepReason.LongestInLibrary], reasons);
    }

    [Fact]
    public void Safety_first_a_copy_that_cant_be_kept_never_and_a_Live_Photo_with_its_movie()
    {
        var offline = Copy("offline", "IMG_1.JPG", DuplicatePlaceKind.PhotoFolder) with { AlbumCount = 3, IsFavorite = true, FileExists = false };
        var reachable = Copy("here", "IMG_1 - Copy.JPG", DuplicatePlaceKind.Downloads);
        var (keeper, reasons) = DuplicateKeepRules.Choose([offline, reachable], filesChecked: true);
        Assert.Equal("here", keeper.AssetId);
        Assert.Equal(DuplicateKeepReason.OnlyOneCanBeKept, reasons[0]);

        var withMovie = Copy("movie", "IMG_1.JPG", DuplicatePlaceKind.Downloads) with { MotionAssetId = "m", MotionFileSize = 2000 };
        var withoutMovie = Copy("still", "IMG_1.JPG", DuplicatePlaceKind.PhotoFolder) with { AlbumCount = 1 };
        (keeper, reasons) = DuplicateKeepRules.Choose([withoutMovie, withMovie], filesChecked: true);
        Assert.Equal("movie", keeper.AssetId);
        Assert.Equal(DuplicateKeepReason.WithLiveMovie, reasons[0]);
    }

    [Fact]
    public void Places_are_named_by_the_users_folders_and_the_librarys_own_place_is_not_passing()
    {
        // Paths only (nothing on disk); not under the real temporary folder, whose "Temp" would say "temporary".
        var home = @"C:\Users\T129 home";
        var places = new DuplicatePlaces(
            [Path.Combine(home, "Downloads")],
            [Path.Combine(home, "Desktop")],
            [Path.Combine(home, "AppData", "Local", "Temp")]);
        Assert.Equal(DuplicatePlaceKind.Downloads, places.Classify(Path.Combine(home, "Downloads", "IMG_1.JPG"), false));
        Assert.Equal(DuplicatePlaceKind.Desktop, places.Classify(Path.Combine(home, "Desktop", "old", "IMG_1.JPG"), false));
        Assert.Equal(DuplicatePlaceKind.Temporary, places.Classify(Path.Combine(home, "AppData", "Local", "Temp", "x", "IMG_1.JPG"), false));
        Assert.Equal(DuplicatePlaceKind.Temporary, places.Classify(@"D:\Work\tmp\IMG_1.JPG", false));
        Assert.Equal(DuplicatePlaceKind.PhotoFolder, places.Classify(@"D:\Photo\2024\IMG_1.JPG", false));
        Assert.Equal(DuplicatePlaceKind.PhotoFolder, places.Classify(Path.Combine(home, "Downloadsx", "IMG_1.JPG"), false));
        Assert.Equal(DuplicatePlaceKind.PearlOriginals, places.Classify(null, true));
        // A library kept in Downloads: its own folders there are not "Downloads" to it.
        Assert.Equal(DuplicatePlaceKind.PhotoFolder, places.Classify(Path.Combine(home, "Downloads", "IMG_1.JPG"), false, Path.Combine(home, "Downloads", "Library")));
    }

    [Fact]
    public void The_suggestion_says_why_in_words_and_the_group_says_once_that_the_quality_is_the_same()
    {
        var paths = LibraryPaths.FromRoot(Path.Combine(Path.GetTempPath(), "T129 words"));
        var keep = Copy("a", "IMG_1234.JPG", DuplicatePlaceKind.PhotoFolder) with
        {
            AlbumCount = 1, AlbumNames = ["Sea"], Width = 4032, Height = 3024, CameraMake = "Apple", CameraModel = "iPhone 15 Pro", DisplayDateUtc = Day,
            FileCreatedUtc = Day, FileModifiedUtc = Day.AddDays(1), IsInImportFolder = true
        };
        var other = Copy("b", "IMG_1234 (1).JPG", DuplicatePlaceKind.Downloads);
        var (keeper, reasons) = DuplicateKeepRules.Choose([other, keep], filesChecked: true);
        var group = new DuplicateGroupViewModel(new DuplicateGroupView("hash", 3_200_000, Day, false, [keep, other])
        {
            SuggestedKeeperId = keeper.AssetId,
            SuggestionReasons = reasons
        }, paths);

        Assert.Equal("Keep: it is in the album “Sea”, it is in the main photo folder and it has the original name", group.SuggestionText);
        Assert.Equal("These files are the same to the last byte: the quality is the same.", group.SameQualityText);
        Assert.Equal($"4032 × 3024 · {DesktopMetadataFormatter.FormatFileSize(3_200_000)} · taken {DesktopMetadataFormatter.FormatDateOnly(Day)} · Apple iPhone 15 Pro", group.FactsText);
        var kept = group.Copies.Single(copy => copy.AssetId == "a");
        Assert.Equal("Main photo folder", kept.PlaceKindText);
        Assert.Equal("In the album “Sea”", kept.MembershipText);
        Assert.True(kept.IsInImportFolder);
        Assert.Equal($"Created {DesktopMetadataFormatter.FormatDateOnly(Day)} · modified {DesktopMetadataFormatter.FormatDateOnly(Day.AddDays(1))}", kept.FileDatesText);
        var passing = group.Copies.Single(copy => copy.AssetId == "b");
        Assert.Equal("Downloads", passing.PlaceKindText);
        Assert.True(passing.IsPassingPlace);

        // The owner's words, in Russian.
        PearlLanguage.Apply(UiLanguage.Russian);
        try
        {
            Assert.Equal("Оставить: есть в альбоме «Sea», лежит в основной папке фото и у неё исходное имя", group.SuggestionText);
            Assert.Equal("Эти файлы одинаковы до последнего байта — качество одинаковое.", group.SameQualityText);
            Assert.Equal("Загрузки", passing.PlaceKindText);
            Assert.Equal("Здесь только точные копии. Тот же кадр в другом размере или сжатии, а также серии кадров — в разделе", group.OnlyExactNote);
        }
        finally
        {
            PearlLanguage.Apply(UiLanguage.English);
        }
    }

    /// <summary>From the catalog and the disk: album names, the picture's size and camera, the import folder, the file's dates.</summary>
    [Fact]
    public async Task The_service_reads_album_names_size_camera_import_folder_and_file_dates_and_suggests_by_the_rules()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            DuplicateTestFiles.Write(root, "Photos/IMG_1234.JPG", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "Downloads/IMG_1234 (1).JPG", DuplicateTestFiles.Shared);
        });
        await new HashBackfillRunner(fixture.Paths).RunAsync();
        var photoId = await fixture.AssetIdAsync("IMG_1234.JPG");
        await using (var connection = new SqliteConnection($"Data Source={fixture.Paths.DatabaseFile};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO albums (id, name, created_at_utc, updated_at_utc) VALUES ('album-sea', 'Sea', '2024-09-14T10:00:00Z', '2024-09-14T10:00:00Z');
                INSERT INTO album_assets (album_id, asset_id, added_at_utc) VALUES ('album-sea', $photo, '2024-09-14T10:00:00Z');
                UPDATE assets SET width = 4032, height = 3024 WHERE id = $photo;
                """;
            command.Parameters.AddWithValue("$photo", photoId);
            await command.ExecuteNonQueryAsync();
        }

        var places = new DuplicatePlaces([Path.Combine(fixture.SourceRoot, "Downloads")], [], []);
        var group = Assert.Single((await new DuplicateGroupService(fixture.Paths, places: places).ListAsync()).Groups);
        var kept = group.Copies.Single(copy => copy.AssetId == photoId);
        Assert.Equal(photoId, group.SuggestedKeeperId);
        // The strongest three (the files' dates may differ by a moment too).
        Assert.Equal([DuplicateKeepReason.InAlbumsOrFavorites, DuplicateKeepReason.InMainPhotoFolder, DuplicateKeepReason.OriginalName], group.SuggestionReasons.Take(3));
        Assert.Equal(["Sea"], kept.AlbumNames);
        Assert.Equal((4032, 3024), (kept.Width, kept.Height));
        Assert.Equal(DuplicatePlaceKind.PhotoFolder, kept.PlaceKind);
        Assert.Equal(DuplicatePlaceKind.Downloads, group.Copies.Single(copy => copy.AssetId != photoId).PlaceKind);
        Assert.NotNull(kept.FileCreatedUtc);
        Assert.NotNull(kept.FileModifiedUtc);
        Assert.False(kept.IsInImportFolder);
    }

    private static DuplicateCopyView Copy(string id, string name, DuplicatePlaceKind place, DuplicateCopyLocation location = DuplicateCopyLocation.LibraryFolder)
        => new(
            id,
            location,
            location == DuplicateCopyLocation.LibraryFolder ? "folder" : null,
            location == DuplicateCopyLocation.LibraryFolder ? "Folder" : null,
            location == DuplicateCopyLocation.LibraryFolder ? Path.Combine(Path.GetTempPath(), "T129 folder") : null,
            name,
            name,
            1000,
            null,
            null,
            Day,
            false,
            0,
            null,
            null,
            null,
            IsRootAvailable: true)
        {
            FileExists = true,
            IsCloudOnly = false,
            PlaceKind = place
        };
}
