param(
    # Natural Earth's ADM0_A3 code of the country: GEO, PRT, JPN... (python tools\map\country-region.py list ... shows all).
    [Parameter(Mandatory = $true)] [string[]] $Country,
    # A Protomaps basemap build (the same build as the world map: 2026-11-17), an address or a local copy.
    [string] $Source = "https://build.protomaps.com/20261117.pmtiles",
    [string] $Pmtiles = "pmtiles.exe",
    [string] $Python = "python",
    # A folder holding the Python "pmtiles" package (pip install pmtiles==3.8.1), when it is not installed.
    [string] $PythonPackages = "",
    # Protomaps' basemap goes to zoom 15: streets and their names on the map at any closer zoom are drawn from it.
    [int] $MaxZoom = 15,
    # A GitHub release asset must be under 2 GiB: larger maps are cut into parts of this size.
    [long] $PartSize = 1900000000,
    [string] $WorkDirectory = (Join-Path ([IO.Path]::GetTempPath()) "pearl-country-maps"),
    # Where the files to publish go (the parts) and the list of countries (country-maps.json) is updated.
    [string] $OutputDirectory = (Join-Path ([IO.Path]::GetTempPath()) "pearl-country-maps\release"),
    # The GitHub release the files are published in (the list gives each part's address under it).
    [string] $ReleaseTag = "maps-20261117",
    [string] $Repository = "remrem23/pearl-photos-releases",
    [switch] $KeepRaw
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest
# The names (Russian) come from Python in UTF-8.
[Console]::OutputEncoding = [Text.Encoding]::UTF8

# T203 (D54, D56): the detailed map of one country for "Places", made from OpenStreetMap data.
#   1. tools\map\country-region.py: the country's border (Natural Earth 1:50m, public domain) widened by ~5 km;
#   2. pmtiles extract: every tile of the Protomaps build that touches it, to zoom 15;
#   3. tools\map\filter.py with PEARL_MAP_MODE=country: the layers and names of the world map, with the streets, villages,
#      suburbs and streams (no buildings, POIs, land use, paths or rail);
#   4. cut into parts under 2 GiB (GitHub's limit for one release file), SHA-256 of each part and of the whole;
#   5. country-maps.json: the list Pearl ships (names in English and Russian, size, parts, SHA-256, bounds).
# Then: copy country-maps.json to src\PearlPhotos.Desktop\Places\Catalog\ and publish the parts (docs\MAP_DATA.md).

# "GEO,PRT" given as one argument (powershell -File) is several countries too.
$Country = @($Country | ForEach-Object { $_ -split "," } | Where-Object { $_ })
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$Countries = Join-Path $PSScriptRoot "data\ne_50m_admin_0_countries.geojson"
New-Item -ItemType Directory -Force -Path $WorkDirectory, $OutputDirectory | Out-Null
if ($PythonPackages) { $env:PYTHONPATH = $PythonPackages }
$env:PYTHONIOENCODING = "utf-8"
$catalogPath = Join-Path $OutputDirectory "country-maps.json"
$catalog = if (Test-Path -LiteralPath $catalogPath) { Get-Content -LiteralPath $catalogPath -Raw -Encoding UTF8 | ConvertFrom-Json } else { $null }
$entries = [System.Collections.Generic.List[object]]::new()
if ($catalog) { foreach ($entry in $catalog.countries) { $entries.Add($entry) } }

function Get-Sha256([string] $Path, [long] $Offset = 0, [long] $Length = -1) {
    $stream = [IO.File]::OpenRead($Path)
    try {
        if ($Length -lt 0) { $Length = $stream.Length - $Offset }
        $stream.Position = $Offset
        $sha = [Security.Cryptography.SHA256]::Create()
        $buffer = New-Object byte[] (4MB)
        $left = $Length
        while ($left -gt 0) {
            $read = $stream.Read($buffer, 0, [int][Math]::Min($buffer.Length, $left))
            if ($read -le 0) { throw "Unexpected end of $Path" }
            [void]$sha.TransformBlock($buffer, 0, $read, $null, 0)
            $left -= $read
        }
        [void]$sha.TransformFinalBlock($buffer, 0, 0)
        return ([BitConverter]::ToString($sha.Hash) -replace "-", "").ToLowerInvariant()
    }
    finally { $stream.Dispose() }
}

foreach ($code in $Country) {
    $code = $code.ToUpperInvariant()
    $region = Join-Path $WorkDirectory "$code-region.geojson"
    $raw = Join-Path $WorkDirectory "$code-raw.pmtiles"
    $map = Join-Path $WorkDirectory "$code.pmtiles"
    Write-Host "== ${code}: region"
    $info = & $Python (Join-Path $PSScriptRoot "country-region.py") region $Countries $code $region | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0) { throw "country-region.py failed for $code." }

    Write-Host "== ${code}: extract to zoom $MaxZoom from $Source"
    if (-not (Test-Path -LiteralPath $raw)) {
        & $Pmtiles extract $Source $raw "--region=$region" "--maxzoom=$MaxZoom"
        if ($LASTEXITCODE -ne 0) { throw "pmtiles extract failed for $code ($LASTEXITCODE)." }
    }

    Write-Host "== ${code}: filter (country)"
    $env:PEARL_MAP_MODE = "country"
    try {
        Remove-Item -LiteralPath $map -ErrorAction SilentlyContinue
        & $Python (Join-Path $PSScriptRoot "filter.py") $raw $map $MaxZoom
        if ($LASTEXITCODE -ne 0) { throw "filter.py failed for $code ($LASTEXITCODE)." }
    }
    finally { Remove-Item Env:PEARL_MAP_MODE }

    $size = (Get-Item -LiteralPath $map).Length
    $whole = Get-Sha256 $map
    Write-Host "== ${code}: $size bytes, sha256 $whole; parts of at most $PartSize bytes"
    $parts = [System.Collections.Generic.List[object]]::new()
    $count = [int][Math]::Ceiling($size / [double]$PartSize)
    Get-ChildItem -LiteralPath $OutputDirectory -Filter "$code.pmtiles*" | Remove-Item
    if ($count -le 1) {
        $file = "$code.pmtiles"
        Copy-Item -LiteralPath $map -Destination (Join-Path $OutputDirectory $file) -Force
        $parts.Add([ordered]@{ file = $file; size = $size; sha256 = $whole })
    }
    else {
        $reader = [IO.File]::OpenRead($map)
        try {
            for ($index = 1; $index -le $count; $index++) {
                $file = "$code.pmtiles.{0:000}" -f $index
                $target = Join-Path $OutputDirectory $file
                $length = [Math]::Min($PartSize, $size - $reader.Position)
                $output = [IO.File]::Create($target)
                try {
                    $buffer = New-Object byte[] (4MB)
                    $left = $length
                    while ($left -gt 0) {
                        $read = $reader.Read($buffer, 0, [int][Math]::Min($buffer.Length, $left))
                        $output.Write($buffer, 0, $read)
                        $left -= $read
                    }
                }
                finally { $output.Dispose() }
                $parts.Add([ordered]@{ file = $file; size = $length; sha256 = (Get-Sha256 $target) })
            }
        }
        finally { $reader.Dispose() }
    }

    $entry = [ordered]@{
        id = $code; nameEn = $info.nameEn; nameRu = $info.nameRu; bounds = $info.bounds; maxZoom = $MaxZoom
        size = $size; sha256 = $whole; parts = $parts
    }
    $existing = @($entries | Where-Object { $_.id -eq $code })
    foreach ($old in $existing) { [void]$entries.Remove($old) }
    $entries.Add($entry)
    if (-not $KeepRaw) { Remove-Item -LiteralPath $raw }
}

$sorted = @($entries | Sort-Object { $_.nameEn })
$output = [ordered]@{
    format = 1
    release = $ReleaseTag
    baseUrl = "https://github.com/$Repository/releases/download/$ReleaseTag/"
    osmDate = "2026-11-17"
    source = "Protomaps basemap 4.15.2, build of $(Split-Path -Leaf $Source)"
    countries = $sorted
}
$json = $output | ConvertTo-Json -Depth 6
[IO.File]::WriteAllText($catalogPath, $json, [Text.UTF8Encoding]::new($false))
Write-Host "Country list: $catalogPath ($($sorted.Count) countries)"
