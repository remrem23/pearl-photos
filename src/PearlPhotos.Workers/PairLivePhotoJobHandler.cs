using PearlPhotos.Core;
using PearlPhotos.Diagnostics;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Workers;

/// <summary>
/// Runs a queued Live Photo pass with <see cref="LivePhotoLinker"/>, the only pairing implementation. The desktop
/// runs the same linker directly (with its write lock); this handler serves CLI job runs.
/// </summary>
public sealed class PairLivePhotoJobHandler : IJobHandler
{
    private readonly IDiagnosticEventWriter diagnosticWriter;
    private readonly LibraryPaths paths;
    private readonly LivePhotoLinker linker;

    public PairLivePhotoJobHandler(LibraryPaths paths, LivePhotoLinker? linker = null)
    {
        this.paths = paths ?? throw new ArgumentNullException(nameof(paths));
        this.linker = linker ?? new LivePhotoLinker();
        diagnosticWriter = new DiagnosticEventWriter(new DiagnosticEventRepository(paths).AddAsync);
    }

    public string JobType => JobTypes.PairLivePhoto;

    public async Task HandleAsync(Job job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);

        try
        {
            // Pairing is decided for the whole library from the files' Apple metadata; the job's session id no
            // longer narrows it (a Live Photo's two files can arrive in different imports or scans).
            var result = await linker.LinkAsync(paths, cancellationToken).ConfigureAwait(false);

            await diagnosticWriter.InfoAsync(
                DiagnosticModules.Import,
                DiagnosticEventCodes.LivePhotoPairingCompleted,
                $"Live Photo pairing job completed. Paired {result.PairsCompleted}, updated {result.PairsDemoted}, ambiguous {result.Ambiguous}.",
                operationId: job.Id,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await diagnosticWriter.ErrorAsync(
                DiagnosticModules.Import,
                DiagnosticEventCodes.LivePhotoPairingFailed,
                $"Live Photo pairing job failed: {ex.Message}",
                operationId: job.Id,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            throw;
        }
    }
}
