param([switch] $TestNoRegister)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

# T111: builds PearlPhotos-<version>-setup.exe with Inno Setup 7 from the package folder that the zip was made from
# (run scripts\package-release.ps1 first). -TestNoRegister builds a copy whose last-page "Open photos with Pearl
# Photos" does nothing, for checking the wizard on a developer's computer.

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$InstallerScript = Join-Path $RepoRoot "installer\PearlPhotos.iss"
. (Join-Path $PSScriptRoot "release-version.ps1")
$Version = Get-PearlVersion -RepoRoot $RepoRoot
$ReleaseName = Get-PearlReleaseName -RepoRoot $RepoRoot
$ReleaseRoot = Join-Path $RepoRoot "artifacts\$ReleaseName"
$ReleaseZip = Join-Path $RepoRoot "artifacts\$ReleaseName.zip"
$OutputDir = Join-Path $RepoRoot "artifacts"

if (-not (Test-Path $ReleaseZip -PathType Leaf) -or -not (Test-Path (Join-Path $ReleaseRoot "Desktop\PearlPhotos.Desktop.exe") -PathType Leaf)) {
    Write-Host "Portable release zip was not found. Run scripts\package-release.ps1 first."
    exit 0
}

# Inno Setup 7 installed for the current user (installer\README.md), or on PATH, or for all users.
$candidates = @(
    (Get-Command "ISCC.exe" -ErrorAction SilentlyContinue | ForEach-Object { $_.Source }),
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 7\ISCC.exe"),
    (Join-Path ${env:ProgramFiles} "Inno Setup 7\ISCC.exe"),
    (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 7\ISCC.exe")
) | Where-Object { $_ -and (Test-Path $_ -PathType Leaf) }
$iscc = @($candidates) | Select-Object -First 1
if (-not $iscc) {
    Write-Host "Installer tool not found; portable package is available."
    Write-Host "Primary package: $ReleaseZip"
    exit 0
}

if (-not (Test-Path $InstallerScript -PathType Leaf)) {
    Write-Host "Installer script not found; portable package is available."
    Write-Host "Primary package: $ReleaseZip"
    exit 0
}

$arguments = @("/Q", "/DAppVersion=$Version", "/DSourceDir=$ReleaseRoot", "/DOutputDir=$OutputDir")
if ($TestNoRegister) {
    $arguments += "/DTestNoRegister"
    $arguments += "/FPearlPhotos-$Version-setup-test"
}

Write-Host "Building the installer with Inno Setup ($iscc): $InstallerScript"
& $iscc @arguments $InstallerScript
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$setupName = if ($TestNoRegister) { "PearlPhotos-$Version-setup-test.exe" } else { "PearlPhotos-$Version-setup.exe" }
$setup = Join-Path $OutputDir $setupName
$hash = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath "$setup.sha256" -Value "$hash  $setupName" -Encoding ASCII
Write-Host "Installer: $setup"
Write-Host "Installer checksum: $setup.sha256"
