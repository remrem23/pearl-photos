namespace PearlPhotos.Core;

/// <summary>
/// "Report a problem" (T112, D33): what the person writes is kept on this computer, and a report for the developer is
/// built as a file the person sends themselves. Pearl never sends anything.
/// </summary>
public interface IProblemReportService
{
    /// <summary>Keeps what the person wrote, with the section of the app it was written in. Can be called any number of times.</summary>
    Task SaveFeedbackAsync(string text, string section, CancellationToken ct = default);

    /// <summary>Builds the report for the developer; returns the path of the finished zip file.</summary>
    Task<string> BuildReportAsync(CancellationToken ct = default); // путь к готовому zip
}
