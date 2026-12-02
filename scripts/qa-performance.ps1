param(
    [string] $OutputDirectory = "",
    [int[]] $CatalogSizes = @(1000, 10000, 50000, 100000),
    [int[]] $DesktopSizes = @(10000),
    [int] $LongSessionMinutes = 0,
    # Size of the library's album (spread over the whole library, at most half of it): the catalog benchmark reads
    # pages deep into it and the Desktop run opens it, scrolls to its end, selects, removes from the album and undoes.
    [int] $AlbumSize = 5000,
    [switch] $NoBuild
)

# Performance QA on synthetic libraries in a temporary folder:
#  1. catalog benchmark (the queries behind the grid, timeline, details, viewer, search, Favorites, albums, Trash)
#     on 1k / 10k / 50k / 100k catalog rows;
#  2. the real Desktop app driven by --performance-run (startup, first viewport, scrolling, timeline jumps,
#     selection, Viewer next x20, search, page navigation, a large album, memory; optional long session).
# Synthetic catalogs carry small generated thumbnails and no originals. On a CI virtual machine the numbers are a
# regression signal only; user-perceived smoothness is accepted on a real PC with a real library.

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $RepoRoot "artifacts/performance"
}

if (-not $NoBuild) {
    & dotnet build (Join-Path $RepoRoot "src/PearlPhotos.App/PearlPhotos.App.csproj") -c Debug -m:1 --disable-build-servers | Out-Null
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & dotnet build (Join-Path $RepoRoot "src/PearlPhotos.Desktop/PearlPhotos.Desktop.csproj") -c Debug -m:1 --disable-build-servers | Out-Null
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

. (Join-Path $PSScriptRoot "build-output.ps1")
$AppDll = Get-PearlAppDll
$DesktopExe = Get-PearlDesktopExe
$Work = Join-Path ([System.IO.Path]::GetTempPath()) ("pearl-performance-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $Work, $OutputDirectory | Out-Null
$env:PEARL_PHOTOS_SETTINGS_PATH = Join-Path $Work "settings.json"

$summary = [System.Collections.Generic.List[string]]::new()
$summary.Add("# Pearl Photos performance QA")
$summary.Add("")
$summary.Add("Synthetic libraries (generated catalog rows and small thumbnails, no originals). Not a real-library validation.")
$summary.Add("")

$cpu = (Get-CimInstance Win32_Processor -ErrorAction SilentlyContinue | Select-Object -First 1).Name
$ram = [Math]::Round(((Get-CimInstance Win32_ComputerSystem -ErrorAction SilentlyContinue).TotalPhysicalMemory) / 1GB, 1)
$gpu = (Get-CimInstance Win32_VideoController -ErrorAction SilentlyContinue | Select-Object -First 1).Name
$os = (Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue).Caption
$summary.Add("- Machine: $cpu; RAM $ram GB; GPU $gpu; $os")
$summary.Add("")

function New-Library([int] $count) {
    $path = Join-Path $Work "lib$count"
    if (-not (Test-Path -LiteralPath $path)) {
        $albumSize = [Math]::Min($AlbumSize, [int][Math]::Floor($count / 2))
        $output = & dotnet $AppDll --create-synthetic-library $path $count --realistic --album-size $albumSize --album-spread 2>&1
        if ($LASTEXITCODE -ne 0) { $output | Write-Host; throw "Synthetic library $count failed" }
    }
    return $path
}

foreach ($count in $CatalogSizes) {
    $library = New-Library $count
    $report = Join-Path $OutputDirectory "catalog-$count.md"
    & dotnet $AppDll --benchmark-catalog $library --report $report | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Catalog benchmark $count failed" }
    $summary.AddRange([string[]](Get-Content -LiteralPath $report))
    $summary.Add("")
}

foreach ($count in $DesktopSizes) {
    $library = New-Library $count
    $report = Join-Path $OutputDirectory "desktop-$count.md"
    # Start-Process joins arguments with spaces: quote paths (the repository folder may contain spaces).
    # --performance-album-edits: this is a synthetic library, so the run may also remove photos from its album and undo.
    $arguments = @("--performance-run", "--performance-album-edits", "--library", "`"$library`"", "--performance-report", "`"$report`"")
    if ($LongSessionMinutes -gt 0) { $arguments += @("--performance-minutes", "$LongSessionMinutes") }
    $process = Start-Process -FilePath $DesktopExe -ArgumentList $arguments -PassThru -Wait -NoNewWindow
    if ($process.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $report)) {
        # The Desktop app has no console: show its crash log, if it wrote one, before failing.
        $crashes = Join-Path $library "Logs/DesktopCrashes"
        if (Test-Path -LiteralPath $crashes) {
            Get-ChildItem -LiteralPath $crashes -Filter *.log | Sort-Object LastWriteTime | ForEach-Object {
                Write-Host "---- $($_.FullName)"
                Get-Content -LiteralPath $_.FullName | Write-Host
            }
        }
        throw "Desktop performance run $count failed ($($process.ExitCode))"
    }
    $summary.Add("## Desktop run: $count assets")
    $summary.Add("")
    $summary.AddRange([string[]](Get-Content -LiteralPath $report | Select-Object -Skip 1))
    $summary.Add("")
}

$summary | Set-Content -LiteralPath (Join-Path $OutputDirectory "PERFORMANCE.md")
Remove-Item -LiteralPath $Work -Recurse -Force -ErrorAction SilentlyContinue
Write-Host "Performance QA written to $(Join-Path $OutputDirectory 'PERFORMANCE.md')"
