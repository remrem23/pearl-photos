param(
    [string] $ReleaseRoot = "",
    [string] $ZipPath = "",
    [string] $ZipChecksumPath = ""
)

$ErrorActionPreference = "Stop"

function Resolve-RepoRoot {
    $scriptRoot = Split-Path -Parent $PSCommandPath
    return (Resolve-Path (Join-Path $scriptRoot "..")).Path
}

function Assert-FileExists {
    param(
        [Parameter(Mandatory = $true)]
        [string] $Path,
        [Parameter(Mandatory = $true)]
        [string] $Label
    )

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "$Label is missing: $Path"
    }
}

function Assert-DirectoryExists {
    param(
        [Parameter(Mandatory = $true)]
        [string] $Path,
        [Parameter(Mandatory = $true)]
        [string] $Label
    )

    if (-not (Test-Path -LiteralPath $Path -PathType Container)) {
        throw "$Label is missing: $Path"
    }
}

function Get-ExpectedHashAndName {
    param(
        [Parameter(Mandatory = $true)]
        [string] $Line,
        [Parameter(Mandatory = $true)]
        [string] $SourcePath
    )

    if ($Line -notmatch '^([0-9a-fA-F]{64})\s+(.+)$') {
        throw "Invalid checksum line in ${SourcePath}: $Line"
    }

    return @{
        Hash = $matches[1].ToLowerInvariant()
        Name = $matches[2]
    }
}

$repoRoot = Resolve-RepoRoot
. (Join-Path $PSScriptRoot "release-version.ps1")
$expectedVersion = Get-PearlVersion -RepoRoot $repoRoot
$releaseName = Get-PearlReleaseName -RepoRoot $repoRoot
if ([string]::IsNullOrWhiteSpace($ReleaseRoot)) {
    $ReleaseRoot = Join-Path $repoRoot "artifacts\$releaseName"
}
if ([string]::IsNullOrWhiteSpace($ZipPath)) {
    $ZipPath = Join-Path $repoRoot "artifacts\$releaseName.zip"
}
if ([string]::IsNullOrWhiteSpace($ZipChecksumPath)) {
    $ZipChecksumPath = Join-Path $repoRoot "artifacts\$releaseName.zip.sha256"
}

$ReleaseRoot = (Resolve-Path $ReleaseRoot).Path
Assert-DirectoryExists -Path $ReleaseRoot -Label "Release package folder"

$requiredFiles = @(
    "Desktop\PearlPhotos.Desktop.exe",
    "Cli\PearlPhotos.App.exe",
    "README_FIRST.md",
    "RELEASE_MANIFEST.json",
    "checksums.sha256",
    "Docs\USER_GUIDE.md",
    "Docs\KNOWN_LIMITATIONS.md",
    "Docs\PRIVACY_SUMMARY.md",
    "Docs\TROUBLESHOOTING.md",
    "Docs\THIRD_PARTY_NOTICES.md",
    "Docs\INTER_FONT_LICENSE.txt",
    "Docs\PHOSPHOR_ICONS_LICENSE.txt",
    "Docs\MAP_DATA.md",
    "Docs\MAPLIBRE_LICENSE.txt",
    "Docs\PMTILES_LICENSE.txt",
    "Docs\NOTO_FONT_LICENSE.txt",
    "Docs\WEBVIEW2_SDK_LICENSE.txt",
    "Docs\RETINAFACE_LICENSE.txt",
    "Docs\SFACE_LICENSE.txt",
    # T205: People's face models and the ONNX Runtime beside the exe
    "Desktop\Models\Faces\retinaface_mv2.onnx",
    "Desktop\Models\Faces\face_recognition_sface_2021dec.onnx",
    "Desktop\onnxruntime.dll",
    # T199: the Places map beside the exe
    "Desktop\Places\index.html",
    "Desktop\Places\world-z7.pmtiles"
)

foreach ($relativePath in $requiredFiles) {
    Assert-FileExists -Path (Join-Path $ReleaseRoot $relativePath) -Label $relativePath
}

$manifestPath = Join-Path $ReleaseRoot "RELEASE_MANIFEST.json"
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
if ($manifest.version -ne $expectedVersion) {
    throw "Unexpected manifest version: $($manifest.version)"
}
if (-not $manifest.self_contained) {
    throw "Manifest does not mark the package self-contained."
}
if ($manifest.desktop_exe_relative_path -ne "Desktop/PearlPhotos.Desktop.exe") {
    throw "Unexpected desktop exe path in manifest: $($manifest.desktop_exe_relative_path)"
}
if ($manifest.cli_exe_relative_path -ne "Cli/PearlPhotos.App.exe") {
    throw "Unexpected CLI exe path in manifest: $($manifest.cli_exe_relative_path)"
}

$enabledFlags = @(
    "folder_import",
    "iphone_import",
    "live_photo_pairing",
    "viewer",
    "search_filters",
    "trash",
    "diagnostics",
    "backup_basics"
)
foreach ($flag in $enabledFlags) {
    if (-not $manifest.feature_flags.$flag) {
        throw "Expected feature flag to be enabled: $flag"
    }
}

$disabledFlags = @(
    "cloud_sync",
    "accounts",
    "telemetry_upload",
    "face_recognition",
    "ocr",
    "semantic_search"
)
foreach ($flag in $disabledFlags) {
    if ($manifest.feature_flags.$flag) {
        throw "Expected feature flag to be disabled: $flag"
    }
}

$checksumPath = Join-Path $ReleaseRoot "checksums.sha256"
$checksumLines = Get-Content -LiteralPath $checksumPath | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
if ($checksumLines.Count -lt 10) {
    throw "Checksum file appears too small: $checksumPath"
}

$checkedCount = 0
foreach ($line in $checksumLines) {
    $entry = Get-ExpectedHashAndName -Line $line -SourcePath $checksumPath
    $filePath = Join-Path $ReleaseRoot ($entry.Name -replace '/', [System.IO.Path]::DirectorySeparatorChar)
    Assert-FileExists -Path $filePath -Label "Checksum entry"
    $actual = (Get-FileHash -LiteralPath $filePath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $entry.Hash) {
        throw "Checksum mismatch for $($entry.Name): expected $($entry.Hash), actual $actual"
    }

    $checkedCount++
}

Assert-FileExists -Path $ZipPath -Label "Release zip"
Assert-FileExists -Path $ZipChecksumPath -Label "Release zip checksum"
$zipLine = (Get-Content -LiteralPath $ZipChecksumPath | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)
$zipEntry = Get-ExpectedHashAndName -Line $zipLine -SourcePath $ZipChecksumPath
$zipActual = (Get-FileHash -LiteralPath $ZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
if ($zipActual -ne $zipEntry.Hash) {
    throw "Zip checksum mismatch: expected $($zipEntry.Hash), actual $zipActual"
}

Write-Host "Release verification passed."
Write-Host "  Package: $ReleaseRoot"
Write-Host "  Version: $($manifest.version)"
Write-Host "  Commit:  $($manifest.commit_hash)"
Write-Host "  Files checked: $checkedCount"
Write-Host "  Zip: $ZipPath"
