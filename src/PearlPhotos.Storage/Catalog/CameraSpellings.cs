using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

/// <summary>
/// T145: one camera, one name. Cameras write their maker and model in different cases ("Canon" and "CANON", "NIKON
/// CORPORATION" and "Nikon Corporation", even one camera across firmware versions); the catalog keeps what each file
/// says, and Pearl shows each camera the way most of the library's files write it. Read from the catalog once a minute
/// at most (a few hundred distinct names, from the camera index); nothing is changed in the catalog.
/// </summary>
public sealed class CameraSpellings
{
    private static readonly TimeSpan Freshness = TimeSpan.FromMinutes(1);
    private static readonly ConcurrentDictionary<string, (CameraSpellings Spellings, long ReadAt)> Cache = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, string> makes;
    private readonly Dictionary<(string Make, string Model), string> models;

    private CameraSpellings(Dictionary<string, string> makes, Dictionary<(string, string), string> models)
    {
        this.makes = makes;
        this.models = models;
    }

    /// <summary>The library's spellings, read again when older than a minute.</summary>
    public static CameraSpellings For(SqliteConnection connection, string databaseFile)
    {
        var now = Stopwatch.GetTimestamp();
        if (Cache.TryGetValue(databaseFile, out var cached) && Stopwatch.GetElapsedTime(cached.ReadAt, now) < Freshness)
        {
            return cached.Spellings;
        }

        var spellings = Read(connection);
        Cache[databaseFile] = (spellings, now);
        return spellings;
    }

    /// <summary>The cached spellings go (tests that change a library's cameras and read them back at once).</summary>
    public static void Forget() => Cache.Clear();

    /// <summary>The make and model as most of the library writes them (as given when the library has no other spelling).</summary>
    public (string? Make, string? Model) Canonical(string? make, string? model)
    {
        var makeKey = Fold(make);
        var modelKey = Fold(model);
        return (
            make is null ? null : makes.GetValueOrDefault(makeKey, make),
            model is null ? null : models.GetValueOrDefault((makeKey, modelKey), model));
    }

    internal static CameraSpellings Read(SqliteConnection connection)
    {
        var makeCounts = new Dictionary<string, Dictionary<string, long>>();
        var modelCounts = new Dictionary<(string, string), Dictionary<string, long>>();
        try
        {
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT camera_make, camera_model, COUNT(*)
                FROM asset_metadata
                WHERE camera_make IS NOT NULL OR camera_model IS NOT NULL
                GROUP BY camera_make, camera_model;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var make = reader.IsDBNull(0) ? null : reader.GetString(0);
                var model = reader.IsDBNull(1) ? null : reader.GetString(1);
                var count = reader.GetInt64(2);
                if (make is not null)
                {
                    Add(makeCounts, Fold(make), make, count);
                }

                if (model is not null)
                {
                    Add(modelCounts, (Fold(make), Fold(model)), model, count);
                }
            }
        }
        catch (SqliteException)
        {
            // A catalog without the table (a test's), or busy: names are shown as written.
        }

        return new CameraSpellings(
            makeCounts.ToDictionary(pair => pair.Key, pair => MostUsed(pair.Value)),
            modelCounts.ToDictionary(pair => pair.Key, pair => MostUsed(pair.Value)));
    }

    /// <summary>
    /// The spelling most files use; on a tie the one with small letters ("Canon" before "CANON"), then the first by
    /// ordinal order, so the choice never changes between two reads of the same library.
    /// </summary>
    private static string MostUsed(Dictionary<string, long> spellings)
        => spellings
            .OrderByDescending(pair => pair.Value)
            .ThenByDescending(pair => pair.Key.Any(char.IsLower))
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .First().Key;

    private static void Add<TKey>(Dictionary<TKey, Dictionary<string, long>> counts, TKey key, string spelling, long count)
        where TKey : notnull
    {
        if (!counts.TryGetValue(key, out var spellings))
        {
            counts[key] = spellings = new Dictionary<string, long>(StringComparer.Ordinal);
        }

        spellings[spelling] = spellings.GetValueOrDefault(spelling) + count;
    }

    private static string Fold(string? text) => text?.Trim().ToUpperInvariant() ?? "";
}
