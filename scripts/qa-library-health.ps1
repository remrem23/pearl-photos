param(
    [string] $OutputFile = "",
    [switch] $NoBuild
)

# Library Health / Recovery QA, end to end through the CLI (the same services the desktop app uses).
# Works ONLY on a throwaway fixture library under the temp directory. The catalog corruption scenario damages a
# COPY of the fixture library, never the fixture itself and never a real library. Every original (managed and
# indexed in place) is hashed before and after to prove no automatic repair changes a photo.
# For a real library use only the read-only commands: --recovery-status and --library-health-report.

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
if (-not $OutputFile) {
    $OutputFile = Join-Path $RepoRoot "artifacts/qa/LIBRARY_HEALTH_QA.md"
}

$AppProject = Join-Path $RepoRoot "src/PearlPhotos.App/PearlPhotos.App.csproj"
if (-not $NoBuild) {
    & dotnet build $AppProject -c Debug -m:1 --disable-build-servers | Out-Null
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

. (Join-Path $PSScriptRoot "build-output.ps1")
$AppDll = Get-PearlAppDll
$Samples = Join-Path $RepoRoot "tools/design-capture/samples"
$Work = Join-Path ([System.IO.Path]::GetTempPath()) ("pearl-health-qa-" + [Guid]::NewGuid().ToString("N"))
$Library = Join-Path $Work "Library"
$Indexed = Join-Path $Work "Indexed Photos"
$ToImport = Join-Path $Work "Camera Card"
New-Item -ItemType Directory -Force -Path $Work, $Indexed, $ToImport | Out-Null
$env:PEARL_PHOTOS_SETTINGS_PATH = Join-Path $Work "settings.json"

$report = [System.Collections.Generic.List[string]]::new()
function Add-Line([string] $text = "") { $report.Add($text); Write-Host $text }

function Invoke-Cli {
    [CmdletBinding(PositionalBinding = $false)]
    param(
        [int[]] $Expect = @(0),
        [Parameter(ValueFromRemainingArguments = $true)] [string[]] $CliArgs
    )
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    $output = & dotnet $AppDll @CliArgs 2>&1 | ForEach-Object { "$_" }
    $code = $LASTEXITCODE
    $watch.Stop()
    if ($Expect -notcontains $code) {
        $output | Write-Host
        throw "CLI exit code $code (expected $($Expect -join '/')): $($CliArgs -join ' ')"
    }

    return [pscustomobject]@{ Output = @($output); ExitCode = $code; Seconds = [Math]::Round($watch.Elapsed.TotalSeconds, 2) }
}

function Get-Value($result, [string] $label) {
    $line = $result.Output | Where-Object { $_ -like "$label*" } | Select-Object -First 1
    if (-not $line) { return "" }
    return ($line.Substring($label.Length)).Trim(" ", ":")
}

function Test-Output($result, [string] $pattern) {
    return [bool]($result.Output | Where-Object { $_ -like $pattern } | Select-Object -First 1)
}

function Get-Snapshot([string] $root) {
    if (-not (Test-Path -LiteralPath $root)) { return "" }
    $items = Get-ChildItem -LiteralPath $root -Recurse -File | Sort-Object FullName | ForEach-Object {
        "$($_.FullName.Substring($root.Length))|$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash)|$($_.Length)"
    }
    return ($items -join "`n")
}

function Assert-True([bool] $condition, [string] $message) {
    if (-not $condition) {
        Add-Line "- **FAILED:** $message"
        throw "QA check failed: $message"
    }

    Add-Line "- OK: $message"
}

# --- Fixture ----------------------------------------------------------------------------------------------------
$sampleFiles = @(Get-ChildItem -LiteralPath $Samples -File -Filter *.JPG | Sort-Object Name)
for ($index = 0; $index -lt 12; $index++) {
    $folder = Join-Path $Indexed ("2024/{0:D2}" -f (1 + $index % 6))
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    Copy-Item -LiteralPath $sampleFiles[$index % $sampleFiles.Count].FullName (Join-Path $folder ("IMG_{0:D4}.JPG" -f $index))
}
for ($index = 0; $index -lt 4; $index++) {
    $target = Join-Path $ToImport ("DSC_{0:D4}.JPG" -f $index)
    Copy-Item -LiteralPath $sampleFiles[($index + 5) % $sampleFiles.Count].FullName $target
    # Trailing bytes keep the JPEG readable and make it distinct from the indexed copies (no duplicate skipping).
    [System.IO.File]::AppendAllText($target, "pearl-qa-import-$index")
}

Add-Line "# Library Health QA"
Add-Line ""
Add-Line "Temporary fixture library only: $Work. Synthetic data; this is not a validation of a real library."
Add-Line ""

Add-Line "## 1. Healthy library"
Invoke-Cli --create-library $Library | Out-Null
$add = Invoke-Cli --add-library-folder $Library $Indexed
$folderId = Get-Value $add "Folder id"
Invoke-Cli --rescan-library-folder $Library $folderId | Out-Null
Invoke-Cli --import-folder $Library $ToImport | Out-Null
Invoke-Cli --generate-thumbnails $Library | Out-Null
$indexedBefore = Get-Snapshot $Indexed
$importSourceBefore = Get-Snapshot $ToImport
$managedBefore = Get-Snapshot (Join-Path $Library "Originals")
$health = Invoke-Cli --library-health-report $Library
Add-Line "- $(($health.Output | Select-Object -First 1)) ($($health.Seconds) s including process start; check itself $(Get-Value $health 'Elapsed ms') ms)"
Assert-True (Test-Output $health "Category database: Healthy*") "the catalog database is healthy"
Assert-True (Test-Output $health "Category folders: Healthy*") "the library folder is available"
$deep = Invoke-Cli --library-health-report $Library --deep --hash-originals
Assert-True (Test-Output $deep "Category managed: Healthy*") "deep check: every managed original matches its recorded SHA-256"
Add-Line "- Deep check: $(Get-Value $deep 'Elapsed ms') ms"

Add-Line ""
Add-Line "## 2. Catalog backup"
$backup = Invoke-Cli --backup-database $Library
Assert-True (Test-Output $backup "Database backup created:*") "a validated catalog backup is created"
$status = Invoke-Cli --recovery-status $Library
Assert-True (Test-Output $status "Backup:*valid (schema v*") "the backup is listed as valid"
Assert-True ((Get-Snapshot (Join-Path $Library "Originals")) -eq $managedBefore) "the backup did not touch any original"

Add-Line ""
Add-Line "## 3. Library folder unavailable"
$parked = "$Indexed (offline)"
Rename-Item -LiteralPath $Indexed -NewName (Split-Path $parked -Leaf)
Invoke-Cli --rescan-library-folder $Library $folderId | Out-Null
$offline = Invoke-Cli --library-health-report $Library
Assert-True (Test-Output $offline "Category folders: Unavailable*") "the folder is reported unavailable"
$summaryOffline = Invoke-Cli --library-summary $Library
Assert-True ((Get-Value $summaryOffline "Total assets") -eq "16") "all 16 items stay in the catalog while the folder is away"
New-Item -ItemType Directory -Force -Path $Indexed | Out-Null
Invoke-Cli --rescan-library-folder $Library $folderId | Out-Null
$emptyFolder = Invoke-Cli --library-health-report $Library
Assert-True (Test-Output $emptyFolder "Category folders: Unavailable*") "an empty folder in its place is not treated as 'everything deleted'"
Remove-Item -LiteralPath $Indexed
Rename-Item -LiteralPath $parked -NewName (Split-Path $Indexed -Leaf)
$back = Invoke-Cli --rescan-library-folder $Library $folderId
Assert-True ((Get-Value $back 'Missing source files') -eq "0" -and (Get-Value $back 'Indexed new assets') -eq "0") "when the folder returns nothing is missing or duplicated"

Add-Line ""
Add-Line "## 4. Broken thumbnail cache"
$thumbs = @(Get-ChildItem -LiteralPath (Join-Path $Library "Cache/Thumbnails") -Recurse -File -Filter *.jpg)
Remove-Item -LiteralPath $thumbs[0].FullName
Set-Content -LiteralPath $thumbs[1].FullName -Value "not a jpeg"
$orphanDir = Join-Path $Library "Cache/Thumbnails/qa"
New-Item -ItemType Directory -Force -Path $orphanDir | Out-Null
# T90: only files named the way Pearl names thumbnails (32 hex digits) count as unused cache; a photo someone put there never does.
[System.IO.File]::WriteAllBytes((Join-Path $orphanDir "0123456789abcdef0123456789abcdef.jpg"), [byte[]](0xFF, 0xD8, 0xFF, 0xE0))
$cacheReport = Invoke-Cli --library-health-report $Library --deep
Assert-True (Test-Output $cacheReport "Safe repair available: RequeueThumbnails*") "missing and damaged thumbnails are offered for regeneration"
Assert-True (Test-Output $cacheReport "Safe repair available: RemoveOrphanThumbnails*") "an unused cache file is found"
Assert-True (-not (Test-Output $cacheReport "*Corrupted*")) "a missing thumbnail is not called 'Corrupted'"

Add-Line ""
Add-Line "## 5. Abandoned staging and unknown files"
$unknownDir = Join-Path $Library "Staging/not-pearl"
New-Item -ItemType Directory -Force -Path $unknownDir | Out-Null
Set-Content -LiteralPath (Join-Path $unknownDir "keep-me.jpg") -Value "unknown"
Set-Content -LiteralPath (Join-Path $Library "Staging/loose.txt") -Value "unknown"
$staging = Invoke-Cli --staging-report $Library
Assert-True ([int](Get-Value $staging "Staging unknown (never removed)") -ge 2) "unknown staging content is classified as unknown"

Add-Line ""
Add-Line "## 6. Interrupted session (crash marker)"
Invoke-Cli --simulate-crashed-session $Library | Out-Null
$open = Invoke-Cli --open-library-check $Library
Assert-True (Test-Output $open "Previous shutdown: Abnormal") "the abnormal shutdown is detected"
Assert-True (Test-Output $open "Open state: Ready") "a crash alone is not reported as catalog damage"
$openAgain = Invoke-Cli --open-library-check $Library
Assert-True (Test-Output $openAgain "Previous shutdown: Clean") "a normal close is not a crash"

Add-Line ""
Add-Line "## 7. Safe repair"
$plan = Invoke-Cli --repair-safe $Library --deep
Add-Line "- Plan shown before anything changes: $((@($plan.Output | Where-Object { $_ -like 'Plan:*' }) -join '; '))"
Assert-True (Test-Output $plan "Nothing was changed*") "without --confirm nothing is changed"
$repair = Invoke-Cli --repair-safe $Library --deep --confirm
Add-Line "- $((@($repair.Output | Where-Object { $_ -like 'Repaired:*' }) -join '; '))"
Invoke-Cli --generate-thumbnails $Library | Out-Null
$afterRepair = Invoke-Cli --library-health-report $Library --deep
Assert-True (Test-Output $afterRepair "Category cache: Healthy*") "thumbnails are regenerated and the cache is healthy"
Assert-True (Test-Path -LiteralPath (Join-Path $unknownDir "keep-me.jpg")) "unknown staging files are kept"
Assert-True (Test-Path -LiteralPath (Join-Path $Library "Staging/loose.txt")) "a loose unknown staging file is kept"

Add-Line ""
Add-Line "## 8. Damaged catalog (on a COPY of the fixture library)"
$Copy = Join-Path $Work "Library copy"
Copy-Item -LiteralPath $Library -Destination $Copy -Recurse
$copyDb = Join-Path $Copy "Database/library.sqlite"
$stream = [System.IO.File]::Open($copyDb, [System.IO.FileMode]::Open)
try { $stream.SetLength([Math]::Floor($stream.Length / 2)) } finally { $stream.Dispose() }
$damaged = Invoke-Cli -Expect 3 --recovery-status $Copy
Assert-True (Test-Output $damaged "Catalog status: Truncated") "the damaged catalog is detected"
$refused = Invoke-Cli -Expect 2 --library-summary $Copy
Assert-True ($refused.ExitCode -eq 2) "normal commands refuse to run on the damaged catalog"
$damagedHash = (Get-FileHash -LiteralPath $copyDb -Algorithm SHA256).Hash
$dry = Invoke-Cli --restore-latest-backup $Copy
Assert-True (Test-Output $dry "Nothing was changed*") "restore needs explicit confirmation"
$restore = Invoke-Cli --restore-latest-backup $Copy --confirm
Add-Line "- $(($restore.Output | Where-Object { $_ -like 'Recovered from*' }) -join '')"
Add-Line "- $(($restore.Output | Where-Object { $_ -like 'Original damaged catalog preserved at*' }) -join '')"
$preserved = Get-Value $restore "Original damaged catalog preserved at"
Assert-True ((Test-Path -LiteralPath $preserved) -and ((Get-FileHash -LiteralPath $preserved -Algorithm SHA256).Hash -eq $damagedHash)) "the damaged catalog is preserved byte for byte"
$restored = Invoke-Cli --recovery-status $Copy
Assert-True (Test-Output $restored "Catalog status: Healthy") "the restored catalog is healthy"
$fixtureStatus = Invoke-Cli --recovery-status $Library
Assert-True (Test-Output $fixtureStatus "Catalog status: Healthy") "the fixture library itself was never damaged"

Add-Line ""
Add-Line "## 9. Originals"
Assert-True ((Get-Snapshot $Indexed) -eq $indexedBefore) "indexed originals are byte-for-byte unchanged after every step"
Assert-True ((Get-Snapshot $ToImport) -eq $importSourceBefore) "the imported source folder is unchanged"
Assert-True ((Get-Snapshot (Join-Path $Library "Originals")) -eq $managedBefore) "managed originals in the library are unchanged"

New-Item -ItemType Directory -Force -Path (Split-Path $OutputFile -Parent) | Out-Null
$report | Set-Content -LiteralPath $OutputFile
Remove-Item -LiteralPath $Work -Recurse -Force -ErrorAction SilentlyContinue
Write-Host "Library health QA written to $OutputFile"
