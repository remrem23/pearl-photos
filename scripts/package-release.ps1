param(
    [string] $Configuration = "Release",
    [string] $RuntimeIdentifier = "win-x64"
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

function Resolve-DotNetCli {
    $candidates = @()

    if ($env:DOTNET_ROOT) {
        $candidates += Join-Path $env:DOTNET_ROOT "dotnet.exe"
    }

    if ($env:USERPROFILE) {
        $candidates += Join-Path $env:USERPROFILE ".dotnet\dotnet.exe"
    }

    $pathDotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($pathDotnet) {
        $candidates += $pathDotnet.Source
    }

    foreach ($candidate in $candidates | Select-Object -Unique) {
        if (-not (Test-Path $candidate)) {
            continue
        }

        $sdks = & $candidate --list-sdks 2>$null
        if ($LASTEXITCODE -eq 0 -and $sdks) {
            return $candidate
        }
    }

    Write-Error "The dotnet SDK was not found. Install the .NET SDK before packaging Pearl Photos."
    exit 1
}

function Remove-ArtifactPath {
    param(
        [Parameter(Mandatory = $true)]
        [string] $RepoRoot,
        [Parameter(Mandatory = $true)]
        [string] $Path
    )

    if (-not (Test-Path $Path)) {
        return
    }

    $resolvedRepoRoot = [System.IO.Path]::GetFullPath($RepoRoot)
    $resolvedArtifactsRoot = [System.IO.Path]::GetFullPath((Join-Path $resolvedRepoRoot "artifacts"))
    $resolvedPath = [System.IO.Path]::GetFullPath($Path)

    if (-not $resolvedPath.StartsWith($resolvedArtifactsRoot, [StringComparison]::OrdinalIgnoreCase)) {
        Write-Error "Refusing to remove release output outside the repository artifacts folder: $resolvedPath"
        exit 1
    }

    Remove-Item -LiteralPath $resolvedPath -Recurse -Force
}

function Remove-DesktopGeneratedBuildFiles {
    param(
        [Parameter(Mandatory = $true)]
        [string] $RepoRoot,
        [Parameter(Mandatory = $true)]
        [string] $DesktopProject
    )

    $resolvedRepoRoot = [System.IO.Path]::GetFullPath($RepoRoot)
    $desktopDirectory = Split-Path -Parent $DesktopProject
    $resolvedDesktopDirectory = [System.IO.Path]::GetFullPath($desktopDirectory)

    if (-not $resolvedDesktopDirectory.StartsWith($resolvedRepoRoot, [StringComparison]::OrdinalIgnoreCase)) {
        Write-Error "Refusing to clean Desktop build files outside the repository: $resolvedDesktopDirectory"
        exit 1
    }

    foreach ($generatedDirectoryName in @("bin", "obj")) {
        $generatedDirectory = Join-Path $resolvedDesktopDirectory $generatedDirectoryName
        if (Test-Path $generatedDirectory) {
            $resolvedGeneratedDirectory = [System.IO.Path]::GetFullPath($generatedDirectory)
            if (-not $resolvedGeneratedDirectory.StartsWith($resolvedDesktopDirectory, [StringComparison]::OrdinalIgnoreCase)) {
                Write-Error "Refusing to remove generated directory outside Desktop project: $resolvedGeneratedDirectory"
                exit 1
            }

            Remove-Item -LiteralPath $resolvedGeneratedDirectory -Recurse -Force
        }
    }

    Get-ChildItem -Path $resolvedDesktopDirectory -Filter "*_wpftmp.*" -File -Force |
        ForEach-Object {
            $resolvedTempFile = [System.IO.Path]::GetFullPath($_.FullName)
            if (-not $resolvedTempFile.StartsWith($resolvedDesktopDirectory, [StringComparison]::OrdinalIgnoreCase)) {
                Write-Error "Refusing to remove generated WPF temp file outside Desktop project: $resolvedTempFile"
                exit 1
            }

            Remove-Item -LiteralPath $resolvedTempFile -Force
        }
}

function Get-GitCommitHash {
    param([Parameter(Mandatory = $true)][string] $RepoRoot)

    $commit = & git -C $RepoRoot rev-parse --short HEAD 2>$null
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($commit)) {
        return "unknown"
    }

    return $commit.Trim()
}

function Copy-ReleaseDocs {
    param(
        [Parameter(Mandatory = $true)]
        [string] $RepoRoot,
        [Parameter(Mandatory = $true)]
        [string] $DocsOutput
    )

    $requiredDocs = @(
        "USER_GUIDE.md",
        "KNOWN_LIMITATIONS.md",
        "PRIVACY_SUMMARY.md",
        "TROUBLESHOOTING.md",
        "THIRD_PARTY_NOTICES.md",
        "INTER_FONT_LICENSE.txt",
        "PHOSPHOR_ICONS_LICENSE.txt",
        # T199: the Places map (its data and the software of its page).
        "MAP_DATA.md",
        "MAPLIBRE_LICENSE.txt",
        "PMTILES_LICENSE.txt",
        "NOTO_FONT_LICENSE.txt",
        "WEBVIEW2_SDK_LICENSE.txt",
        # T205: the face models of People.
        "RETINAFACE_LICENSE.txt",
        "SFACE_LICENSE.txt"
    )

    New-Item -ItemType Directory -Path $DocsOutput -Force | Out-Null
    foreach ($docName in $requiredDocs) {
        $source = Join-Path $RepoRoot "docs\$docName"
        if (-not (Test-Path $source -PathType Leaf)) {
            Write-Error "Required release document is missing: $source"
            exit 1
        }

        Copy-Item -LiteralPath $source -Destination (Join-Path $DocsOutput $docName) -Force
    }

    return $requiredDocs
}

function Write-ReadmeFirst {
    param(
        [Parameter(Mandatory = $true)]
        [string] $RepoRoot,
        [Parameter(Mandatory = $true)]
        [string] $Path
    )

    # T10: the beta release notes (Russian and English) are the first thing a tester opens.
    $source = Join-Path $RepoRoot "docs\BETA_RELEASE_NOTES.md"
    if (-not (Test-Path $source -PathType Leaf)) {
        Write-Error "Beta release notes are missing: $source"
        exit 1
    }

    Copy-Item -LiteralPath $source -Destination $Path -Force
}
function Write-ReleaseManifest {
    param(
        [Parameter(Mandatory = $true)]
        [string] $Path,
        [Parameter(Mandatory = $true)]
        [string] $Version,
        [Parameter(Mandatory = $true)]
        [string] $CommitHash,
        [Parameter(Mandatory = $true)]
        [string[]] $DocsIncluded,
        [Parameter(Mandatory = $true)]
        [string] $Configuration,
        [Parameter(Mandatory = $true)]
        [string] $RuntimeIdentifier
    )

    $manifest = [ordered]@{
        app_name = "Pearl Photos"
        version = $Version
        channel = $Channel
        build_configuration = $Configuration
        runtime_identifier = $RuntimeIdentifier
        self_contained = $true
        commit_hash = $CommitHash
        build_time_utc = [DateTime]::UtcNow.ToString("o")
        desktop_exe_relative_path = "Desktop/PearlPhotos.Desktop.exe"
        cli_exe_relative_path = "Cli/PearlPhotos.App.exe"
        docs_included = $DocsIncluded
        feature_flags = [ordered]@{
            folder_import = $true
            iphone_import = $true
            live_photo_pairing = $true
            viewer = $true
            search_filters = $true
            trash = $true
            diagnostics = $true
            backup_basics = $true
            cloud_sync = $false
            accounts = $false
            telemetry_upload = $false
            face_recognition = $false
            ocr = $false
            semantic_search = $false
        }
        known_limitations_file = "Docs/KNOWN_LIMITATIONS.md"
        checksum_file = "checksums.sha256"
    }

    $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $Path -Encoding UTF8
}

function Write-Checksums {
    param(
        [Parameter(Mandatory = $true)]
        [string] $ReleaseRoot,
        [Parameter(Mandatory = $true)]
        [string] $ChecksumPath
    )

    $resolvedReleaseRoot = [System.IO.Path]::GetFullPath($ReleaseRoot)
    $lines = Get-ChildItem -LiteralPath $ReleaseRoot -File -Recurse |
        Where-Object { $_.Name -ne "checksums.sha256" } |
        Sort-Object FullName |
        ForEach-Object {
            $resolvedFile = [System.IO.Path]::GetFullPath($_.FullName)
            if (-not $resolvedFile.StartsWith($resolvedReleaseRoot, [StringComparison]::OrdinalIgnoreCase)) {
                Write-Error "Refusing to checksum file outside release root: $resolvedFile"
                exit 1
            }

            $relative = $resolvedFile.Substring($resolvedReleaseRoot.Length).TrimStart('\', '/').Replace('\', '/')
            $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            "$hash  $relative"
        }

    Set-Content -LiteralPath $ChecksumPath -Value $lines -Encoding ASCII
}

function Write-ZipChecksum {
    param(
        [Parameter(Mandatory = $true)]
        [string] $ZipPath,
        [Parameter(Mandatory = $true)]
        [string] $ChecksumPath
    )

    $hash = (Get-FileHash -LiteralPath $ZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $name = Split-Path -Leaf $ZipPath
    Set-Content -LiteralPath $ChecksumPath -Value "$hash  $name" -Encoding ASCII
}

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$DesktopProject = Join-Path $RepoRoot "src\PearlPhotos.Desktop\PearlPhotos.Desktop.csproj"
$CliProject = Join-Path $RepoRoot "src\PearlPhotos.App\PearlPhotos.App.csproj"
. (Join-Path $PSScriptRoot "release-version.ps1")
$Version = Get-PearlVersion -RepoRoot $RepoRoot
$CommitHash = Get-GitCommitHash -RepoRoot $RepoRoot

# T10: the name says the version, for example PearlPhotos-0.9.0-beta.1-win-x64.zip.
$ReleaseName = "PearlPhotos-$Version-$RuntimeIdentifier"
$Channel = if ($Version -match "-beta\.") { "Beta" } elseif ($Version -match "-rc\.") { "Release Candidate" } else { "Release" }
$ArtifactRoot = Join-Path $RepoRoot "artifacts\$ReleaseName"
$ZipPath = Join-Path $RepoRoot "artifacts\$ReleaseName.zip"
$ZipChecksumPath = "$ZipPath.sha256"
$DesktopOutput = Join-Path $ArtifactRoot "Desktop"
$CliOutput = Join-Path $ArtifactRoot "Cli"
$DocsOutput = Join-Path $ArtifactRoot "Docs"

if (-not (Test-Path $DesktopProject -PathType Leaf)) {
    Write-Error "Desktop project not found: $DesktopProject"
    exit 1
}

if (-not (Test-Path $CliProject -PathType Leaf)) {
    Write-Error "CLI project not found: $CliProject"
    exit 1
}

$DotNet = Resolve-DotNetCli

Write-Host "Packaging Pearl Photos $Version ($Channel, $RuntimeIdentifier)"
& $DotNet --version
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Remove-ArtifactPath -RepoRoot $RepoRoot -Path $ArtifactRoot
Remove-ArtifactPath -RepoRoot $RepoRoot -Path $ZipPath
Remove-ArtifactPath -RepoRoot $RepoRoot -Path $ZipChecksumPath
New-Item -ItemType Directory -Path $DesktopOutput -Force | Out-Null
New-Item -ItemType Directory -Path $CliOutput -Force | Out-Null

Write-Host "Publishing Desktop to $DesktopOutput"
Remove-DesktopGeneratedBuildFiles -RepoRoot $RepoRoot -DesktopProject $DesktopProject
& $DotNet restore $DesktopProject -r $RuntimeIdentifier
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& $DotNet build $DesktopProject -c $Configuration -r $RuntimeIdentifier --self-contained true -p:PublishSingleFile=false -p:PublishTrimmed=false -p:PearlReleasePackage=true --no-restore --no-incremental -m:1
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& $DotNet publish $DesktopProject -c $Configuration -r $RuntimeIdentifier --self-contained true -p:PublishSingleFile=false -p:PublishTrimmed=false -p:PearlReleasePackage=true --no-build -o $DesktopOutput
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "Publishing CLI to $CliOutput"
& $DotNet publish $CliProject -c $Configuration -r $RuntimeIdentifier --self-contained true -p:PublishSingleFile=false -p:PublishTrimmed=false -p:PearlReleasePackage=true -o $CliOutput
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$DesktopExe = Join-Path $DesktopOutput "PearlPhotos.Desktop.exe"
$CliExe = Join-Path $CliOutput "PearlPhotos.App.exe"
if (-not (Test-Path $DesktopExe -PathType Leaf)) {
    Write-Error "Release package failed: missing Desktop executable at $DesktopExe"
    exit 1
}

if (-not (Test-Path $CliExe -PathType Leaf)) {
    Write-Error "Release package failed: missing CLI executable at $CliExe"
    exit 1
}

# Debugging symbols and XML API docs are for developers only (T10: a smaller zip).
# Filtered by extension, not -Include: Windows PowerShell 5.1 ignores -Include with -LiteralPath and took every file.
Get-ChildItem -LiteralPath $DesktopOutput, $CliOutput -File -Recurse |
    Where-Object { $_.Extension -in ".pdb", ".xml" } |
    ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force }

$DocsIncluded = Copy-ReleaseDocs -RepoRoot $RepoRoot -DocsOutput $DocsOutput
Write-ReadmeFirst -RepoRoot $RepoRoot -Path (Join-Path $ArtifactRoot "README_FIRST.md")
Write-ReleaseManifest -Path (Join-Path $ArtifactRoot "RELEASE_MANIFEST.json") -Version $Version -CommitHash $CommitHash -DocsIncluded $DocsIncluded -Configuration $Configuration -RuntimeIdentifier $RuntimeIdentifier
Write-Checksums -ReleaseRoot $ArtifactRoot -ChecksumPath (Join-Path $ArtifactRoot "checksums.sha256")

Write-Host "Creating portable zip $ZipPath"
Compress-Archive -Path (Join-Path $ArtifactRoot "*") -DestinationPath $ZipPath -CompressionLevel Optimal -Force
Write-ZipChecksum -ZipPath $ZipPath -ChecksumPath $ZipChecksumPath

Write-Host "Release package created:"
Write-Host "  Folder: $ArtifactRoot"
Write-Host "  Zip:    $ZipPath"
Write-Host "  Zip checksum: $ZipChecksumPath"
