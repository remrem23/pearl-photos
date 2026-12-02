using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Media.Faces;

namespace PearlPhotos.Tests;

/// <summary>
/// T206: People without real people. Made-up people with drawn faces (a head, hair, eyes, a smile: no photo of anyone),
/// on drawn scenes, written straight into a library's catalog as T205 would leave it: the photos and their thumbnails,
/// the faces with their boxes and face prints (each person's near one point, so a real rebuild finds them again), the
/// people (names, favorites, hidden, a birthday), the photos looked at, and the questions of the Review tab.
/// </summary>
internal sealed class PeopleFixture
{
    public sealed record Person(string Id, string? Name, Color Skin, Color Hair, int HairStyle, Color Shirt, bool Glasses, bool Favorite = false, int? FavoriteOrder = null, bool Hidden = false);

    public LibraryPaths Paths { get; private init; } = null!;

    public IReadOnlyList<Person> People { get; private init; } = [];

    public Dictionary<string, string> Ids { get; } = new(StringComparer.Ordinal);

    /// <summary>Faces still to review (not assigned to the person they are asked about).</summary>
    public List<(string FaceId, string PersonId)> Questions { get; } = [];

    public List<string> Photos { get; } = [];

    public string PersonId(string name) => Ids[name];

    private static readonly (string Ru, string En)[] Names =
    [
        ("Аня", "Anna"), ("Петя", "Peter"), ("Мама", "Mom"), ("Папа", "Dad"), ("Бабушка", "Grandma"), ("Дедушка", "Grandpa"),
        ("Лиза", "Lisa"), ("Марк", "Mark"), ("Нино", "Nino"), ("Ева", "Eve"), ("Тимур", "Timur"), ("Света", "Sveta"),
        ("Олег", "Oleg"), ("Катя", "Kate")
    ];

    private static readonly Color[] Skins = [Color.FromRgb(0xF6, 0xD3, 0xB8), Color.FromRgb(0xE8, 0xB9, 0x96), Color.FromRgb(0xC6, 0x8E, 0x64), Color.FromRgb(0x8D, 0x5A, 0x3B), Color.FromRgb(0xF2, 0xC9, 0xA8)];
    private static readonly Color[] Hairs = [Color.FromRgb(0x3A, 0x27, 0x1C), Color.FromRgb(0x8A, 0x5A, 0x2B), Color.FromRgb(0xE2, 0xC0, 0x6E), Color.FromRgb(0x1E, 0x1A, 0x1A), Color.FromRgb(0xB8, 0x4A, 0x2A), Color.FromRgb(0xC9, 0xC6, 0xC2)];
    private static readonly Color[] Shirts = [Color.FromRgb(0x73, 0x59, 0xD9), Color.FromRgb(0x2F, 0x8A, 0x6A), Color.FromRgb(0xE0, 0x6B, 0x5A), Color.FromRgb(0x3E, 0x5B, 0xB8), Color.FromRgb(0xF2, 0xA6, 0x3B), Color.FromRgb(0x5A, 0x5F, 0x70)];

    /// <summary>
    /// A library with <paramref name="named"/> named people (two favorites, one hidden, one with a birthday),
    /// <paramref name="unnamed"/> without a name, <paramref name="photos"/> photos of 1 to 3 of them, and
    /// <paramref name="questions"/> faces to review. <paramref name="firstPassDone"/>: false leaves a quarter of the photos
    /// not looked at yet (the first look).
    /// </summary>
    public static async Task<PeopleFixture> CreateAsync(bool russian = true, int named = 10, int unnamed = 5, int photos = 220, int questions = 30, bool firstPassDone = true, int seed = 206)
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var random = new Random(seed);
        var people = new List<Person>();
        for (var index = 0; index < named + unnamed; index++)
        {
            var id = AssetId.New().Value;
            string? name = index < named ? (russian ? Names[index % Names.Length].Ru : Names[index % Names.Length].En) : null;
            // Looks that fit the names: Mom and Dad not grey, the grandparents grey (Grandma's long, Grandpa's short).
            var (hair, style) = index switch
            {
                0 => (Hairs[(index * 7 + 3) % Hairs.Length], 1),
                1 => (Hairs[(index * 7 + 3) % Hairs.Length], 0),
                2 => (Hairs[1], 1),
                3 => (Hairs[3], 0),
                4 => (Hairs[5], 3),
                5 => (Hairs[5], 0),
                _ => (Hairs[(index * 7 + 3) % Hairs.Length], index % 4)
            };
            people.Add(new Person(id, name, Skins[index % Skins.Length], hair, style, Shirts[(index * 5 + 1) % Shirts.Length],
                Glasses: index % 5 == 3, Favorite: index is 0 or 1, FavoriteOrder: index is 0 or 1 ? index : null, Hidden: index == named - 1));
        }

        var fixture = new PeopleFixture { Paths = paths, People = people };
        foreach (var person in people)
        {
            fixture.Ids[person.Name ?? person.Id] = person.Id;
        }

        // Each person's face print: near one point (SFace prints are 128 numbers, 512 bytes).
        var centers = people.ToDictionary(person => person.Id, _ => Unit(Enumerable.Range(0, 128).Select(_ => (float)(random.NextDouble() * 2 - 1)).ToArray()));
        var folder = Path.Combine(paths.Root, "Cache", "Thumbnails", "people-fixture");
        Directory.CreateDirectory(folder);
        await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync();
        async Task Run(string sql, params (string Name, object? Value)[] values)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            foreach (var (name, value) in values)
            {
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            }

            await command.ExecuteNonQueryAsync();
        }

        var now = DateTimeOffset.UtcNow.ToString("O");
        foreach (var person in people)
        {
            await Run(
                """
                INSERT INTO people (id, name, is_favorite, favorite_order, is_hidden, birth_date, made_by, created_at_utc, updated_at_utc)
                VALUES ($id, $name, $fav, $order, $hidden, $birth, 'Pearl', $now, $now);
                """,
                ("$id", person.Id), ("$name", person.Name), ("$fav", person.Favorite ? 1 : 0), ("$order", person.FavoriteOrder), ("$hidden", person.Hidden ? 1 : 0),
                ("$birth", person == people[0] ? "2021-03-14" : null), ("$now", now));
        }

        // A family's photos: the first people far more often (as in a real library).
        var visible = people.Where(person => !person.Hidden).ToList();
        var asked = 0;
        var start = new DateTimeOffset(2024, 2, 1, 12, 0, 0, TimeSpan.Zero);
        for (var index = 0; index < photos; index++)
        {
            var id = AssetId.New().Value;
            var taken = start.AddDays(index * 960.0 / photos).AddHours(random.Next(8));
            var count = 1 + (random.NextDouble() < 0.45 ? 1 : 0) + (random.NextDouble() < 0.2 ? 1 : 0);
            var onPhoto = new List<Person>();
            while (onPhoto.Count < count)
            {
                var pick = index % 29 == 5 && onPhoto.Count == 0 ? people.First(person => person.Hidden) : visible[(int)Math.Floor(Math.Pow(random.NextDouble(), 1.8) * visible.Count)];
                if (!onPhoto.Contains(pick))
                {
                    onPhoto.Add(pick);
                }
            }

            var boxes = Layout(onPhoto.Count, random);
            var file = Path.Combine(folder, id + ".png");
            DrawPhoto(file, onPhoto, boxes, random.Next(5), seed + index);
            var relative = Path.GetRelativePath(paths.Root, file);
            await Run(
                """
                INSERT INTO assets (id, media_type, library_path, original_filename, library_filename, extension, file_size, taken_at_utc, imported_at_utc)
                VALUES ($id, 'Photo', $path, $name, $name, '.jpg', 1000, $taken, $taken);
                """,
                ("$id", id), ("$path", $"Originals/{id}.jpg"), ("$name", $"IMG_{4000 + index}.JPG"), ("$taken", taken.UtcDateTime.ToString("O")));
            await Run(
                "INSERT INTO thumbnail_status (asset_id, small_status, medium_status, small_path, medium_path, updated_at_utc) VALUES ($id, 'Completed', 'Completed', $path, $path, $now);",
                ("$id", id), ("$path", relative), ("$now", now));
            if (firstPassDone || index % 4 != 0)
            {
                await Run("INSERT INTO face_scans (asset_id, model, content_key, faces, scanned_at_utc) VALUES ($id, $model, '1000:-1', $faces, $now);",
                    ("$id", id), ("$model", FaceModels.Version), ("$faces", onPhoto.Count), ("$now", now));
            }

            fixture.Photos.Add(id);
            for (var face = 0; face < onPhoto.Count; face++)
            {
                var faceId = AssetId.New().Value;
                var person = onPhoto[face];
                var print = Unit(centers[person.Id].Select(value => value + (float)((random.NextDouble() * 2 - 1) * 0.06)).ToArray());
                // Some faces Pearl was not sure of: kept without a person, asked about (after the first look).
                var ask = asked < questions && index % 3 == 1 && face == 0 && person.Name is not null;
                var box = boxes[face];
                await Run(
                    """
                    INSERT INTO faces (id, asset_id, box_x, box_y, box_w, box_h, points, score, size_px, fingerprint, model, person_id, assignment, created_at_utc)
                    VALUES ($id, $asset, $x, $y, $w, $h, '[]', 0.99, 140, $print, $model, $person, $assignment, $now);
                    """,
                    ("$id", faceId), ("$asset", id), ("$x", box.X), ("$y", box.Y), ("$w", box.Width), ("$h", box.Height), ("$print", Bytes(print)),
                    ("$model", FaceModels.Version), ("$person", ask ? null : person.Id), ("$assignment", ask ? "None" : "Auto"), ("$now", now));
                if (ask)
                {
                    asked++;
                    fixture.Questions.Add((faceId, person.Id));
                    await Run("INSERT INTO people_questions (id, kind, face_id, person_id, similarity, weight) VALUES ($id, 'IsThisPerson', $face, $person, 0.49, $weight);",
                        ("$id", AssetId.New().Value), ("$face", faceId), ("$person", person.Id), ("$weight", 100 - asked));
                }
            }
        }

        // "Is this one person?": two people without a name, close in years.
        var loose = people.Where(person => person.Name is null).ToList();
        if (loose.Count >= 2)
        {
            await Run("INSERT INTO people_questions (id, kind, person_id, other_person_id, similarity, weight) VALUES ($id, 'SamePerson', $a, $b, 0.51, 5);",
                ("$id", AssetId.New().Value), ("$a", loose[0].Id), ("$b", loose[1].Id));
        }

        await Run("INSERT OR REPLACE INTO people_settings (id, enabled, enabled_at_utc, first_pass_done_at_utc, answers_since_rebuild) VALUES (1, 1, $now, $done, 0);",
            ("$now", now), ("$done", firstPassDone ? now : null));
        await transaction.CommitAsync();
        return fixture;
    }

    /// <summary>
    /// T206's scale check: a big library written as rows only (100k photos, 150k faces, thousands of people). All photos
    /// share one drawn thumbnail, so faces can still be cut out; nothing else is drawn.
    /// </summary>
    public static async Task<PeopleFixture> CreateLargeAsync(int photos = 100_000, int faces = 150_000, int people = 3_000, int named = 400, int questions = 5_000, int seed = 2060)
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var random = new Random(seed);
        var folder = Path.Combine(paths.Root, "Cache", "Thumbnails", "people-fixture");
        Directory.CreateDirectory(folder);
        var thumb = Path.Combine(folder, "shared.png");
        var sample = Enumerable.Range(0, 3).Select(index => new Person("", null, Skins[index], Hairs[index], index, Shirts[index], false)).ToList();
        var sampleBoxes = Layout(3, random);
        DrawPhoto(thumb, sample, sampleBoxes, 0, seed);
        var relative = Path.GetRelativePath(paths.Root, thumb);
        var ids = Enumerable.Range(0, people).Select(_ => AssetId.New().Value).ToList();
        var fixture = new PeopleFixture { Paths = paths };
        for (var index = 0; index < people; index++)
        {
            fixture.Ids[index < named ? $"Person {index + 1}" : ids[index]] = ids[index];
        }

        var print = Bytes(Unit(Enumerable.Range(0, 128).Select(_ => (float)(random.NextDouble() * 2 - 1)).ToArray()));
        await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync();
        SqliteCommand Prepare(string sql, params string[] names)
        {
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            foreach (var name in names)
            {
                command.Parameters.Add(new SqliteParameter(name, null));
            }

            return command;
        }

        async Task Exec(SqliteCommand command, params object?[] values)
        {
            for (var index = 0; index < values.Length; index++)
            {
                command.Parameters[index].Value = values[index] ?? DBNull.Value;
            }

            await command.ExecuteNonQueryAsync();
        }

        var now = DateTimeOffset.UtcNow.ToString("O");
        await using var person = Prepare(
            "INSERT INTO people (id, name, is_favorite, favorite_order, is_hidden, made_by, created_at_utc, updated_at_utc) VALUES ($id, $name, $fav, $order, $hidden, 'Pearl', $now, $now);",
            "$id", "$name", "$fav", "$order", "$hidden", "$now");
        for (var index = 0; index < people; index++)
        {
            await Exec(person, ids[index], index < named ? $"Person {index + 1}" : null, index < 8 ? 1 : 0, index < 8 ? index : null, index % 97 == 50 ? 1 : 0, now);
        }

        await using var asset = Prepare(
            "INSERT INTO assets (id, media_type, library_path, original_filename, library_filename, extension, file_size, taken_at_utc, imported_at_utc) VALUES ($id, 'Photo', $path, $name, $name, '.jpg', 1000, $taken, $taken);",
            "$id", "$path", "$name", "$taken");
        await using var thumbnail = Prepare(
            "INSERT INTO thumbnail_status (asset_id, small_status, medium_status, small_path, medium_path, updated_at_utc) VALUES ($id, 'Completed', 'Completed', $path, $path, $now);",
            "$id", "$path", "$now");
        await using var scan = Prepare(
            "INSERT INTO face_scans (asset_id, model, content_key, faces, scanned_at_utc) VALUES ($id, $model, '1000:-1', $faces, $now);",
            "$id", "$model", "$faces", "$now");
        await using var face = Prepare(
            """
            INSERT INTO faces (id, asset_id, box_x, box_y, box_w, box_h, points, score, size_px, fingerprint, model, person_id, assignment, created_at_utc)
            VALUES ($id, $asset, $x, $y, $w, $h, '[]', 0.99, 140, $print, $model, $person, $assignment, $now);
            """,
            "$id", "$asset", "$x", "$y", "$w", "$h", "$print", "$model", "$person", "$assignment", "$now");
        await using var question = Prepare(
            "INSERT INTO people_questions (id, kind, face_id, person_id, similarity, weight) VALUES ($id, 'IsThisPerson', $face, $person, 0.49, $weight);",
            "$id", "$face", "$person", "$weight");
        var start = new DateTimeOffset(2008, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var written = 0;
        var asked = 0;
        for (var index = 0; index < photos; index++)
        {
            var id = AssetId.New().Value;
            var taken = start.AddMinutes(index * 90.0);
            await Exec(asset, id, $"Originals/{id}.jpg", $"IMG_{index}.JPG", taken.UtcDateTime.ToString("O"));
            await Exec(thumbnail, id, relative, now);
            var left = photos - index;
            var count = Math.Clamp((int)Math.Round((faces - written) / (double)left + (random.NextDouble() - 0.5)), 0, 3);
            await Exec(scan, id, FaceModels.Version, count, now);
            for (var slot = 0; slot < count; slot++)
            {
                var faceId = AssetId.New().Value;
                var who = ids[(int)Math.Floor(Math.Pow(random.NextDouble(), 2.2) * people)];
                var ask = asked < questions && random.NextDouble() < 0.05;
                var box = sampleBoxes[slot];
                await Exec(face, faceId, id, box.X, box.Y, box.Width, box.Height, print, FaceModels.Version, ask ? null : who, ask ? "None" : "Auto", now);
                if (ask)
                {
                    asked++;
                    await Exec(question, AssetId.New().Value, faceId, who, 100.0 - asked / 100.0);
                }

                written++;
            }

            fixture.Photos.Add(id);
        }

        await using var settings = Prepare(
            "INSERT OR REPLACE INTO people_settings (id, enabled, enabled_at_utc, first_pass_done_at_utc, answers_since_rebuild) VALUES (1, 1, $now, $now, 0);", "$now");
        await Exec(settings, now);
        await transaction.CommitAsync();
        return fixture;
    }

    /// <summary>A photo's own file (the fixture writes only thumbnails), for the viewer: its drawn thumbnail.</summary>
    public static void WriteOriginal(LibraryPaths paths, string assetId)
    {
        var original = Path.Combine(paths.Root, "Originals", assetId + ".jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(original)!);
        File.Copy(Path.Combine(paths.Root, "Cache", "Thumbnails", "people-fixture", assetId + ".png"), original, overwrite: true);
    }

    private static float[] Unit(float[] vector)
    {
        var length = Math.Sqrt(vector.Sum(value => (double)value * value));
        return vector.Select(value => (float)(value / length)).ToArray();
    }

    private static byte[] Bytes(float[] vector)
    {
        var bytes = new byte[vector.Length * sizeof(float)];
        Buffer.BlockCopy(vector, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    /// <summary>Where the faces stand on a 640 × 480 photo (fractions), side by side.</summary>
    private static IReadOnlyList<FaceBox> Layout(int count, Random random)
    {
        var boxes = new List<FaceBox>();
        var width = count == 1 ? 0.30 : count == 2 ? 0.24 : 0.19;
        for (var index = 0; index < count; index++)
        {
            var slot = 1.0 / count;
            var x = slot * index + (slot - width) / 2 + (random.NextDouble() - 0.5) * 0.04;
            var y = 0.16 + random.NextDouble() * 0.12;
            boxes.Add(new FaceBox(Math.Clamp(x, 0.01, 0.99 - width), y, width, width * 4.0 / 3.0 * 0.75 * 1.33));
        }

        return boxes;
    }

    /// <summary>A drawn photo: a scene (sky, sea, park, room, city) and the people's drawn faces at their boxes.</summary>
    private static void DrawPhoto(string file, IReadOnlyList<Person> people, IReadOnlyList<FaceBox> boxes, int scene, int seed)
    {
        const int width = 640;
        const int height = 480;
        var random = new Random(seed);
        var visual = new DrawingVisual();
        using (var g = visual.RenderOpen())
        {
            var (top, bottom, ground) = scene switch
            {
                0 => (Color.FromRgb(0x8F, 0xD3, 0xF4), Color.FromRgb(0xD8, 0xF0, 0xFF), Color.FromRgb(0x5C, 0xA8, 0xD8)),
                1 => (Color.FromRgb(0xFF, 0xD2, 0x9A), Color.FromRgb(0xF7, 0x8F, 0xB3), Color.FromRgb(0x7A, 0x6C, 0xF0)),
                2 => (Color.FromRgb(0xB8, 0xE6, 0xA0), Color.FromRgb(0xE6, 0xF7, 0xD9), Color.FromRgb(0x5C, 0xC6, 0x90)),
                3 => (Color.FromRgb(0xF3, 0xE6, 0xD6), Color.FromRgb(0xE9, 0xD5, 0xBE), Color.FromRgb(0xB9, 0x8E, 0x6A)),
                _ => (Color.FromRgb(0xA1, 0xC4, 0xFD), Color.FromRgb(0xC2, 0xE9, 0xFB), Color.FromRgb(0x8A, 0x93, 0xA8))
            };
            g.DrawRectangle(new LinearGradientBrush(top, bottom, 90), null, new Rect(0, 0, width, height));
            g.DrawRectangle(new SolidColorBrush(ground), null, new Rect(0, height * 0.72, width, height * 0.28));
            for (var blob = 0; blob < 5; blob++)
            {
                g.DrawEllipse(new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)), null, new Point(random.Next(width), random.Next(height / 2)), 20 + random.Next(50), 12 + random.Next(30));
            }

            for (var index = 0; index < people.Count; index++)
            {
                DrawPerson(g, people[index], boxes[index], width, height);
            }
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(file);
        encoder.Save(stream);
    }

    private static void DrawPerson(DrawingContext g, Person person, FaceBox box, int width, int height)
    {
        var cx = (box.X + box.Width / 2) * width;
        var cy = (box.Y + box.Height / 2) * height;
        var rx = box.Width * width / 2 * 0.78;
        var ry = box.Height * height / 2 * 0.82;
        // Shoulders, neck.
        g.DrawRoundedRectangle(new SolidColorBrush(person.Shirt), null, new Rect(cx - rx * 1.7, cy + ry * 1.05, rx * 3.4, ry * 2.4), rx * 0.8, rx * 0.8);
        g.DrawRectangle(new SolidColorBrush(person.Skin), null, new Rect(cx - rx * 0.32, cy + ry * 0.7, rx * 0.64, ry * 0.5));
        var hair = new SolidColorBrush(person.Hair);
        // Long hair behind the head.
        if (person.HairStyle is 1 or 3)
        {
            g.DrawRoundedRectangle(hair, null, new Rect(cx - rx * 1.18, cy - ry * 0.9, rx * 2.36, ry * (person.HairStyle == 1 ? 2.2 : 1.6)), rx * 0.9, rx * 0.9);
        }

        g.DrawEllipse(new SolidColorBrush(person.Skin), null, new Point(cx, cy), rx, ry);
        // Hair on top.
        var top = new StreamGeometry();
        using (var ctx = top.Open())
        {
            ctx.BeginFigure(new Point(cx - rx * 1.02, cy - ry * 0.05), true, true);
            ctx.ArcTo(new Point(cx + rx * 1.02, cy - ry * 0.05), new Size(rx * 1.02, ry * 1.05), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(cx + rx * 0.7, cy - ry * (person.HairStyle == 2 ? 0.55 : 0.35)), true, false);
            ctx.LineTo(new Point(cx - rx * 0.2, cy - ry * 0.6), true, false);
            ctx.LineTo(new Point(cx - rx * 0.8, cy - ry * 0.3), true, false);
        }

        g.DrawGeometry(hair, null, top);
        // Eyes, brows, a smile, cheeks.
        var eye = new SolidColorBrush(Color.FromRgb(0x2A, 0x22, 0x30));
        foreach (var side in new[] { -1, 1 })
        {
            g.DrawEllipse(Brushes.White, null, new Point(cx + side * rx * 0.38, cy + ry * 0.02), rx * 0.17, ry * 0.12);
            g.DrawEllipse(eye, null, new Point(cx + side * rx * 0.38, cy + ry * 0.03), rx * 0.09, ry * 0.09);
            g.DrawLine(new Pen(hair, Math.Max(1.5, rx * 0.07)), new Point(cx + side * rx * 0.22, cy - ry * 0.2), new Point(cx + side * rx * 0.55, cy - ry * 0.22));
            g.DrawEllipse(new SolidColorBrush(Color.FromArgb(70, 0xF0, 0x6E, 0x7A)), null, new Point(cx + side * rx * 0.55, cy + ry * 0.32), rx * 0.14, ry * 0.08);
        }

        if (person.Glasses)
        {
            var frame = new Pen(new SolidColorBrush(Color.FromRgb(0x30, 0x30, 0x38)), Math.Max(1.5, rx * 0.05));
            foreach (var side in new[] { -1, 1 })
            {
                g.DrawEllipse(null, frame, new Point(cx + side * rx * 0.38, cy + ry * 0.03), rx * 0.25, ry * 0.18);
            }
        }

        var smile = new StreamGeometry();
        using (var ctx = smile.Open())
        {
            ctx.BeginFigure(new Point(cx - rx * 0.32, cy + ry * 0.42), false, false);
            ctx.QuadraticBezierTo(new Point(cx, cy + ry * 0.68), new Point(cx + rx * 0.32, cy + ry * 0.42), true, false);
        }

        g.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromRgb(0xB0, 0x4A, 0x5A)), Math.Max(1.5, rx * 0.07)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, smile);
    }
}
