param(
    [string] $OutputDirectory = "",
    # Full-size JPEGs made from tools/design-capture samples (4032 x 3024), in a temporary library.
    [int] $Photos = 2400,
    [string] $Window = "1920x1200",
    # Reuse a work folder made by an earlier run (-Keep), e.g. to compare two builds on the same library.
    [string] $WorkFolder = "",
    [switch] $Keep,
    # Also records the window at real speed (ffmpeg on PATH): notches, a fast series, a slow and a fast scrubber drag.
    [switch] $Video,
    # Only makes the library (and keeps its work folder), to measure later with -WorkFolder.
    [switch] $PrepareOnly,
    [switch] $NoBuild
)

# Wheel animation benchmark: real wheel notches (single, slow series, fast series; down and up) over a library of real
# full-size photos, cold (thumbnails not in memory yet) and warm, with every frame recorded and attributed (rows
# realized, thumbnails, layout and render, other UI work, GC). Temporary settings and a temporary library only.

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $RepoRoot "artifacts/wheel-benchmark"
}

if (-not $NoBuild) {
    & dotnet build (Join-Path $RepoRoot "src/PearlPhotos.Desktop/PearlPhotos.Desktop.csproj") -c Debug -m:1 --disable-build-servers | Out-Null
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

. (Join-Path $PSScriptRoot "build-output.ps1")
$DesktopExe = Get-PearlDesktopExe
$Temp = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
if ($WorkFolder) {
    $Work = [System.IO.Path]::GetFullPath($WorkFolder)
    if (-not $Work.StartsWith($Temp, [StringComparison]::OrdinalIgnoreCase) -or -not (Test-Path -LiteralPath (Join-Path $Work ".pearl-wheel-benchmark"))) {
        throw "Not a wheel benchmark work folder: $Work"
    }
} else {
    $Work = Join-Path $Temp ("pearl-wheel-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Force -Path $Work | Out-Null
    Set-Content -LiteralPath (Join-Path $Work ".pearl-wheel-benchmark") -Value "Pearl Photos wheel benchmark (temporary)"
}

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$env:PEARL_PHOTOS_SETTINGS_PATH = Join-Path $Work "settings.json"
$Library = Join-Path $Work "Library"

function Invoke-Desktop([string[]] $arguments) {
    # Start-Process joins arguments with spaces: quote paths (the repository folder may contain spaces).
    $process = Start-Process -FilePath $DesktopExe -ArgumentList $arguments -PassThru -Wait -NoNewWindow
    if ($process.ExitCode -ne 0) {
        $crashes = Join-Path $Library "Logs/DesktopCrashes"
        if (Test-Path -LiteralPath $crashes) {
            Get-ChildItem -LiteralPath $crashes -Filter *.log | Sort-Object LastWriteTime | ForEach-Object { Get-Content -LiteralPath $_.FullName | Write-Host }
        }
        throw "Pearl Photos exited with $($process.ExitCode)"
    }
}

if (-not (Test-Path -LiteralPath (Join-Path $Work "prepared"))) {
    $samples = Join-Path $RepoRoot "tools/design-capture"
    Invoke-Desktop @("--wheel-benchmark", "--wheel-benchmark-prepare", "`"$samples`"", "$Photos", "--library", "`"$Library`"")
    Set-Content -LiteralPath (Join-Path $Work "prepared") -Value $Photos
}

if ($PrepareOnly) {
    Write-Host "Wheel benchmark library prepared: $Work"
    exit 0
}

$report = Join-Path $OutputDirectory "wheel.md"
$arguments = @("--wheel-benchmark", "--library", "`"$Library`"", "--wheel-benchmark-window", $Window, "--performance-report", "`"$report`"")
if ($Video) {
    $ffmpeg = (Get-Command ffmpeg -ErrorAction Stop).Source
    $arguments += @("--wheel-benchmark-video", "`"$ffmpeg`"", "`"$(Join-Path $OutputDirectory 'wheel-and-scrubber.mp4')`"")
}
Invoke-Desktop $arguments

if ($Keep) {
    Write-Host "Work folder kept: $Work"
} else {
    Remove-Item -LiteralPath $Work -Recurse -Force -ErrorAction SilentlyContinue
}
Write-Host "Wheel benchmark written to $report"
