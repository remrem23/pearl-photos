using System.Text.Json;

namespace PearlPhotos.Import;

public sealed record IPhoneHelperImportRequest(
    int SchemaVersion,
    string SessionId,
    IReadOnlyList<string> SelectedItemIds,
    ImportOptions Options,
    bool AllowPartialScan,
    int? Limit,
    int TimeoutSeconds,
    string? ProgressFilePath = null,
    string? StopFilePath = null)
{
    public const int CurrentSchemaVersion = 1;
}

public static class IPhoneHelperImportRequestFile
{
    public const int MaxSelectedItems = 200_000;
    public const long MaxRequestBytes = 16L * 1024L * 1024L;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    public static async Task WriteAsync(
        string path,
        IPhoneHelperImportRequest request,
        CancellationToken cancellationToken = default)
    {
        Validate(request);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        await using var stream = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 64 * 1024,
            useAsync: true);
        await JsonSerializer.SerializeAsync(stream, request, JsonOptions, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        if (stream.Length > MaxRequestBytes)
        {
            throw new InvalidDataException($"iPhone helper request exceeds the {MaxRequestBytes} byte safety limit.");
        }
    }

    public static async Task<IPhoneHelperImportRequest> ReadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new FileNotFoundException("iPhone helper request file was not found.", path);
        }

        if (info.Length <= 0 || info.Length > MaxRequestBytes)
        {
            throw new InvalidDataException($"iPhone helper request must be between 1 and {MaxRequestBytes} bytes.");
        }

        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            useAsync: true);
        var request = await JsonSerializer.DeserializeAsync<IPhoneHelperImportRequest>(stream, JsonOptions, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidDataException("iPhone helper request JSON was empty or invalid.");
        Validate(request);
        return request;
    }

    public static void Validate(IPhoneHelperImportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.SchemaVersion != IPhoneHelperImportRequest.CurrentSchemaVersion)
        {
            throw new InvalidDataException($"Unsupported iPhone helper request schema: {request.SchemaVersion}.");
        }

        if (string.IsNullOrWhiteSpace(request.SessionId))
        {
            throw new InvalidDataException("iPhone helper request session id is required.");
        }

        if (request.SelectedItemIds.Count == 0 || request.SelectedItemIds.Count > MaxSelectedItems)
        {
            throw new InvalidDataException($"iPhone helper request must contain between 1 and {MaxSelectedItems} selected item ids.");
        }

        if (request.SelectedItemIds.Any(string.IsNullOrWhiteSpace)
            || request.SelectedItemIds.Distinct(StringComparer.Ordinal).Count() != request.SelectedItemIds.Count)
        {
            throw new InvalidDataException("iPhone helper request item ids must be non-empty and unique.");
        }

        if (request.TimeoutSeconds < 1)
        {
            throw new InvalidDataException("iPhone helper request timeout must be positive.");
        }

        if (request.Limit is <= 0)
        {
            throw new InvalidDataException("iPhone helper request limit must be positive when supplied.");
        }
    }
}
