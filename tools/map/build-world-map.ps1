param(
    # A Protomaps basemap build: a daily build's address (https://build.protomaps.com/<yyyyMMdd>.pmtiles) or a local copy.
    [string] $Source = "https://build.protomaps.com/20261117.pmtiles",
    # go-pmtiles (BSD-3, https://github.com/protomaps/go-pmtiles/releases), 1.31.2 was used for the shipped map.
    [string] $Pmtiles = "pmtiles.exe",
    # Python 3 with the "pmtiles" package (pip install pmtiles==3.8.1, BSD-3), or a folder holding it (-PythonPackages).
    [string] $Python = "python",
    [string] $PythonPackages = "",
    [int] $MaxZoom = 7,
    [string] $WorkDirectory = (Join-Path ([IO.Path]::GetTempPath()) "pearl-world-map"),
    # Copy the result over the map Pearl ships (src\PearlPhotos.Desktop\Places\Web\world-z7.pmtiles).
    [switch] $Install
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

# T199 (D54): the simple world map Pearl ships for "Places", made again from OpenStreetMap data.
#   1. pmtiles extract: zooms 0..7 of a Protomaps basemap build (about 190 MB read from the build; nothing else).
#   2. filter.py (T191): keeps land, water (no streams), country and region borders, highways and major roads, and the
#      names (local, English, Russian) of countries, regions, cities and towns; drops buildings, POIs, land use, minor
#      roads, paths and rail. About 56 MB.
# The shipped file (OSM data of 2026-11-17, Protomaps basemap 4.15.2) was made from the build of 2026-11-17 this way:
#   sha256 ebfeea269b256dcae35b531f1c335667b9d601f329b24da4f4cce5363f9d55ec, 55 546 757 bytes. Made again (T199) it has
#   the same 21 845 tiles and the same metadata; only the order of the metadata keys differs (12 bytes).
# Protomaps asks that its builds be copied, not read by apps: Pearl reads only the file made here.
# The map data is © OpenStreetMap contributors, ODbL 1.0 (docs/MAP_DATA.md); this recipe is published with it.

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$Target = Join-Path $RepoRoot "src\PearlPhotos.Desktop\Places\Web\world-z$MaxZoom.pmtiles"
New-Item -ItemType Directory -Force -Path $WorkDirectory | Out-Null
$raw = Join-Path $WorkDirectory "world-z$MaxZoom-raw.pmtiles"
$simple = Join-Path $WorkDirectory "world-z$MaxZoom.pmtiles"

Write-Host "1/2 extract zooms 0..$MaxZoom from $Source"
Remove-Item -LiteralPath $raw -ErrorAction SilentlyContinue
& $Pmtiles extract $Source $raw "--maxzoom=$MaxZoom"
if ($LASTEXITCODE -ne 0) { throw "pmtiles extract failed ($LASTEXITCODE)." }

Write-Host "2/2 filter (tools\map\filter.py)"
if ($PythonPackages) { $env:PYTHONPATH = $PythonPackages }
Remove-Item -LiteralPath $simple -ErrorAction SilentlyContinue
& $Python (Join-Path $PSScriptRoot "filter.py") $raw $simple $MaxZoom
if ($LASTEXITCODE -ne 0) { throw "filter.py failed ($LASTEXITCODE)." }

$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $simple).Hash.ToLowerInvariant()
$size = (Get-Item -LiteralPath $simple).Length
Write-Host "World map: $simple"
Write-Host "  $size bytes, sha256 $hash"
& $Pmtiles show $simple | Select-String "max zoom|osmosisreplicationtime|^version"

if ($Install) {
    Copy-Item -LiteralPath $simple -Destination $Target -Force
    Write-Host "Installed: $Target (update docs/MAP_DATA.md: the build date, size and sha256)"
}
