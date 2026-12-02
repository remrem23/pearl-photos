using System.Text.Json;
using System.Xml.Linq;

namespace PearlPhotos.Tests;

public sealed class ReleaseCandidatePackagingTests
{
    [Fact]
    public void DirectoryBuildProps_uses_the_beta_version()
    {
        var root = FindRepositoryRoot();
        var props = XDocument.Load(Path.Combine(root, "Directory.Build.props"));
        var propertyGroup = props.Root?.Element("PropertyGroup");

        Assert.NotNull(propertyGroup);
        Assert.Equal("0.9.0-beta.14", propertyGroup!.Element("Version")?.Value);
        Assert.Equal("$(Version)", propertyGroup.Element("AssemblyInformationalVersion")?.Value);
        Assert.Equal("Pearl Photos", propertyGroup.Element("Product")?.Value);
        Assert.Equal("Pearl Photos", propertyGroup.Element("Company")?.Value);
        Assert.Contains("2026", propertyGroup.Element("Copyright")?.Value ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void Release_documents_exist_and_state_scope_limits()
    {
        var root = FindRepositoryRoot();
        var docs = Path.Combine(root, "docs");

        foreach (var docName in new[]
        {
            "BETA_RELEASE_NOTES.md",
            "USER_GUIDE.md",
            "KNOWN_LIMITATIONS.md",
            "PRIVACY_SUMMARY.md",
            "TROUBLESHOOTING.md",
            "THIRD_PARTY_NOTICES.md",
            "INTER_FONT_LICENSE.txt",
            "PHOSPHOR_ICONS_LICENSE.txt",
            "MAP_DATA.md",
            "MAPLIBRE_LICENSE.txt",
            "PMTILES_LICENSE.txt",
            "NOTO_FONT_LICENSE.txt",
            "WEBVIEW2_SDK_LICENSE.txt",
        })
        {
            Assert.True(File.Exists(Path.Combine(docs, docName)), docName);
        }

        var userGuide = SourceText.Read(Path.Combine(docs, "USER_GUIDE.md"));
        Assert.Contains("Import from folder", userGuide, StringComparison.Ordinal);
        Assert.Contains("iPhone USB Import", userGuide, StringComparison.Ordinal);
        Assert.Contains("Trash", userGuide, StringComparison.Ordinal);
        Assert.Contains("Backups", userGuide, StringComparison.Ordinal);
        Assert.Contains("Diagnostics", userGuide, StringComparison.Ordinal);

        // T10: what testers read first, in Russian and English: how to start, what is not there yet, how to report.
        var releaseNotes = File.ReadAllText(Path.Combine(docs, "BETA_RELEASE_NOTES.md"));
        foreach (var expected in new[] { "0.9.0 Beta 14", "## По-русски", "## In English", "VIDEO_TS", "GIF", "HEVC", "Экспорт диагностического отчёта", "Export diagnostic report", "%LOCALAPPDATA%\\Pearl Photos\\settings.json", "D:\\Pearl Photos Library", "deleted by hand", "удалить папку программы вручную", "setup.exe", "https://t.me/PearlPhotosBot", "Report a problem", "Send to the developer", "Open logs folder", "Как удалить", "Uninstalling" })
        {
            Assert.Contains(expected, releaseNotes, StringComparison.Ordinal);
        }

        var limitations = SourceText.Read(Path.Combine(docs, "KNOWN_LIMITATIONS.md"));
        foreach (var expected in new[]
        {
            "No cloud sync",
            "No accounts",
            "No telemetry upload",
            "No OCR",
            "No face recognition",
            "No semantic/vector search",
            "No maps",
            "Duplicates finds exact copies only",
        })
        {
            Assert.Contains(expected, limitations, StringComparison.OrdinalIgnoreCase);
        }

        var privacy = SourceText.Read(Path.Combine(docs, "PRIVACY_SUMMARY.md"));
        Assert.Contains("No account required", privacy, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("No cloud sync", privacy, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("No telemetry upload", privacy, StringComparison.OrdinalIgnoreCase);

    }

    [Fact]
    public void Package_release_script_generates_manifest_checksums_zip_and_docs()
    {
        var root = FindRepositoryRoot();
        var scriptPath = Path.Combine(root, "scripts", "package-release.ps1");
        var script = SourceText.Read(scriptPath);

        Assert.Contains("PearlPhotos-$Version-$RuntimeIdentifier", script, StringComparison.Ordinal);
        Assert.Contains("RELEASE_MANIFEST.json", script, StringComparison.Ordinal);
        Assert.Contains("checksums.sha256", script, StringComparison.Ordinal);
        Assert.Contains("Compress-Archive", script, StringComparison.Ordinal);
        Assert.Contains("USER_GUIDE.md", script, StringComparison.Ordinal);
        Assert.Contains("BETA_RELEASE_NOTES.md", script, StringComparison.Ordinal);
        Assert.Contains("\".pdb\"", script, StringComparison.Ordinal);
        Assert.Contains("KNOWN_LIMITATIONS.md", script, StringComparison.Ordinal);
        Assert.Contains("THIRD_PARTY_NOTICES.md", script, StringComparison.Ordinal);
        Assert.Contains("INTER_FONT_LICENSE.txt", script, StringComparison.Ordinal);
        Assert.Contains("PHOSPHOR_ICONS_LICENSE.txt", script, StringComparison.Ordinal);
        // Internal QA papers are not for testers.
        Assert.DoesNotContain("QA_RC1_REPORT.md", script, StringComparison.Ordinal);
        Assert.DoesNotContain("MVP_ACCEPTANCE_CHECKLIST.md", script, StringComparison.Ordinal);
        Assert.Contains("PublishSingleFile=false", script, StringComparison.Ordinal);
        Assert.Contains("PublishTrimmed=false", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Package_release_script_manifest_feature_flags_keep_post_mvp_features_disabled()
    {
        var root = FindRepositoryRoot();
        var script = SourceText.Read(Path.Combine(root, "scripts", "package-release.ps1"));

        foreach (var disabledFlag in new[]
        {
            "cloud_sync = $false",
            "accounts = $false",
            "telemetry_upload = $false",
            "face_recognition = $false",
            "ocr = $false",
            "semantic_search = $false",
        })
        {
            Assert.Contains(disabledFlag, script, StringComparison.Ordinal);
        }

        foreach (var enabledFlag in new[]
        {
            "folder_import = $true",
            "iphone_import = $true",
            "live_photo_pairing = $true",
            "viewer = $true",
            "search_filters = $true",
            "trash = $true",
            "diagnostics = $true",
            "backup_basics = $true",
        })
        {
            Assert.Contains(enabledFlag, script, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Smoke_release_and_installer_scripts_are_present_and_non_networked()
    {
        var root = FindRepositoryRoot();
        var smokeRelease = SourceText.Read(Path.Combine(root, "scripts", "smoke-release.ps1"));
        var packageInstaller = SourceText.Read(Path.Combine(root, "scripts", "package-installer.ps1"));
        var verifyRelease = SourceText.Read(Path.Combine(root, "scripts", "verify-release.ps1"));
        var installerReadme = SourceText.Read(Path.Combine(root, "installer", "README.md"));

        Assert.Contains("package-release.ps1", smokeRelease, StringComparison.Ordinal);
        Assert.DoesNotContain("--detect-iphones", smokeRelease, StringComparison.Ordinal);
        Assert.DoesNotContain("--scan-iphone", smokeRelease, StringComparison.Ordinal);
        Assert.DoesNotContain("--import-iphone", smokeRelease, StringComparison.Ordinal);
        Assert.Contains("hardware-neutral", smokeRelease, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Installer tool not found; portable package is available.", packageInstaller, StringComparison.Ordinal);
        Assert.Contains("RELEASE_MANIFEST.json", verifyRelease, StringComparison.Ordinal);
        Assert.Contains("checksums.sha256", verifyRelease, StringComparison.Ordinal);
        Assert.Contains("release-version.ps1", verifyRelease, StringComparison.Ordinal);
        Assert.Contains("$releaseName.zip.sha256", verifyRelease, StringComparison.Ordinal);
        // T111: the installer is how testers start; the zip stays as the portable copy.
        Assert.Contains("Inno Setup 7.1.1", installerReadme, StringComparison.Ordinal);
        Assert.Contains("PrivilegesRequired=lowest", installerReadme, StringComparison.Ordinal);
        var iss = File.ReadAllText(Path.Combine(root, "installer", "PearlPhotos.iss"));
        Assert.Contains("SetupArchitecture=x64", iss, StringComparison.Ordinal);
        Assert.Contains("PrivilegesRequired=lowest", iss, StringComparison.Ordinal);
        Assert.Contains("--open-photos-with-pearl", iss, StringComparison.Ordinal);
        Assert.Contains("--remove-open-with", iss, StringComparison.Ordinal);
        Assert.Contains("skipifsilent", iss, StringComparison.Ordinal);
        Assert.DoesNotContain("Invoke-WebRequest", smokeRelease, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Invoke-WebRequest", packageInstaller, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Invoke-WebRequest", verifyRelease, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Release_manifest_shape_documented_in_script_is_json_compatible()
    {
        var manifest = new
        {
            app_name = "Pearl Photos",
            version = "0.9.0-beta.1",
            build_configuration = "Release",
            runtime_identifier = "win-x64",
            self_contained = true,
            commit_hash = "test",
            build_time_utc = DateTime.UtcNow.ToString("o"),
            desktop_exe_relative_path = "Desktop/PearlPhotos.Desktop.exe",
            cli_exe_relative_path = "Cli/PearlPhotos.App.exe",
            docs_included = new[] { "USER_GUIDE.md" },
            feature_flags = new
            {
                folder_import = true,
                iphone_import = true,
                cloud_sync = false,
                accounts = false,
                telemetry_upload = false,
                face_recognition = false,
                ocr = false,
                semantic_search = false,
            },
            known_limitations_file = "Docs/KNOWN_LIMITATIONS.md",
            checksum_file = "checksums.sha256",
        };

        var json = JsonSerializer.Serialize(manifest);
        using var document = JsonDocument.Parse(json);
        Assert.Equal("Pearl Photos", document.RootElement.GetProperty("app_name").GetString());
        Assert.False(document.RootElement.GetProperty("feature_flags").GetProperty("cloud_sync").GetBoolean());
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Directory.Build.props"))
                && Directory.Exists(Path.Combine(directory.FullName, "docs"))
                && Directory.Exists(Path.Combine(directory.FullName, "scripts")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root from test output directory.");
    }
}
