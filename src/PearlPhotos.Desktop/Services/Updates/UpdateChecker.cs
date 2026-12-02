using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

/// <summary>What one check found.</summary>
public enum UpdateCheckOutcome
{
    /// <summary>The latest release is this version or older.</summary>
    UpToDate,

    /// <summary>A newer version is out (<see cref="UpdateCheckResult.Offer"/>).</summary>
    Newer,

    /// <summary>The latest release's tag is not a version: no newer version is assumed (the work log says so).</summary>
    UnreadableTag,

    /// <summary>No network, GitHub did not answer in time, or answered with an error: nothing is shown.</summary>
    Failed
}

public sealed record UpdateCheckResult(UpdateCheckOutcome Outcome, UpdateOffer? Offer, string? Detail);

/// <summary>
/// T119 (D42): asks GitHub for the number of the latest Pearl release, and nothing else. The request carries no cookie,
/// no identifier and nothing of the person or their photos: only "PearlPhotos/&lt;version&gt;" as its User-Agent (GitHub's
/// API refuses a request without one) and the API's own Accept header. The answer is read for the tag, the release
/// page and the installer's two links. Downloads (<see cref="UpdateInstaller"/>) use the same client.
/// </summary>
public sealed class UpdateChecker
{
    public const string ReleasesRepository = "remrem23/pearl-photos-releases";

    /// <summary>T175: the page about supporting Pearl (it links to Ko-fi), beside the releases.</summary>
    public const string SupportPageUrl = "https://github.com/" + ReleasesRepository + "/blob/main/DONATE.md";

    /// <summary>The Russian part of that page: "#поддержать-pearl-photos", encoded for the address.</summary>
    public const string SupportPageRussianAnchor = "#%D0%BF%D0%BE%D0%B4%D0%B4%D0%B5%D1%80%D0%B6%D0%B0%D1%82%D1%8C-pearl-photos";

    /// <summary>The support page in Pearl's language (<see cref="PearlPhotos.Core.Localization.PearlLanguage.Current"/>; Russian: its Russian part).</summary>
    public static string SupportPageFor(System.Globalization.CultureInfo language)
        => string.Equals(language.TwoLetterISOLanguageName, "ru", StringComparison.OrdinalIgnoreCase) ? SupportPageUrl + SupportPageRussianAnchor : SupportPageUrl;

    public static readonly Uri LatestReleaseUri = new($"https://api.github.com/repos/{ReleasesRepository}/releases/latest");

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly HttpClient client;

    /// <param name="handler">Tests give their own; null uses a handler without cookies.</param>
    public UpdateChecker(HttpMessageHandler? handler = null)
    {
        client = CreateClient(handler);
    }

    internal HttpClient Client => client;

    /// <summary>The User-Agent Pearl sends: its name and version, nothing else.</summary>
    public static string UserAgent => $"PearlPhotos/{PearlRelease.Version}";

    internal static HttpClient CreateClient(HttpMessageHandler? handler)
    {
        var client = new HttpClient(handler ?? new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = true }, disposeHandler: handler is null)
        {
            Timeout = System.Threading.Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return client;
    }

    public async Task<UpdateCheckResult> CheckAsync(string currentVersion, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseUri);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(UpdateCheckOutcome.Failed, null, $"GitHub answered {(int)response.StatusCode} {response.ReasonPhrase}");
            }

            await using var body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var json = await JsonDocument.ParseAsync(body, cancellationToken: timeout.Token).ConfigureAwait(false);
            return Read(json.RootElement, currentVersion);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new UpdateCheckResult(UpdateCheckOutcome.Failed, null, $"GitHub did not answer in {Timeout.TotalSeconds:0} s");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidOperationException)
        {
            return new UpdateCheckResult(UpdateCheckOutcome.Failed, null, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>The latest release's answer: newer or not, and where its page and installer are.</summary>
    internal static UpdateCheckResult Read(JsonElement release, string currentVersion)
    {
        var tag = release.TryGetProperty("tag_name", out var tagValue) && tagValue.ValueKind == JsonValueKind.String ? tagValue.GetString() : null;
        if (!PearlVersion.TryParse(tag, out var latest))
        {
            return new UpdateCheckResult(UpdateCheckOutcome.UnreadableTag, null, $"the latest release's tag \"{tag}\" is not a version");
        }

        if (!PearlVersion.TryParse(currentVersion, out var current))
        {
            return new UpdateCheckResult(UpdateCheckOutcome.UnreadableTag, null, $"this Pearl's version \"{currentVersion}\" is not a version");
        }

        if (!latest.IsNewerThan(current))
        {
            return new UpdateCheckResult(UpdateCheckOutcome.UpToDate, null, $"latest {latest}, this one {current}");
        }

        string? setupUrl = null, setupName = null, shaUrl = null;
        if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            var named = assets.EnumerateArray()
                .Where(asset => asset.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
                                && asset.TryGetProperty("browser_download_url", out var url) && url.ValueKind == JsonValueKind.String)
                .Select(asset => (Name: asset.GetProperty("name").GetString()!, Url: asset.GetProperty("browser_download_url").GetString()!))
                .ToList();
            var setup = named.FirstOrDefault(asset => asset.Name.EndsWith("-setup.exe", StringComparison.OrdinalIgnoreCase)
                                                      && !asset.Name.Contains("-test", StringComparison.OrdinalIgnoreCase));
            if (setup.Name is not null && IsGitHub(setup.Url))
            {
                (setupName, setupUrl) = setup;
                var sha = named.FirstOrDefault(asset => string.Equals(asset.Name, setup.Name + ".sha256", StringComparison.OrdinalIgnoreCase));
                shaUrl = sha.Name is not null && IsGitHub(sha.Url) ? sha.Url : null;
            }
        }

        var page = release.TryGetProperty("html_url", out var html) && html.ValueKind == JsonValueKind.String && IsGitHub(html.GetString()!)
            ? html.GetString()!
            : $"https://github.com/{ReleasesRepository}/releases/tag/{tag}";
        return new UpdateCheckResult(
            UpdateCheckOutcome.Newer,
            new UpdateOffer { Version = latest.ToString(), PageUrl = page, SetupUrl = setupUrl, SetupName = setupName, SetupSha256Url = shaUrl },
            $"latest {latest}, this one {current}");
    }

    /// <summary>Only GitHub's own addresses are opened or downloaded from (never one the answer points elsewhere).</summary>
    internal static bool IsGitHub(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri)
           && uri.Scheme == Uri.UriSchemeHttps
           && (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase));
}
