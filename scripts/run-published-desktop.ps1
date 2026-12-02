param(
    [string] $LibraryPath
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$DesktopExe = Join-Path $RepoRoot "artifacts\PearlPhotos-dev-win-x64\Desktop\PearlPhotos.Desktop.exe"

if (-not (Test-Path $DesktopExe -PathType Leaf)) {
    Write-Error "Published Desktop executable was not found. Run scripts\publish-dev.ps1 first."
    exit 1
}

if ([string]::IsNullOrWhiteSpace($LibraryPath)) {
    $LibraryPath = Join-Path ([System.IO.Path]::GetTempPath()) ("PearlPhotosPublishedDesktop-" + [Guid]::NewGuid().ToString("N"))
}

Write-Host "Launching Pearl Photos Desktop with library: $LibraryPath"
& $DesktopExe --library $LibraryPath
exit $LASTEXITCODE
