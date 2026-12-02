using System.IO.Compression;
using ImageMagick;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Media;
using PearlPhotos.Media.Faces;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// T205 (D59): People's engine. The models (RetinaFace MobileNetV2 + SFace) give what T192 measured in Python; faces are
/// put together by T192's thresholds and rules; the person's answers are rules kept through every rebuild and rescan;
/// faces follow their photo (moved, renamed, deleted); "turn off and erase" leaves nothing; nothing about faces reaches the
/// logs. Fingerprints here are made up (random directions in 128 dimensions, as SFace's strangers are), so no photo of a
/// real person is needed; the search over files uses a fake model.
/// </summary>
public sealed class PeopleT205Tests
{
    // The models ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The same drawn picture (320 × 240, colours from a formula) through T192's Python (facelib.py, ONNX Runtime 1.23.2)
    /// and through Pearl: SFace's fingerprint of the same five points, and RetinaFace's strongest boxes.
    /// </summary>
    [Fact]
    public void The_models_give_what_T192_measured_in_Python()
    {
        Assert.True(FaceModels.AreInstalled(), "the face models are not beside the tests");
        var picture = DrawnPicture();
        using var analyzer = new OnnxFaceAnalyzer();
        float[] points = [120, 100, 180, 102, 151, 140, 126, 178, 174, 179];
        var fingerprint = analyzer.Fingerprint(OnnxFaceAnalyzer.Align(picture, points)!);
        Assert.Equal(1f, FaceVectors.Similarity(fingerprint, fingerprint), 3);
        Assert.True(FaceVectors.Similarity(fingerprint, PythonFingerprint) > 0.999f, $"SFace differs from Python: {FaceVectors.Similarity(fingerprint, PythonFingerprint)}");

        var boxes = analyzer.Detect(picture, minScore: 0.001f).OrderByDescending(box => box.Score).Take(3).ToList();
        Assert.Equal(PythonBoxes.Length, boxes.Count);
        for (var index = 0; index < boxes.Count; index++)
        {
            Assert.Equal(PythonBoxes[index][0], boxes[index].X, 1);
            Assert.Equal(PythonBoxes[index][1], boxes[index].Y, 1);
            Assert.Equal(PythonBoxes[index][2], boxes[index].W, 1);
            Assert.Equal(PythonBoxes[index][3], boxes[index].H, 1);
        }

        // A picture with no face: no face at Pearl's threshold.
        Assert.Empty(analyzer.Analyze(picture));
    }

    private static StillPixels DrawnPicture()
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

    // Putting faces together (from fingerprints only) ------------------------------------------------------------------------------

    [Fact]
    public void Three_people_on_six_photos_each_are_three_people_and_a_face_seen_twice_is_nobody()
    {
        var faces = new List<ClusterFace>();
        foreach (var person in new[] { 1, 2, 3 })
        {
            faces.AddRange(Faces($"p{person}", Person(person), 6, Day.AddYears(person)));
        }

        faces.AddRange(Faces("passer", Person(9), 2, Day));
        var result = FaceClusterer.Run(faces, ClusterAnswers.None);

        var people = faces.Select((face, index) => (face.FaceId, Person: result.PersonOf[index])).ToList();
        foreach (var person in new[] { "p1", "p2", "p3" })
        {
            var theirs = people.Where(face => face.FaceId.StartsWith(person + "-", StringComparison.Ordinal)).Select(face => face.Person).Distinct().ToList();
            Assert.Single(theirs);
            Assert.NotNull(theirs[0]);
        }

        Assert.Equal(3, result.PersonOf.OfType<string>().Distinct().Count());
        Assert.All(people.Where(face => face.FaceId.StartsWith("passer", StringComparison.Ordinal)), face => Assert.Null(face.Person));
        Assert.Equal(3, result.NewPeople.Count);
    }

    [Fact]
    public void Two_faces_on_one_photo_are_never_one_person()
    {
        // Twins (or a photo and its mirror): very close faces, but on the same photos.
        var faces = new List<ClusterFace>();
        for (var photo = 0; photo < 4; photo++)
        {
            faces.Add(new ClusterFace($"a-{photo}", $"photo-{photo}", Noisy(Person(1), 100 + photo, 0.3f), true, Day, null));
            faces.Add(new ClusterFace($"b-{photo}", $"photo-{photo}", Noisy(Person(1), 200 + photo, 0.3f), true, Day, null));
        }

        var result = FaceClusterer.Run(faces, ClusterAnswers.None);
        for (var photo = 0; photo < 4; photo++)
        {
            var a = result.PersonOf[photo * 2];
            var b = result.PersonOf[photo * 2 + 1];
            Assert.False(a is not null && a == b, $"photo {photo}: both faces went to one person");
        }
    }

    [Fact]
    public void Between_043_and_053_a_face_is_asked_about_never_joined_and_below_it_is_a_stranger()
    {
        var anna = Person(1);
        var faces = Faces("anna", anna, 8, Day).ToList();
        faces.Add(new ClusterFace("maybe", "photo-maybe", Toward(anna, 0.49f, 77), true, Day, null));
        faces.Add(new ClusterFace("stranger", "photo-stranger", Toward(anna, 0.30f, 78), true, Day, null));
        var result = FaceClusterer.Run(faces, ClusterAnswers.None);

        var annaId = result.PersonOf[0]!;
        Assert.Null(result.PersonOf[faces.FindIndex(face => face.FaceId == "maybe")]);
        Assert.Null(result.PersonOf[faces.FindIndex(face => face.FaceId == "stranger")]);
        var question = Assert.Single(result.Questions, question => question.FaceId == "maybe");
        Assert.Equal(PeopleQuestionKind.IsThisPerson, question.Kind);
        Assert.Equal(annaId, question.PersonId);
        Assert.InRange(question.Similarity, 0.43f, 0.53f);
        Assert.DoesNotContain(result.Questions, question => question.FaceId == "stranger");
    }

    [Fact]
    public void A_child_and_the_adult_are_offered_as_one_person_only_when_their_years_are_close()
    {
        // Two groups whose average faces are close (0.47): the same child a year later, or a toddler ten years apart.
        var young = Person(1);
        var older = Toward(young, 0.47f, 5);
        var near = Faces("young", young, 5, Day).Concat(Faces("older", older, 5, Day.AddYears(1))).ToList();
        var far = Faces("young", young, 5, Day).Concat(Faces("older", older, 5, Day.AddYears(10))).ToList();

        var nearResult = FaceClusterer.Run(near, ClusterAnswers.None);
        var farResult = FaceClusterer.Run(far, ClusterAnswers.None);

        Assert.Equal(2, nearResult.PersonOf.OfType<string>().Distinct().Count());
        Assert.Contains(nearResult.Questions, question => question.Kind == PeopleQuestionKind.SamePerson);
        Assert.Equal(2, farResult.PersonOf.OfType<string>().Distinct().Count());
        Assert.DoesNotContain(farResult.Questions, question => question.Kind == PeopleQuestionKind.SamePerson);
    }

    [Fact]
    public void Close_faces_are_found_by_the_block_search_as_by_comparing_every_pair()
    {
        var random = new Random(205);
        const int count = 203;
        var vectors = new float[count * FaceVectors.Length];
        var people = Enumerable.Range(0, 20).Select(Person).ToArray();
        for (var face = 0; face < count; face++)
        {
            Noisy(people[random.Next(people.Length)], face, 0.7f).CopyTo(vectors, face * FaceVectors.Length);
        }

        var found = FaceNeighbours.Find(vectors, count, 0.43f, 1000);
        for (var face = 0; face < count; face++)
        {
            var expected = Enumerable.Range(0, count)
                .Where(other => other != face)
                .Select(other => (other, FaceVectors.Similarity(vectors.AsSpan(face * 128, 128), vectors.AsSpan(other * 128, 128))))
                .ToList();
            // Pairs a rounding away from the threshold may fall either way.
            var sure = expected.Where(pair => Math.Abs(pair.Item2 - 0.43f) > 1e-4f).ToList();
            var got = found[face].Select(pair => pair.Row).ToHashSet();
            Assert.All(sure, pair => Assert.Equal(pair.Item2 >= 0.43f, got.Contains(pair.other)));
            Assert.All(found[face], pair => Assert.True(pair.Similarity >= 0.43f));
        }
    }

    // The person's answers, kept through rebuilds ----------------------------------------------------------------------------------

    [Fact]
    public async Task Answers_names_and_no_as_a_rule_stay_through_rebuilds()
    {
        await using var library = await FaceLibrary.CreateAsync();
        var anna = Person(1);
        var ids = await library.AddPersonAsync("anna", anna, 6);
        await library.AddPersonAsync("boris", Person(2), 6);
        var maybe = await library.AddFaceAsync("maybe", Toward(anna, 0.49f, 31));
        await new PeopleStore(library.Paths).MarkFirstPassDoneAsync();
        var service = library.Service();

        var first = await service.RebuildAsync(library.Paths);
        Assert.Equal(2, first.People);
        var annaId = await library.PersonOfAsync(ids[0]);
        Assert.NotNull(annaId);
        var page = await new PeopleStore(library.Paths).ListQuestionsAsync(0, 10);
        var question = Assert.Single(page.Questions, item => item.Face?.FaceId == maybe);
        Assert.Equal(annaId, question.PersonId);

        // The name; "yes" for the doubtful face; "no" for one of Anna's own faces (a hard rule).
        await service.RenameAsync(library.Paths, annaId!, "Anna");
        await service.AnswerFaceAsync(library.Paths, maybe, annaId!, FaceAnswerKind.Yes);
        var refused = ids[5];
        await service.AnswerFaceAsync(library.Paths, refused, annaId!, FaceAnswerKind.No);
        Assert.Null(await library.PersonOfAsync(refused));

        for (var run = 0; run < 2; run++)
        {
            var again = await service.RebuildAsync(library.Paths);
            Assert.Equal(2, again.People);
            Assert.Equal(annaId, await library.PersonOfAsync(ids[0]));
            Assert.Equal(annaId, await library.PersonOfAsync(maybe));
            Assert.Equal(FaceAssignment.Confirmed, (await new PeopleStore(library.Paths).GetFaceAsync(maybe))!.Assignment);
            Assert.NotEqual(annaId, await library.PersonOfAsync(refused));
            var people = await new PeopleStore(library.Paths).ListPeopleAsync();
            Assert.Equal("Anna", Assert.Single(people.Named).Name);
            Assert.Equal(annaId, people.Named[0].PersonId);
            Assert.DoesNotContain((await new PeopleStore(library.Paths).ListQuestionsAsync(0, 100)).Questions,
                item => item.Face?.FaceId == refused && item.PersonId == annaId);
        }
    }

    [Fact]
    public async Task A_merge_and_different_people_stay_through_rebuilds()
    {
        await using var library = await FaceLibrary.CreateAsync();
        var child = Person(1);
        var grown = Toward(child, 0.50f, 3);
        var childFaces = await library.AddPersonAsync("child", child, 5, Day);
        var grownFaces = await library.AddPersonAsync("grown", grown, 5, Day.AddYears(1));
        var other = Toward(child, 0.49f, 4);
        var otherFaces = await library.AddPersonAsync("other", other, 5, Day.AddMonths(6));
        await new PeopleStore(library.Paths).MarkFirstPassDoneAsync();
        var service = library.Service();
        await service.RebuildAsync(library.Paths);
        var childId = (await library.PersonOfAsync(childFaces[0]))!;
        var grownId = (await library.PersonOfAsync(grownFaces[0]))!;
        var otherId = (await library.PersonOfAsync(otherFaces[0]))!;
        Assert.Equal(3, new[] { childId, grownId, otherId }.Distinct().Count());
        var questions = (await new PeopleStore(library.Paths).ListQuestionsAsync(0, 100)).Questions.Where(item => item.Kind == PeopleQuestionKind.SamePerson).ToList();
        Assert.Contains(questions, item => new[] { item.PersonId, item.OtherPersonId }.Order().SequenceEqual(new[] { childId, grownId }.Order()));

        await service.MergeAsync(library.Paths, grownId, childId);
        await service.MarkDifferentAsync(library.Paths, childId, otherId);
        for (var run = 0; run < 2; run++)
        {
            await service.RebuildAsync(library.Paths);
            foreach (var face in childFaces.Concat(grownFaces))
            {
                Assert.Equal(childId, await library.PersonOfAsync(face));
            }

            Assert.Equal(otherId, await library.PersonOfAsync(otherFaces[0]));
            var left = (await new PeopleStore(library.Paths).ListQuestionsAsync(0, 100)).Questions;
            Assert.DoesNotContain(left, item => item.Kind == PeopleQuestionKind.SamePerson
                                                && new[] { item.PersonId, item.OtherPersonId }.Contains(childId) && new[] { item.PersonId, item.OtherPersonId }.Contains(otherId));
        }

        // The merged person's photos are found under the one they were merged into.
        Assert.Equal(10, (await new PeopleStore(library.Paths).ListPersonPhotosAsync(grownId)).Count);
    }

    [Fact]
    public async Task A_rescan_finds_the_answered_faces_again_by_their_place_on_the_photo()
    {
        await using var library = await FaceLibrary.CreateAsync();
        var anna = Person(1);
        var ids = await library.AddPersonAsync("anna", anna, 6);
        var service = library.Service();
        await service.RebuildAsync(library.Paths);
        var annaId = (await library.PersonOfAsync(ids[0]))!;
        await service.RenameAsync(library.Paths, annaId, "Anna");
        await service.AnswerFaceAsync(library.Paths, ids[1], annaId, FaceAnswerKind.No);
        var store = new PeopleStore(library.Paths);
        await store.SetCoverAsync(annaId, ids[2]);

        // The same photos looked at again (a new model): new faces, a little shifted, with new ids.
        var assets = await library.AssetsOfAsync(ids);
        var writes = assets.Select((asset, index) => new FaceScanWrite(asset, "1:-1",
            [new FaceRowWrite(0.11f, 0.21f, 0.2f, 0.3f, new float[10], 0.95f, 120, FaceVectors.ToBytes(Noisy(anna, 500 + index, 0.5f)))])).ToList();
        await store.SaveScansAsync(writes, "new-model");
        await service.RebuildAsync(library.Paths);

        var faces = new List<PhotoFace>();
        foreach (var asset in assets)
        {
            faces.Add(Assert.Single(await store.ListPhotoFacesAsync(asset)));
        }

        Assert.DoesNotContain(faces, face => ids.Contains(face.FaceId));
        Assert.NotEqual(annaId, faces[1].PersonId);
        Assert.Equal(FaceAssignment.Confirmed, faces[2].Assignment);
        Assert.All(faces.Where((_, index) => index != 1), face => Assert.Equal(annaId, face.PersonId));
        var people = await store.ListPeopleAsync();
        var annaCard = Assert.Single(people.Named);
        Assert.Equal("Anna", annaCard.Name);
        Assert.Equal(faces[2].FaceId, annaCard.Cover!.FaceId);
    }

    // Faces follow their photo -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_moved_or_renamed_file_keeps_its_faces_and_a_photo_deleted_for_good_takes_them_away()
    {
        await using var library = await FaceLibrary.CreateAsync();
        var ids = await library.AddPersonAsync("anna", Person(1), 6);
        var service = library.Service();
        await service.RebuildAsync(library.Paths);
        var annaId = (await library.PersonOfAsync(ids[0]))!;
        await service.AnswerFaceAsync(library.Paths, ids[0], annaId, FaceAnswerKind.Yes);
        var assets = await library.AssetsOfAsync(ids);

        // Renamed and moved to another folder (the record stays; the indexer changes its paths).
        await library.RunAsync("UPDATE assets SET library_path = 'Originals/2024/renamed.jpg', original_filename = 'renamed.jpg', library_filename = 'renamed.jpg' WHERE id = $id;", ("$id", assets[0]));
        await service.RebuildAsync(library.Paths);
        Assert.Single(await new PeopleStore(library.Paths).ListPhotoFacesAsync(assets[0]));
        Assert.Equal(annaId, await library.PersonOfAsync(ids[0]));
        Assert.Contains(assets[0], await new PeopleStore(library.Paths).ListPersonPhotosAsync(annaId));

        // In Pearl's trash: not among the person's photos, faces kept (it may come back).
        await library.RunAsync("UPDATE assets SET is_deleted = 1 WHERE id = $id;", ("$id", assets[1]));
        Assert.DoesNotContain(assets[1], await new PeopleStore(library.Paths).ListPersonPhotosAsync(annaId));
        Assert.Single(await new PeopleStore(library.Paths).ListPhotoFacesAsync(assets[1]));

        // Deleted for good from Pearl's trash (the record stays as a tombstone): its faces go.
        await AssetRecordRemoval.ForgetSimilarAsync(library.Paths, assets[1], CancellationToken.None);
        Assert.Empty(await new PeopleStore(library.Paths).ListPhotoFacesAsync(assets[1]));

        // The record deleted (a folder leaving the library): its faces and the answers about them go; the person stays.
        await using (var connection = new SqliteConnection($"Data Source={library.Paths.DatabaseFile};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var transaction = connection.BeginTransaction();
            await AssetRecordRemoval.PrepareAsync(connection, transaction, CancellationToken.None);
            await AssetRecordRemoval.AddAsync(connection, transaction, [assets[0]], CancellationToken.None);
            await AssetRecordRemoval.DeleteAsync(connection, transaction, DateTimeOffset.UtcNow, CancellationToken.None);
            await transaction.CommitAsync();
        }

        Assert.Equal(0L, await library.ScalarAsync("SELECT COUNT(*) FROM faces WHERE asset_id = $id;", ("$id", assets[0])));
        Assert.Equal(0L, await library.ScalarAsync("SELECT COUNT(*) FROM face_answers WHERE asset_id = $id;", ("$id", assets[0])));
        Assert.Equal(1L, await library.ScalarAsync("SELECT COUNT(*) FROM people WHERE id = $id;", ("$id", annaId)));
    }

    // Erasing ------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Turn_off_and_erase_leaves_nothing_about_faces_answers_included()
    {
        await using var library = await FaceLibrary.CreateAsync();
        var ids = await library.AddPersonAsync("anna", Person(1), 6);
        await library.AddPersonAsync("boris", Person(2), 6);
        var service = library.Service();
        await new PeopleStore(library.Paths).SetEnabledAsync(true);
        await service.RebuildAsync(library.Paths);
        var annaId = (await library.PersonOfAsync(ids[0]))!;
        await service.RenameAsync(library.Paths, annaId, "Anna Erase-Test");
        await service.AnswerFaceAsync(library.Paths, ids[1], annaId, FaceAnswerKind.No);
        await service.SetFavoriteAsync(library.Paths, annaId, true);

        var erased = await service.DisableAndEraseAsync(library.Paths);
        Assert.Equal(12, erased.Faces);
        Assert.Equal(2, erased.People);
        Assert.True(erased.Answers > 0);
        foreach (var table in new[] { "faces", "face_scans", "people", "face_answers", "people_pairs", "people_questions" })
        {
            Assert.Equal(0L, await library.ScalarAsync($"SELECT COUNT(*) FROM {table};"));
        }

        Assert.Equal(0L, await library.ScalarAsync("SELECT enabled FROM people_settings;"));
        Assert.False((await service.GetStatusAsync(library.Paths)).IsEnabled);
        Assert.False(service.IsModelLoaded);
        // Overwritten, not only unlinked: the name is nowhere in the catalog's file or its log.
        await using (var connection = new SqliteConnection($"Data Source={library.Paths.DatabaseFile};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var checkpoint = connection.CreateCommand();
            checkpoint.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            await checkpoint.ExecuteNonQueryAsync();
        }

        SqliteConnection.ClearAllPools();
        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(library.Paths.DatabaseFile)!, Path.GetFileName(library.Paths.DatabaseFile) + "*"))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            var bytes = copy.ToArray();
            Assert.DoesNotContain("Erase-Test", System.Text.Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        }
    }

    // The People page ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_people_page_has_favorites_in_order_named_unnamed_hidden_and_photos_together()
    {
        await using var library = await FaceLibrary.CreateAsync();
        var anna = await library.AddPersonAsync("anna", Person(1), 6);
        var boris = await library.AddPersonAsync("boris", Person(2), 4);
        var carla = await library.AddPersonAsync("carla", Person(3), 8);
        var dmitri = await library.AddPersonAsync("dmitri", Person(4), 5);
        // Anna and Boris together on two photos.
        var together = new List<string>();
        for (var photo = 0; photo < 2; photo++)
        {
            var asset = await library.AddAssetAsync(Day.AddDays(100 + photo));
            together.Add(asset);
            await library.SaveFacesAsync(asset, [Noisy(Person(1), 900 + photo, 0.5f), Noisy(Person(2), 950 + photo, 0.5f)]);
        }

        var service = library.Service();
        await service.RebuildAsync(library.Paths);
        var annaId = (await library.PersonOfAsync(anna[0]))!;
        var borisId = (await library.PersonOfAsync(boris[0]))!;
        var carlaId = (await library.PersonOfAsync(carla[0]))!;
        var dmitriId = (await library.PersonOfAsync(dmitri[0]))!;
        await service.RenameAsync(library.Paths, annaId, "Anna");
        await service.RenameAsync(library.Paths, borisId, "Boris");
        await service.SetFavoriteAsync(library.Paths, borisId, true);
        await service.SetFavoriteAsync(library.Paths, annaId, true);
        await service.ReorderFavoritesAsync(library.Paths, [annaId, borisId]);
        await service.SetHiddenAsync(library.Paths, dmitriId, true);
        await service.SetBirthDateAsync(library.Paths, annaId, new DateOnly(2019, 5, 12));
        await service.SetCoverAsync(library.Paths, annaId, anna[3]);
        // A photo in Pearl's trash is not counted.
        await library.RunAsync("UPDATE assets SET is_deleted = 1 WHERE id = (SELECT asset_id FROM faces WHERE id = $face);", ("$face", carla[0]));

        var page = await new PeopleStore(library.Paths).ListPeopleAsync();
        Assert.Equal(new[] { annaId, borisId }, page.Favorites.Select(person => person.PersonId));
        Assert.Empty(page.Named);
        Assert.Equal(carlaId, Assert.Single(page.Unnamed).PersonId);
        Assert.Equal(7, page.Unnamed[0].PhotoCount);
        Assert.Equal(dmitriId, Assert.Single(page.Hidden).PersonId);
        var annaCard = page.Favorites[0];
        Assert.Equal(8, annaCard.PhotoCount);
        Assert.Equal(new DateOnly(2019, 5, 12), annaCard.BirthDate);
        Assert.Equal(anna[3], annaCard.Cover!.FaceId);
        Assert.Equal(Day.AddDays(101), annaCard.LastPhoto);

        var store = new PeopleStore(library.Paths);
        Assert.Equal(together.AsEnumerable().Reverse(), await store.ListPhotosWithAsync([annaId, borisId], PeopleMatch.All));
        Assert.Equal(12, (await store.ListPhotosWithAsync([annaId, borisId], PeopleMatch.Any)).Count);
        var faces = await store.ListPhotoFacesAsync(together[0]);
        Assert.Equal(2, faces.Count);
        Assert.Equal(new[] { "Anna", "Boris" }.Order(), faces.Select(face => face.PersonName).Order());
    }

    // The search over the library's photos -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task People_is_off_by_default_then_looks_at_every_photo_once_and_goes_on_after_a_restart()
    {
        await using var library = await FaceLibrary.CreateAsync();
        var models = new FakeModels();
        var photos = new List<string>();
        for (var index = 0; index < 15; index++)
        {
            // Three people, five photos each: the fake model reads the person from the photo's colour.
            photos.Add(await library.AddPhotoFileAsync(index % 3, Day.AddDays(index)));
        }

        var video = await library.AddAssetAsync(Day, mediaType: "Video");
        var still = await library.AddPhotoFileAsync(0, Day.AddDays(20), mediaType: "LivePhotoStill");
        var motion = await library.AddAssetAsync(Day.AddDays(20), mediaType: "LivePhotoMotion");
        await library.RunAsync(
            "INSERT INTO live_photos (id, still_asset_id, motion_asset_id, pairing_method, pairing_confidence_score, status, created_at_utc, updated_at_utc) VALUES ('lp', $s, $m, 'Test', 100, 'Complete', '2026-01-01', '2026-01-01');",
            ("$s", still), ("$m", motion));

        // Off: nothing is looked at, no model is loaded.
        var service = library.Service(models);
        Assert.Equal(PeopleScanState.Off, (await service.GetStatusAsync(library.Paths)).State);
        await service.StartScanAsync(library.Paths);
        await service.CurrentPass;
        Assert.Equal(0, models.Loaded);
        Assert.Equal(0L, await library.ScalarAsync("SELECT COUNT(*) FROM face_scans;"));

        // On: every photo once (the Live Photo by its photo; no video), then people.
        await service.EnableAsync(library.Paths);
        await service.CurrentPass;
        var status = await service.GetStatusAsync(library.Paths);
        Assert.Equal(PeopleScanState.Done, status.State);
        Assert.Equal((16, 16), (status.PhotosChecked, status.PhotosTotal));
        Assert.Equal(16, status.Faces);
        Assert.True(status.FirstPassDone);
        Assert.Equal(3, status.People);
        Assert.Equal(1, models.Loaded);
        Assert.Equal(0, models.Open);
        Assert.DoesNotContain(models.Seen, size => size.Width > FaceModels.FrameSize || size.Height > FaceModels.FrameSize);
        Assert.Equal(0L, await library.ScalarAsync("SELECT COUNT(*) FROM face_scans WHERE asset_id IN ($v, $m);", ("$v", video), ("$m", motion)));

        // Pearl starts again: nothing to do; a new photo: only it is looked at.
        var again = library.Service(models);
        await again.StartScanAsync(library.Paths);
        await again.CurrentPass;
        Assert.Equal(1, models.Loaded);
        await library.AddPhotoFileAsync(1, Day.AddDays(30));
        await again.StartScanAsync(library.Paths);
        await again.CurrentPass;
        Assert.Equal(2, models.Loaded);
        Assert.Equal(17, models.Analyzed);
        status = await again.GetStatusAsync(library.Paths);
        Assert.Equal((17, 17), (status.PhotosChecked, status.PhotosTotal));

        // Paused: it waits, then goes on.
        await library.AddPhotoFileAsync(2, Day.AddDays(31));
        again.PauseScan();
        await again.StartScanAsync(library.Paths);
        await Task.Delay(600);
        Assert.Equal(17, models.Analyzed);
        again.ResumeScan();
        await again.CurrentPass;
        Assert.Equal(18, models.Analyzed);

        // A rescan looks at every photo again.
        await again.RescanFacesAsync(library.Paths);
        await again.CurrentPass;
        Assert.Equal(36, models.Analyzed);
        Assert.Equal(3, (await again.GetStatusAsync(library.Paths)).People);
    }

    // D60: the owner's choices ------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_card_needs_five_photos_and_fewer_faces_wait_for_more()
    {
        Assert.Equal(5, PeopleRules.MinPhotos);
        var four = Faces("four", Person(1), 4, Day).ToList();
        var fourResult = FaceClusterer.Run(four, ClusterAnswers.None);
        Assert.All(fourResult.PersonOf, person => Assert.Null(person));

        // A fifth photo: the same faces are a person now.
        var five = Faces("four", Person(1), 5, Day).ToList();
        var fiveResult = FaceClusterer.Run(five, ClusterAnswers.None);
        Assert.Single(fiveResult.PersonOf.Distinct());
        Assert.NotNull(fiveResult.PersonOf[0]);

        // A person Pearl found drops below five (photos deleted for good): no card, faces kept for later.
        var before = five.Take(4).Select(face => face with { PreviousPerson = fiveResult.PersonOf[0] }).ToList();
        Assert.All(FaceClusterer.Run(before, ClusterAnswers.None).PersonOf, person => Assert.Null(person));

        // Named by the person: a person whatever the number.
        var named = new ClusterAnswers(new Dictionary<string, string>(), new HashSet<(string, string)>(), new HashSet<(string, string)>(),
            new HashSet<string>(), new HashSet<string> { fiveResult.PersonOf[0]! }, new HashSet<string>());
        Assert.All(FaceClusterer.Run(before, named).PersonOf, person => Assert.Equal(fiveResult.PersonOf[0], person));
    }

    [Fact]
    public async Task A_face_seen_on_two_photos_becomes_a_card_when_the_person_names_it()
    {
        await using var library = await FaceLibrary.CreateAsync();
        var faces = await library.AddPersonAsync("aunt", Person(1), 2);
        await library.AddPersonAsync("anna", Person(2), 5);
        var service = library.Service();
        await service.RebuildAsync(library.Paths);
        Assert.Null(await library.PersonOfAsync(faces[0]));
        Assert.Single((await new PeopleStore(library.Paths).ListPeopleAsync()).Unnamed);

        var aunt = await service.AssignFaceAsync(library.Paths, faces[0], null, null, "Aunt Vera");
        await service.RebuildAsync(library.Paths);
        var page = await new PeopleStore(library.Paths).ListPeopleAsync();
        var card = Assert.Single(page.Named);
        Assert.Equal((aunt, "Aunt Vera", 2), (card.PersonId, card.Name, card.PhotoCount));
    }

    [Fact]
    public async Task Names_are_given_during_the_first_look_and_questions_wait_for_its_end()
    {
        await using var library = await FaceLibrary.CreateAsync();
        var models = new FakeModels { Delay = TimeSpan.FromMilliseconds(60) };
        for (var index = 0; index < 24; index++)
        {
            await library.AddPhotoFileAsync(index % 2, Day.AddDays(index));
        }

        var service = library.Service(models);
        await service.EnableAsync(library.Paths);
        var store = new PeopleStore(library.Paths);
        while ((await service.GetStatusAsync(library.Paths)).PhotosChecked < 4)
        {
            await Task.Delay(20);
        }

        // During the look: the page and the counts answer, a face is named; no question yet.
        var during = await service.GetStatusAsync(library.Paths);
        Assert.Equal(PeopleScanState.Running, during.State);
        Assert.False(during.FirstPassDone);
        await store.ListPeopleAsync();
        var photo = (await store.ListScanSourcesAsync(service.Model)).First(source => source.Scanned).AssetId;
        var face = Assert.Single(await store.ListPhotoFacesAsync(photo));
        var anna = await service.AssignFaceAsync(library.Paths, face.FaceId, null, null, "Anna");
        Assert.Empty((await store.ListQuestionsAsync(0, 10)).Questions);
        Assert.Equal(0, (await service.GetStatusAsync(library.Paths)).ToReview);

        await service.CurrentPass;
        var after = await service.GetStatusAsync(library.Paths);
        Assert.True(after.FirstPassDone);
        Assert.Equal((24, 24), (after.PhotosChecked, after.PhotosTotal));
        // The name stayed on its face, and the person's other photos joined it.
        var page = await store.ListPeopleAsync();
        var card = Assert.Single(page.Named);
        Assert.Equal((anna, "Anna"), (card.PersonId, card.Name));
        Assert.Equal(12, card.PhotoCount);
        Assert.Equal(FaceAssignment.Confirmed, (await store.GetFaceAsync(face.FaceId))!.Assignment);
        Assert.Equal(24, models.Analyzed);
    }

    [Fact]
    public async Task The_first_look_waits_on_battery_goes_on_on_mains_and_the_persons_pause_wins()
    {
        await using var library = await FaceLibrary.CreateAsync();
        var models = new FakeModels();
        for (var index = 0; index < 8; index++)
        {
            await library.AddPhotoFileAsync(index % 2, Day.AddDays(index));
        }

        var battery = true;
        var service = library.Service(models, () => Volatile.Read(ref battery));
        await service.EnableAsync(library.Paths);
        await WaitForAsync(async () => (await service.GetStatusAsync(library.Paths)).State == PeopleScanState.OnBattery);
        await Task.Delay(400);
        Assert.Equal(0, models.Analyzed);

        // The person pauses too; mains power does not lift the person's pause.
        service.PauseScan();
        Volatile.Write(ref battery, false);
        await Task.Delay(600);
        Assert.Equal(0, models.Analyzed);
        Assert.Equal(PeopleScanState.Paused, (await service.GetStatusAsync(library.Paths)).State);
        service.ResumeScan();
        await service.CurrentPass;
        Assert.Equal(8, models.Analyzed);
        Assert.True((await service.GetStatusAsync(library.Paths)).FirstPassDone);

        // After the first look, new photos are looked at on battery too.
        Volatile.Write(ref battery, true);
        await library.AddPhotoFileAsync(0, Day.AddDays(20));
        await service.StartScanAsync(library.Paths);
        await service.CurrentPass;
        Assert.Equal(9, models.Analyzed);

        // The setting off: the first look does not wait (a library looked at from the start).
        await service.DisableAndEraseAsync(library.Paths);
        var unheld = library.Service(models, () => true);
        unheld.PauseOnBattery = false;
        await unheld.EnableAsync(library.Paths);
        await unheld.CurrentPass;
        Assert.Equal(18, models.Analyzed);
    }

    [Fact]
    public async Task After_a_hundred_answers_Pearl_offers_a_rebuild_once_and_a_rebuild_starts_the_count_again()
    {
        await using var library = await FaceLibrary.CreateAsync();
        var faces = await library.AddPersonAsync("anna", Person(1), 6);
        var service = library.Service();
        await service.RebuildAsync(library.Paths);
        var anna = (await library.PersonOfAsync(faces[0]))!;
        var offered = 0;
        service.RebuildSuggested += (_, _) => offered++;

        for (var answer = 0; answer < 99; answer++)
        {
            await service.AnswerFaceAsync(library.Paths, faces[answer % 6], anna, answer % 2 == 0 ? FaceAnswerKind.Yes : FaceAnswerKind.No);
        }

        var status = await service.GetStatusAsync(library.Paths);
        Assert.Equal((99, false, 0), (status.AnswersSinceRebuild, status.SuggestRebuild, offered));
        await service.AnswerFaceAsync(library.Paths, faces[0], anna, FaceAnswerKind.Yes);
        status = await service.GetStatusAsync(library.Paths);
        Assert.Equal((100, true, 1), (status.AnswersSinceRebuild, status.SuggestRebuild, offered));
        await service.AnswerFaceAsync(library.Paths, faces[1], anna, FaceAnswerKind.Yes);
        Assert.Equal(1, offered);

        await service.RebuildAsync(library.Paths);
        status = await service.GetStatusAsync(library.Paths);
        Assert.Equal((0, false), (status.AnswersSinceRebuild, status.SuggestRebuild));
    }

    [Fact]
    public async Task The_review_view_and_the_battery_setting_are_remembered_one_by_one_and_on_the_first_time()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var settings = new AppSettingsService(Path.Combine(folder, "settings.json"));
            var first = await settings.LoadAsync();
            Assert.Equal(PeopleReviewView.OneByOne, first.PeopleReviewView);
            Assert.True(first.PeoplePauseOnBattery);
            await settings.SaveAsync(first with { PeopleReviewView = PeopleReviewView.Grid, PeoplePauseOnBattery = false });
            var again = await new AppSettingsService(Path.Combine(folder, "settings.json")).LoadAsync();
            Assert.Equal(PeopleReviewView.Grid, again.PeopleReviewView);
            Assert.False(again.PeoplePauseOnBattery);
            Assert.Contains("\"people_review_view\": \"Grid\"", await File.ReadAllTextAsync(Path.Combine(folder, "settings.json")), StringComparison.Ordinal);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    internal static async Task WaitForAsync(Func<Task<bool>> condition)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!await condition())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), "waited too long");
            await Task.Delay(25);
        }
    }

    // Helpers -----------------------------------------------------------------------------------------------------------------------------

    internal static readonly DateTimeOffset Day = new(2024, 6, 1, 10, 0, 0, TimeSpan.Zero);

    /// <summary>A person's face direction: a random direction in 128 dimensions (strangers are about 0 apart, as in SFace).</summary>
    internal static float[] Person(int seed)
    {
        var random = new Random(seed * 7919 + 1);
        var vector = new float[FaceVectors.Length];
        for (var index = 0; index < vector.Length; index++)
        {
            vector[index] = (float)NextGaussian(random);
        }

        return FaceVectors.Normalized(vector);
    }

    /// <summary>One photo of the person: their direction plus noise (0.5: about 0.8 apart from each other).</summary>
    internal static float[] Noisy(float[] person, int seed, float noise = 0.5f)
    {
        var other = Person(10_000 + seed);
        return FaceVectors.Normalized(person.Select((value, index) => value + noise * other[index]).ToArray());
    }

    /// <summary>A direction <paramref name="similarity"/> close to <paramref name="person"/>.</summary>
    internal static float[] Toward(float[] person, float similarity, int seed)
    {
        var other = Person(20_000 + seed);
        var dot = FaceVectors.Similarity(other, person);
        var orthogonal = FaceVectors.Normalized(other.Select((value, index) => value - dot * person[index]).ToArray());
        var rest = MathF.Sqrt(1 - similarity * similarity);
        return FaceVectors.Normalized(person.Select((value, index) => similarity * value + rest * orthogonal[index]).ToArray());
    }

    private static IEnumerable<ClusterFace> Faces(string name, float[] person, int count, DateTimeOffset when)
        => Enumerable.Range(0, count).Select(index => new ClusterFace($"{name}-{index}", $"{name}-photo-{index}", Noisy(person, name.Sum(letter => letter) + index * 13, 0.5f), true, when.AddDays(index), null));

    private static double NextGaussian(Random random)
        => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());

    /// <summary>A library with a catalog, faces written as the face search writes them.</summary>
    internal sealed class FaceLibrary : IAsyncDisposable
    {
        private readonly SqliteConnection connection;
        private int seed;

        private FaceLibrary(LibraryPaths paths, SqliteConnection connection)
        {
            Paths = paths;
            this.connection = connection;
        }

        public LibraryPaths Paths { get; }

        public static async Task<FaceLibrary> CreateAsync()
        {
            var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
            var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
            await connection.OpenAsync();
            return new FaceLibrary(paths, connection);
        }

        public PeopleService Service(FakeModels? models = null, Func<bool>? onBattery = null)
            => new(analyzerFactory: () => (models ?? new FakeModels()).Load(), workers: 2, batchSize: 4, onBattery: onBattery ?? (() => false));

        public async Task RunAsync(string sql, params (string Name, object? Value)[] values)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            foreach (var (name, value) in values)
            {
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            }

            await command.ExecuteNonQueryAsync();
        }

        public async Task<long> ScalarAsync(string sql, params (string Name, object? Value)[] values)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            foreach (var (name, value) in values)
            {
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            }

            return Convert.ToInt64(await command.ExecuteScalarAsync());
        }

        public async Task<string> AddAssetAsync(DateTimeOffset taken, string mediaType = "Photo", string extension = ".jpg")
        {
            var id = AssetId.New().Value;
            await RunAsync(
                """
                INSERT INTO assets (id, media_type, library_path, original_filename, library_filename, extension, file_size, taken_at_utc, imported_at_utc)
                VALUES ($id, $type, $path, $name, $name, $ext, 1000, $taken, $taken);
                """,
                ("$id", id), ("$type", mediaType), ("$path", $"Originals/{id}{extension}"), ("$name", $"{id}{extension}"), ("$ext", extension),
                ("$taken", taken.UtcDateTime.ToString("O")));
            return id;
        }

        /// <summary>A photo whose file is a plain colour: the fake model sees person <paramref name="person"/> on it.</summary>
        public async Task<string> AddPhotoFileAsync(int person, DateTimeOffset taken, string mediaType = "Photo")
        {
            var id = await AddAssetAsync(taken, mediaType);
            var file = Path.Combine(Paths.Root, "Originals", id + ".jpg");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var image = new MagickImage(new MagickColor((byte)(40 + person * 60), 90, 140), 1600, 1200);
            image.Format = MagickFormat.Jpeg;
            image.Write(file);
            await RunAsync("UPDATE assets SET file_size = $size WHERE id = $id;", ("$size", new FileInfo(file).Length), ("$id", id));
            return id;
        }

        public async Task SaveFacesAsync(string asset, IReadOnlyList<float[]> fingerprints)
        {
            var faces = fingerprints.Select((print, index) => new FaceRowWrite(0.1f + index * 0.4f, 0.2f, 0.2f, 0.3f, new float[10], 0.95f, 120, FaceVectors.ToBytes(print))).ToList();
            await new PeopleStore(Paths).SaveScansAsync([new FaceScanWrite(asset, "1000:-1", faces)], FaceModels.Version);
        }

        /// <summary>A person on <paramref name="count"/> photos of their own, one face each; returns the face ids.</summary>
        public async Task<IReadOnlyList<string>> AddPersonAsync(string name, float[] person, int count, DateTimeOffset? from = null)
        {
            var faces = new List<string>();
            for (var index = 0; index < count; index++)
            {
                faces.Add(await AddFaceAsync($"{name}-{index}", Noisy(person, ++seed * 31, 0.5f), (from ?? Day).AddDays(index)));
            }

            return faces;
        }

        public async Task<string> AddFaceAsync(string label, float[] fingerprint, DateTimeOffset? taken = null)
        {
            var asset = await AddAssetAsync(taken ?? Day);
            await SaveFacesAsync(asset, [fingerprint]);
            return (await new PeopleStore(Paths).ListPhotoFacesAsync(asset)).Single().FaceId;
        }

        public async Task<string?> PersonOfAsync(string faceId)
            => (await new PeopleStore(Paths).GetFaceAsync(faceId))?.PersonId;

        public async Task<IReadOnlyList<string>> AssetsOfAsync(IReadOnlyList<string> faceIds)
        {
            var list = new List<string>();
            foreach (var face in faceIds)
            {
                list.Add((await new PeopleStore(Paths).GetFaceAsync(face))!.AssetId);
            }

            return list;
        }

        public async ValueTask DisposeAsync()
        {
            await connection.DisposeAsync();
            SqliteConnection.ClearAllPools();
            TestLibraryFactory.DeleteTempLibrary(Paths.Root);
        }
    }

    /// <summary>A model that sees one face per photo, of the person its colour says; counts loads and photos.</summary>
    internal sealed class FakeModels
    {
        private int loaded;
        private int open;
        private int analyzed;

        public int Loaded => Volatile.Read(ref loaded);

        public int Open => Volatile.Read(ref open);

        public int Analyzed => Volatile.Read(ref analyzed);

        public System.Collections.Concurrent.ConcurrentBag<(int Width, int Height)> Seen { get; } = [];

        /// <summary>T207: the boxes the person marked, with the size the photo was read at for each.</summary>
        public System.Collections.Concurrent.ConcurrentBag<(float Height, int PhotoWidth, int PhotoHeight)> Regions { get; } = [];

        /// <summary>T207: whether a marked box shows its face's points.</summary>
        public bool PointsInRegions { get; init; } = true;

        /// <summary>How long each photo takes (to look at the search while it runs).</summary>
        public TimeSpan Delay { get; init; }

        public IFaceAnalyzer Load()
        {
            Interlocked.Increment(ref loaded);
            Interlocked.Increment(ref open);
            return new Analyzer(this);
        }

        private sealed class Analyzer(FakeModels owner) : IFaceAnalyzer
        {
            public IReadOnlyList<FoundFace> Analyze(StillPixels photo, CancellationToken cancellationToken = default)
            {
                if (owner.Delay > TimeSpan.Zero)
                {
                    Thread.Sleep(owner.Delay);
                }

                Interlocked.Increment(ref owner.analyzed);
                owner.Seen.Add((photo.Width, photo.Height));
                var red = photo.Bgr[(photo.Height / 2 * photo.Width + photo.Width / 2) * 3 + 2];
                var person = (int)Math.Round((red - 40) / 60.0);
                var print = Noisy(Person(person + 1), owner.Analyzed * 7, 0.5f);
                return [new FoundFace(0.4f, 0.3f, 0.2f, 0.3f, new float[10], 0.97f, 150, print)];
            }

            /// <summary>T207: the person of the photo's colour, in the person's box.</summary>
            public RegionFace? AnalyzeRegion(StillPixels photo, float x, float y, float width, float height, CancellationToken cancellationToken = default)
            {
                owner.Regions.Add((height, photo.Width, photo.Height));
                var red = photo.Bgr[(photo.Height / 2 * photo.Width + photo.Width / 2) * 3 + 2];
                var person = (int)Math.Round((red - 40) / 60.0);
                var print = Noisy(Person(person + 1), 900 + owner.Regions.Count, 0.5f);
                return new RegionFace(new FoundFace(x, y, width, height, new float[10], owner.PointsInRegions ? 0.5f : 0f, height * 1024, print), owner.PointsInRegions);
            }

            public void Dispose() => Interlocked.Decrement(ref owner.open);
        }
    }

    // T192's Python (facelib.py) on the drawn picture: SFace of points (120,100) (180,102) (151,140) (126,178) (174,179), and
    // RetinaFace's three strongest boxes (x, y, w, h) at confidence 0.001.
    private static readonly float[] PythonFingerprint =
    [
        0.011025f, 0.051018f, 0.026585f, 0.038200f, -0.011483f, 0.036155f, -0.159450f, -0.034251f,
        -0.060872f, -0.107662f, -0.041768f, -0.037270f, 0.096833f, -0.146996f, 0.021525f, -0.176643f,
        0.023315f, -0.030395f, -0.029342f, 0.019684f, -0.147224f, -0.112781f, -0.037899f, -0.134832f,
        0.032839f, 0.161989f, -0.034985f, 0.051146f, 0.075636f, -0.054980f, -0.013856f, -0.121342f,
        0.115363f, 0.078178f, 0.031193f, -0.072481f, -0.046164f, 0.028316f, -0.029529f, 0.181673f,
        -0.016246f, 0.015870f, 0.127180f, -0.073669f, -0.112919f, 0.062992f, 0.133891f, -0.083760f,
        0.096082f, -0.102627f, -0.026892f, 0.035638f, 0.092018f, -0.049060f, -0.110742f, 0.163694f,
        -0.005060f, 0.139762f, -0.023205f, -0.153262f, -0.062623f, 0.069956f, -0.052253f, -0.054810f,
        0.060495f, -0.034933f, -0.024532f, 0.126114f, 0.011328f, -0.043256f, -0.121015f, -0.034516f,
        -0.119722f, -0.146896f, 0.016040f, 0.059152f, 0.025402f, 0.098075f, -0.030386f, -0.084761f,
        0.096455f, -0.027279f, 0.051575f, -0.061372f, -0.163053f, 0.076555f, 0.027698f, -0.052690f,
        0.225070f, -0.161300f, -0.002495f, 0.027291f, 0.097611f, 0.071074f, 0.051604f, -0.005920f,
        -0.035808f, -0.113095f, 0.011566f, -0.012938f, 0.114559f, 0.085288f, 0.158594f, -0.010517f,
        0.006334f, -0.038858f, -0.028122f, 0.047263f, 0.013468f, 0.128818f, 0.047459f, 0.073733f,
        0.167124f, -0.132902f, -0.004542f, 0.018948f, 0.205774f, -0.047967f, -0.070176f, 0.150628f,
        0.007563f, -0.025298f, -0.078142f, 0.204281f, -0.032212f, -0.099189f, 0.083039f, 0.018620f
    ];

    private static readonly float[][] PythonBoxes =
    [
        [8.914f, 5.682f, 48.487f, 68.902f],
        [280.941f, 175.03f, 37.399f, 50.5f],
        [179.491f, 129.216f, 30.391f, 37.713f]
    ];
}

/// <summary>T205: nothing about faces or names reaches the logs, so none reaches a report for the bot.</summary>
[Collection(WorkLogCollection.Name)]
public sealed class PeopleReportT205Tests
{
    [Fact]
    public async Task The_report_for_the_bot_has_no_name_and_no_face()
    {
        var computer = PearlLog.ComputerFolderOverride;
        await using var library = await PeopleT205Tests.FaceLibrary.CreateAsync();
        try
        {
            PearlLog.FolderOverride = library.Paths.Logs;
            PearlLog.ComputerFolderOverride = Path.Combine(library.Paths.Root, "Computer");
            var models = new PeopleT205Tests.FakeModels();
            for (var index = 0; index < 10; index++)
            {
                await library.AddPhotoFileAsync(index % 2, PeopleT205Tests.Day.AddDays(index));
            }

            var service = library.Service(models);
            await service.EnableAsync(library.Paths);
            await service.CurrentPass;
            var page = await new PeopleStore(library.Paths).ListPeopleAsync();
            var person = page.Unnamed[0].PersonId;
            await service.RenameAsync(library.Paths, person, "Zoë Reporttest");
            var face = (await new PeopleStore(library.Paths).ListPhotoFacesAsync((await new PeopleStore(library.Paths).ListPersonPhotosAsync(person))[0]))[0];
            await service.AnswerFaceAsync(library.Paths, face.FaceId, person, FaceAnswerKind.No);
            await service.RebuildAsync(library.Paths);
            PearlLog.Info("test", "People report check.");

            var zip = await ProblemReportBuilder.CreateAsync(library.Paths);
            using var archive = ZipFile.OpenRead(zip);
            var text = string.Join("\n", archive.Entries.Select(entry =>
            {
                using var reader = new StreamReader(entry.Open());
                return reader.ReadToEnd();
            }));
            Assert.Contains("People put together", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Reporttest", text, StringComparison.Ordinal);
            Assert.DoesNotContain(person, text, StringComparison.Ordinal);
            Assert.DoesNotContain(face.FaceId, text, StringComparison.Ordinal);
        }
        finally
        {
            PearlLog.Flush();
            PearlLog.FolderOverride = null;
            PearlLog.ComputerFolderOverride = computer;
        }
    }
}
