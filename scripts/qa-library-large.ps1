param(
    # Your own folder for the test (media, libraries, reports, build). Several tens of GB for 50k.
    [Parameter(Mandatory = $true)] [string] $Root,
    # Libraries, settings, reports and the build, best on a fast disk as a real library would be (default: -Root).
    [string] $RunsRoot = "",
    # Run one after another; the largest is the main run, the others show what grows faster than the library.
    # Comma-separated ("10000,50000,100000"): powershell -File passes a list as one string.
    [string] $Sizes = "10000,50000,100000",
    [int] $Seed = 7,
    # The generator refuses to start when its estimate is larger than this.
    [int] $MaxGB = 120,
    [switch] $NoBuild,
    # Skip the iPhone part (a fake iPhone of -IPhoneFiles files on top of the library just measured).
    [switch] $NoIPhone,
    [int] $IPhoneFiles = 20000,
    # The size of the generated folder that runs take subsets of (default: the largest of -Sizes), so a 10k run can
    # reuse the 100k folder already on disk.
    [int] $FullSize = 0,
    # Before each import, read other media files of the same disk so Windows' file cache no longer holds this run's
    # files (about as much as the computer's memory; a cold start like after a restart).
    [switch] $ColdCache,
    # The import waits only until every photo's details are read; thumbnails may still be running.
    [switch] $DatesOnly,
    # Only the import (and its timeline and sizes): no further opens, benchmarks, backup or iPhone.
    [switch] $ImportOnly
)

# T07 + T08: Pearl on realistic libraries of 10k / 50k / 100k photos and videos, measured in the real app.
# One command: scripts\qa-library-large.ps1 -Root F:\PearlPhotos-LargeTest -RunsRoot G:\PearlPhotos-iPhoneTests\t07
# (folders of your own, outside the repo: the media on -Root, the libraries and reports on -RunsRoot).
#  1. A folder of synthetic photos and videos written by --generate-realistic-library (JPEG with EXIF from eight cameras,
#     iPhone HEIC, Live Photos, PNG screenshots and messenger photos without a date, DNG, MP4/MOV, exact copies, long and
#     Russian names, twelve years), HEIC made by Windows' own encoder (scripts\qa-library\heic-encode.ps1). Made once
#     for the largest size and kept; smaller sizes are every n-th item of it as hard links (no extra space).
#  2. A new library: the real Desktop adds the folder (as Add folder does) and waits for every thumbnail and every photo's
#     details (--performance-import); albums and favorites are added; the Desktop is opened twice more (first and second
#     open) and driven through the grid, timeline, filters, search, viewer, Duplicates, Trash, Library health, Select all
#     and a catalog backup (--performance-run --performance-extended).
#  3. The catalog benchmark (the queries behind every page, search), backup and restore from the command line, sizes.
#  4. The iPhone page with a fake iPhone of 20,000 files on top of that library: the saved list and a new month
#     (tests\PearlPhotos.Tests\LargeLibraryIPhoneTests.cs, PEARL_PHOTOS_LARGE_TESTS).
# Writes SUMMARY.md in a new folder under <RunsRoot>\runs for each size. Not part of -Quick, -Full or -Perf: hours at 100k.
# Pearl runs only from this build, with settings and libraries inside <RunsRoot>. The window it opens is driven by Pearl
# itself; the mouse and keyboard are not used.

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$Root = [System.IO.Path]::GetFullPath($Root)
if ($Root.StartsWith($RepoRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Choose a folder outside the repository for the test data (-Root)."
}

$RunsRoot = if ($RunsRoot) { [System.IO.Path]::GetFullPath($RunsRoot) } else { $Root }
if ($RunsRoot.StartsWith($RepoRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Choose a folder outside the repository for the libraries and reports (-RunsRoot)."
}

New-Item -ItemType Directory -Force -Path $Root, $RunsRoot | Out-Null
$env:PEARL_BUILD_ROOT = Join-Path $RunsRoot "build"
if (-not $NoBuild) {
    foreach ($project in "src\PearlPhotos.App\PearlPhotos.App.csproj", "src\PearlPhotos.Desktop\PearlPhotos.Desktop.csproj", "tests\PearlPhotos.Tests\PearlPhotos.Tests.csproj") {
        $configuration = if ($project -like "tests*") { "Debug" } else { "Release" }
        & dotnet build (Join-Path $RepoRoot $project) -c $configuration -v q -nologo | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Build of $project failed." }
    }
}

$App = Join-Path $env:PEARL_BUILD_ROOT "bin\PearlPhotos.App\Release\net8.0\PearlPhotos.App.exe"
$Desktop = Join-Path $env:PEARL_BUILD_ROOT "bin\PearlPhotos.Desktop\Release\net8.0-windows\PearlPhotos.Desktop.exe"
$Tests = Join-Path $env:PEARL_BUILD_ROOT "bin\PearlPhotos.Tests\Debug\net8.0-windows\PearlPhotos.Tests.dll"
$SizeList = @($Sizes -split "[,; ]+" | Where-Object { $_ } | ForEach-Object { [int]$_ })
$Largest = if ($FullSize -gt 0) { $FullSize } else { ($SizeList | Measure-Object -Maximum).Maximum }
$Full = Join-Path $Root "media-$Largest-seed$Seed"
foreach ($Size in $SizeList) {
$Run = Join-Path $RunsRoot ("runs\" + (Get-Date -Format "yyyyMMdd-HHmmss") + "-$Size")
New-Item -ItemType Directory -Force -Path $Run | Out-Null
$env:PEARL_PHOTOS_SETTINGS_PATH = Join-Path $Run "settings.json"
$Summary = Join-Path $Run "SUMMARY.md"
$lines = [System.Collections.Generic.List[string]]::new()
function Add-Line([string] $text) { $lines.Add($text); Write-Host $text; Set-Content -LiteralPath $Summary -Value $lines -Encoding UTF8 }
function Measure-Step([string] $name, [scriptblock] $action) {
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    $output = & $action
    Add-Line ("| {0} | {1:0.0} s |" -f $name, $clock.Elapsed.TotalSeconds)
    return $output
}
function Get-FolderSize([string] $path) {
    if (-not (Test-Path -LiteralPath $path)) { return 0 }
    return (Get-ChildItem -LiteralPath $path -Recurse -File -Force -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum
}

$cpu = (Get-CimInstance Win32_Processor | Select-Object -First 1).Name
$ram = [Math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB)
$disk = (Get-Item -LiteralPath $Root).PSDrive
function Get-DiskKind([string] $path) {
    $letter = (Get-Item -LiteralPath $path).PSDrive.Name
    try { return "$letter`: $((Get-PhysicalDisk -DeviceNumber (Get-Partition -DriveLetter $letter).DiskNumber -ErrorAction Stop).MediaType)" } catch { return "$letter`:" }
}
Add-Line "# Pearl Photos on a realistic library of $($Size.ToString('N0')) items"
Add-Line ""
Add-Line "- Machine: $cpu; RAM $ram GB; media on $(Get-DiskKind $Root), library on $(Get-DiskKind $RunsRoot); $(Get-Date -Format 'yyyy-MM-dd HH:mm'); commit $(git -C $RepoRoot rev-parse --short HEAD)"
Add-Line ""

# 1. The media folder: the largest size is generated once; a smaller one is a subset of it, as hard links.
if (-not (Test-Path -LiteralPath (Join-Path $Full "_generator.json"))) {
    $estimate = & $App --generate-realistic-library $Full $Largest --seed $Seed --estimate
    $estimate | Write-Host
    $gb = [double](([regex]::Match(($estimate | Select-Object -First 1), "about ([0-9]+[.,][0-9])")).Groups[1].Value -replace ",", ".")
    $free = (Get-PSDrive $disk.Name).Free / 1GB
    if ($gb -gt $MaxGB) { throw "The media would take about $gb GB, more than -MaxGB $MaxGB." }
    if ($gb * 1.3 -gt $free) { throw "Not enough free space on $($disk.Name): ($([Math]::Round($free)) GB) for about $gb GB of media and the libraries." }
    if (Test-Path -LiteralPath $Full) { Remove-Item -LiteralPath $Full -Recurse -Force }
    $generated = Measure-Step "Generate the media folder of $($Largest.ToString('N0')) (files written by the generator)" { & $App --generate-realistic-library $Full $Largest --seed $Seed }
    $generated | Select-Object -Last 3 | Write-Host
    $queue = Join-Path $Full "_heic-queue.txt"
    $shards = [Math]::Max(1, [Math]::Min(8, [Environment]::ProcessorCount / 2))
    Measure-Step "Encode the HEIC stills (Windows HEIF encoder)" {
        $jobs = 0..($shards - 1) | ForEach-Object {
            Start-Process powershell.exe -ArgumentList @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$PSScriptRoot\qa-library\heic-encode.ps1`"", "-Queue", "`"$queue`"", "-Shard", $_, "-Shards", $shards) -NoNewWindow -PassThru
        }
        $jobs | ForEach-Object { $_.WaitForExit() }
    } | Out-Null
}

$Media = if ($Size -eq $Largest) { $Full } else { Join-Path $Root "media-$Size-of-$Largest-seed$Seed" }
if (-not (Test-Path -LiteralPath (Join-Path $Media "_generator.json"))) {
    if (Test-Path -LiteralPath $Media) { Remove-Item -LiteralPath $Media -Recurse -Force }
    & $App --link-realistic-subset $Full $Media $Size | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "The subset of $Size could not be linked." }
}

$mediaBytes = Get-FolderSize $Media
$mediaFiles = (Get-ChildItem -LiteralPath $Media -Recurse -File | Where-Object { $_.FullName -notmatch '\\_[a-z-]+\\' -and $_.Name -notlike "_*" }).Count
if ($Size -ne $Largest) { $mediaBytes = 0 }
Add-Line ""
Add-Line "Media: $($mediaFiles.ToString('N0')) files, $(if ($mediaBytes -gt 0) { "$([Math]::Round($mediaBytes / 1GB, 1)) GB" } else { "hard links into the largest folder" }) ($Media)"
Get-Content -LiteralPath (Join-Path $Media "_generator.json") | ForEach-Object { Add-Line "    $_" }
Add-Line ""
Add-Line "| Step | Time |"
Add-Line "|---|---|"

# 2. A new library: import in the real app, then albums and favorites, then two more opens.
$Library = Join-Path $Run "library"
& $App --create-library $Library | Out-Null
if ($ColdCache) {
    # Windows keeps recently read files in memory; reading as much again of other files pushes this run's out.
    $subset = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    if ($Media -ne $Full) { Get-ChildItem -LiteralPath $Media -Recurse -File | ForEach-Object { [void]$subset.Add($_.FullName.Substring($Media.Length)) } }
    $budget = (Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory
    $read = 0L
    $buffer = [byte[]]::new(4MB)
    # Largest first: a hard disk reads big files many times faster than small ones (minutes instead of half an hour).
    $others = @(Get-ChildItem -LiteralPath $Full -Recurse -File | Where-Object { -not $subset.Contains($_.FullName.Substring($Full.Length)) } | Sort-Object Length -Descending)
    if ($Media -eq $Full) { $others = @() }
    Measure-Step "Cold cache: read $([Math]::Round($budget / 1GB)) GB of other media files first" {
        foreach ($file in $others) {
            if ($read -ge $budget) { break }
            $stream = [System.IO.File]::OpenRead($file.FullName)
            try { while (($count = $stream.Read($buffer, 0, $buffer.Length)) -gt 0) { $read += $count } } finally { $stream.Dispose() }
        }
    } | Out-Null
    if ($Media -eq $Full) { Add-Line "    (the run's own folder is the whole set: no other files to read; the cache may still hold some of it)" }
}
function Start-Desktop([string] $name, [string[]] $extra) {
    $report = Join-Path $Run "$name.md"
    $arguments = @("--performance-run", "--performance-extended", "--library", "`"$Library`"", "--performance-report", "`"$report`"") + $extra
    $process = Start-Process -FilePath $Desktop -ArgumentList $arguments -PassThru -NoNewWindow -RedirectStandardOutput (Join-Path $Run "$name.log")
    # Windows PowerShell keeps the exit code only when the handle was read while the process ran.
    $null = $process.Handle
    $process.WaitForExit()
    if ($process.ExitCode -ne 0) { throw "Desktop run $name failed with exit code $($process.ExitCode); see $name.log." }
    return $report
}

$importArguments = @("--performance-import", "`"$Media`"") + $(if ($DatesOnly) { @("--performance-import-dates-only") } else { @() })
Measure-Step "Import in the Desktop: add the folder, wait for $(if ($DatesOnly) { 'every photo''s details' } else { 'all thumbnails and photo details' }), then the scenario" {
    Start-Desktop "desktop-1-import" $importArguments
} | Out-Null
# T87: when the dates, thumbnails, Live Photos and the duplicate check were done, read back from the catalog.
if (Get-Command python -ErrorAction SilentlyContinue) {
    & python -I (Join-Path $PSScriptRoot "qa-library\import-timeline.py") (Join-Path $Library "Database\library.sqlite") (Join-Path $Run "import-timeline.md") | Out-Null
    Add-Line ""
    Get-Content -LiteralPath (Join-Path $Run "import-timeline.md") -Encoding UTF8 | Select-Object -Skip 2 | ForEach-Object { Add-Line $_ }
    Add-Line ""
}

if ($ImportOnly) {
    Add-Line "| Catalog (library.sqlite) | $([Math]::Round((Get-FolderSize (Join-Path $Library 'Database')) / 1MB)) MB |"
    Add-Line ""
    Add-Line "Summary: $Summary"
    continue
}

$decorated = Measure-Step "Albums and favorites added (command line)" { & $App --decorate-realistic-library $Library }
Add-Line "    $decorated"
Measure-Step "Desktop: first open (after the import's process closed) and the scenario" { Start-Desktop "desktop-2-first-open" @() } | Out-Null
Measure-Step "Desktop: second open and the scenario" { Start-Desktop "desktop-3-second-open" @() } | Out-Null

# 3. Catalog queries, backup, restore, health, sizes.
Measure-Step "Catalog benchmark (command line)" { & $App --benchmark-catalog $Library --report (Join-Path $Run "catalog-benchmark.md") } | Out-Null
# T08: today's LIKE search against an FTS5 trigram index, on a copy of the catalog (python on PATH; skipped without it).
if (Get-Command python -ErrorAction SilentlyContinue) {
    Measure-Step "Search benchmark: LIKE and FTS5 (copy of the catalog)" { & python -I (Join-Path $PSScriptRoot "qa-library\search-benchmark.py") (Join-Path $Library "Database\library.sqlite") (Join-Path $Run "search-benchmark.md") } | Out-Null
}
$backupOutput = Measure-Step "Catalog backup (command line)" { & $App --backup-database $Library }
$backup = Get-ChildItem -LiteralPath (Join-Path $Library "Database\Backups") -Filter "library_*.sqlite" | Sort-Object LastWriteTime | Select-Object -Last 1
Measure-Step "Catalog restore of that backup (command line)" { & $App --restore-backup $Library $backup.FullName --yes } | Out-Null
Measure-Step "Library health report, deep (command line)" { & $App --library-health-report $Library --deep } | Out-Null
Add-Line ""
Add-Line "| Size | |"
Add-Line "|---|---|"
Add-Line ("| Catalog (library.sqlite) | {0:N0} MB |" -f ((Get-Item -LiteralPath (Join-Path $Library "Database\library.sqlite")).Length / 1MB))
Add-Line ("| Thumbnails (Cache) | {0:N0} MB |" -f ((Get-FolderSize (Join-Path $Library "Cache")) / 1MB))
Add-Line ("| Catalog backups | {0:N0} MB |" -f ((Get-FolderSize (Join-Path $Library "Database\Backups")) / 1MB))
Add-Line ("| Whole library folder (not the photos) | {0:N0} MB |" -f ((Get-FolderSize $Library) / 1MB))

# 4. The iPhone page: a fake iPhone of -IPhoneFiles on top of the library just measured (last, as it adds to it).
if (-not $NoIPhone) {
    Add-Line ""
    Add-Line "| iPhone (fake, month folders of 1,000, on top of this library) | |"
    Add-Line "|---|---|"
    $env:PEARL_PHOTOS_LARGE_TESTS = "1"
    $env:PEARL_PHOTOS_LARGE_IPHONE_MONTHS = [string][Math]::Max(1, [int]($IPhoneFiles / 1000))
    $env:PEARL_PHOTOS_LARGE_LIBRARY = $Library
    $env:PEARL_PHOTOS_LARGE_REPORT = Join-Path $Run "iphone.md"
    # Through cmd: Windows PowerShell turns a native program's error output into errors and cuts the log.
    cmd /c "dotnet test `"$Tests`" --nologo --filter FullyQualifiedName~LargeLibraryIPhoneTests --logger `"console;verbosity=normal`" > `"$(Join-Path $Run 'iphone.log')`" 2>&1"
    $iphoneOk = $LASTEXITCODE -eq 0
    if (Test-Path -LiteralPath $env:PEARL_PHOTOS_LARGE_REPORT) { Get-Content -LiteralPath $env:PEARL_PHOTOS_LARGE_REPORT -Encoding UTF8 | ForEach-Object { Add-Line $_ } }
    if (-not $iphoneOk) { Add-Line "| The iPhone test FAILED: see iphone.log | |" }
    Remove-Item Env:PEARL_PHOTOS_LARGE_TESTS, Env:PEARL_PHOTOS_LARGE_IPHONE_MONTHS, Env:PEARL_PHOTOS_LARGE_LIBRARY, Env:PEARL_PHOTOS_LARGE_REPORT
}

Add-Line ""
Add-Line "Desktop reports: desktop-1-import.md, desktop-2-first-open.md, desktop-3-second-open.md; catalog-benchmark.md; logs next to them."
Write-Host "Summary: $Summary"
}
