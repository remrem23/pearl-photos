param(
    [string] $OutputFile = "",
    [switch] $NoBuild
)

# Manual QA scenarios for indexed-in-place library folders and thumbnails, run end to end through the CLI
# (the same services the desktop app uses). Works only in a throwaway folder under the temp directory and
# writes a Markdown evidence report. Originals are hashed before and after every step to prove they are
# never modified.

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
if (-not $OutputFile) {
    $OutputFile = Join-Path $RepoRoot "artifacts/qa/QA_EVIDENCE.md"
}

$AppProject = Join-Path $RepoRoot "src/PearlPhotos.App/PearlPhotos.App.csproj"
if (-not $NoBuild) {
    & dotnet build $AppProject -c Debug -m:1 --disable-build-servers | Out-Null
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

. (Join-Path $PSScriptRoot "build-output.ps1")
$AppDll = Get-PearlAppDll
$Samples = Join-Path $RepoRoot "tools/design-capture/samples"
$Videos = Join-Path $RepoRoot "tests/PearlPhotos.Tests/Fixtures/Video"
$Work = Join-Path ([System.IO.Path]::GetTempPath()) ("pearl-qa-" + [Guid]::NewGuid().ToString("N"))
$Library = Join-Path $Work "Library"
$Source = Join-Path $Work "My Photos"
New-Item -ItemType Directory -Force -Path $Work, $Source | Out-Null
$env:PEARL_PHOTOS_SETTINGS_PATH = Join-Path $Work "settings.json"

$report = [System.Collections.Generic.List[string]]::new()
function Add-Line([string] $text = "") { $report.Add($text); Write-Host $text }

function Invoke-Cli {
    param([Parameter(ValueFromRemainingArguments = $true)] [string[]] $CliArgs)
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    $output = & dotnet $AppDll @CliArgs 2>&1 | ForEach-Object { "$_" }
    $watch.Stop()
    if ($LASTEXITCODE -ne 0) {
        $output | Write-Host
        throw "CLI failed ($LASTEXITCODE): $($CliArgs -join ' ')"
    }

    return [pscustomobject]@{ Output = @($output); Seconds = [Math]::Round($watch.Elapsed.TotalSeconds, 2) }
}

function Get-Value($result, [string] $label) {
    $line = $result.Output | Where-Object { $_ -like "$label*" } | Select-Object -First 1
    if (-not $line) { return "" }
    return ($line.Substring($label.Length)).Trim(" ", ":")
}

function Get-SourceSnapshot {
    $items = Get-ChildItem -LiteralPath $Source -Recurse -File | Sort-Object FullName | ForEach-Object {
        "$($_.FullName.Substring($Source.Length))|$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash)|$($_.Length)|$($_.LastWriteTimeUtc.Ticks)"
    }
    return ($items -join "`n")
}

function Get-ThumbnailStates($result) {
    $line = $result.Output | Where-Object { $_ -like "Small thumbnail states:*" } | Select-Object -First 1
    $values = @{}
    foreach ($part in ($line -replace "Small thumbnail states:", "").Split(",")) {
        $pair = $part.Trim().Split(" ")
        $values[$pair[0]] = [int]$pair[1]
    }

    return [pscustomobject]@{
        Ready = $values["ready"]
        Pending = $values["pending"]
        Processing = $values["processing"]
        Failed = $values["failed"]
        Unsupported = $values["unsupported"]
    }
}

function Assert-True([bool] $condition, [string] $message) {
    if (-not $condition) {
        Add-Line "- **FAILED:** $message"
        throw "QA check failed: $message"
    }

    Add-Line "- OK: $message"
}

# --- 100 mixed files -------------------------------------------------------------------------------------
$sampleFiles = @(Get-ChildItem -LiteralPath $Samples -File -Filter *.JPG | Sort-Object Name)
for ($index = 0; $index -lt 72; $index++) {
    $folder = Join-Path $Source ("{0}/{1:D2}" -f (2022 + [int]($index / 30)), (1 + $index % 12))
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    Copy-Item -LiteralPath $sampleFiles[$index % $sampleFiles.Count].FullName (Join-Path $folder ("IMG_{0:D4}.JPG" -f $index))
}

$pngFolder = Join-Path $Source "Screenshots"
New-Item -ItemType Directory -Force -Path $pngFolder | Out-Null
for ($index = 0; $index -lt 15; $index++) {
    # PNG copies of the samples keep this script free of image libraries.
    Copy-Item -LiteralPath $sampleFiles[$index % $sampleFiles.Count].FullName (Join-Path $pngFolder ("Screenshot_{0:D2}.jpeg" -f $index))
}

$videoFolder = Join-Path $Source "Videos"
New-Item -ItemType Directory -Force -Path $videoFolder | Out-Null
Copy-Item (Join-Path $Videos "black-start-h264.mp4") (Join-Path $videoFolder "Birthday.mp4")
Copy-Item (Join-Path $Videos "rotated-h264.mov") (Join-Path $videoFolder "Portrait clip.mov")
Copy-Item (Join-Path $Videos "black-start-h264.mp4") (Join-Path $videoFolder "Trailer.m4v")
Copy-Item (Join-Path $Videos "prores-unsupported.mov") (Join-Path $videoFolder "Studio master.mov")

# Live Photo: still + motion file sharing an Apple content identifier (as written by an iPhone).
$liveFolder = Join-Path $Source "Live"
New-Item -ItemType Directory -Force -Path $liveFolder | Out-Null
$LiveFixtures = Join-Path $RepoRoot "tests/PearlPhotos.Tests/Fixtures/LivePhoto"
Copy-Item (Join-Path $LiveFixtures "live-still.jpg") (Join-Path $liveFolder "IMG_9001.JPG")
Copy-Item (Join-Path $LiveFixtures "live-motion.mov") (Join-Path $liveFolder "IMG_9001.MOV")

$brokenFolder = Join-Path $Source "Broken"
New-Item -ItemType Directory -Force -Path $brokenFolder | Out-Null
for ($index = 0; $index -lt 3; $index++) {
    Set-Content -LiteralPath (Join-Path $brokenFolder "corrupt_$index.jpg") -Value "not an image $index"
}

Set-Content -LiteralPath (Join-Path $brokenFolder "fake.heic") -Value "not a heic file"
for ($index = 0; $index -lt 3; $index++) {
    Set-Content -LiteralPath (Join-Path $Source "notes_$index.txt") -Value "unsupported file $index"
}

$totalFiles = @(Get-ChildItem -LiteralPath $Source -Recurse -File).Count
$before = Get-SourceSnapshot

Add-Line "# Library folders and thumbnails: manual QA evidence"
Add-Line ""
Add-Line "- Date (UTC): $([DateTime]::UtcNow.ToString('dd.MM.yyyy HH:mm'))"
Add-Line "- Machine: $([Environment]::MachineName), $([Environment]::ProcessorCount) CPUs, $([System.Runtime.InteropServices.RuntimeInformation]::OSDescription)"
Add-Line "- Source folder: $totalFiles files (72 JPEG, 15 JPEG screenshots, 4 videos, 1 Live Photo pair, 3 corrupt JPEG, 1 fake HEIC, 3 text files)"
Add-Line ""

Add-Line "## 1. Add a folder with 100 mixed files (index in place)"
Invoke-Cli --create-library $Library | Out-Null
$add = Invoke-Cli --add-library-folder $Library $Source
$folderId = Get-Value $add "Folder id"
$scan = Invoke-Cli --rescan-library-folder $Library $folderId
Add-Line "- Indexed new assets: $(Get-Value $scan 'Indexed new assets'), unsupported files skipped: $(Get-Value $scan 'Unsupported files'), time: $($scan.Seconds) s"
$originalsCount = @(Get-ChildItem -LiteralPath (Join-Path $Library "Originals") -Recurse -File -ErrorAction SilentlyContinue).Count
Assert-True ($originalsCount -eq 0) "no files were copied into the library (Originals has $originalsCount files)"
Assert-True ([int](Get-Value $scan 'Indexed new assets') -eq ($totalFiles - 3)) "every supported file is in the catalog ($($totalFiles - 3) of $totalFiles; the 3 text files are skipped)"

$pairs = Invoke-Cli --pair-live-photos $Library
Assert-True ((Get-Value $pairs 'Created pairs') -eq "1") "the Live Photo still and movie are recognised as one Live Photo (Apple content identifier)"
$thumbs = Invoke-Cli --generate-thumbnails $Library
Add-Line "- First thumbnail pass: $(Get-Value $thumbs 'Generated'), time $($thumbs.Seconds) s"
$states = Get-ThumbnailStates $thumbs
Add-Line "- Small thumbnail states: ready $($states.Ready), failed $($states.Failed), unsupported $($states.Unsupported), pending $($states.Pending), processing $($states.Processing)"
Assert-True ($states.Processing -eq 0 -and $states.Pending -eq 0) "no thumbnail is left pending or processing"
Assert-True ($states.Failed -ge 3) "corrupt images end in Failed ($($states.Failed))"
Assert-True ((Get-SourceSnapshot) -eq $before) "originals unchanged after indexing and thumbnails (SHA-256, size and timestamp of every file)"

Add-Line ""
Add-Line "## 2. Five new files added in Explorer"
$newFolder = Join-Path $Source "New from phone"
New-Item -ItemType Directory -Force -Path $newFolder | Out-Null
for ($index = 0; $index -lt 5; $index++) {
    Copy-Item -LiteralPath $sampleFiles[$index].FullName (Join-Path $newFolder ("NEW_{0}.JPG" -f $index))
}

$rescan = Invoke-Cli --rescan-library-folder $Library $folderId
Assert-True ((Get-Value $rescan 'Indexed new assets') -eq "5") "reconciliation finds exactly the 5 new files ($($rescan.Seconds) s)"
$again = Invoke-Cli --rescan-library-folder $Library $folderId
Assert-True ((Get-Value $again 'Indexed new assets') -eq "0") "a repeated reconciliation adds no duplicates"
$newThumbs = Invoke-Cli --generate-thumbnails $Library
Add-Line "- Thumbnails for the new files: $(Get-Value $newThumbs 'Generated')"
Add-Line "- The desktop app picks these up without a rescan through its folder watcher (automated test: LibraryFolderMonitorTests.Files_added_in_explorer_appear_without_a_manual_rescan)."

Add-Line ""
Add-Line "## 3. Video thumbnails"
$assetRows = (Invoke-Cli --list-assets $Library 500).Output
foreach ($name in @("Birthday.mp4", "Portrait clip.mov", "Trailer.m4v", "Studio master.mov", "IMG_9001.JPG", "IMG_9001.MOV")) {
    $assetLine = $assetRows | Where-Object { $_ -like "*| $name |*" } | Select-Object -First 1
    Add-Line "- ${name}: $(if ($assetLine) { ($assetLine -split ' \| ')[1,4] -join ', ' } else { 'shown as part of its Live Photo' })"
}

Add-Line ""
Add-Line "## 4. Restart with a warm cache"
$warm = Invoke-Cli --generate-thumbnails $Library --all
Add-Line "- New process, every catalog item requested: $(Get-Value $warm 'Thumbnails requested') requests, $(Get-Value $warm 'Generated') ($($warm.Seconds) s including process start)"
Assert-True ((Get-Value $warm 'Generated') -like "0;*") "no thumbnail was regenerated after the restart"

Add-Line ""
Add-Line "## 5. One image modified"
$edited = Join-Path $Source "2022/01/IMG_0000.JPG"
Copy-Item -LiteralPath $sampleFiles[5].FullName $edited -Force
(Get-Item -LiteralPath $edited).LastWriteTimeUtc = [DateTime]::UtcNow.AddMinutes(1)
$changed = Invoke-Cli --rescan-library-folder $Library $folderId
Assert-True ((Get-Value $changed 'Changed assets') -eq "1") "reconciliation detects exactly one changed original"
$regen = Invoke-Cli --generate-thumbnails $Library --all
Add-Line "- Next pass: $(Get-Value $regen 'Generated')"
Assert-True ((Get-Value $regen 'Generated') -like "1;*") "only the modified image gets a new thumbnail"

Add-Line ""
Add-Line "## 6. Library folder unavailable"
$before = Get-SourceSnapshot
$parked = "$Source (offline)"
Rename-Item -LiteralPath $Source -NewName (Split-Path $parked -Leaf)
$offline = Invoke-Cli --rescan-library-folder $Library $folderId
Add-Line "- Rescan while offline: $($offline.Output[0])"
$folders = (Invoke-Cli --list-library-folders $Library).Output
Add-Line "- Folder list: $(($folders | Where-Object { $_ -like '*Availability*' }) -join '; ')"
$summaryOffline = Invoke-Cli --library-summary $Library
Add-Line "- Catalog while offline: $(($summaryOffline.Output | Where-Object { $_ -like 'Total assets*' }) -join '')"
Assert-True ((($folders | Where-Object { $_ -like '*Availability*' }) -join '') -like "*Library folder unavailable*") "the folder is reported as 'Library folder unavailable'"
Rename-Item -LiteralPath $parked -NewName (Split-Path $Source -Leaf)
$back = Invoke-Cli --rescan-library-folder $Library $folderId
Assert-True ((Get-Value $back 'Missing source files') -eq "0" -and (Get-Value $back 'Indexed new assets') -eq "0") "after it returns nothing is missing or duplicated"

Add-Line ""
Add-Line "## 7. Remove the library folder"
$remove = Invoke-Cli --remove-library-folder $Library $folderId --confirm
$summary = Invoke-Cli --library-summary $Library
Add-Line "- $(($summary.Output | Where-Object { $_ -like 'Total assets*' }) -join '')"
Assert-True ((Get-SourceSnapshot) -eq $before) "removing the folder left every original byte-for-byte unchanged"

Add-Line ""
Add-Line "Thumbnail cache: $(Join-Path $Library 'Cache/Thumbnails') (inside the Pearl library, never next to originals)."

New-Item -ItemType Directory -Force -Path (Split-Path $OutputFile -Parent) | Out-Null
$report | Set-Content -LiteralPath $OutputFile
Remove-Item -LiteralPath $Work -Recurse -Force -ErrorAction SilentlyContinue
Write-Host "QA evidence written to $OutputFile"
