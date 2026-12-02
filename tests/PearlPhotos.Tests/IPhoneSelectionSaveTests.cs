using System.Diagnostics;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Storage;
using Xunit.Abstractions;

namespace PearlPhotos.Tests;

/// <summary>
/// T69: what is ticked on the iPhone page is saved to the scan session by ids. Before, every save read the whole session
/// (all its rows) to check the ids: "Select all" on 30,000 took about a second. Now the ids are checked and written by
/// the catalog itself, without reading the rows.
/// </summary>
public sealed class IPhoneSelectionSaveTests(ITestOutputHelper output)
{
    private const string Session = "scan-session";

    [Trait("Category", "Slow")]
    [Fact]
    public async Task Select_all_of_30000_is_saved_in_one_go_and_only_the_given_ids_change()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await SeedAsync(paths, eligible: 30_000, alreadyHere: 500);
            var repository = new ImportSessionItemRepository(paths);
            var all = Enumerable.Range(0, 30_000).Select(Id).ToArray();

            var clock = Stopwatch.StartNew();
            await repository.SetSelectionAsync(Session, all, selected: true);
            var selectAll = clock.Elapsed;
            clock.Restart();
            await repository.SetSelectionAsync(Session, all[..10_000], selected: false);
            var clearPart = clock.Elapsed;
            output.WriteLine($"Select all of 30,000: {selectAll.TotalMilliseconds:0} ms; untick 10,000: {clearPart.TotalMilliseconds:0} ms");

            Assert.Equal(20_000, await repository.CountSelectedEligibleAsync(Session));
            Assert.Equal(0, await ScalarAsync(paths, "SELECT COUNT(*) FROM import_session_items WHERE id LIKE 'here-%' AND is_selected = 1;"));
            Assert.Equal(20_000, await ScalarAsync(paths, "SELECT COUNT(*) FROM import_session_items WHERE is_selected = 1 AND selected_at_utc IS NOT NULL;"));
            Assert.Equal(0, await ScalarAsync(paths, "SELECT COUNT(*) FROM import_session_items WHERE is_selected = 0 AND selected_at_utc IS NOT NULL;"));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Ids_that_are_unknown_of_another_session_or_not_importable_change_nothing()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await SeedAsync(paths, eligible: 10, alreadyHere: 2);
            await ExecuteAsync(paths, "INSERT INTO import_sessions (id, source_type, status, started_at_utc) VALUES ('other', 'IPhone', 'Scanned', '2026-11-05T00:00:00Z');");
            await ExecuteAsync(paths, "INSERT INTO import_session_items (id, session_id, source_name, status, planning_status, access_status) VALUES ('elsewhere', 'other', 'IMG.JPG', 'Pending', 'New', 'Readable');");
            var repository = new ImportSessionItemRepository(paths);

            await Assert.ThrowsAsync<InvalidOperationException>(() => repository.SetSelectionAsync(Session, [Id(0), "no-such-item"], selected: true));
            await Assert.ThrowsAsync<InvalidOperationException>(() => repository.SetSelectionAsync(Session, [Id(1), "elsewhere"], selected: true));
            await Assert.ThrowsAsync<InvalidOperationException>(() => repository.SetSelectionAsync(Session, [Id(2), "here-0"], selected: true));
            Assert.Equal(0, await ScalarAsync(paths, "SELECT COUNT(*) FROM import_session_items WHERE is_selected = 1;"));

            // Unticking is allowed for any row of the session, and a repeated id counts once.
            await repository.SetSelectionAsync(Session, [Id(3), Id(3), Id(4)], selected: true);
            await repository.SetSelectionAsync(Session, [Id(3), "here-1"], selected: false);
            Assert.Equal(1, await repository.CountSelectedEligibleAsync(Session));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    private static string Id(int index) => $"item-{index:00000}";

    /// <summary>A scan session of <paramref name="eligible"/> new photos and <paramref name="alreadyHere"/> already in the library.</summary>
    private static async Task SeedAsync(LibraryPaths paths, int eligible, int alreadyHere)
    {
        await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var transaction = connection.BeginTransaction();
        await using (var session = connection.CreateCommand())
        {
            session.Transaction = transaction;
            session.CommandText = $"INSERT INTO import_sessions (id, source_type, status, started_at_utc) VALUES ('{Session}', 'IPhone', 'Scanned', '2026-11-05T00:00:00Z');";
            await session.ExecuteNonQueryAsync();
        }

        await using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO import_session_items (id, session_id, source_name, status, planning_status, access_status) VALUES ($id, $session, $name, 'Pending', $planning, 'Readable');";
        var id = insert.Parameters.Add("$id", SqliteType.Text);
        insert.Parameters.AddWithValue("$session", Session);
        var name = insert.Parameters.Add("$name", SqliteType.Text);
        var planning = insert.Parameters.Add("$planning", SqliteType.Text);
        for (var index = 0; index < eligible + alreadyHere; index++)
        {
            var isNew = index < eligible;
            id.Value = isNew ? Id(index) : $"here-{index - eligible}";
            name.Value = $"IMG_{index:00000}.HEIC";
            planning.Value = isNew ? nameof(IPhoneMediaPlanningStatus.New) : nameof(IPhoneMediaPlanningStatus.Unsupported);
            await insert.ExecuteNonQueryAsync();
        }

        await transaction.CommitAsync();
    }

    private static async Task<long> ScalarAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static async Task ExecuteAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}
