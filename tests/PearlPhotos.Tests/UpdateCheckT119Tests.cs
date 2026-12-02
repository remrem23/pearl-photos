using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T119 (D42): Pearl checks for a new version once a day only with the person's yes, and sends nothing about them. No
/// request leaves these tests: GitHub is a handler of the test's own.
/// </summary>
[Collection(nameof(UpdateCheckT119Tests))]
[Trait("Category", "Slow")]
public sealed class UpdateCheckT119Tests
{
    [Theory]
    [InlineData("v0.9.0-beta.10", "0.9.0-beta.5", true)]
    [InlineData("v0.9.0-beta.5", "0.9.0-beta.10", false)]
    [InlineData("v0.9.0", "0.9.0-beta.12", true)]
    [InlineData("v0.9.0-beta.12", "0.9.0", false)]
    [InlineData("v0.9.0-rc.1", "0.9.0-beta.9", true)]
    [InlineData("v0.9.1-beta.1", "0.9.0", true)]
    [InlineData("v1.0.0", "0.10.0", true)]
    [InlineData("v0.9.0-beta.5", "0.9.0-beta.5", false)]
    public void Versions_compare_as_numbers(string tag, string current, bool newer)
    {
        Assert.True(PearlVersion.TryParse(tag, out var latest));
        Assert.True(PearlVersion.TryParse(current, out var mine));
        Assert.Equal(newer, latest.IsNewerThan(mine));
    }

    [Theory]
    [InlineData("latest")]
    [InlineData("v0.9")]
    [InlineData("")]
    [InlineData("v0.9.0-")]
    [InlineData("v0.9.0-beta..1")]
    [InlineData("v0.9.x")]
    public void A_tag_that_is_not_a_version_means_no_newer_version(string tag)
    {
        Assert.False(PearlVersion.TryParse(tag, out _));
        using var json = System.Text.Json.JsonDocument.Parse($$"""{"tag_name": "{{tag}}"}""");
        Assert.Equal(UpdateCheckOutcome.UnreadableTag, UpdateChecker.Read(json.RootElement, "0.9.0-beta.5").Outcome);
    }

    [Fact]
    public async Task Without_a_yes_no_request_is_made_and_the_card_asks_once()
    {
        await using var pearl = await TestPearl.OpenAsync();
        pearl.ViewModel.EnableUpdateChecks = true;

        // Not answered: the card, no request.
        Assert.True(pearl.ViewModel.IsUpdateConsentCardVisible);
        pearl.ViewModel.StartUpdateChecks();
        await Task.Delay(300);
        Assert.Empty(pearl.GitHub.Requests);

        // "No": the card goes, still no request.
        await pearl.ViewModel.AnswerUpdateConsentAsync(false);
        Assert.False(pearl.ViewModel.IsUpdateConsentCardVisible);
        Assert.False((await pearl.Settings.LoadAsync()).UpdateCheckConsent);
        pearl.ViewModel.StartUpdateChecks();
        await Task.Delay(300);
        Assert.Empty(pearl.GitHub.Requests);
        Assert.False(pearl.ViewModel.SettingsCheckForUpdates);

        // "Check now" with the switch off: the person asked, so one request, and the answer under the button.
        await pearl.ViewModel.CheckForUpdatesNowAsync();
        Assert.Single(pearl.GitHub.Requests);
        Assert.Equal("You're up to date (" + PearlRelease.DisplayVersion + ").", pearl.ViewModel.UpdateCheckNowResult);
        Assert.False((await pearl.Settings.LoadAsync()).UpdateCheckConsent);
    }

    [Fact]
    public async Task The_request_says_only_Pearls_name_and_version()
    {
        await using var pearl = await TestPearl.OpenAsync();
        await pearl.ViewModel.AnswerUpdateConsentAsync(true);
        await pearl.ViewModel.CheckForUpdatesNowAsync();

        var request = Assert.Single(pearl.GitHub.Requests);
        Assert.Equal("https://api.github.com/repos/remrem23/pearl-photos-releases/releases/latest", request.Uri);
        Assert.Equal(["Accept: application/vnd.github+json", $"User-Agent: PearlPhotos/{PearlRelease.Version}"], request.Headers);
        Assert.DoesNotContain(request.Headers, header => header.StartsWith("Cookie", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Once_a_day_and_quietly_without_a_network()
    {
        var now = DateTimeOffset.UtcNow;
        var asked = AppSettings.CreateDefault() with { UpdateCheckConsent = true };
        Assert.True(LibraryShellViewModel.IsUpdateCheckDue(asked, now));
        Assert.False(LibraryShellViewModel.IsUpdateCheckDue(asked with { UpdateLastCheckedUtc = now.AddHours(-23) }, now));
        Assert.True(LibraryShellViewModel.IsUpdateCheckDue(asked with { UpdateLastCheckedUtc = now.AddHours(-24) }, now));
        Assert.False(LibraryShellViewModel.IsUpdateCheckDue(asked with { UpdateCheckConsent = false }, now));
        Assert.False(LibraryShellViewModel.IsUpdateCheckDue(AppSettings.CreateDefault(), now));

        // The loop: checked an hour ago, nothing asked; a day ago, one request; no network, nothing on screen.
        var delays = (LibraryShellViewModel.UpdateFirstCheckDelay, LibraryShellViewModel.UpdateLookInterval);
        LibraryShellViewModel.UpdateFirstCheckDelay = TimeSpan.FromMilliseconds(50);
        LibraryShellViewModel.UpdateLookInterval = TimeSpan.FromMilliseconds(100);
        try
        {
            await using (var recent = await TestPearl.OpenAsync(settings => settings with { UpdateCheckConsent = true, UpdateLastCheckedUtc = now.AddHours(-1) }))
            {
                recent.ViewModel.EnableUpdateChecks = true;
                recent.ViewModel.StartUpdateChecks();
                await Task.Delay(600);
                Assert.Empty(recent.GitHub.Requests);
            }

            await using var pearl = await TestPearl.OpenAsync(settings => settings with { UpdateCheckConsent = true, UpdateLastCheckedUtc = now.AddDays(-2) });
            pearl.GitHub.Offline = true;
            pearl.ViewModel.EnableUpdateChecks = true;
            pearl.ViewModel.StartUpdateChecks();
            await WaitUntilAsync(() => pearl.GitHub.Requests.Count == 1);
            await Task.Delay(600);
            Assert.Single(pearl.GitHub.Requests);
            await pearl.ViewModel.UpdateCheck;
            Assert.False(pearl.ViewModel.IsUpdateAvailable);
            Assert.Equal("", pearl.ViewModel.UpdateCheckNowResult);
            Assert.False(pearl.ViewModel.HasUpdateNotice);
            Assert.True((await pearl.Settings.LoadAsync()).UpdateLastCheckedUtc > now.AddMinutes(-1));
            pearl.ViewModel.StopUpdateChecks();

            // "Check now" without a network says so in words.
            await pearl.ViewModel.CheckForUpdatesNowAsync();
            Assert.Equal("Couldn't check: can't reach GitHub. Try again later.", pearl.ViewModel.UpdateCheckNowResult);
        }
        finally
        {
            (LibraryShellViewModel.UpdateFirstCheckDelay, LibraryShellViewModel.UpdateLookInterval) = delays;
        }
    }

    [Fact]
    public async Task A_newer_version_shows_in_the_window_and_the_tray_and_can_be_skipped()
    {
        await using var pearl = await TestPearl.OpenAsync(settings => settings with { UpdateCheckConsent = true });
        pearl.GitHub.Tag = "v0.9.99-beta.6";
        await pearl.ViewModel.CheckForUpdatesNowAsync();

        Assert.True(pearl.ViewModel.IsUpdateStripVisible);
        Assert.Equal("Pearl Photos 0.9.99 Beta 6 is available", pearl.ViewModel.UpdateAvailableText);
        Assert.Equal("Pearl Photos 0.9.99 Beta 6 is available", pearl.ViewModel.UpdateTrayText);
        var opened = new List<string>();
        pearl.ViewModel.OpenLink = opened.Add;
        pearl.ViewModel.OpenUpdatePage();
        Assert.Equal(["https://github.com/remrem23/pearl-photos-releases/releases/tag/v0.9.99-beta.6"], opened);

        // Skipped: gone, and stays gone after the next check.
        await pearl.ViewModel.SkipUpdateAsync();
        Assert.False(pearl.ViewModel.IsUpdateStripVisible);
        Assert.Equal("", pearl.ViewModel.UpdateTrayText);
        Assert.Equal("0.9.99-beta.6", (await pearl.Settings.LoadAsync()).UpdateSkippedVersion);
        await pearl.ViewModel.CheckForUpdatesNowAsync();
        Assert.False(pearl.ViewModel.IsUpdateStripVisible);

        // A newer one than the skipped one comes back.
        pearl.GitHub.Tag = "v0.9.99-beta.7";
        await pearl.ViewModel.CheckForUpdatesNowAsync();
        Assert.True(pearl.ViewModel.IsUpdateStripVisible);
    }

    [Fact]
    public async Task An_installer_whose_SHA256_does_not_match_is_deleted_and_never_started()
    {
        await using var pearl = await TestPearl.OpenAsync(settings => settings with { UpdateCheckConsent = true });
        pearl.GitHub.Tag = "v0.9.99-beta.6";
        pearl.GitHub.PublishedSha256 = new string('0', 64);
        pearl.ViewModel.IsInstalledCopy = () => true;
        var started = new List<string>();
        pearl.ViewModel.CloseAndRunInstaller = started.Add;
        await pearl.ViewModel.CheckForUpdatesNowAsync();

        await pearl.ViewModel.InstallUpdateAsync();

        Assert.Empty(started);
        Assert.Equal(0, pearl.Confirm.Count);
        Assert.StartsWith("The downloaded installer doesn't match the published one", pearl.ViewModel.UpdateNotice, StringComparison.Ordinal);
        Assert.Empty(Directory.Exists(pearl.ViewModel.UpdatesFolder) ? Directory.GetFiles(pearl.ViewModel.UpdatesFolder) : []);
    }

    [Fact]
    public async Task Install_downloads_checks_asks_then_closes_Pearl_and_keeps_only_the_newest_installer()
    {
        await using var pearl = await TestPearl.OpenAsync(settings => settings with { UpdateCheckConsent = true });
        pearl.GitHub.Tag = "v0.9.99-beta.6";
        pearl.ViewModel.IsInstalledCopy = () => true;
        var started = new List<string>();
        pearl.ViewModel.CloseAndRunInstaller = started.Add;
        Directory.CreateDirectory(pearl.ViewModel.UpdatesFolder);
        var older = Path.Combine(pearl.ViewModel.UpdatesFolder, "PearlPhotos-0.9.0-beta.5-setup.exe");
        await File.WriteAllTextAsync(older, "old");
        await pearl.ViewModel.CheckForUpdatesNowAsync();
        Assert.Equal("Install", pearl.ViewModel.UpdateInstallText);

        // Not now: downloaded, checked, not started.
        pearl.Confirm.Answer = false;
        await pearl.ViewModel.InstallUpdateAsync();
        Assert.Empty(started);
        Assert.Equal(("Install Pearl Photos 0.9.99 Beta 6?", "Pearl will close and install the new version. Your library and settings are kept.", "Close and install"),
            (pearl.Confirm.LastTitle, pearl.Confirm.LastMessage, pearl.Confirm.LastConfirm));

        pearl.Confirm.Answer = true;
        await pearl.ViewModel.InstallUpdateAsync();
        var installer = Assert.Single(started);
        Assert.Equal(Path.Combine(pearl.ViewModel.UpdatesFolder, "PearlPhotos-0.9.99-beta.6-setup.exe"), installer);
        Assert.Equal(GitHubForTests.Installer, await File.ReadAllBytesAsync(installer));
        Assert.False(File.Exists(older));
        Assert.Equal([installer], Directory.GetFiles(pearl.ViewModel.UpdatesFolder));
        Assert.Equal("", pearl.ViewModel.UpdateNotice);
    }

    [Fact]
    public async Task The_portable_Pearl_opens_the_release_page_instead_of_downloading()
    {
        await using var pearl = await TestPearl.OpenAsync(settings => settings with { UpdateCheckConsent = true });
        pearl.GitHub.Tag = "v0.9.99-beta.6";
        pearl.ViewModel.IsInstalledCopy = () => false;
        var opened = new List<string>();
        pearl.ViewModel.OpenLink = opened.Add;
        await pearl.ViewModel.CheckForUpdatesNowAsync();
        Assert.Equal("Download", pearl.ViewModel.UpdateInstallText);

        await pearl.ViewModel.InstallUpdateAsync();

        Assert.Equal(["https://github.com/remrem23/pearl-photos-releases/releases/tag/v0.9.99-beta.6"], opened);
        Assert.Single(pearl.GitHub.Requests);
    }

    /// <summary>
    /// The one real request, by hand only (PEARL_REAL_GITHUB_CHECK=&lt;report folder&gt;): GitHub's latest release must be
    /// this build's version ("no newer one"); what was sent, header by header, and what came back go to the report.
    /// </summary>
    [Fact]
    public async Task By_hand_one_real_request_to_GitHub()
    {
        if (Environment.GetEnvironmentVariable("PEARL_REAL_GITHUB_CHECK") is not { Length: > 0 } report)
        {
            return;
        }

        var recorder = new Recorder(new SocketsHttpHandler { UseCookies = false });
        var result = await new UpdateChecker(recorder).CheckAsync(PearlRelease.Version);
        var lines = new List<string> { $"GET {UpdateChecker.LatestReleaseUri}" };
        lines.AddRange(recorder.Sent);
        lines.Add("");
        lines.Add($"Answer: HTTP {recorder.Status}; outcome {result.Outcome}; {result.Detail}");
        // As Beta 4 would: the latest release is newer, its installer is downloaded and checked against its .sha256.
        var asBeta4 = await new UpdateChecker(new SocketsHttpHandler { UseCookies = false }).CheckAsync("0.9.0-beta.4");
        lines.Add($"As 0.9.0-beta.4: outcome {asBeta4.Outcome}; installer {asBeta4.Offer?.SetupName}; SHA-256 file {(asBeta4.Offer?.SetupSha256Url is null ? "none" : "listed")}");
        var download = await new UpdateInstaller(Path.Combine(report, "Updates")).DownloadAsync(asBeta4.Offer!);
        lines.Add($"Download: {download.Outcome}; {download.InstallerPath} ({(download.InstallerPath is null ? 0 : new FileInfo(download.InstallerPath).Length):N0} bytes) {download.Detail}");
        Directory.CreateDirectory(report);
        await File.WriteAllLinesAsync(Path.Combine(report, "real-github-request.txt"), lines);
        Assert.Equal(UpdateCheckOutcome.UpToDate, result.Outcome);
        Assert.Equal(UpdateDownloadOutcome.Ready, download.Outcome);
    }

    private sealed class Recorder(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public List<string> Sent { get; } = [];

        public int Status { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            // The headers as they went, the ones the handler adds included (Host, and Accept-Encoding when it adds one).
            Sent.Add($"Host: {request.RequestUri!.Host}");
            Sent.AddRange(request.Headers.Select(header => $"{header.Key}: {string.Join(", ", header.Value)}"));
            Status = (int)response.StatusCode;
            return response;
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "not there in 10 s");
            await Task.Delay(20);
        }
    }

    /// <summary>A view model of a temporary library and settings, and GitHub as a handler of the test's own.</summary>
    private sealed class TestPearl : IAsyncDisposable
    {
        private TestPearl(LibraryShellViewModel viewModel, AppSettingsService settings, GitHubForTests gitHub, Answers confirm, string library, string settingsFolder)
            => (ViewModel, Settings, GitHub, Confirm, Library, SettingsFolder) = (viewModel, settings, gitHub, confirm, library, settingsFolder);

        public LibraryShellViewModel ViewModel { get; }

        public AppSettingsService Settings { get; }

        public GitHubForTests GitHub { get; }

        public Answers Confirm { get; }

        public string Library { get; }

        private string SettingsFolder { get; }

        public static async Task<TestPearl> OpenAsync(Func<AppSettings, AppSettings>? settings = null)
        {
            var library = (await TestLibraryFactory.CreateInitializedDatabaseAsync()).Root;
            var folder = TestLibraryFactory.CreateTempLibraryPath();
            Directory.CreateDirectory(folder);
            var service = new AppSettingsService(Path.Combine(folder, "settings.json"));
            var initial = AppSettings.CreateDefault() with { OnboardingCompleted = true, LastLibraryPath = library, OpenWithAsked = true };
            await service.SaveAsync(settings?.Invoke(initial) ?? initial);
            var gitHub = new GitHubForTests();
            var confirm = new Answers();
            var viewModel = new LibraryShellViewModel(confirmationService: confirm, appSettingsService: service) { UpdateHttpHandler = gitHub };
            await viewModel.StartAsync(null);
            return new TestPearl(viewModel, service, gitHub, confirm, library, folder);
        }

        public async ValueTask DisposeAsync()
        {
            ViewModel.StopUpdateChecks();
            await ViewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(Library);
            TestLibraryFactory.DeleteTempLibrary(SettingsFolder);
        }
    }

    /// <summary>GitHub's latest release, its installer and SHA-256, served in the test; every request is recorded.</summary>
    internal sealed class GitHubForTests : HttpMessageHandler
    {
        public static readonly byte[] Installer = Encoding.UTF8.GetBytes("pretend installer " + new string('x', 300_000));

        public List<(string Uri, List<string> Headers)> Requests { get; } = [];

        public string Tag { get; set; } = "v0.9.0-beta.5";

        public string? PublishedSha256 { get; set; }

        public bool Offline { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var headers = request.Headers.Select(header => $"{header.Key}: {string.Join(", ", header.Value)}").Order(StringComparer.Ordinal).ToList();
            lock (Requests)
            {
                Requests.Add((request.RequestUri!.ToString(), headers));
            }

            if (Offline)
            {
                throw new HttpRequestException("No such host is known.");
            }

            var uri = request.RequestUri!.ToString();
            var setupName = $"PearlPhotos-{Tag.TrimStart('v')}-setup.exe";
            var download = $"https://github.com/remrem23/pearl-photos-releases/releases/download/{Tag}/";
            if (uri.EndsWith("/releases/latest", StringComparison.Ordinal))
            {
                var json = $$"""
                    {"tag_name": "{{Tag}}", "html_url": "https://github.com/remrem23/pearl-photos-releases/releases/tag/{{Tag}}",
                     "assets": [
                       {"name": "{{setupName}}", "browser_download_url": "{{download}}{{setupName}}"},
                       {"name": "{{setupName}}.sha256", "browser_download_url": "{{download}}{{setupName}}.sha256"},
                       {"name": "PearlPhotos-x-win-x64.zip", "browser_download_url": "{{download}}PearlPhotos-x-win-x64.zip"}]}
                    """;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
            }

            if (uri.EndsWith(".sha256", StringComparison.Ordinal))
            {
                var sha = PublishedSha256 ?? Convert.ToHexString(SHA256.HashData(Installer)).ToLowerInvariant();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{sha}  {setupName}\n") });
            }

            if (uri.EndsWith("-setup.exe", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Installer) });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    internal sealed class Answers : IUserConfirmationService
    {
        public bool Answer { get; set; } = true;

        public int Count { get; private set; }

        public string LastTitle { get; private set; } = "";

        public string LastMessage { get; private set; } = "";

        public string LastConfirm { get; private set; } = "";

        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null)
        {
            Count++;
            (LastTitle, LastMessage, LastConfirm) = (title, message, confirmText);
            return Answer;
        }

        public bool Confirm(string title, string message, string confirmText, string cancelText, ConfirmationKind kind)
            => Confirm(title, message, confirmText, kind);
    }
}
