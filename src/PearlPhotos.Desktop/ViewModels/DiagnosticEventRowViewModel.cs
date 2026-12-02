using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

public sealed class DiagnosticEventRowViewModel
{
    public DiagnosticEventRowViewModel(DiagnosticEventView diagnosticEvent)
    {
        Id = diagnosticEvent.Id;
        Severity = diagnosticEvent.Severity.ToString();
        Module = diagnosticEvent.Module;
        EventCode = diagnosticEvent.EventCode;
        Message = diagnosticEvent.Message;
        CreatedAt = DesktopMetadataFormatter.FormatDateWithSeconds(diagnosticEvent.CreatedAtUtc);
        AssetId = ShortId(diagnosticEvent.AssetId);
        OperationId = ShortId(diagnosticEvent.OperationId);
        Recommendation = diagnosticEvent.Recommendation ?? "";
    }

    public string Id { get; }

    public string Severity { get; }

    public string Module { get; }

    public string EventCode { get; }

    public string Message { get; }

    public string CreatedAt { get; }

    public string AssetId { get; }

    public string OperationId { get; }

    public string Recommendation { get; }

    public string DetailsLine => string.Join(
        " · ",
        new[]
        {
            Recommendation,
            string.IsNullOrWhiteSpace(AssetId) ? null : $"Asset {AssetId}"
        }.Where(value => !string.IsNullOrWhiteSpace(value)));

    private static string ShortId(string? id)
        => string.IsNullOrWhiteSpace(id) ? "" : id[..Math.Min(id.Length, 12)];
}
