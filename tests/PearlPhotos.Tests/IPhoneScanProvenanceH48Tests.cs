using System.Text.Json;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using PearlPhotos.Desktop;

namespace PearlPhotos.Tests;

public sealed class IPhoneScanProvenanceH48Tests
{
    [Fact]
    public async Task Planner_persists_enumerator_and_database_counts_in_scan_provenance()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var started = DateTimeOffset.UtcNow;
            var provenance = IPhoneScanProvenance.Create(
                IPhoneScanOptions.Default,
                paths.Root,
                "CLI",
                "Test",
                "Fake",
                "PearlPhotos.App.exe",
                started) with
            {
                ObjectsVisited = 12,
                FoldersVisited = 2,
                CandidatesEnumerated = 2,
                TerminationReason = IPhoneScanTerminationReasons.Exhausted
            };
            var scan = new IPhoneMediaScanResult(
                AssetId.New().Value,
                Device(),
                started,
                DateTimeOffset.UtcNow,
                [Candidate("IMG_1.JPG"), Candidate("IMG_2.MOV")],
                [],
                "fake",
                BackendName: "WPD",
                ScanStatus: IPhoneMediaScanStatuses.Completed,
                ObjectsVisited: 12,
                FoldersVisited: 2,
                TerminationReason: IPhoneScanTerminationReasons.Exhausted,
                Provenance: provenance);

            var result = await new IPhoneImportPlanner().PlanAsync(paths, scan);
            var session = await new ImportSessionRepository(paths).GetByIdAsync(result.ImportSessionId!);
            var stored = JsonSerializer.Deserialize<IPhoneScanProvenance>(session!.ScanProvenanceJson!);

            Assert.Equal(2, stored!.CandidatesEnumerated);
            Assert.Equal(2, stored.CandidatesPersisted);
            Assert.Equal(2, stored.DbCandidateRowCount);
            Assert.Equal(2, await new ImportSessionItemRepository(paths).CountBySessionIdAsync(session.Id));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Scan_request_file_round_trips_shared_cli_desktop_defaults()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var path = Path.Combine(root, "request.json");
        try
        {
            var request = new IPhoneHelperScanRequest(
                IPhoneHelperScanRequest.CurrentSchemaVersion,
                IPhoneScanOptions.Default,
                "DesktopEquivalent",
                "H48",
                "RequestFile");
            await IPhoneHelperScanRequestFile.WriteAsync(path, request);
            var read = await IPhoneHelperScanRequestFile.ReadAsync(path);
            Assert.Equal(IPhoneScanOptions.Default, read.Options);
            Assert.Equal(0, read.Options.ItemLimit);
            Assert.Equal(12, read.Options.MaxDepth);
            Assert.Equal(900, read.Options.TimeoutSeconds);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Scan_single_flight_prevents_concurrent_process_path()
    {
        using var first = await IPhoneScanSingleFlight.AcquireAsync();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => IPhoneScanSingleFlight.AcquireAsync(cancellation.Token));
    }

    [Fact]
    public void Helper_version_mismatch_is_rejected_and_matching_build_is_allowed()
    {
        Assert.Null(IPhoneWpdHelperProcessService.GetVersionIdentityError(
            "0.1.0-rc.1+abc123",
            "0.1.0-rc.1+abc123"));

        var error = IPhoneWpdHelperProcessService.GetVersionIdentityError(
            "0.1.0-rc.1+oldhelper",
            "0.1.0-rc.1+currentdesktop");

        Assert.Contains("does not match Desktop", error);
        Assert.Contains("oldhelper", error);
        Assert.Contains("currentdesktop", error);
    }

    private static IPhoneMediaCandidate Candidate(string filename)
        => new(
            AssetId.New().Value,
            "device",
            "Test iPhone",
            filename,
            Path.GetExtension(filename),
            MediaType.Unknown,
            "",
            IPhoneMediaPlanningStatus.Unknown,
            IPhoneMediaAccessStatus.Readable,
            SourceObjectId: $"object-{filename}",
            SourcePath: $"object-{filename}",
            FileSize: 100,
            ModifiedAtUtc: DateTimeOffset.UtcNow);

    private static IPhoneDeviceView Device()
        => new(
            "device",
            "Test iPhone",
            DeviceImportBackendKind.Wpd,
            IPhoneDeviceAccessStatus.Connected,
            false,
            DateTimeOffset.UtcNow,
            "Connected",
            "Keep unlocked");
}
