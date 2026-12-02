using System.Text.Json;
using PearlPhotos.Core;

namespace PearlPhotos.Import;

public static class IPhoneHelperScanRequestFile
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    public static async Task WriteAsync(string path, IPhoneHelperScanRequest request, CancellationToken cancellationToken = default)
    {
        Validate(request);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16 * 1024, true);
        await JsonSerializer.SerializeAsync(stream, request, JsonOptions, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<IPhoneHelperScanRequest> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16 * 1024, true);
        var request = await JsonSerializer.DeserializeAsync<IPhoneHelperScanRequest>(stream, JsonOptions, cancellationToken)
            .ConfigureAwait(false) ?? throw new InvalidDataException("iPhone scan helper request JSON was empty or invalid.");
        Validate(request);
        return request;
    }

    public static void Validate(IPhoneHelperScanRequest request)
    {
        if (request.SchemaVersion != IPhoneHelperScanRequest.CurrentSchemaVersion)
        {
            throw new InvalidDataException($"Unsupported iPhone scan helper request schema: {request.SchemaVersion}.");
        }

        if (request.Options.TimeoutSeconds < 1 || request.Options.MaxDepth < 1
            || request.Options.ItemLimit < 0 || request.Options.CandidateLimit < 0)
        {
            throw new InvalidDataException("iPhone scan helper request contains invalid limits.");
        }
    }
}
