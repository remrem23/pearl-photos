using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>T205: a photo People looks at (or has looked at): where its original is and whether it was looked at as it is now.</summary>
/// <param name="ContentKey">The file's size and date: a file changed since makes the photo looked at again.</param>
public sealed record PeopleScanSource(
    string AssetId,
    MediaType MediaType,
    string Extension,
    string LibraryPath,
    string? StorageRootPath,
    string? RelativePathWithinFolder,
    string ContentKey,
    DateTimeOffset? Date,
    bool Scanned);

/// <summary>T205: one face to save (box and points as fractions of the upright photo; the fingerprint as SFace's 128 floats).</summary>
public sealed record FaceRowWrite(float X, float Y, float Width, float Height, float[] Points, float Score, float SizePixels, byte[] Fingerprint);

/// <summary>T205: a photo looked at: its faces (none is an answer too), or why it could not be read.</summary>
public sealed record FaceScanWrite(string AssetId, string ContentKey, IReadOnlyList<FaceRowWrite> Faces, string? Error = null);

/// <summary>T205: a face as the rebuild needs it.</summary>
public sealed record StoredFace(string FaceId, string AssetId, byte[] Fingerprint, double Score, double SizePixels, DateTimeOffset? Date, string? PersonId, string Assignment);

/// <summary>T205: the person's answers, merged people resolved to the one they were merged into.</summary>
public sealed record PeopleAnswersSnapshot(
    Dictionary<string, string> Confirmed,
    HashSet<(string FaceId, string PersonId)> Refused,
    HashSet<(string A, string B)> Different,
    HashSet<string> Hidden,
    HashSet<string> Named,
    HashSet<string> Favorites,
    Dictionary<string, string> MergedInto,
    HashSet<string>? Kept = null)
{
    public string Resolve(string person)
    {
        var seen = 0;
        while (MergedInto.TryGetValue(person, out var into) && seen++ < 64)
        {
            person = into;
        }

        return person;
    }
}

/// <summary>T205: one face's new person after a rebuild.</summary>
public sealed record FacePersonWrite(string FaceId, string? PersonId, string Assignment, int? Group);

/// <summary>T205: a question to keep for the Review page.</summary>
public sealed record PeopleQuestionWrite(string Kind, string? FaceId, string PersonId, string? OtherPersonId, double Similarity, double Weight);

/// <summary>T205: the counts behind "checked N of M" and the People page.</summary>
public sealed record PeopleCounts(bool Enabled, int PhotosTotal, int PhotosChecked, int Faces, int People, int Questions, bool FirstPassDone = false, int AnswersSinceRebuild = 0);

/// <summary>
/// T205 (D59): the catalog side of People (schema v26, <see cref="Migration026People"/>; v27, <see cref="Migration027ManualFaces"/>:
/// faces the person marked by hand, T207). What Pearl found (faces, which photo
/// was looked at, questions) is written by the face search and the rebuild; what the person decided (people, names,
/// answers, "different people") only by the person's actions, and kept through every rebuild and rescan: a rescanned
/// photo's answers find their faces again by place on the photo. Names and the details of faces are never written to a
/// log. Reads are fast on 100,000 photos (one indexed pass).
/// </summary>
public sealed class PeopleStore : SqliteRepositoryBase
{
    public const string Yes = "Yes";
    public const string No = "No";
    public const string AssignedNone = "None";
    public const string AssignedAuto = "Auto";
    public const string AssignedConfirmed = "Confirmed";

    /// <summary>A rescanned face is the same face as before when their boxes overlap this much.</summary>
    public const double SameFaceOverlap = 0.5;

    public PeopleStore(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    /// <summary>A photo the library shows (as Places: not in the trash, missing, removed, nor in a folder that is off).</summary>
    internal const string ShownJoin = "LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id";

    internal static readonly string Shown =
        "a.is_deleted = 0 AND a.deleted_permanently_at_utc IS NULL AND a.is_hidden = 0 AND a.source_state = 'Present' AND a.removed_by_person IS NULL"
        + " AND (a.storage_folder_id IS NULL OR lf.kind = 'InternalOriginals' OR (lf.is_active = 1 AND lf.availability <> 'Unavailable'))"
        + $" AND {LogicalAssetSql.IsVisible("a")}";

    /// <summary>Photos People looks at: shown stills (a Live Photo by its photo; videos have no faces yet).</summary>
    private static readonly string Scannable = $"{Shown} AND a.media_type IN ('Photo', 'LivePhotoStill', 'Raw')";

    private const string ContentKey = "CAST(a.file_size AS TEXT) || ':' || CAST(COALESCE(a.source_mtime_ticks, -1) AS TEXT)";

    // On, off, erase ---------------------------------------------------------------------------------------------------------

    public async Task<bool> IsEnabledAsync(CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand("SELECT enabled FROM people_settings WHERE id = 1;");
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is long enabled && enabled == 1;
    }

    public async Task SetEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            "UPDATE people_settings SET enabled = $enabled, enabled_at_utc = CASE WHEN $enabled = 1 THEN COALESCE(enabled_at_utc, $now) ELSE enabled_at_utc END WHERE id = 1;");
        command.AddParameter("$enabled", enabled ? 1 : 0);
        command.AddParameter("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// "Turn off and erase face data": every face, fingerprint, person, name and answer goes, and People is off. The freed
    /// space is overwritten (secure delete) and the write-ahead log emptied, so nothing of it stays in the catalog file.
    /// </summary>
    public async Task<PeopleEraseResult> EraseAsync(CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using (var secure = connection.CreateCommand("PRAGMA secure_delete = ON;"))
        {
            await secure.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        int faces, people, answers;
        await using (var transaction = connection.BeginTransaction())
        {
            faces = await ScalarAsync(connection, transaction, "SELECT COUNT(*) FROM faces;", ct).ConfigureAwait(false);
            people = await ScalarAsync(connection, transaction, "SELECT COUNT(*) FROM people WHERE merged_into IS NULL;", ct).ConfigureAwait(false);
            answers = await ScalarAsync(connection, transaction, "SELECT (SELECT COUNT(*) FROM face_answers) + (SELECT COUNT(*) FROM people_pairs);", ct).ConfigureAwait(false);
            foreach (var sql in new[]
                     {
                         "DELETE FROM people_questions;", "DELETE FROM face_answers;", "DELETE FROM people_pairs;", "DELETE FROM faces;",
                         "DELETE FROM face_scans;", "DELETE FROM people;",
                         "UPDATE people_settings SET enabled = 0, enabled_at_utc = NULL, rebuilt_at_utc = NULL, first_pass_done_at_utc = NULL, answers_since_rebuild = 0 WHERE id = 1;"
                     })
            {
                await using var command = connection.CreateCommand(sql, transaction);
                await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }

        // Earlier versions of the rows (a renamed person's old name) may still lie in the pages' free space: the catalog is
        // written anew without them. When another reader keeps it from that, the rows are gone all the same.
        try
        {
            await using var vacuum = connection.CreateCommand("VACUUM;");
            await vacuum.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        catch (SqliteException ex) when (StorageErrors.IsCatalogBusy(ex))
        {
            PearlLog.Warning("people", "The catalog could not be compacted after erasing face data; it will be next time.");
        }

        await using (var checkpoint = connection.CreateCommand("PRAGMA wal_checkpoint(TRUNCATE);"))
        {
            await checkpoint.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        return new PeopleEraseResult(faces, people, answers);
    }

    public async Task<PeopleCounts> CountAsync(string model, CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var enabled = await ScalarAsync(connection, transaction, "SELECT enabled FROM people_settings WHERE id = 1;", ct).ConfigureAwait(false) == 1;
        var firstPassDone = await ScalarAsync(connection, transaction, "SELECT first_pass_done_at_utc IS NOT NULL FROM people_settings WHERE id = 1;", ct).ConfigureAwait(false) == 1;
        var answers = await ScalarAsync(connection, transaction, "SELECT answers_since_rebuild FROM people_settings WHERE id = 1;", ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $"""
            SELECT COUNT(*), COALESCE(SUM(CASE WHEN fs.asset_id IS NOT NULL THEN 1 ELSE 0 END), 0)
            FROM assets a {ShownJoin}
            LEFT JOIN face_scans fs ON fs.asset_id = a.id AND fs.model = $model AND fs.content_key = {ContentKey}
            WHERE {Scannable};
            """,
            transaction);
        command.AddParameter("$model", model);
        int total = 0, done = 0;
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                total = reader.GetInt32(0);
                done = reader.GetInt32(1);
            }
        }

        var faces = await ScalarAsync(connection, transaction, "SELECT COUNT(*) FROM faces;", ct).ConfigureAwait(false);
        var people = await ScalarAsync(connection, transaction, "SELECT COUNT(DISTINCT person_id) FROM faces WHERE person_id IS NOT NULL;", ct).ConfigureAwait(false);
        var questions = firstPassDone ? await ScalarAsync(connection, transaction, "SELECT COUNT(*) FROM people_questions;", ct).ConfigureAwait(false) : 0;
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new PeopleCounts(enabled, total, done, faces, people, questions, firstPassDone, answers);
    }

    /// <summary>D60: the first look through the library ended (the Review tab may ask from now on).</summary>
    public async Task MarkFirstPassDoneAsync(CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await ExecuteAsync(connection, null, "UPDATE people_settings SET first_pass_done_at_utc = COALESCE(first_pass_done_at_utc, $now) WHERE id = 1;", ct,
            ("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow))).ConfigureAwait(false);
    }

    /// <summary>D60: one more answer of the person's since the last rebuild; returns how many there are now.</summary>
    private static async Task<int> CountAnswerAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken ct)
    {
        await ExecuteAsync(connection, transaction, "UPDATE people_settings SET answers_since_rebuild = answers_since_rebuild + 1 WHERE id = 1;", ct).ConfigureAwait(false);
        return await ScalarAsync(connection, transaction, "SELECT answers_since_rebuild FROM people_settings WHERE id = 1;", ct).ConfigureAwait(false);
    }

    // The face search ----------------------------------------------------------------------------------------------------------

    /// <summary>Every photo People looks at, newest first, and whether it was looked at with <paramref name="model"/> as the file is now.</summary>
    public async Task<IReadOnlyList<PeopleScanSource>> ListScanSourcesAsync(string model, CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $"""
            SELECT a.id, a.media_type, a.extension, a.library_path, lf.root_path, a.relative_path_within_folder, {ContentKey},
                   {LogicalAssetSql.DisplayDate("a")}, fs.asset_id IS NOT NULL
            FROM assets a {ShownJoin}
            LEFT JOIN face_scans fs ON fs.asset_id = a.id AND fs.model = $model AND fs.content_key = {ContentKey}
            WHERE {Scannable}
            ORDER BY {LogicalAssetSql.DisplayDate("a")} DESC, a.id;
            """);
        command.AddParameter("$model", model);
        var list = new List<PeopleScanSource>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new PeopleScanSource(
                reader.GetString(0),
                Enum.TryParse<MediaType>(reader.GetString(1), out var type) ? type : MediaType.Photo,
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetString(6),
                reader.IsDBNull(7) ? null : SqliteValue.ParseDate(reader.GetString(7)),
                reader.GetInt64(8) == 1));
        }

        return list;
    }

    /// <summary>
    /// Saves photos looked at. A photo looked at again (a rescan, a changed file) gets its new faces; each takes the
    /// person of the old face in its place, and the answers about the photo find their faces again by place (an answer
    /// whose face is no longer found waits, it is never lost). T207: faces the person marked by hand stay as they are,
    /// with their answers; a face found in the place of one is that face and is not added.
    /// </summary>
    public async Task SaveScansAsync(IReadOnlyList<FaceScanWrite> scans, string model, CancellationToken ct = default)
    {
        if (scans.Count == 0)
        {
            return;
        }

        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var merged = await MergedIntoAsync(connection, transaction, ct).ConfigureAwait(false);
        var now = SqliteValue.ToUtcString(DateTimeOffset.UtcNow);
        await using var insert = connection.CreateCommand(
            """
            INSERT INTO faces (id, asset_id, box_x, box_y, box_w, box_h, points, score, size_px, fingerprint, model, person_id, assignment, created_at_utc)
            VALUES ($id, $asset, $x, $y, $w, $h, $points, $score, $size, $print, $model, $person, $assignment, $now);
            """,
            transaction);
        foreach (var name in new[] { "$id", "$asset", "$x", "$y", "$w", "$h", "$points", "$score", "$size", "$print", "$person", "$assignment" })
        {
            insert.AddParameter(name, DBNull.Value);
        }

        insert.AddParameter("$model", model);
        insert.AddParameter("$now", now);
        foreach (var scan in scans)
        {
            ct.ThrowIfCancellationRequested();
            var all = await ReadFacesOfAsync(connection, transaction, scan.AssetId, ct).ConfigureAwait(false);
            var marked = all.Where(face => face.Manual).ToList();
            var old = all.Where(face => !face.Manual).ToList();
            var answers = await ReadAnswersOfAsync(connection, transaction, scan.AssetId, ct).ConfigureAwait(false);
            await ExecuteAsync(connection, transaction, "DELETE FROM people_questions WHERE face_id IN (SELECT id FROM faces WHERE asset_id = $asset AND manual = 0);", ct, ("$asset", scan.AssetId)).ConfigureAwait(false);
            await ExecuteAsync(connection, transaction, "DELETE FROM faces WHERE asset_id = $asset AND manual = 0;", ct, ("$asset", scan.AssetId)).ConfigureAwait(false);

            var found = scan.Faces
                .Where(face => !marked.Any(mark => Overlap(mark.Box, new FaceBox(face.X, face.Y, face.Width, face.Height)) >= SameFaceOverlap))
                .ToList();
            var made = new List<(string Id, FaceBox Box, string? Person, string Assignment)>();
            foreach (var face in found)
            {
                var box = new FaceBox(face.X, face.Y, face.Width, face.Height);
                var before = Closest(old, item => item.Box, box);
                var person = before?.Person;
                var assignment = person is null ? AssignedNone : AssignedAuto;
                made.Add((Guid.NewGuid().ToString("N"), box, person, assignment));
            }

            // The answers about this photo, in the order they were given: each finds its face by place.
            var answerFace = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var answer in answers)
            {
                var index = ClosestIndex(made, item => item.Box, answer.Box);
                answerFace[answer.Id] = index < 0 ? null : made[index].Id;
                if (index < 0)
                {
                    continue;
                }

                var person = Resolve(merged, answer.PersonId);
                var face = made[index];
                if (answer.Kind == Yes)
                {
                    made[index] = face with { Person = person, Assignment = AssignedConfirmed };
                }
                else if (face.Person == person)
                {
                    made[index] = face with { Person = null, Assignment = AssignedNone };
                }
            }

            for (var index = 0; index < found.Count; index++)
            {
                var face = found[index];
                Set(insert, ("$id", made[index].Id), ("$asset", scan.AssetId), ("$x", (double)face.X), ("$y", (double)face.Y), ("$w", (double)face.Width),
                    ("$h", (double)face.Height), ("$points", Points(face.Points)), ("$score", (double)face.Score), ("$size", (double)face.SizePixels),
                    ("$print", face.Fingerprint), ("$person", (object?)made[index].Person ?? DBNull.Value), ("$assignment", made[index].Assignment));
                await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            foreach (var (answerId, faceId) in answerFace)
            {
                await ExecuteAsync(connection, transaction, "UPDATE face_answers SET face_id = $face WHERE id = $id;", ct, ("$face", faceId), ("$id", answerId)).ConfigureAwait(false);
            }

            // A cover on this photo follows its face.
            foreach (var before in old)
            {
                var index = ClosestIndex(made, item => item.Box, before.Box);
                await ExecuteAsync(connection, transaction, "UPDATE people SET cover_face_id = $new WHERE cover_face_id = $old;", ct,
                    ("$new", index < 0 ? null : made[index].Id), ("$old", before.Id)).ConfigureAwait(false);
            }

            await ExecuteAsync(connection, transaction,
                """
                INSERT INTO face_scans (asset_id, model, content_key, faces, error, scanned_at_utc) VALUES ($asset, $model, $key, $faces, $error, $now)
                ON CONFLICT(asset_id) DO UPDATE SET model = excluded.model, content_key = excluded.content_key, faces = excluded.faces,
                    error = excluded.error, scanned_at_utc = excluded.scanned_at_utc;
                """,
                ct, ("$asset", scan.AssetId), ("$model", model), ("$key", scan.ContentKey), ("$faces", found.Count), ("$error", scan.Error), ("$now", now)).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>"Rescan faces": every photo is looked at again (the faces stay until each photo's new ones replace them).</summary>
    public async Task ForgetScansAsync(CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await ExecuteAsync(connection, null, "DELETE FROM face_scans;", ct).ConfigureAwait(false);
    }

    // The rebuild ----------------------------------------------------------------------------------------------------------------

    /// <summary>Every face of a photo not deleted for good, with its fingerprint and its person now.</summary>
    public async Task<IReadOnlyList<StoredFace>> ListFacesForRebuildAsync(CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $"""
            SELECT f.id, f.asset_id, f.fingerprint, f.score, f.size_px, {LogicalAssetSql.DisplayDate("a")}, f.person_id, f.assignment
            FROM faces f JOIN assets a ON a.id = f.asset_id
            WHERE a.deleted_permanently_at_utc IS NULL
            ORDER BY f.id;
            """);
        var list = new List<StoredFace>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new StoredFace(
                reader.GetString(0),
                reader.GetString(1),
                (byte[])reader.GetValue(2),
                reader.GetDouble(3),
                reader.GetDouble(4),
                reader.IsDBNull(5) ? null : SqliteValue.ParseDate(reader.GetString(5)),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.GetString(7)));
        }

        return list;
    }

    /// <summary>The person's answers as the rebuild needs them (later answers about the same face and person win).</summary>
    public async Task<PeopleAnswersSnapshot> ReadAnswersAsync(CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var merged = await MergedIntoAsync(connection, transaction, ct).ConfigureAwait(false);
        var snapshot = new PeopleAnswersSnapshot(new(StringComparer.Ordinal), [], [], new(StringComparer.Ordinal), new(StringComparer.Ordinal), new(StringComparer.Ordinal), merged,
            new(StringComparer.Ordinal));
        await using (var command = connection.CreateCommand(
                         "SELECT face_id, person_id, kind FROM face_answers WHERE face_id IS NOT NULL ORDER BY created_at_utc, id;", transaction))
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var face = reader.GetString(0);
                var person = snapshot.Resolve(reader.GetString(1));
                if (reader.GetString(2) == Yes)
                {
                    snapshot.Confirmed[face] = person;
                    snapshot.Refused.Remove((face, person));
                }
                else
                {
                    snapshot.Refused.Add((face, person));
                    if (snapshot.Confirmed.TryGetValue(face, out var confirmed) && confirmed == person)
                    {
                        snapshot.Confirmed.Remove(face);
                    }
                }
            }
        }

        await using (var command = connection.CreateCommand("SELECT person_a, person_b FROM people_pairs WHERE kind = 'Different';", transaction))
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var a = snapshot.Resolve(reader.GetString(0));
                var b = snapshot.Resolve(reader.GetString(1));
                if (a != b)
                {
                    snapshot.Different.Add(string.CompareOrdinal(a, b) <= 0 ? (a, b) : (b, a));
                }
            }
        }

        await using (var command = connection.CreateCommand("SELECT id, name, is_hidden, is_favorite, made_by FROM people WHERE merged_into IS NULL;", transaction))
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var id = reader.GetString(0);
                if (!reader.IsDBNull(1))
                {
                    snapshot.Named.Add(id);
                }

                if (reader.GetInt64(2) == 1)
                {
                    snapshot.Hidden.Add(id);
                }

                if (reader.GetInt64(3) == 1)
                {
                    snapshot.Favorites.Add(id);
                }

                if (reader.GetString(4) == "Person")
                {
                    snapshot.Kept!.Add(id);
                }
            }
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return snapshot;
    }

    /// <summary>
    /// Writes a rebuild: the faces whose person changed, the new people, the questions; people Pearl made that have no
    /// face left and nothing the person gave them (a name, an answer, a mark) go.
    /// </summary>
    /// <param name="since">When the rebuild read the answers: a face answered after it keeps what the answer made it (D60: names and answers
    /// are given while the first look goes on).</param>
    public async Task ApplyRebuildAsync(IReadOnlyList<FacePersonWrite> changes, IReadOnlyList<string> newPeople, IReadOnlyList<PeopleQuestionWrite> questions, DateTimeOffset since, CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var now = SqliteValue.ToUtcString(DateTimeOffset.UtcNow);
        await using (var person = connection.CreateCommand(
                         "INSERT OR IGNORE INTO people (id, made_by, created_at_utc, updated_at_utc) VALUES ($id, 'Pearl', $now, $now);", transaction))
        {
            var id = person.AddParameter("$id", "");
            person.AddParameter("$now", now);
            foreach (var made in newPeople)
            {
                id.Value = made;
                await person.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }

        await using (var update = connection.CreateCommand(
                         "UPDATE faces SET person_id = $person, assignment = $assignment, group_no = $group WHERE id = $id AND NOT EXISTS (SELECT 1 FROM face_answers fa WHERE fa.face_id = faces.id AND fa.created_at_utc >= $since);",
                         transaction))
        {
            update.AddParameter("$since", SqliteValue.ToUtcString(since));
            var personParameter = update.AddParameter("$person", DBNull.Value);
            var assignment = update.AddParameter("$assignment", "");
            var group = update.AddParameter("$group", DBNull.Value);
            var id = update.AddParameter("$id", "");
            foreach (var change in changes)
            {
                personParameter.Value = (object?)change.PersonId ?? DBNull.Value;
                assignment.Value = change.Assignment;
                group.Value = (object?)change.Group ?? DBNull.Value;
                id.Value = change.FaceId;
                await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }

        await ExecuteAsync(connection, transaction,
            """
            DELETE FROM people
            WHERE made_by = 'Pearl' AND name IS NULL AND is_favorite = 0 AND is_hidden = 0 AND birth_date IS NULL AND merged_into IS NULL
              AND NOT EXISTS (SELECT 1 FROM faces f WHERE f.person_id = people.id)
              AND NOT EXISTS (SELECT 1 FROM face_answers fa WHERE fa.person_id = people.id)
              AND NOT EXISTS (SELECT 1 FROM people_pairs pp WHERE pp.person_a = people.id OR pp.person_b = people.id)
              AND NOT EXISTS (SELECT 1 FROM people other WHERE other.merged_into = people.id);
            """,
            ct).ConfigureAwait(false);
        await ReplaceQuestionsAsync(connection, transaction, questions, ct).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, "UPDATE people_settings SET rebuilt_at_utc = $now, answers_since_rebuild = 0 WHERE id = 1;", ct, ("$now", now)).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    private static async Task ReplaceQuestionsAsync(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<PeopleQuestionWrite> questions, CancellationToken ct)
    {
        await ExecuteAsync(connection, transaction, "DELETE FROM people_questions;", ct).ConfigureAwait(false);
        await using var insert = connection.CreateCommand(
            "INSERT OR IGNORE INTO people_questions (id, kind, face_id, person_id, other_person_id, similarity, weight) VALUES ($id, $kind, $face, $person, $other, $similarity, $weight);",
            transaction);
        foreach (var name in new[] { "$id", "$kind", "$face", "$person", "$other", "$similarity", "$weight" })
        {
            insert.AddParameter(name, DBNull.Value);
        }

        foreach (var question in questions)
        {
            var id = question.FaceId is { } face ? $"face:{face}:{question.PersonId}" : $"pair:{question.PersonId}:{question.OtherPersonId}";
            Set(insert, ("$id", id), ("$kind", question.Kind), ("$face", question.FaceId), ("$person", question.PersonId), ("$other", question.OtherPersonId),
                ("$similarity", question.Similarity), ("$weight", question.Weight));
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    // Reading for the screen ---------------------------------------------------------------------------------------------------

    /// <summary>The People page: each person shown with their photos (as the library shows them), cover and dates.</summary>
    public async Task<PeopleList> ListPeopleAsync(CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        // T206: on 100k photos and 150k faces this took 3 s; read once (MATERIALIZED), the best face kept per person
        // before the join, and the chosen cover looked up by its key, it takes under one.
        await using var command = connection.CreateCommand(
            $"""
            WITH shown AS MATERIALIZED (
                SELECT f.id, f.asset_id, f.person_id, f.assignment, f.score * MIN(f.size_px, 160.0) AS goodness,
                       f.box_x, f.box_y, f.box_w, f.box_h, {LogicalAssetSql.DisplayDate("a")} AS shown_date
                FROM faces f JOIN assets a ON a.id = f.asset_id {ShownJoin}
                WHERE f.person_id IS NOT NULL AND {Shown}
            ),
            counted AS (
                SELECT person_id, COUNT(DISTINCT asset_id) AS photos, COUNT(*) AS faces,
                       SUM(CASE WHEN assignment = 'Confirmed' THEN 1 ELSE 0 END) AS confirmed,
                       MIN(shown_date) AS first_date, MAX(shown_date) AS last_date
                FROM shown GROUP BY person_id
            ),
            best AS (
                SELECT * FROM (
                    SELECT person_id, id, asset_id, box_x, box_y, box_w, box_h,
                           ROW_NUMBER() OVER (PARTITION BY person_id ORDER BY assignment = 'Confirmed' DESC, goodness DESC, id) AS rank
                    FROM shown)
                WHERE rank = 1
            )
            SELECT p.id, p.name, c.photos, c.faces, c.confirmed, p.is_favorite, p.favorite_order, p.is_hidden, p.birth_date,
                   COALESCE(cf.id, b.id), COALESCE(cf.asset_id, b.asset_id),
                   COALESCE(cf.box_x, b.box_x), COALESCE(cf.box_y, b.box_y), COALESCE(cf.box_w, b.box_w), COALESCE(cf.box_h, b.box_h),
                   (SELECT CASE WHEN t.medium_status = 'Completed' AND t.medium_path IS NOT NULL THEN t.medium_path ELSE t.small_path END
                    FROM thumbnail_status t WHERE t.asset_id = COALESCE(cf.asset_id, b.asset_id)),
                   c.first_date, c.last_date
            FROM people p
            JOIN counted c ON c.person_id = p.id
            LEFT JOIN best b ON b.person_id = p.id
            LEFT JOIN faces cf ON cf.id = p.cover_face_id AND cf.person_id = p.id
                AND EXISTS (SELECT 1 FROM assets a {ShownJoin} WHERE a.id = cf.asset_id AND {Shown})
            WHERE p.merged_into IS NULL AND (p.made_by = 'Person' OR c.confirmed > 0 OR c.photos >= $min);
            """,
            transaction);
        command.AddParameter("$min", PeopleRules.MinPhotos);
        var all = new List<PersonSummary>();
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                PersonCover? cover = reader.IsDBNull(9)
                    ? null
                    : new PersonCover(reader.GetString(9), reader.GetString(10),
                        new FaceBox(reader.GetDouble(11), reader.GetDouble(12), reader.GetDouble(13), reader.GetDouble(14)),
                        reader.IsDBNull(15) ? null : Absolute(reader.GetString(15)));
                all.Add(new PersonSummary(
                    reader.GetString(0),
                    reader.IsDBNull(1) ? null : reader.GetString(1),
                    reader.GetInt32(2),
                    reader.GetInt32(3),
                    reader.GetInt32(4),
                    reader.GetInt64(5) == 1,
                    reader.IsDBNull(6) ? null : reader.GetInt32(6),
                    reader.GetInt64(7) == 1,
                    reader.IsDBNull(8) ? null : DateOnly.ParseExact(reader.GetString(8), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    cover,
                    reader.IsDBNull(16) ? null : SqliteValue.ParseDate(reader.GetString(16)),
                    reader.IsDBNull(17) ? null : SqliteValue.ParseDate(reader.GetString(17))));
            }
        }

        var questions = await ScalarAsync(connection, transaction,
            "SELECT CASE WHEN (SELECT first_pass_done_at_utc FROM people_settings WHERE id = 1) IS NULL THEN 0 ELSE (SELECT COUNT(*) FROM people_questions) END;", ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        var byPhotos = all.OrderByDescending(person => person.PhotoCount).ThenBy(person => person.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(person => person.PersonId, StringComparer.Ordinal);
        return new PeopleList(
            all.Where(person => person.IsFavorite && !person.IsHidden).OrderBy(person => person.FavoriteOrder ?? int.MaxValue).ThenBy(person => person.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            byPhotos.Where(person => !person.IsFavorite && !person.IsHidden && person.Name is not null).ToList(),
            byPhotos.Where(person => !person.IsFavorite && !person.IsHidden && person.Name is null).ToList(),
            byPhotos.Where(person => person.IsHidden).ToList(),
            questions);
    }

    /// <summary>A person's photos as the library shows them, newest first (asset ids).</summary>
    public async Task<IReadOnlyList<string>> ListPersonPhotosAsync(string personId, CancellationToken ct = default)
        => await ListPhotosWithAsync([personId], PeopleMatch.Any, ct).ConfigureAwait(false);

    /// <summary>
    /// Photos with these people, newest first: all of them on one photo, or any of them. Merged people count as the one
    /// they were merged into.
    /// </summary>
    public async Task<IReadOnlyList<string>> ListPhotosWithAsync(IReadOnlyCollection<string> personIds, PeopleMatch match, CancellationToken ct = default)
    {
        if (personIds.Count == 0)
        {
            return [];
        }

        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        var merged = await MergedIntoAsync(connection, null, ct).ConfigureAwait(false);
        var wanted = personIds.Select(id => Resolve(merged, id)).Distinct(StringComparer.Ordinal).ToList();
        await using var command = connection.CreateCommand(
            $"""
            SELECT a.id
            FROM faces f JOIN assets a ON a.id = f.asset_id {ShownJoin}
            WHERE f.person_id IN (SELECT value FROM json_each($people)) AND {Shown}
            GROUP BY a.id
            HAVING COUNT(DISTINCT f.person_id) >= $need
            ORDER BY MAX({LogicalAssetSql.DisplayDate("a")}) DESC, a.id;
            """);
        command.AddParameter("$people", JsonSerializer.Serialize(wanted));
        command.AddParameter("$need", match == PeopleMatch.All ? wanted.Count : 1);
        var list = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(reader.GetString(0));
        }

        return list;
    }

    /// <summary>
    /// T206: "Most often with…": the people (shown, not hidden) who share the most photos with this one, with their
    /// covers. One pass over this person's faces and the faces on the same photos.
    /// </summary>
    public async Task<IReadOnlyList<PersonCompanion>> ListCompanionsAsync(string personId, int limit, CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        var merged = await MergedIntoAsync(connection, null, ct).ConfigureAwait(false);
        var person = Resolve(merged, personId);
        await using var command = connection.CreateCommand(
            $"""
            SELECT o.person_id, p.name, COUNT(DISTINCT o.asset_id) AS together
            FROM faces f
            JOIN assets a ON a.id = f.asset_id {ShownJoin}
            JOIN faces o ON o.asset_id = f.asset_id AND o.person_id IS NOT NULL AND o.person_id <> f.person_id
            JOIN people p ON p.id = o.person_id AND p.merged_into IS NULL AND p.is_hidden = 0
            WHERE f.person_id = $person AND {Shown}
            GROUP BY o.person_id
            ORDER BY together DESC, p.name IS NULL, p.name, o.person_id
            LIMIT $limit;
            """);
        command.AddParameter("$person", person);
        command.AddParameter("$limit", Math.Max(0, limit));
        var rows = new List<(string Id, string? Name, int Together)>();
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                rows.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetInt32(2)));
            }
        }

        var covers = await CoversAsync(rows.Select(row => row.Id).ToList(), ct).ConfigureAwait(false);
        return rows.Select(row => new PersonCompanion(row.Id, row.Name, row.Together, covers.GetValueOrDefault(row.Id))).ToList();
    }

    /// <summary>The faces of a photo (of a Live Photo: of its photo), left to right.</summary>
    public async Task<IReadOnlyList<PhotoFace>> ListPhotoFacesAsync(string assetId, CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $"""
            SELECT f.id, f.asset_id, f.box_x, f.box_y, f.box_w, f.box_h, f.person_id, p.name, f.assignment, f.score, f.size_px, t.small_path, f.manual
            FROM faces f
            LEFT JOIN people p ON p.id = f.person_id
            LEFT JOIN thumbnail_status t ON t.asset_id = f.asset_id
            WHERE f.asset_id = {LogicalAssetSql.LogicalId("$asset")}
            ORDER BY f.box_x, f.id;
            """);
        command.AddParameter("$asset", assetId);
        return await ReadFacesAsync(command, ct).ConfigureAwait(false);
    }

    /// <summary>One face (null when it is gone).</summary>
    public async Task<PhotoFace?> GetFaceAsync(string faceId, CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT f.id, f.asset_id, f.box_x, f.box_y, f.box_w, f.box_h, f.person_id, p.name, f.assignment, f.score, f.size_px, t.small_path, f.manual
            FROM faces f LEFT JOIN people p ON p.id = f.person_id LEFT JOIN thumbnail_status t ON t.asset_id = f.asset_id
            WHERE f.id = $id;
            """);
        command.AddParameter("$id", faceId);
        return (await ReadFacesAsync(command, ct).ConfigureAwait(false)).FirstOrDefault();
    }

    /// <summary>The Review page: the most useful questions first; ones answered meanwhile (or about faces now hidden) are left out.</summary>
    public async Task<PeopleQuestionPage> ListQuestionsAsync(int offset, int limit, CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        if (await ScalarAsync(connection, transaction, "SELECT first_pass_done_at_utc IS NOT NULL FROM people_settings WHERE id = 1;", ct).ConfigureAwait(false) == 0)
        {
            // D60: "Is this Anna?" waits for the end of the first look (names can be given meanwhile).
            return new PeopleQuestionPage([], 0);
        }

        var where = $"""
            FROM people_questions q
            JOIN people p ON p.id = q.person_id AND p.merged_into IS NULL AND p.is_hidden = 0
            LEFT JOIN people o ON o.id = q.other_person_id
            LEFT JOIN faces f ON f.id = q.face_id
            LEFT JOIN assets a ON a.id = f.asset_id
            {ShownJoin}
            LEFT JOIN people fp ON fp.id = f.person_id
            LEFT JOIN thumbnail_status t ON t.asset_id = f.asset_id
            WHERE (q.face_id IS NULL OR (f.id IS NOT NULL AND f.assignment <> 'Confirmed' AND {Shown}
                       AND NOT EXISTS (SELECT 1 FROM face_answers fa WHERE fa.face_id = q.face_id AND fa.person_id = q.person_id)))
              AND (q.other_person_id IS NULL OR (o.id IS NOT NULL AND o.merged_into IS NULL AND o.is_hidden = 0
                       AND NOT EXISTS (SELECT 1 FROM people_pairs pp WHERE (pp.person_a = q.person_id AND pp.person_b = q.other_person_id)
                                                                        OR (pp.person_a = q.other_person_id AND pp.person_b = q.person_id))))
            """;
        int total;
        await using (var count = connection.CreateCommand($"SELECT COUNT(*) {where};", transaction))
        {
            total = Convert.ToInt32(await count.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
        }

        await using var command = connection.CreateCommand(
            $"""
            SELECT q.id, q.kind, q.person_id, p.name, q.other_person_id, o.name, q.similarity, q.weight,
                   f.id, f.asset_id, f.box_x, f.box_y, f.box_w, f.box_h, f.person_id, fp.name, f.assignment, f.score, f.size_px, t.small_path, f.manual
            {where}
            ORDER BY q.weight DESC, q.id
            LIMIT $limit OFFSET $offset;
            """,
            transaction);
        command.AddParameter("$limit", Math.Max(0, limit));
        command.AddParameter("$offset", Math.Max(0, offset));
        var list = new List<(PeopleQuestion Question, string PersonId, string? OtherId)>();
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                PhotoFace? face = reader.IsDBNull(8) ? null : ReadFace(reader, 8);
                var question = new PeopleQuestion(
                    reader.GetString(0),
                    Enum.Parse<PeopleQuestionKind>(reader.GetString(1)),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    face,
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.GetDouble(6),
                    reader.GetDouble(7));
                list.Add((question, question.PersonId, question.OtherPersonId));
            }
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        var covers = await CoversAsync(list.SelectMany(item => new[] { item.PersonId, item.OtherId }).OfType<string>().Distinct().ToList(), ct).ConfigureAwait(false);
        return new PeopleQuestionPage(
            list.Select(item => item.Question with
            {
                PersonCover = covers.GetValueOrDefault(item.PersonId),
                OtherPersonCover = item.OtherId is { } other ? covers.GetValueOrDefault(other) : null
            }).ToList(),
            total);
    }

    private async Task<Dictionary<string, PersonCover>> CoversAsync(IReadOnlyList<string> personIds, CancellationToken ct)
    {
        var covers = new Dictionary<string, PersonCover>(StringComparer.Ordinal);
        if (personIds.Count == 0)
        {
            return covers;
        }

        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $"""
            WITH ranked AS (
                SELECT f.person_id, f.id, f.asset_id, f.box_x, f.box_y, f.box_w, f.box_h,
                       ROW_NUMBER() OVER (PARTITION BY f.person_id
                           ORDER BY f.id = (SELECT cover_face_id FROM people WHERE id = f.person_id) DESC,
                                    f.assignment = 'Confirmed' DESC, f.score * MIN(f.size_px, 160.0) DESC, f.id) AS rank
                FROM faces f JOIN assets a ON a.id = f.asset_id {ShownJoin}
                WHERE f.person_id IN (SELECT value FROM json_each($people)) AND {Shown}
            )
            SELECT r.person_id, r.id, r.asset_id, r.box_x, r.box_y, r.box_w, r.box_h,
                   (SELECT CASE WHEN t.medium_status = 'Completed' AND t.medium_path IS NOT NULL THEN t.medium_path ELSE t.small_path END
                    FROM thumbnail_status t WHERE t.asset_id = r.asset_id)
            FROM ranked r WHERE r.rank = 1;
            """);
        command.AddParameter("$people", JsonSerializer.Serialize(personIds));
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            covers[reader.GetString(0)] = new PersonCover(reader.GetString(1), reader.GetString(2),
                new FaceBox(reader.GetDouble(3), reader.GetDouble(4), reader.GetDouble(5), reader.GetDouble(6)),
                reader.IsDBNull(7) ? null : Absolute(reader.GetString(7)));
        }

        return covers;
    }

    /// <summary>The fingerprints of a person's faces (to choose their most typical ones).</summary>
    public async Task<IReadOnlyList<(string FaceId, byte[] Fingerprint, string Assignment)>> ListPersonFingerprintsAsync(string personId, CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand("SELECT id, fingerprint, assignment FROM faces WHERE person_id = $person ORDER BY id;");
        command.AddParameter("$person", personId);
        var list = new List<(string, byte[], string)>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add((reader.GetString(0), (byte[])reader.GetValue(1), reader.GetString(2)));
        }

        return list;
    }

    // The person's answers --------------------------------------------------------------------------------------------------------

    /// <summary>
    /// An answer about a face: "yes" confirms it for the person (one of their samples from now on); "no" is a rule, the
    /// face never goes to that person again. Applied at once; the questions it answered go.
    /// </summary>
    /// <returns>The person's answers since the last rebuild (D60), counting this one.</returns>
    public async Task<int> AnswerFaceAsync(string faceId, string personId, FaceAnswerKind kind, string source = "Answer", CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var merged = await MergedIntoAsync(connection, transaction, ct).ConfigureAwait(false);
        personId = Resolve(merged, personId);
        await RequirePersonAsync(connection, transaction, personId, ct).ConfigureAwait(false);
        await AnswerCoreAsync(connection, transaction, faceId, personId, kind, source, ct).ConfigureAwait(false);
        var answers = source == "Answer" ? await CountAnswerAsync(connection, transaction, ct).ConfigureAwait(false) : 0;
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return answers;
    }

    private static async Task AnswerCoreAsync(SqliteConnection connection, SqliteTransaction transaction, string faceId, string personId, FaceAnswerKind kind, string source, CancellationToken ct)
    {
        var now = SqliteValue.ToUtcString(DateTimeOffset.UtcNow);
        var answer = kind == FaceAnswerKind.Yes ? Yes : No;
        var inserted = await ExecuteAsync(connection, transaction,
            """
            INSERT INTO face_answers (id, kind, asset_id, face_id, box_x, box_y, box_w, box_h, person_id, source, created_at_utc)
            SELECT $id, $kind, asset_id, id, box_x, box_y, box_w, box_h, $person, $source, $now FROM faces WHERE id = $face;
            """,
            ct, ("$id", Guid.NewGuid().ToString("N")), ("$kind", answer), ("$person", personId), ("$source", source), ("$now", now), ("$face", faceId)).ConfigureAwait(false);
        if (inserted == 0)
        {
            throw new KeyNotFoundException("The face is no longer on its photo.");
        }

        if (kind == FaceAnswerKind.Yes)
        {
            // A face confirmed for one person is no longer said to be anyone else.
            await ExecuteAsync(connection, transaction, "DELETE FROM face_answers WHERE face_id = $face AND kind = 'Yes' AND person_id <> $person;", ct,
                ("$face", faceId), ("$person", personId)).ConfigureAwait(false);
            await ExecuteAsync(connection, transaction, "UPDATE faces SET person_id = $person, assignment = 'Confirmed' WHERE id = $face;", ct,
                ("$person", personId), ("$face", faceId)).ConfigureAwait(false);
            await ExecuteAsync(connection, transaction, "DELETE FROM people_questions WHERE face_id = $face;", ct, ("$face", faceId)).ConfigureAwait(false);
        }
        else
        {
            await ExecuteAsync(connection, transaction, "DELETE FROM face_answers WHERE face_id = $face AND kind = 'Yes' AND person_id = $person;", ct,
                ("$face", faceId), ("$person", personId)).ConfigureAwait(false);
            await ExecuteAsync(connection, transaction, "UPDATE faces SET person_id = NULL, assignment = 'None', group_no = NULL WHERE id = $face AND person_id = $person;", ct,
                ("$person", personId), ("$face", faceId)).ConfigureAwait(false);
            await ExecuteAsync(connection, transaction, "UPDATE people SET cover_face_id = NULL WHERE id = $person AND cover_face_id = $face;", ct,
                ("$person", personId), ("$face", faceId)).ConfigureAwait(false);
            await ExecuteAsync(connection, transaction, "DELETE FROM people_questions WHERE face_id = $face AND person_id = $person;", ct,
                ("$face", faceId), ("$person", personId)).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// "This is…": the face is not <paramref name="wrongPersonId"/> (when given) but <paramref name="personId"/>, or a new
    /// person named <paramref name="newName"/>. Returns the person it now belongs to.
    /// </summary>
    public async Task<string> AssignFaceAsync(string faceId, string? wrongPersonId, string? personId, string? newName, CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var merged = await MergedIntoAsync(connection, transaction, ct).ConfigureAwait(false);
        var target = personId is null ? await CreatePersonAsync(connection, transaction, newName, ct).ConfigureAwait(false) : Resolve(merged, personId);
        await RequirePersonAsync(connection, transaction, target, ct).ConfigureAwait(false);
        if (wrongPersonId is not null && Resolve(merged, wrongPersonId) is var wrong && wrong != target)
        {
            await AnswerCoreAsync(connection, transaction, faceId, wrong, FaceAnswerKind.No, "Answer", ct).ConfigureAwait(false);
        }

        await AnswerCoreAsync(connection, transaction, faceId, target, FaceAnswerKind.Yes, "Answer", ct).ConfigureAwait(false);
        await CountAnswerAsync(connection, transaction, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return target;
    }

    /// <summary>
    /// "Split": these faces are someone else: a new person (named or not) with these faces confirmed, and each of them a
    /// "no" for the person they were with.
    /// </summary>
    public async Task<string> SplitAsync(string personId, IReadOnlyCollection<string> faceIds, string? newName, CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var merged = await MergedIntoAsync(connection, transaction, ct).ConfigureAwait(false);
        personId = Resolve(merged, personId);
        var target = await CreatePersonAsync(connection, transaction, newName, ct).ConfigureAwait(false);
        foreach (var face in faceIds)
        {
            await AnswerCoreAsync(connection, transaction, face, personId, FaceAnswerKind.No, "Split", ct).ConfigureAwait(false);
            await AnswerCoreAsync(connection, transaction, face, target, FaceAnswerKind.Yes, "Split", ct).ConfigureAwait(false);
        }

        await CountAnswerAsync(connection, transaction, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return target;
    }

    /// <summary>
    /// "Merge": <paramref name="fromPersonId"/> is <paramref name="intoPersonId"/>. Its faces and answers go to the other;
    /// the name, favorite and date of birth stay when the other has none; the merge is kept (a rebuild never splits them
    /// again: <paramref name="anchorFaceIds"/>, the merged person's most typical faces, are confirmed for the other).
    /// </summary>
    public async Task MergeAsync(string fromPersonId, string intoPersonId, IReadOnlyCollection<string> anchorFaceIds, CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var merged = await MergedIntoAsync(connection, transaction, ct).ConfigureAwait(false);
        var from = Resolve(merged, fromPersonId);
        var into = Resolve(merged, intoPersonId);
        if (from == into)
        {
            return;
        }

        await RequirePersonAsync(connection, transaction, from, ct).ConfigureAwait(false);
        await RequirePersonAsync(connection, transaction, into, ct).ConfigureAwait(false);
        var now = SqliteValue.ToUtcString(DateTimeOffset.UtcNow);
        foreach (var face in anchorFaceIds)
        {
            await ExecuteAsync(connection, transaction,
                """
                INSERT INTO face_answers (id, kind, asset_id, face_id, box_x, box_y, box_w, box_h, person_id, source, created_at_utc)
                SELECT $id, 'Yes', asset_id, id, box_x, box_y, box_w, box_h, $into, 'Merge', $now FROM faces
                WHERE id = $face AND person_id = $from
                  AND NOT EXISTS (SELECT 1 FROM face_answers fa WHERE fa.face_id = faces.id AND fa.kind = 'Yes');
                """,
                ct, ("$id", Guid.NewGuid().ToString("N")), ("$into", into), ("$now", now), ("$face", face), ("$from", from)).ConfigureAwait(false);
        }

        foreach (var sql in new[]
                 {
                     "UPDATE faces SET person_id = $into WHERE person_id = $from;",
                     "UPDATE face_answers SET person_id = $into WHERE person_id = $from;",
                     "UPDATE OR IGNORE people_pairs SET person_a = $into WHERE person_a = $from;",
                     "UPDATE OR IGNORE people_pairs SET person_b = $into WHERE person_b = $from;",
                     "DELETE FROM people_pairs WHERE person_a = $from OR person_b = $from OR person_a = person_b;",
                     """
                     UPDATE people SET
                         name = COALESCE(name, (SELECT name FROM people WHERE id = $from)),
                         birth_date = COALESCE(birth_date, (SELECT birth_date FROM people WHERE id = $from)),
                         is_favorite = MAX(is_favorite, (SELECT is_favorite FROM people WHERE id = $from)),
                         favorite_order = COALESCE(favorite_order, (SELECT favorite_order FROM people WHERE id = $from)),
                         cover_face_id = COALESCE(cover_face_id, (SELECT cover_face_id FROM people WHERE id = $from)),
                         made_by = 'Person', updated_at_utc = $now
                     WHERE id = $into;
                     """,
                     "UPDATE people SET merged_into = $into, updated_at_utc = $now WHERE id = $from;",
                     "UPDATE people SET merged_into = $into WHERE merged_into = $from;",
                     "DELETE FROM people_questions WHERE person_id = $from OR other_person_id = $from;"
                 })
        {
            await ExecuteAsync(connection, transaction, sql, ct, ("$from", from), ("$into", into), ("$now", now)).ConfigureAwait(false);
        }

        await CountAnswerAsync(connection, transaction, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>"Different people": never asked again whether these two are one.</summary>
    public async Task MarkDifferentAsync(string personA, string personB, CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var merged = await MergedIntoAsync(connection, transaction, ct).ConfigureAwait(false);
        var a = Resolve(merged, personA);
        var b = Resolve(merged, personB);
        if (a == b)
        {
            throw new InvalidOperationException("Both are one person.");
        }

        if (string.CompareOrdinal(a, b) > 0)
        {
            (a, b) = (b, a);
        }

        await ExecuteAsync(connection, transaction,
            "INSERT OR IGNORE INTO people_pairs (person_a, person_b, kind, created_at_utc) VALUES ($a, $b, 'Different', $now);",
            ct, ("$a", a), ("$b", b), ("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow))).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction,
            "DELETE FROM people_questions WHERE (person_id = $a AND other_person_id = $b) OR (person_id = $b AND other_person_id = $a);",
            ct, ("$a", a), ("$b", b)).ConfigureAwait(false);
        await CountAnswerAsync(connection, transaction, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>A name (null or blank: no name). Returns false when the person is gone.</summary>
    public Task<bool> RenameAsync(string personId, string? name, CancellationToken ct = default)
        => UpdatePersonAsync(personId, "name = $value", string.IsNullOrWhiteSpace(name) ? null : name.Trim(), ct);

    public Task<bool> SetHiddenAsync(string personId, bool hidden, CancellationToken ct = default)
        => UpdatePersonAsync(personId, "is_hidden = $value", hidden ? 1 : 0, ct);

    public Task<bool> SetBirthDateAsync(string personId, DateOnly? birthDate, CancellationToken ct = default)
        => UpdatePersonAsync(personId, "birth_date = $value", birthDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ct);

    /// <summary>Favorite (last among the favorites) or not.</summary>
    public Task<bool> SetFavoriteAsync(string personId, bool favorite, CancellationToken ct = default)
        => UpdatePersonAsync(
            personId,
            favorite
                ? "is_favorite = 1, favorite_order = COALESCE(favorite_order, (SELECT COALESCE(MAX(favorite_order), 0) + 1 FROM people WHERE is_favorite = 1))"
                : "is_favorite = 0, favorite_order = NULL",
            null,
            ct);

    /// <summary>The favorites' order, as the person dragged them.</summary>
    public async Task ReorderFavoritesAsync(IReadOnlyList<string> personIds, CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        for (var index = 0; index < personIds.Count; index++)
        {
            await ExecuteAsync(connection, transaction, "UPDATE people SET favorite_order = $order, updated_at_utc = $now WHERE id = $id AND is_favorite = 1;", ct,
                ("$order", index + 1), ("$id", personIds[index]), ("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow))).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The cover, chosen from the person's faces: the face is confirmed for them too.</summary>
    // Faces marked by hand (T207) -------------------------------------------------------------------------------------------------

    /// <summary>The photo a face can be marked on (of a Live Photo: its photo), with its file; null when People cannot look at it (a video, not shown).</summary>
    public async Task<PeopleScanSource?> GetScanSourceAsync(string assetId, string model, CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $"""
            SELECT a.id, a.media_type, a.extension, a.library_path, lf.root_path, a.relative_path_within_folder, {ContentKey},
                   {LogicalAssetSql.DisplayDate("a")}, fs.asset_id IS NOT NULL
            FROM assets a {ShownJoin}
            LEFT JOIN face_scans fs ON fs.asset_id = a.id AND fs.model = $model AND fs.content_key = {ContentKey}
            WHERE a.id = {LogicalAssetSql.LogicalId("$asset")} AND {Scannable};
            """);
        command.AddParameter("$asset", assetId);
        command.AddParameter("$model", model);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new PeopleScanSource(
            reader.GetString(0),
            Enum.TryParse<MediaType>(reader.GetString(1), out var type) ? type : MediaType.Photo,
            reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.GetString(6),
            reader.IsDBNull(7) ? null : SqliteValue.ParseDate(reader.GetString(7)),
            reader.GetInt64(8) == 1);
    }

    /// <summary>
    /// T207: a face the person marked on a photo, for <paramref name="personId"/> or a new person (named
    /// <paramref name="newName"/>, or not). It is the person's decision: confirmed for that person (an answer, counted
    /// as one), kept through rebuilds and rescans. Returns the face and its person.
    /// </summary>
    public async Task<(string FaceId, string PersonId)> AddMarkedFaceAsync(string assetId, FaceRowWrite face, string model, string? personId, string? newName, CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var merged = await MergedIntoAsync(connection, transaction, ct).ConfigureAwait(false);
        var target = personId is null ? await CreatePersonAsync(connection, transaction, newName, ct).ConfigureAwait(false) : Resolve(merged, personId);
        await RequirePersonAsync(connection, transaction, target, ct).ConfigureAwait(false);
        var id = Guid.NewGuid().ToString("N");
        await ExecuteAsync(connection, transaction,
            """
            INSERT INTO faces (id, asset_id, box_x, box_y, box_w, box_h, points, score, size_px, fingerprint, model, person_id, assignment, created_at_utc, manual)
            VALUES ($id, $asset, $x, $y, $w, $h, $points, $score, $size, $print, $model, $person, 'Confirmed', $now, 1);
            """,
            ct, ("$id", id), ("$asset", assetId), ("$x", (double)face.X), ("$y", (double)face.Y), ("$w", (double)face.Width), ("$h", (double)face.Height),
            ("$points", Points(face.Points)), ("$score", (double)face.Score), ("$size", (double)face.SizePixels), ("$print", face.Fingerprint), ("$model", model),
            ("$person", target), ("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow))).ConfigureAwait(false);
        await AnswerCoreAsync(connection, transaction, id, target, FaceAnswerKind.Yes, "Manual", ct).ConfigureAwait(false);
        await CountAnswerAsync(connection, transaction, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return (id, target);
    }

    /// <summary>
    /// T207: "Remove the marked face": a face the person marked goes, with its answers (a face Pearl found is not removed
    /// this way: false). The person stays (without it).
    /// </summary>
    public async Task<bool> RemoveMarkedFaceAsync(string faceId, CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        await using (var check = connection.CreateCommand("SELECT COUNT(*) FROM faces WHERE id = $id AND manual = 1;", transaction))
        {
            check.AddParameter("$id", faceId);
            if (Convert.ToInt32(await check.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture) == 0)
            {
                return false;
            }
        }

        foreach (var sql in new[]
                 {
                     "DELETE FROM people_questions WHERE face_id = $id;", "DELETE FROM face_answers WHERE face_id = $id;",
                     "UPDATE people SET cover_face_id = NULL WHERE cover_face_id = $id;", "DELETE FROM faces WHERE id = $id AND manual = 1;"
                 })
        {
            await ExecuteAsync(connection, transaction, sql, ct, ("$id", faceId)).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }

    public async Task SetCoverAsync(string personId, string faceId, CancellationToken ct = default)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var merged = await MergedIntoAsync(connection, transaction, ct).ConfigureAwait(false);
        personId = Resolve(merged, personId);
        await RequirePersonAsync(connection, transaction, personId, ct).ConfigureAwait(false);
        await AnswerCoreAsync(connection, transaction, faceId, personId, FaceAnswerKind.Yes, "Cover", ct).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, "UPDATE people SET cover_face_id = $face, made_by = 'Person', updated_at_utc = $now WHERE id = $person;", ct,
            ("$face", faceId), ("$person", personId), ("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow))).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    private async Task<bool> UpdatePersonAsync(string personId, string set, object? value, CancellationToken ct)
    {
        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var merged = await MergedIntoAsync(connection, transaction, ct).ConfigureAwait(false);
        var changed = await ExecuteAsync(connection, transaction, $"UPDATE people SET {set}, made_by = 'Person', updated_at_utc = $now WHERE id = $id;", ct,
            ("$value", value), ("$id", Resolve(merged, personId)), ("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow))).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return changed > 0;
    }

    private static async Task<string> CreatePersonAsync(SqliteConnection connection, SqliteTransaction transaction, string? name, CancellationToken ct)
    {
        var id = Guid.NewGuid().ToString("N");
        var now = SqliteValue.ToUtcString(DateTimeOffset.UtcNow);
        await ExecuteAsync(connection, transaction,
            "INSERT INTO people (id, name, made_by, created_at_utc, updated_at_utc) VALUES ($id, $name, 'Person', $now, $now);",
            ct, ("$id", id), ("$name", string.IsNullOrWhiteSpace(name) ? null : name.Trim()), ("$now", now)).ConfigureAwait(false);
        return id;
    }

    private static async Task RequirePersonAsync(SqliteConnection connection, SqliteTransaction transaction, string personId, CancellationToken ct)
    {
        await using var command = connection.CreateCommand("SELECT COUNT(*) FROM people WHERE id = $id;", transaction);
        command.AddParameter("$id", personId);
        if (Convert.ToInt32(await command.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture) == 0)
        {
            throw new KeyNotFoundException("No such person.");
        }
    }

    // Helpers ----------------------------------------------------------------------------------------------------------------------

    private string Absolute(string relative) => Path.GetFullPath(Path.Combine(Paths.Root, relative));

    private async Task<IReadOnlyList<PhotoFace>> ReadFacesAsync(SqliteCommand command, CancellationToken ct)
    {
        var list = new List<PhotoFace>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(ReadFace(reader, 0));
        }

        return list;
    }

    private PhotoFace ReadFace(SqliteDataReader reader, int at)
    {
        var score = reader.GetDouble(at + 9);
        return new PhotoFace(
            reader.GetString(at),
            reader.GetString(at + 1),
            new FaceBox(reader.GetDouble(at + 2), reader.GetDouble(at + 3), reader.GetDouble(at + 4), reader.GetDouble(at + 5)),
            reader.IsDBNull(at + 6) ? null : reader.GetString(at + 6),
            reader.IsDBNull(at + 7) ? null : reader.GetString(at + 7),
            Enum.TryParse<FaceAssignment>(reader.GetString(at + 8), out var assignment) ? assignment : FaceAssignment.None,
            score,
            !FaceQuality.IsClear(score, reader.GetDouble(at + 10)),
            reader.IsDBNull(at + 11) ? null : Absolute(reader.GetString(at + 11)),
            reader.GetInt64(at + 12) == 1);
    }

    private static async Task<List<(string Id, FaceBox Box, string? Person, string Assignment, bool Manual)>> ReadFacesOfAsync(SqliteConnection connection, SqliteTransaction transaction, string assetId, CancellationToken ct)
    {
        await using var command = connection.CreateCommand("SELECT id, box_x, box_y, box_w, box_h, person_id, assignment, manual FROM faces WHERE asset_id = $asset;", transaction);
        command.AddParameter("$asset", assetId);
        var list = new List<(string, FaceBox, string?, string, bool)>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add((reader.GetString(0), new FaceBox(reader.GetDouble(1), reader.GetDouble(2), reader.GetDouble(3), reader.GetDouble(4)),
                reader.IsDBNull(5) ? null : reader.GetString(5), reader.GetString(6), reader.GetInt64(7) == 1));
        }

        return list;
    }

    /// <summary>The answers about a photo's faces Pearl found (the ones about faces marked by hand stay with them).</summary>
    private static async Task<List<(string Id, string Kind, FaceBox Box, string PersonId)>> ReadAnswersOfAsync(SqliteConnection connection, SqliteTransaction transaction, string assetId, CancellationToken ct)
    {
        await using var command = connection.CreateCommand(
            """
            SELECT id, kind, box_x, box_y, box_w, box_h, person_id FROM face_answers
            WHERE asset_id = $asset AND (face_id IS NULL OR face_id NOT IN (SELECT id FROM faces WHERE asset_id = $asset AND manual = 1))
            ORDER BY created_at_utc, id;
            """,
            transaction);
        command.AddParameter("$asset", assetId);
        var list = new List<(string, string, FaceBox, string)>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add((reader.GetString(0), reader.GetString(1), new FaceBox(reader.GetDouble(2), reader.GetDouble(3), reader.GetDouble(4), reader.GetDouble(5)), reader.GetString(6)));
        }

        return list;
    }

    private static async Task<Dictionary<string, string>> MergedIntoAsync(SqliteConnection connection, SqliteTransaction? transaction, CancellationToken ct)
    {
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var command = connection.CreateCommand("SELECT id, merged_into FROM people WHERE merged_into IS NOT NULL;", transaction);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            merged[reader.GetString(0)] = reader.GetString(1);
        }

        return merged;
    }

    private static string Resolve(Dictionary<string, string> merged, string person)
    {
        var seen = 0;
        while (merged.TryGetValue(person, out var into) && seen++ < 64)
        {
            person = into;
        }

        return person;
    }

    /// <summary>How much two boxes overlap (intersection over union).</summary>
    public static double Overlap(FaceBox a, FaceBox b)
    {
        var x1 = Math.Max(a.X, b.X);
        var y1 = Math.Max(a.Y, b.Y);
        var x2 = Math.Min(a.X + a.Width, b.X + b.Width);
        var y2 = Math.Min(a.Y + a.Height, b.Y + b.Height);
        var inter = Math.Max(0, x2 - x1) * Math.Max(0, y2 - y1);
        var union = a.Width * a.Height + b.Width * b.Height - inter;
        return union <= 0 ? 0 : inter / union;
    }

    private static T? Closest<T>(IReadOnlyList<T> items, Func<T, FaceBox> box, FaceBox target) where T : struct
        => ClosestIndex(items, box, target) is var index and >= 0 ? items[index] : null;

    private static int ClosestIndex<T>(IReadOnlyList<T> items, Func<T, FaceBox> box, FaceBox target)
    {
        var best = -1;
        var bestOverlap = SameFaceOverlap;
        for (var index = 0; index < items.Count; index++)
        {
            var overlap = Overlap(box(items[index]), target);
            if (overlap >= bestOverlap)
            {
                bestOverlap = overlap;
                best = index;
            }
        }

        return best;
    }

    private static string Points(float[] points)
    {
        var text = new StringBuilder();
        foreach (var point in points)
        {
            if (text.Length > 0)
            {
                text.Append(',');
            }

            text.Append(point.ToString("0.#####", CultureInfo.InvariantCulture));
        }

        return text.ToString();
    }

    private static void Set(SqliteCommand command, params (string Name, object? Value)[] values)
    {
        foreach (var (name, value) in values)
        {
            command.Parameters[name].Value = value ?? DBNull.Value;
        }
    }

    private static async Task<int> ExecuteAsync(SqliteConnection connection, SqliteTransaction? transaction, string sql, CancellationToken ct, params (string Name, object? Value)[] values)
    {
        await using var command = connection.CreateCommand(sql, transaction);
        foreach (var (name, value) in values)
        {
            command.AddParameter(name, value ?? DBNull.Value);
        }

        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<int> ScalarAsync(SqliteConnection connection, SqliteTransaction? transaction, string sql, CancellationToken ct)
    {
        await using var command = connection.CreateCommand(sql, transaction);
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0, CultureInfo.InvariantCulture);
    }
}
