using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

/// <summary>
/// Report a problem (T110 for T112): the person's note goes into the work log as feedback; the report is one zip with
/// the logs of 14 days, all notes, crash logs and, when the person agrees in the usual preview, a diagnostic report.
/// </summary>
/// <param name="currentLibrary">The open library, or null (the zip then goes to %LOCALAPPDATA%\PearlPhotos\Logs).</param>
/// <param name="diagnosticReport">
/// Shows what a diagnostic report holds and saves it when the person agrees (Export diagnostic report…); null when there
/// is no library or the person says no. Tests leave it out.
/// </param>
public sealed class ProblemReportService(
    Func<LibraryPaths?> currentLibrary,
    Func<CancellationToken, Task<string?>>? diagnosticReport = null) : IProblemReportService
{
    public Task SaveFeedbackAsync(string text, string section, CancellationToken ct = default)
    {
        PearlLog.Feedback(text ?? "", string.IsNullOrWhiteSpace(section) ? "-" : section);
        PearlLog.Flush();
        return Task.CompletedTask;
    }

    public async Task<string> BuildReportAsync(CancellationToken ct = default)
    {
        var diagnostic = diagnosticReport is null ? null : await diagnosticReport(ct).ConfigureAwait(true);
        return await ProblemReportBuilder.CreateAsync(currentLibrary(), diagnostic, ct).ConfigureAwait(true);
    }
}
