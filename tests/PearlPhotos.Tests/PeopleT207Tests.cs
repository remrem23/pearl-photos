using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Media;
using PearlPhotos.Media.Faces;
using PearlPhotos.Storage;
using static PearlPhotos.Tests.PeopleT205Tests;

namespace PearlPhotos.Tests;

/// <summary>
/// T207: People, the rest after T205. The tray's "Pause background work" holds People's search too, and resuming there
/// leaves the person's own pause of People and the battery's as they were. "Mark a face": a face Pearl did not find, in a
/// box the person drew, gets its points from a closer look (or from its box) and SFace's fingerprint; it is the person's
/// decision, kept through rebuilds and rescans, and can be taken away again.
/// </summary>
public sealed class PeopleT207Tests
{
    // The tray's pause ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_trays_pause_holds_People_and_resuming_there_leaves_the_persons_pause_and_the_battery()
    {
        await using var library = await FaceLibrary.CreateAsync();
        var models = new FakeModels();
        for (var index = 0; index < 8; index++)
        {
            await library.AddPhotoFileAsync(index % 2, Day.AddDays(index));
        }

        var battery = false;
        var service = library.Service(models, () => Volatile.Read(ref battery));
        service.IsBackgroundPaused = true;
        await service.EnableAsync(library.Paths);
        await WaitForAsync(async () => (await service.GetStatusAsync(library.Paths)).State == PeopleScanState.BackgroundPaused);
        await Task.Delay(400);
        Assert.Equal(0, models.Analyzed);

        // The person pauses People too: resuming from the tray does not lift the person's pause.
        service.PauseScan();
        service.IsBackgroundPaused = false;
        await Task.Delay(600);
        Assert.Equal(0, models.Analyzed);
        Assert.Equal(PeopleScanState.Paused, (await service.GetStatusAsync(library.Paths)).State);

        // Nor does the person's resume lift the tray's pause.
        service.IsBackgroundPaused = true;
        service.ResumeScan();
        await Task.Delay(600);
        Assert.Equal(0, models.Analyzed);
        Assert.Equal(PeopleScanState.BackgroundPaused, (await service.GetStatusAsync(library.Paths)).State);

        // On battery during the first look: resuming from the tray leaves it waiting for mains power.
        Volatile.Write(ref battery, true);
        service.IsBackgroundPaused = false;
        await WaitForAsync(async () => (await service.GetStatusAsync(library.Paths)).State == PeopleScanState.OnBattery);
        await Task.Delay(400);
        Assert.Equal(0, models.Analyzed);
        Volatile.Write(ref battery, false);
        await service.CurrentPass;
        Assert.Equal(8, models.Analyzed);
        Assert.False(service.IsPaused);
    }

    [Fact]
    public void The_trays_pause_switch_reaches_People_and_only_its_hold()
    {
        var coordinator = new DesktopLibraryCoordinator();
        var viewModel = new LibraryShellViewModel(coordinator);
        Assert.False(coordinator.People.IsBackgroundPaused);

        viewModel.IsBackgroundWorkPaused = true;
        Assert.True(coordinator.People.IsBackgroundPaused);
        Assert.False(coordinator.People.IsPaused);

        coordinator.PausePeopleSearch();
        viewModel.IsBackgroundWorkPaused = false;
        Assert.False(coordinator.People.IsBackgroundPaused);
        Assert.True(coordinator.People.IsPaused, "resuming from the tray leaves the person's pause of People");
        coordinator.ResumePeopleSearch();
    }

    // Marking a face by hand -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_marked_face_is_the_persons_decision_kept_through_rebuilds_and_rescans()
    {
        await using var library = await FaceLibrary.CreateAsync();
        var models = new FakeModels();
        var photos = new List<string>();
        for (var index = 0; index < 6; index++)
        {
            photos.Add(await library.AddPhotoFileAsync(0, Day.AddDays(index)));
        }

        var service = library.Service(models);
        await service.EnableAsync(library.Paths);
        await service.CurrentPass;
        var store = new PeopleStore(library.Paths);
        var anna = Assert.Single((await store.ListPeopleAsync()).Unnamed).PersonId;
        await service.RenameAsync(library.Paths, anna, "Anna");
        var answersBefore = (await service.GetStatusAsync(library.Paths)).AnswersSinceRebuild;

        // A second face on the first photo, beside the one Pearl found (0.4, 0.3, 0.2 × 0.3): Anna in profile.
        var box = new FaceBox(0.05, 0.1, 0.15, 0.25);
        var marked = await service.MarkFaceAsync(library.Paths, photos[0], box, anna, null);
        Assert.NotNull(marked);
        Assert.False(marked.WasFound);
        Assert.True(marked.PointsFound);
        Assert.Equal(anna, marked.PersonId);
        Assert.Equal(answersBefore + 1, (await service.GetStatusAsync(library.Paths)).AnswersSinceRebuild);
        Assert.False(service.IsModelLoaded, "the models are let go after the mark");

        PhotoFace Marked(IReadOnlyList<PhotoFace> faces) => Assert.Single(faces, face => face.FaceId == marked.FaceId);
        var faces = await store.ListPhotoFacesAsync(photos[0]);
        Assert.Equal(2, faces.Count);
        Assert.True(Marked(faces).IsManual);
        Assert.Equal(FaceAssignment.Confirmed, Marked(faces).Assignment);
        Assert.Equal(box.X, Marked(faces).Box.X, 4);
        Assert.Equal(box.Height, Marked(faces).Box.Height, 4);
        Assert.All(faces.Where(face => face.FaceId != marked.FaceId), face => Assert.False(face.IsManual));

        // A rebuild keeps it with Anna.
        await service.RebuildAsync(library.Paths);
        Assert.Equal(anna, Marked(await store.ListPhotoFacesAsync(photos[0])).PersonId);

        // "Rescan faces": every photo looked at again; the marked face stays, with its id and its person, beside the new ones.
        await service.RescanFacesAsync(library.Paths);
        await service.CurrentPass;
        faces = await store.ListPhotoFacesAsync(photos[0]);
        Assert.Equal(2, faces.Count);
        Assert.Equal(anna, Marked(faces).PersonId);
        Assert.Equal(FaceAssignment.Confirmed, Marked(faces).Assignment);

        // A later model finds a face where the person marked one: it is that face, not a second one.
        var source = (await store.GetScanSourceAsync(photos[0], FaceModels.Version))!;
        await store.SaveScansAsync(
            [new FaceScanWrite(source.AssetId, source.ContentKey,
                [
                    new FaceRowWrite(0.4f, 0.3f, 0.2f, 0.3f, new float[10], 0.97f, 150, FaceVectors.ToBytes(Noisy(Person(1), 1, 0.5f))),
                    new FaceRowWrite(0.06f, 0.11f, 0.15f, 0.25f, new float[10], 0.9f, 150, FaceVectors.ToBytes(Noisy(Person(1), 2, 0.5f)))
                ])],
            FaceModels.Version);
        faces = await store.ListPhotoFacesAsync(photos[0]);
        Assert.Equal(2, faces.Count);
        Assert.Equal(anna, Marked(faces).PersonId);
        await service.RebuildAsync(library.Paths);
        Assert.Equal(anna, Marked(await store.ListPhotoFacesAsync(photos[0])).PersonId);
        Assert.Equal(1L, await library.ScalarAsync("SELECT COUNT(*) FROM face_answers WHERE face_id = $id AND kind = 'Yes' AND source = 'Manual';", ("$id", marked.FaceId)));
    }

    [Fact]
    public async Task A_face_is_marked_for_a_new_person_or_given_when_Pearl_had_found_it_and_only_marked_faces_are_removed()
    {
        await using var library = await FaceLibrary.CreateAsync();
        var models = new FakeModels();
        var photos = new List<string>();
        for (var index = 0; index < 6; index++)
        {
            photos.Add(await library.AddPhotoFileAsync(0, Day.AddDays(index)));
        }

        var service = library.Service(models);
        await service.EnableAsync(library.Paths);
        await service.CurrentPass;
        var store = new PeopleStore(library.Paths);
        var anna = Assert.Single((await store.ListPeopleAsync()).Unnamed).PersonId;

        // A new person with a name: a card at once, with one photo (the person named them).
        var bea = await service.MarkFaceAsync(library.Paths, photos[1], new FaceBox(0.7, 0.1, 0.12, 0.2), null, "Bea");
        Assert.NotNull(bea);
        Assert.NotEqual(anna, bea.PersonId);
        var card = Assert.Single((await store.ListPeopleAsync()).Named);
        Assert.Equal("Bea", card.Name);
        Assert.Equal(1, card.PhotoCount);

        // A box on the face Pearl found: that face, given to Bea (and no longer Anna's).
        var found = Assert.Single(await store.ListPhotoFacesAsync(photos[2]));
        var given = await service.MarkFaceAsync(library.Paths, photos[2], new FaceBox(0.41, 0.31, 0.2, 0.3), bea.PersonId, null);
        Assert.NotNull(given);
        Assert.True(given.WasFound);
        Assert.Equal(found.FaceId, given.FaceId);
        var now = Assert.Single(await store.ListPhotoFacesAsync(photos[2]));
        Assert.Equal(bea.PersonId, now.PersonId);
        Assert.False(now.IsManual);
        Assert.Equal(1L, await library.ScalarAsync("SELECT COUNT(*) FROM face_answers WHERE face_id = $id AND kind = 'No' AND person_id = $p;", ("$id", found.FaceId), ("$p", anna)));

        // Only a marked face is removed this way; with its answers.
        Assert.False(await service.RemoveMarkedFaceAsync(library.Paths, found.FaceId));
        Assert.Single(await store.ListPhotoFacesAsync(photos[2]));
        await store.SetCoverAsync(bea.PersonId, bea.FaceId);
        Assert.True(await service.RemoveMarkedFaceAsync(library.Paths, bea.FaceId));
        Assert.Single(await store.ListPhotoFacesAsync(photos[1]));
        Assert.Equal(0L, await library.ScalarAsync("SELECT COUNT(*) FROM faces WHERE id = $id;", ("$id", bea.FaceId)));
        Assert.Equal(0L, await library.ScalarAsync("SELECT COUNT(*) FROM face_answers WHERE face_id = $id;", ("$id", bea.FaceId)));
        Assert.Equal(0L, await library.ScalarAsync("SELECT COUNT(*) FROM people WHERE cover_face_id = $id;", ("$id", bea.FaceId)));
        Assert.False(await service.RemoveMarkedFaceAsync(library.Paths, bea.FaceId));

        // A photo deleted for good takes its marked faces along.
        var other = await service.MarkFaceAsync(library.Paths, photos[3], new FaceBox(0.05, 0.6, 0.1, 0.2), anna, null);
        await AssetRecordRemoval.ForgetSimilarAsync(library.Paths, photos[3], CancellationToken.None);
        Assert.Equal(0L, await library.ScalarAsync("SELECT COUNT(*) FROM faces WHERE id = $id;", ("$id", other!.FaceId)));

        // "Turn off and erase" takes them too.
        await service.MarkFaceAsync(library.Paths, photos[4], new FaceBox(0.05, 0.6, 0.1, 0.2), null, "Cleo");
        await service.DisableAndEraseAsync(library.Paths);
        Assert.Equal(0L, await library.ScalarAsync("SELECT COUNT(*) FROM faces;"));
        Assert.Equal(0L, await library.ScalarAsync("SELECT COUNT(*) FROM people;"));
    }

    [Fact]
    public async Task A_small_marked_face_is_read_larger_and_a_video_or_an_empty_box_is_not_marked()
    {
        await using var library = await FaceLibrary.CreateAsync();
        var models = new FakeModels();
        var photo = await library.AddPhotoFileAsync(0, Day);
        var service = library.Service(models);
        await service.EnableAsync(library.Paths);
        await service.CurrentPass;

        // 0.3 of the height on the 1024-pixel frame (768 tall) is 230 pixels: read at 1024.
        Assert.NotNull(await service.MarkFaceAsync(library.Paths, photo, new FaceBox(0.05, 0.05, 0.2, 0.3), null, null));
        Assert.Contains(models.Regions, region => Math.Abs(region.Height - 0.3f) < 1e-4 && region.PhotoWidth == 1024);

        // 0.04 is 31 pixels there: read larger (the file is 1600 wide, so at most that).
        Assert.NotNull(await service.MarkFaceAsync(library.Paths, photo, new FaceBox(0.8, 0.8, 0.03, 0.04), null, null));
        Assert.Contains(models.Regions, region => Math.Abs(region.Height - 0.04f) < 1e-4 && region.PhotoWidth == 1600);

        // A video has no faces for People; an empty box is no face.
        var video = await library.AddAssetAsync(Day, mediaType: "Video");
        Assert.Null(await service.MarkFaceAsync(library.Paths, video, new FaceBox(0.1, 0.1, 0.2, 0.2), null, "Dan"));
        await Assert.ThrowsAsync<ArgumentException>(() => service.MarkFaceAsync(library.Paths, photo, new FaceBox(0.5, 0.5, 0, 0.2), null, null));
        Assert.Empty((await new PeopleStore(library.Paths).ListPeopleAsync()).Named);
    }

    /// <summary>
    /// The real models on the drawn picture (no face on it): the closer look finds none at its lower bar, so the face is
    /// lined up by its box, and its fingerprint is SFace's of those points. A cut of the photo at its own scale is the photo.
    /// </summary>
    [Fact]
    public void Without_a_face_in_the_box_the_points_come_from_the_box_and_SFace_gives_the_fingerprint()
    {
        Assert.True(FaceModels.AreInstalled(), "the face models are not beside the tests");
        var picture = DrawnPictureForT207();
        using var analyzer = new OnnxFaceAnalyzer();
        var region = analyzer.AnalyzeRegion(picture, 0.3f, 0.3f, 0.25f, 0.4f);
        Assert.NotNull(region);
        Assert.False(region.PointsFound);
        Assert.Equal(0f, region.Face.Score);
        Assert.Equal(0.25f, region.Face.Width, 4);
        Assert.Equal(0.4f * 240, region.Face.SizePixels, 2);
        var box = new OnnxFaceAnalyzer.Detection(0.3f * 320, 0.3f * 240, 0.25f * 320, 0.4f * 240, [], 0);
        var expected = analyzer.Fingerprint(OnnxFaceAnalyzer.Align(picture, OnnxFaceAnalyzer.PointsInBox(box))!);
        Assert.True(FaceVectors.Similarity(expected, region.Face.Fingerprint) > 0.9999f);
        Assert.Equal(1f, FaceVectors.Similarity(region.Face.Fingerprint, region.Face.Fingerprint), 3);
        Assert.Null(analyzer.AnalyzeRegion(picture, 0.5f, 0.5f, 0f, 0.2f));

        var cut = OnnxFaceAnalyzer.Cut(picture, 10, 20, 1, 16);
        for (var row = 0; row < 16; row++)
        {
            for (var column = 0; column < 16; column++)
            {
                for (var channel = 0; channel < 3; channel++)
                {
                    Assert.Equal(picture.Bgr[((20 + row) * 320 + 10 + column) * 3 + channel], cut.Bgr[(row * 16 + column) * 3 + channel]);
                }
            }
        }

        // Outside the photo is black.
        var outside = OnnxFaceAnalyzer.Cut(picture, -100, -100, 1, 8);
        Assert.All(outside.Bgr, value => Assert.Equal(0, value));
    }

    /// <summary>
    /// A drawn face (no real person), small on its photo (40 by 55 pixels): RetinaFace does not find it on the whole photo,
    /// the closer look in the person's box does, and its eyes and mouth come back where they were drawn (the cut-out's
    /// pixels mapped back to the photo's).
    /// </summary>
    [Fact]
    public void The_closer_look_finds_a_small_face_the_whole_photo_missed_and_its_points_where_they_are()
    {
        Assert.True(FaceModels.AreInstalled(), "the face models are not beside the tests");
        using var drawn = new ImageMagick.MagickImage(new ImageMagick.MagickColor("#6a7f95"), 640, 480);
        new ImageMagick.Drawing.Drawables()
            .FillColor(new ImageMagick.MagickColor("#e0b090")).Ellipse(320, 240, 85, 110, 0, 360)
            .FillColor(new ImageMagick.MagickColor("#3a2a20")).Ellipse(320, 150, 90, 45, 180, 360)
            .FillColor(new ImageMagick.MagickColor("#ffffff")).Ellipse(285, 215, 18, 9, 0, 360).Ellipse(355, 215, 18, 9, 0, 360)
            .FillColor(new ImageMagick.MagickColor("#302018")).Ellipse(285, 215, 7, 7, 0, 360).Ellipse(355, 215, 7, 7, 0, 360)
            .FillColor(new ImageMagick.MagickColor("#5a3a2a")).Rectangle(262, 192, 308, 197).Rectangle(332, 192, 378, 197)
            .FillColor(new ImageMagick.MagickColor("#c89070")).Polygon(new ImageMagick.PointD(320, 225), new ImageMagick.PointD(308, 268), new ImageMagick.PointD(332, 268))
            .FillColor(new ImageMagick.MagickColor("#a04848")).Ellipse(320, 298, 30, 9, 0, 360)
            .Draw(drawn);
        drawn.GaussianBlur(0, 1.5);
        drawn.Resize(160, 120);
        var photo = new StillPixels(drawn.ToByteArray(ImageMagick.MagickFormat.Bgr), 160, 120);
        using var analyzer = new OnnxFaceAnalyzer();
        Assert.Empty(analyzer.Analyze(photo));

        var region = analyzer.AnalyzeRegion(photo, 235f / 640, 130f / 480, 170f / 640, 220f / 480);
        Assert.NotNull(region);
        Assert.True(region.PointsFound);
        Assert.True(region.Face.Score > 0.5f, $"score {region.Face.Score}");
        var points = region.Face.Points;
        Assert.Equal(285f / 640, points[0], 0.02f);
        Assert.Equal(215f / 480, points[1], 0.03f);
        Assert.Equal(355f / 640, points[2], 0.02f);
        Assert.Equal(215f / 480, points[3], 0.03f);
        Assert.Equal(298f / 480, (points[7] + points[9]) / 2, 0.03f);
        Assert.Equal(235f / 640, region.Face.X, 4);
        Assert.Equal(220f / 480 * 120, region.Face.SizePixels, 1);
    }

    [Fact]
    public async Task The_catalog_is_at_schema_27_with_faces_marked_by_hand_apart()
    {
        await using var library = await FaceLibrary.CreateAsync();
        Assert.Equal(27L, await library.ScalarAsync("SELECT MAX(version) FROM schema_migrations;"));
        var asset = await library.AddAssetAsync(Day);
        await library.SaveFacesAsync(asset, [Person(1)]);
        Assert.Equal(0L, await library.ScalarAsync("SELECT manual FROM faces WHERE asset_id = $a;", ("$a", asset)));
    }

    private static StillPixels DrawnPictureForT207()
    {
        const int width = 320, height = 240;
        var bgr = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var at = (y * width + x) * 3;
                bgr[at] = (byte)((x * 3 + y) % 256);
                bgr[at + 1] = (byte)((x + y * 2) % 256);
                bgr[at + 2] = (byte)((x * y) % 256);
            }
        }

        return new StillPixels(bgr, width, height);
    }
}
