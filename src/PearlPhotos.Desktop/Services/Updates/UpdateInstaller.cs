using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

/// <summary>How a download of the new installer ended.</summary>
public enum UpdateDownloadOutcome
{
    /// <summary>Downloaded and its SHA-256 matches the release's: <see cref="UpdateDownloadResult.InstallerPath"/>.</summary>
    Ready,

    /// <summary>The file does not match the release's SHA-256 (or the release has none): it is deleted, never started.</summary>
    HashMismatch,

    /// <summary>No network, GitHub's error, a full disk: nothing was started.</summary>
    Failed
}

public sealed record UpdateDownloadResult(UpdateDownloadOutcome Outcome, string? InstallerPath, string? Detail);

/// <summary>
/// T119: "Install" for an installed Pearl. The new installer is downloaded into the Updates folder (beside Pearl's
/// settings: %LOCALAPPDATA%\Pearl Photos\Updates), checked against the release's SHA-256, and started only when it
/// matches. Only the newest installer is kept there. A portable Pearl (the zip) is never updated this way: it opens the
/// release page.
/// </summary>
public sealed class UpdateInstaller
{
    private readonly HttpClient client;

    public UpdateInstaller(string updatesFolder, HttpMessageHandler? handler = null)
    {
        UpdatesFolder = updatesFolder;
        client = UpdateChecker.CreateClient(handler);
    }

    public string UpdatesFolder { get; }

    /// <summary>The Updates folder beside the settings file (a check with its own settings has its own).</summary>
    public static string FolderBeside(string settingsFilePath)
        => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsFilePath))!, "Updates");

    /// <summary>
    /// True when this Pearl was installed by its installer: the uninstaller Inno Setup leaves beside the program's
    /// Desktop folder. The zip has none.
    /// </summary>
    public static bool IsInstalledCopy(string? executablePath = null)
    {
        var exe = executablePath ?? Environment.ProcessPath;
        var desktop = exe is null ? null : Path.GetDirectoryName(exe);
        var program = desktop is null ? null : Path.GetDirectoryName(desktop);
        return program is not null && File.Exists(Path.Combine(program, "unins000.exe"));
    }

    /// <param name="progress">
    /// Bytes of the file so far (a resumed download starts at what it already had) and the size (0 when GitHub does not
    /// say it).
    /// </param>
    /// <param name="cancellationToken">
    /// T171: "Cancel" (or Pearl closing): the download stops at once and what came is kept, with what it is, for the next
    /// "Install" to go on from there; then it throws <see cref="OperationCanceledException"/>.
    /// </param>
    public async Task<UpdateDownloadResult> DownloadAsync(UpdateOffer offer, IProgress<(long Received, long Total)>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(offer);
        if (offer.SetupUrl is null || offer.SetupName is null || !UpdateChecker.IsGitHub(offer.SetupUrl))
        {
            return new UpdateDownloadResult(UpdateDownloadOutcome.Failed, null, "the release has no installer");
        }

        if (offer.SetupSha256Url is null || !UpdateChecker.IsGitHub(offer.SetupSha256Url))
        {
            return new UpdateDownloadResult(UpdateDownloadOutcome.HashMismatch, null, "the release has no SHA-256 for its installer");
        }

        var name = Path.GetFileName(offer.SetupName);
        var target = Path.Combine(UpdatesFolder, name);
        var partial = target + PartialSuffix;
        var about = partial + AboutSuffix;
        try
        {
            Directory.CreateDirectory(UpdatesFolder);
            var expected = ReadSha256(await client.GetStringAsync(offer.SetupSha256Url, cancellationToken).ConfigureAwait(false));
            if (expected is null)
            {
                return new UpdateDownloadResult(UpdateDownloadOutcome.HashMismatch, null, "the release's SHA-256 file holds no SHA-256");
            }

            // Unfinished downloads of other versions are of no use any more.
            KeepOnly(target, partial, about);
            var resumeFrom = ResumableLength(partial, about, offer.SetupUrl, expected);
            await ReceiveAsync(offer.SetupUrl, expected, partial, about, resumeFrom, progress, cancellationToken).ConfigureAwait(false);

            var actual = await HashFileAsync(partial, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(partial);
                TryDelete(about);
                return new UpdateDownloadResult(UpdateDownloadOutcome.HashMismatch, null, $"SHA-256 {actual}, the release says {expected}");
            }

            File.Move(partial, target, overwrite: true);
            TryDelete(about);
            KeepOnly(target, null, null);
            return new UpdateDownloadResult(UpdateDownloadOutcome.Ready, target, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Kept for the next "Install" (what it is was written before its first byte).
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            // The network dropped or GitHub answered with an error: what came is kept, the next "Install" goes on from there.
            return new UpdateDownloadResult(UpdateDownloadOutcome.Failed, null, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>An unfinished download; beside it, what it is (which installer, its SHA-256, the server's tag and size).</summary>
    public const string PartialSuffix = ".download";

    public const string AboutSuffix = ".json";

    /// <summary>What an unfinished download is, so that only the same file on the server is resumed.</summary>
    internal sealed record PartialDownload(string Url, string Sha256, string? ETag, string? LastModified, long Total);

    /// <summary>The length of an unfinished download of this installer (same address, same SHA-256), or 0 to start over.</summary>
    private static long ResumableLength(string partial, string about, string url, string expected)
    {
        try
        {
            if (File.Exists(partial) && File.Exists(about)
                && System.Text.Json.JsonSerializer.Deserialize<PartialDownload>(File.ReadAllText(about)) is { } known
                && known.Url == url
                && string.Equals(known.Sha256, expected, StringComparison.OrdinalIgnoreCase))
            {
                var length = new FileInfo(partial).Length;
                if (known.Total <= 0 || length <= known.Total)
                {
                    return length;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
        }

        TryDelete(partial);
        TryDelete(about);
        return 0;
    }

    /// <summary>
    /// The installer into <paramref name="partial"/>, from <paramref name="resumeFrom"/> when there is something to go on
    /// from: an HTTP Range request, only if the file on the server is still the one begun (If-Range: its tag or date). A
    /// server that answers with the whole file (no ranges, or the file changed) starts it over, without an error.
    /// </summary>
    private async Task ReceiveAsync(string url, string expected, string partial, string about, long resumeFrom, IProgress<(long Received, long Total)>? progress, CancellationToken cancellationToken)
    {
        var known = resumeFrom > 0 ? System.Text.Json.JsonSerializer.Deserialize<PartialDownload>(await File.ReadAllTextAsync(about, CancellationToken.None).ConfigureAwait(false)) : null;
        if (known is { Total: > 0 } && resumeFrom == known.Total)
        {
            // Everything came already (Pearl closed before checking it).
            progress?.Report((resumeFrom, known.Total));
            return;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (resumeFrom > 0)
        {
            request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(resumeFrom, null);
            if (known?.ETag is { } etag && System.Net.Http.Headers.EntityTagHeaderValue.TryParse(etag, out var tag))
            {
                request.Headers.IfRange = new System.Net.Http.Headers.RangeConditionHeaderValue(tag);
            }
            else if (known?.LastModified is { } date && DateTimeOffset.TryParse(date, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var when))
            {
                request.Headers.IfRange = new System.Net.Http.Headers.RangeConditionHeaderValue(when);
            }
        }

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        var resumed = resumeFrom > 0
            && response.StatusCode == System.Net.HttpStatusCode.PartialContent
            && response.Content.Headers.ContentRange is { From: { } from } && from == resumeFrom;
        if (!resumed && resumeFrom > 0)
        {
            PearlLog.Info("update", $"The unfinished download could not go on ({(int)response.StatusCode}): it starts over.");
            if (response.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                TryDelete(partial);
                TryDelete(about);
                await ReceiveAsync(url, expected, partial, about, 0, progress, cancellationToken).ConfigureAwait(false);
                return;
            }
        }

        response.EnsureSuccessStatusCode();
        var start = resumed ? resumeFrom : 0;
        var total = resumed
            ? response.Content.Headers.ContentRange!.Length ?? start + (response.Content.Headers.ContentLength ?? 0)
            : response.Content.Headers.ContentLength ?? 0;
        // What this file is, before its first byte: the next "Install" goes on only with the same file.
        await File.WriteAllTextAsync(
                about,
                System.Text.Json.JsonSerializer.Serialize(new PartialDownload(
                    url,
                    expected,
                    response.Headers.ETag?.ToString(),
                    response.Content.Headers.LastModified?.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                    total)),
                CancellationToken.None)
            .ConfigureAwait(false);

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var file = new FileStream(partial, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        var buffer = new byte[81920];
        var received = start;
        var lastReport = Stopwatch.StartNew();
        progress?.Report((received, total));
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await file.WriteAsync(buffer.AsMemory(0, read), CancellationToken.None).ConfigureAwait(false);
            received += read;
            if (lastReport.ElapsedMilliseconds >= 200)
            {
                progress?.Report((received, total));
                lastReport.Restart();
            }
        }

        progress?.Report((received, total));
    }

    /// <summary>
    /// Starts the installer the usual way, with its windows (the person sees the wizard). Pearl has closed by then; the
    /// installer finds the installed Pearl's folder itself.
    /// </summary>
    public static void Start(string installerPath)
        => Process.Start(new ProcessStartInfo(installerPath) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(installerPath)! })?.Dispose();

    /// <summary>The 64 hex digits of a .sha256 file ("hash", "hash  name" or "hash *name").</summary>
    internal static string? ReadSha256(string text)
    {
        var first = text.Split([' ', '\t', '\r', '\n', '*'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return first is { Length: 64 } && first.All(Uri.IsHexDigit) ? first.ToLowerInvariant() : null;
    }

    internal static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false)).ToLowerInvariant();
    }

    /// <summary>
    /// Older installers and unfinished downloads in the Updates folder go; <paramref name="keep"/> stays, and so does the
    /// unfinished download being made (<paramref name="keepPartial"/> and what it is, <paramref name="keepAbout"/>).
    /// </summary>
    private void KeepOnly(string keep, string? keepPartial, string? keepAbout)
    {
        foreach (var file in Directory.EnumerateFiles(UpdatesFolder))
        {
            var name = Path.GetFileName(file);
            if (string.Equals(file, keep, StringComparison.OrdinalIgnoreCase)
                || string.Equals(file, keepPartial, StringComparison.OrdinalIgnoreCase)
                || string.Equals(file, keepAbout, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (name.StartsWith("PearlPhotos-", StringComparison.OrdinalIgnoreCase)
                && (name.EndsWith("-setup.exe", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(PartialSuffix, StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(PartialSuffix + AboutSuffix, StringComparison.OrdinalIgnoreCase)))
            {
                TryDelete(file);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PearlLog.Info("update", $"An old download could not be removed: {Path.GetFileName(path)} ({ex.GetType().Name}).");
        }
    }
}
