using PearlPhotos.Core;
using PearlPhotos.Diagnostics;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>An import's notes are written together (T71); warnings and errors at once, and nothing is lost or reordered.</summary>
public sealed class BufferedDiagnosticEventWriterTests
{
    [Fact]
    public async Task Notes_wait_a_warning_takes_them_along_in_order_and_flush_writes_the_rest()
    {
        var writes = new List<IReadOnlyList<DiagnosticEvent>>();
        var writer = new BufferedDiagnosticEventWriter((events, _) =>
        {
            writes.Add(events);
            return Task.CompletedTask;
        });

        await writer.InfoAsync("Import", "A", "first");
        await writer.InfoAsync("Import", "B", "second");
        Assert.Empty(writes);

        await writer.WarningAsync("Import", "C", "a warning");
        Assert.Equal(["A", "B", "C"], Assert.Single(writes).Select(e => e.EventCode));

        await writer.InfoAsync("Import", "D", "after");
        await writer.FlushAsync();
        Assert.Equal(["D"], writes[1].Select(e => e.EventCode));
    }

    [Fact]
    public async Task A_failed_write_does_not_fail_the_import()
    {
        var writer = new BufferedDiagnosticEventWriter((_, _) => throw new IOException("database is locked"));

        await writer.InfoAsync("Import", "A", "note");
        await writer.ErrorAsync("Import", "B", "an error");
        await writer.FlushAsync();
    }

    [Fact]
    public async Task The_catalog_takes_many_events_in_one_write()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var repository = new DiagnosticEventRepository(paths);
            var events = Enumerable.Range(1, 3)
                .Select(index => new DiagnosticEvent(AssetId.New().Value, DiagnosticSeverity.Info, "Import", $"E{index}", $"note {index}", DateTimeOffset.UtcNow.AddSeconds(index), OperationId: "s1"))
                .ToArray();

            await repository.AddRangeAsync(events);

            var stored = (await repository.ListRecentAsync()).Where(e => e.Module == "Import").ToArray();
            Assert.Equal(["E1", "E2", "E3"], stored.Select(e => e.EventCode).Order());
            Assert.All(stored, e => Assert.Equal("s1", e.OperationId));
            Assert.All(stored, e => Assert.Null(e.AssetId));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }
}
