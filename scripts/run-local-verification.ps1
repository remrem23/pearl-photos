param(
    # T154: about 2 minutes: whitespace check, restore, build, and the tests not marked Slow. Before a report.
    [switch] $Quick,
    # Default (the PM, once before a beta): every test (Slow ones too), smoke, QA scenarios, NuGet audit, performance QA
    # (10k desktop run), design capture, publish and publish smoke.
    [switch] $Full,
    # Full plus the long performance run (10k and 50k desktop runs with a 10-minute session each), the library
    # health benchmark and the thumbnail benchmark on 1k / 10k / 50k generated JPEG files (about 10 GB of temporary
    # disk space, about 45-60 minutes).
    [switch] $Perf,
    # Branch the whitespace check compares against (git diff --check <base>...HEAD).
    [string] $BaseBranch = "main"
)

# The local quality gate. One command answers "can this be merged?": every step writes a log, SUMMARY.md lists the
# commit, the working tree state, the time and outcome of every step and the verdict, and the exit code is 0 only
# when every required step passed. Informational steps (performance, design capture, benchmarks) never change the
# verdict. See docs/TESTING.md, "Before merging".
#
# Builds: the gate builds into artifacts/gate-build (PEARL_BUILD_ROOT, see Directory.Build.props), never into
# src/*/bin and obj, and publishes into artifacts/gate-build/publish. So update-dev.cmd, which builds src/*/bin and
# artifacts/PearlPhotos-dev-win-x64, can run at the same time without removing the files a gate step runs (T38).
#
# Data safety: libraries are created only under the temp directory, results go to the ignored artifacts/ folder,
# and PEARL_PHOTOS_SETTINGS_PATH points at a throwaway file so the developer's own settings (last library, theme)
# are never read or written. Your photo libraries are not opened.

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

if (@($Quick, $Full, $Perf | Where-Object { $_ }).Count -gt 1) {
    Write-Error "Choose one profile: -Quick, -Full or -Perf."
    exit 2
}
$RunProfile = if ($Quick) { "Quick" } elseif ($Perf) { "Perf" } else { "Full" }

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
Set-Location $RepoRoot
$Stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$RunsRoot = Join-Path $RepoRoot "artifacts/local-verification"
$OutDir = Join-Path $RunsRoot $Stamp
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$Shell = if (Get-Command pwsh -ErrorAction SilentlyContinue) { "pwsh" } else { "powershell" }
$Solution = Join-Path $RepoRoot "PearlPhotos.sln"

# Own build output, separate from update-dev.cmd and IDE builds; one gate at a time uses it.
$GateBuildRoot = Join-Path $RepoRoot "artifacts/gate-build"
New-Item -ItemType Directory -Force -Path $GateBuildRoot | Out-Null
try {
    $GateLock = [System.IO.File]::Open((Join-Path $GateBuildRoot ".gate.lock"), [System.IO.FileMode]::OpenOrCreate, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
}
catch {
    Write-Error "Another local verification run is using artifacts/gate-build. Wait for it to finish, then run again."
    exit 2
}
$env:PEARL_BUILD_ROOT = $GateBuildRoot
$GatePublishRoot = Join-Path $GateBuildRoot "publish"
. (Join-Path $PSScriptRoot "build-output.ps1")
$AppDll = Get-PearlAppDll
$TestFilter = "Category!=Hardware&Category!=RealIPhone&Category!=DeviceIntegration&Category!=RealRecycleBin"
# T154: Quick leaves out the tests marked [Trait("Category", "Slow")] (windows, the pretend iPhone's waits, packaging,
# large volumes; see docs/TESTING.md); Full runs them all.
$TestScope = "all except Hardware / RealIPhone / DeviceIntegration / RealRecycleBin"
if ($RunProfile -eq "Quick") {
    $TestFilter += "&Category!=Slow"
    $TestScope = "Quick: not Slow, Hardware, RealIPhone, DeviceIntegration or RealRecycleBin"
}
# T182: the tests that measure time in ms ([Trait("Category", "Timing")]) run in a step of their own, after the others,
# in a fresh test host: in the same run as hundreds of other tests their measures caught the leftovers of the tests before
# them (a scrubber frame of 1 097 ms, a catalog wait of 3.6 s in a -Full that passed alone). Their limits are unchanged.
$TimingFilter = "$TestFilter&Category=Timing"
$TestFilter += "&Category!=Timing"
$Invariant = [System.Globalization.CultureInfo]::InvariantCulture
$results = [System.Collections.Generic.List[object]]::new()
$runWatch = [System.Diagnostics.Stopwatch]::StartNew()

$SettingsDir = Join-Path ([System.IO.Path]::GetTempPath()) ("pearl-verify-settings-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $SettingsDir | Out-Null
$env:PEARL_PHOTOS_SETTINGS_PATH = Join-Path $SettingsDir "settings.json"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"

$Commit = (git rev-parse HEAD).Trim()
$Branch = (git rev-parse --abbrev-ref HEAD).Trim()
$DirtyAtStart = @(git status --porcelain)

function Format-Duration([TimeSpan] $Span) {
    return "{0}:{1:00}" -f [int][Math]::Floor($Span.TotalMinutes), $Span.Seconds
}

function Add-Result([string] $Key, [string] $Name, [string] $Kind, [string] $Status, [TimeSpan] $Elapsed, [string] $Log) {
    $results.Add([pscustomobject]@{ Key = $Key; Step = $Name; Kind = $Kind; Status = $Status; Time = (Format-Duration $Elapsed); Log = $Log })
    $color = if ($Status -eq "passed") { "Green" } elseif ($Kind -eq "required" -or $Status -like "FAILED*") { "Red" } else { "Yellow" }
    Write-Host "--- ${Name}: $Status ($(Format-Duration $Elapsed))" -ForegroundColor $color
}

function Test-StepPassed([string] $Key) {
    return @($results | Where-Object { $_.Key -eq $Key -and $_.Status -eq "passed" }).Count -gt 0
}

# Runs one step, logs its output and records the outcome. A step whose prerequisites did not pass is skipped.
function Invoke-Step {
    param(
        [string] $Key,
        [string] $Name,
        [ValidateSet("required", "info")] [string] $Kind,
        [string[]] $DependsOn = @(),
        [scriptblock] $Action
    )

    $log = "{0:00}-{1}.log" -f ($results.Count + 1), $Key
    $missing = @($DependsOn | Where-Object { -not (Test-StepPassed $_) })
    if ($missing.Count -gt 0) {
        Add-Result $Key $Name $Kind "skipped ($($missing -join ', ') did not pass)" ([TimeSpan]::Zero) ""
        return
    }

    Write-Host ""
    Write-Host "=== $Name ===" -ForegroundColor Cyan
    $logPath = Join-Path $OutDir $log
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    $status = "passed"
    $global:LASTEXITCODE = 0
    # Tools write progress to stderr; with "Stop" Windows PowerShell 5.1 would treat that as a failure.
    $ErrorActionPreference = "Continue"
    try {
        & $Action 2>&1 | ForEach-Object {
            if ($_ -is [System.Management.Automation.ErrorRecord]) {
                if ($_.TargetObject -is [string]) { $_.TargetObject } else { $_.Exception.Message }
            }
            else {
                "$_"
            }
        } | Tee-Object -FilePath $logPath
        if ($LASTEXITCODE -ne 0) {
            $status = "FAILED (exit code $LASTEXITCODE)"
        }
    }
    catch {
        $status = "FAILED: $($_.Exception.Message)"
        $_ | Out-String | Add-Content -LiteralPath $logPath
    }

    $watch.Stop()
    Add-Result $Key $Name $Kind $status $watch.Elapsed $log
}

function Invoke-Script([string] $RelativePath, [string[]] $Arguments = @()) {
    $global:LASTEXITCODE = 0
    & $Shell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $RepoRoot $RelativePath) @Arguments
}

# pwsh -File passes "10000,50000" to an [int[]] parameter as the number 1000050000; -Command parses the list.
function Invoke-ScriptCommand([string] $RelativePath, [string] $Arguments) {
    $global:LASTEXITCODE = 0
    $path = (Join-Path $RepoRoot $RelativePath).Replace("'", "''")
    & $Shell -NoProfile -ExecutionPolicy Bypass -Command "& '$path' $Arguments; exit `$LASTEXITCODE"
}

function Invoke-Native([string] $FilePath, [string[]] $Arguments) {
    $global:LASTEXITCODE = 0
    & $FilePath @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$FilePath $($Arguments -join ' ') exited with $LASTEXITCODE" }
}

# ---- Quick ----

Invoke-Step "environment" "Environment" "info" -Action {
    "Profile: $RunProfile"
    "Commit: $Commit ($Branch)"
    "Machine: $env:COMPUTERNAME, $([Environment]::ProcessorCount) logical CPUs, $([Environment]::OSVersion.VersionString)"
    "Shell: $Shell; this script runs in PowerShell $($PSVersionTable.PSVersion)"
    "Settings file for this run: $env:PEARL_PHOTOS_SETTINGS_PATH"
    "Build output for this run: $env:PEARL_BUILD_ROOT (separate from src/*/bin used by update-dev.cmd)"
    dotnet --version
    dotnet --list-sdks
}

$treeWatch = [System.Diagnostics.Stopwatch]::StartNew()
$DirtyAtStart | Set-Content -LiteralPath (Join-Path $OutDir "working-tree-start.txt")
$treeStatus = if ($DirtyAtStart.Count -eq 0) { "passed" } else { "WARNING: $($DirtyAtStart.Count) uncommitted or untracked files; the verdict covers the files on disk, not commit $($Commit.Substring(0, 10))" }
Add-Result "tree" "Working tree is clean" "info" $treeStatus $treeWatch.Elapsed "working-tree-start.txt"

Invoke-Step "diffcheck" "Whitespace errors (git diff --check)" "required" -Action {
    $failed = $false
    "Uncommitted changes:"
    git diff --check
    if ($LASTEXITCODE -ne 0) { $failed = $true }
    git diff --cached --check
    if ($LASTEXITCODE -ne 0) { $failed = $true }
    git rev-parse --verify --quiet "$BaseBranch^{commit}" | Out-Null
    if ($LASTEXITCODE -eq 0) {
        "Commits since ${BaseBranch}:"
        git diff --check "$BaseBranch...HEAD"
        if ($LASTEXITCODE -ne 0) { $failed = $true }
    }
    else {
        "Base branch '$BaseBranch' not found: only uncommitted changes were checked."
    }
    $global:LASTEXITCODE = 0
    if ($failed) { throw "git diff --check found whitespace errors (listed above)" }
}

Invoke-Step "restore" "Restore" "required" -Action {
    Invoke-Native "dotnet" @("restore", $Solution, "-m:1", "--disable-build-servers")
}

Invoke-Step "build" "Build (Debug)" "required" -DependsOn "restore" -Action {
    Invoke-Native "dotnet" @("build", $Solution, "--no-restore", "-m:1", "--disable-build-servers")
}

$TestCounts = $null
# One dotnet test run with its own trx; its counts are added to $TestCounts, its failures to TEST_FAILURES.md.
function Invoke-TestRun([string] $Filter, [string] $TrxName) {
    $resultsDir = Join-Path $OutDir "test-results"
    $trxPath = Join-Path $resultsDir $TrxName
    $global:LASTEXITCODE = 0
    dotnet test $Solution --no-build -m:1 --disable-build-servers --filter $Filter `
        --logger "trx;LogFileName=$TrxName" --logger "console;verbosity=minimal" --results-directory $resultsDir
    $testExit = $LASTEXITCODE
    if (-not (Test-Path -LiteralPath $trxPath)) {
        $trxPath = Get-ChildItem -LiteralPath $resultsDir -Filter $TrxName -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
    }
    if ($trxPath -and (Test-Path -LiteralPath $trxPath)) {
        [xml] $xml = Get-Content -LiteralPath $trxPath -Raw
        $counters = $xml.TestRun.ResultSummary.Counters
        $before = if ($script:TestCounts) { $script:TestCounts } else { [pscustomobject]@{ Total = 0; Passed = 0; Failed = 0; Skipped = 0 } }
        $script:TestCounts = [pscustomobject]@{
            Total = $before.Total + [int]$counters.total
            Passed = $before.Passed + [int]$counters.passed
            Failed = $before.Failed + [int]$counters.failed
            Skipped = $before.Skipped + [int]$counters.total - [int]$counters.executed
        }
        $failures = @($xml.TestRun.Results.UnitTestResult | Where-Object { $_.outcome -eq "Failed" } | ForEach-Object {
            "## $($_.testName)`n`n$($_.Output.ErrorInfo.Message)`n`n$($_.Output.ErrorInfo.StackTrace)`n"
        })
        if ($failures.Count -gt 0) {
            $failures | Add-Content -LiteralPath (Join-Path $OutDir "TEST_FAILURES.md") -Encoding UTF8
        }
    }
    $global:LASTEXITCODE = $testExit
}

Invoke-Step "test" "Tests ($TestScope; not Timing)" "required" -DependsOn "build" -Action {
    Invoke-TestRun $TestFilter "test-results.trx"
}

# T182: after the others, alone, so that a slow measure means a slow Pearl (each failure also says how busy the
# computer was meanwhile).
Invoke-Step "timing-tests" "Timing tests (ms limits; alone, after the other tests)" "required" -DependsOn "build" -Action {
    Invoke-TestRun $TimingFilter "timing-results.trx"
}

# ---- Full ----

if ($RunProfile -ne "Quick") {
    # T154: the smoke starts the CLI and the desktop app (about 40 s): in the full run only.
    Invoke-Step "smoke" "Smoke (CLI and Desktop, scripts/smoke.ps1)" "required" -DependsOn "build" -Action {
        Invoke-Script "scripts/smoke.ps1" @("-NoBuild")
    }

    $qaDir = Join-Path $OutDir "qa"

    Invoke-Step "qa-folders" "QA: library folders and thumbnails" "required" -DependsOn "build" -Action {
        Invoke-Script "scripts/qa-library-folders.ps1" @("-NoBuild", "-OutputFile", (Join-Path $qaDir "QA_EVIDENCE.md"))
    }

    Invoke-Step "qa-health" "QA: library health and recovery" "required" -DependsOn "build" -Action {
        Invoke-Script "scripts/qa-library-health.ps1" @("-NoBuild", "-OutputFile", (Join-Path $qaDir "LIBRARY_HEALTH_QA.md"))
    }

    # Runs before the publish: publish-dev.ps1 deletes the Desktop project's obj folder (project.assets.json).
    Invoke-Step "nuget-audit" "NuGet audit (known vulnerable packages, transitive included)" "required" -DependsOn "restore" -Action {
        # JSON, not the console text: the text is localized with the SDK's UI language.
        $global:LASTEXITCODE = 0
        $json = (dotnet list $Solution package --vulnerable --include-transitive --format json) -join "`n"
        $listExit = $LASTEXITCODE
        if ($listExit -ne 0) { $json; throw "dotnet list package --vulnerable exited with $listExit (no network access to the package source?)" }
        $report = $json | ConvertFrom-Json
        $findings = [System.Collections.Generic.List[string]]::new()
        foreach ($project in @($report.projects)) {
            $projectName = [System.IO.Path]::GetFileNameWithoutExtension($project.path)
            foreach ($problem in @($project.PSObject.Properties | Where-Object { $_.Name -eq "problems" } | ForEach-Object { $_.Value })) {
                $findings.Add("${projectName}: audit problem: $($problem.text)")
            }
            foreach ($framework in @($project.PSObject.Properties | Where-Object { $_.Name -eq "frameworks" } | ForEach-Object { $_.Value })) {
                foreach ($kind in "topLevelPackages", "transitivePackages") {
                    foreach ($package in @($framework.PSObject.Properties | Where-Object { $_.Name -eq $kind } | ForEach-Object { $_.Value })) {
                        foreach ($vulnerability in @($package.vulnerabilities)) {
                            $findings.Add("${projectName} ($($framework.framework), $kind): $($package.id) $($package.resolvedVersion) - $($vulnerability.severity) $($vulnerability.advisoryurl)")
                        }
                    }
                }
            }
        }
        "Projects audited: $(@($report.projects).Count); sources: $(@($report.sources) -join ', ')"
        if ($findings.Count -gt 0) {
            $findings
            throw "$($findings.Count) vulnerable package(s) or audit problem(s) (listed above)"
        }
        "No known vulnerable packages."
        $global:LASTEXITCODE = 0
    }

    $perfDir = Join-Path $OutDir "performance"
    $perfArgs = "-NoBuild -OutputDirectory '$($perfDir.Replace("'", "''"))'"
    if ($RunProfile -eq "Perf") {
        $perfName = "Performance QA (catalog 1k-100k, desktop 10k + 50k, 10-minute sessions)"
        $perfArgs += " -DesktopSizes 10000,50000 -LongSessionMinutes 10"
    }
    else {
        $perfName = "Performance QA (catalog 10k + 50k, desktop 10k)"
        $perfArgs += " -CatalogSizes 10000,50000 -DesktopSizes 10000"
    }
    Invoke-Step "performance" $perfName "info" -DependsOn "build" -Action {
        Invoke-ScriptCommand "scripts/qa-performance.ps1" $perfArgs
    }

    Invoke-Step "design-capture" "Design capture (page screenshots)" "info" -DependsOn "build" -Action {
        Invoke-Script "scripts/capture-design.ps1" @("-NoBuild", "-OutputDirectory", (Join-Path $OutDir "design-capture"))
    }

    if ($RunProfile -eq "Perf") {
        $benchDir = Join-Path $OutDir "benchmark"
        New-Item -ItemType Directory -Force -Path $benchDir | Out-Null

        Invoke-Step "health-benchmark" "Library health benchmark (synthetic 1k / 10k / 50k)" "info" -DependsOn "build" -Action {
            $work = Join-Path ([System.IO.Path]::GetTempPath()) ("pearl-health-benchmark-" + [Guid]::NewGuid().ToString("N"))
            $lines = @("# Library health benchmark (synthetic catalogs, not a real library)", "")
            try {
                foreach ($count in 1000, 10000, 50000) {
                    $dir = Join-Path $work "n$count"
                    Invoke-Native "dotnet" @($AppDll, "--create-synthetic-library", $dir, "$count") | Out-Null
                    $lines += "## $count assets"
                    $lines += @(Invoke-Native "dotnet" @($AppDll, "--health-benchmark", $dir) | ForEach-Object { "- $_" })
                    $lines += ""
                    Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
                }
            }
            finally {
                Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
            }
            $lines | Set-Content -LiteralPath (Join-Path $benchDir "HEALTH_BENCHMARK.md") -Encoding UTF8
            $lines
        }

        $runs = @(
            @{ Count = 1000; Width = 4032; Height = 3024; Cold = 600 },
            @{ Count = 10000; Width = 1600; Height = 1200; Cold = 600 },
            @{ Count = 50000; Width = 800; Height = 600; Cold = 900 }
        )
        foreach ($run in $runs) {
            Invoke-Step "benchmark-$($run.Count)" "Thumbnail benchmark ($($run.Count) generated JPEG files)" "info" -DependsOn "build" -Action {
                $dir = Join-Path ([System.IO.Path]::GetTempPath()) ("pearl-bench-" + [Guid]::NewGuid().ToString("N"))
                try {
                    Invoke-Native "dotnet" @($AppDll, "--benchmark-thumbnails", $dir, "$($run.Count)", "--width", "$($run.Width)", "--height", "$($run.Height)",
                        "--max-cold-seconds", "$($run.Cold)", "--report", (Join-Path $benchDir "BENCHMARK-$($run.Count).md"))
                }
                finally {
                    Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
                }
            }
        }
    }

    # The publish goes last: publish-dev.ps1 deletes the Desktop project's bin and obj folders (the gate's own, under
    # artifacts/gate-build), which the Debug steps above use. It publishes into the gate's folder, not into
    # artifacts/PearlPhotos-dev-win-x64 (the package update-dev.cmd makes).
    Invoke-Step "publish" "Publish (scripts/publish-dev.ps1)" "required" -DependsOn "build" -Action {
        Invoke-Script "scripts/publish-dev.ps1" @("-ArtifactRoot", $GatePublishRoot)
    }

    Invoke-Step "publish-smoke" "Publish smoke (published exe)" "required" -DependsOn "publish" -Action {
        Invoke-Script "scripts/smoke-publish.ps1" @("-NoPublish", "-ArtifactRoot", $GatePublishRoot)
    }

    Invoke-Step "published-cache" "Thumbnail cache of the published build" "required" -DependsOn "publish" -Action {
        $cli = Join-Path $GatePublishRoot "Cli/PearlPhotos.App.exe"
        if (-not (Test-Path $cli)) { throw "Published CLI not found: $cli" }
        $work = Join-Path ([System.IO.Path]::GetTempPath()) ("pearl-pubcheck-" + [Guid]::NewGuid().ToString("N"))
        $library = Join-Path $work "Library"
        $media = Join-Path $work "Media"
        New-Item -ItemType Directory -Force -Path $media | Out-Null
        Copy-Item (Join-Path $RepoRoot "tools/design-capture/samples/*.JPG") $media
        Copy-Item (Join-Path $RepoRoot "tests/PearlPhotos.Tests/Fixtures/Video/black-start-h264.mp4") $media
        $mediaCount = @(Get-ChildItem $media -File).Count
        try {
            Invoke-Native $cli @("--create-library", $library) | Out-Null
            $add = Invoke-Native $cli @("--add-library-folder", $library, $media)
            $add
            $id = (($add | Where-Object { $_ -like "Folder id:*" }) -replace "Folder id:", "").Trim()
            Invoke-Native $cli @("--rescan-library-folder", $library, $id)
            Invoke-Native $cli @("--generate-thumbnails", $library)
            $files = @(Get-ChildItem (Join-Path $library "Cache/Thumbnails") -Recurse -Filter *.jpg)
            "Thumbnail files in the library cache: $($files.Count)"
            if ($files.Count -gt 0) { "Example: $($files[0].FullName.Substring($library.Length))" }
            $after = @(Get-ChildItem $media -File).Count
            "Files in the media folder after indexing: $after ($mediaCount expected: nothing written next to originals)"
            if ($files.Count -lt $mediaCount) { throw "Expected $mediaCount thumbnails (photos and 1 video), found $($files.Count)." }
            if ($after -ne $mediaCount) { throw "The media folder changed: $after files instead of $mediaCount." }
        }
        finally {
            Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

# ---- Verdict, performance comparison, SUMMARY.md ----

$ErrorActionPreference = "Continue"
$DirtyAtEnd = @(git status --porcelain)
$changedByRun = @(@($DirtyAtEnd | Where-Object { $DirtyAtStart -notcontains $_ }) + @($DirtyAtStart | Where-Object { $DirtyAtEnd -notcontains $_ }))
if ($changedByRun.Count -gt 0) {
    $changedByRun | Set-Content -LiteralPath (Join-Path $OutDir "working-tree-changed-by-run.txt")
    Add-Result "tree-after" "Working tree unchanged by the run" "required" "FAILED: the run changed $($changedByRun.Count) tracked or unignored files" ([TimeSpan]::Zero) "working-tree-changed-by-run.txt"
}

$failedRequired = @($results | Where-Object { $_.Kind -eq "required" -and $_.Status -ne "passed" })
$Verdict = if ($failedRequired.Count -eq 0) { "PASS" } else { "FAIL" }

function Read-PerfMetrics([string] $JsonPath) {
    $data = Get-Content -LiteralPath $JsonPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $segments = @($data.Segments | Where-Object { $_.Name -notlike "Long session*" })
    $scroll = $segments | Where-Object { $_.Name -like "Scroll 10 s*" } | Select-Object -First 1
    $fast = $segments | Where-Object { $_.Name -like "Fast continuous scroll*" } | Select-Object -First 1
    $firstViewport = $data.milestones | Where-Object { $_.Name -like "*first viewport thumbnails ready" } | Select-Object -First 1
    $shell = $data.milestones | Where-Object { $_.Name -like "*shell visible" } | Select-Object -First 1
    # Memory rows: | When | Working set MB | Private MB | Managed heap MB | GC 0/1/2 | ...
    $afterScenario = @($data.memory | Where-Object { $_ -like "| After scenario |*" } | Select-Object -First 1)
    $workingSet = $null
    $private = $null
    if ($afterScenario.Count -gt 0) {
        $cells = $afterScenario[0].Trim("|").Split("|") | ForEach-Object { $_.Trim() }
        $workingSet = [double]$cells[1]
        $private = [double]$cells[2]
    }
    $metric = { param($value) if ($null -eq $value) { $null } else { [double]$value } }
    return [ordered]@{
        "Startup: process start -> shell visible, ms" = (& $metric ($shell | ForEach-Object { $_.Ms }))
        "Startup: process start -> first viewport thumbnails, ms" = (& $metric ($firstViewport | ForEach-Object { $_.Ms }))
        "Input latency p95, steady scroll, ms" = (& $metric ($scroll | ForEach-Object { $_.InputLatencyP95Ms }))
        "Input latency p95, fast scroll, ms" = (& $metric ($fast | ForEach-Object { $_.InputLatencyP95Ms }))
        "UI stalls > 50 ms (whole scenario)" = [double](($segments | Measure-Object -Property UiStallsOver50Ms -Sum).Sum)
        "Gen2 collections (whole scenario)" = [double](($segments | ForEach-Object { $_.Counters.Gen2Collections } | Measure-Object -Sum).Sum)
        "Working set after scenario, MB" = $workingSet
        "Private bytes after scenario, MB" = $private
    }
}

function Format-Number($Value) {
    if ($null -eq $Value) { return "n/a" }
    return ([Math]::Round([double]$Value, 0)).ToString("0", $Invariant)
}

$perfLines = [System.Collections.Generic.List[string]]::new()
$currentPerfDir = Join-Path $OutDir "performance"
$currentReports = @(Get-ChildItem -LiteralPath $currentPerfDir -Filter "desktop-*.json" -ErrorAction SilentlyContinue | Sort-Object { [int]($_.BaseName -replace "\D", "") })
foreach ($report in $currentReports) {
    $previous = Get-ChildItem -LiteralPath $RunsRoot -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -lt $Stamp } | Sort-Object Name -Descending |
        ForEach-Object { Join-Path $_.FullName "performance/$($report.Name)" } |
        Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    $previousLabel = if ($previous) { "run $(Split-Path (Split-Path (Split-Path $previous -Parent) -Parent) -Leaf)" } else { $null }
    if (-not $previous) {
        $standalone = Join-Path $RepoRoot "artifacts/performance/$($report.Name)"
        if (Test-Path -LiteralPath $standalone) {
            $previous = $standalone
            $previousLabel = "artifacts/performance (standalone qa-performance.ps1 run, $((Get-Item $standalone).LastWriteTime.ToString('yyyy-MM-dd HH:mm')))"
        }
    }

    $size = $report.BaseName -replace "\D", ""
    $perfLines.Add("### Desktop run, $size assets")
    $perfLines.Add("")
    try {
        $now = Read-PerfMetrics $report.FullName
        $before = if ($previous) { Read-PerfMetrics $previous } else { $null }
        if ($before) { $perfLines.Add("Compared with $previousLabel. Lower is better; WORSE marks a change of more than +25 %.") }
        else { $perfLines.Add("No earlier run with this report to compare with.") }
        $perfLines.Add("")
        $perfLines.Add("| Metric | Previous | This run | Change |")
        $perfLines.Add("| --- | --- | --- | --- |")
        foreach ($name in $now.Keys) {
            $value = $now[$name]
            $old = if ($before) { $before[$name] } else { $null }
            $change = ""
            if ($null -ne $old -and $null -ne $value) {
                $delta = $value - $old
                $change = ($(if ($delta -ge 0) { "+" } else { "" }) + (Format-Number $delta))
                if ($old -gt 0) {
                    $percent = $delta / $old * 100
                    $change += " (" + ($(if ($percent -ge 0) { "+" } else { "" })) + ([Math]::Round($percent, 0)).ToString("0", $Invariant) + " %)"
                    if ($percent -gt 25 -and $delta -ge 3) { $change += " WORSE" }
                }
            }
            $perfLines.Add("| $name | $(Format-Number $old) | $(Format-Number $value) | $change |")
        }
    }
    catch {
        $perfLines.Add("Comparison failed: $($_.Exception.Message)")
    }
    $perfLines.Add("")
}

$summary = [System.Collections.Generic.List[string]]::new()
$summary.Add("# Local verification ${Stamp}: $Verdict")
$summary.Add("")
$summary.Add("- Verdict: **$Verdict** ($(if ($Verdict -eq 'PASS') { 'every required step passed' } else { "$($failedRequired.Count) required step(s) did not pass: $(($failedRequired | ForEach-Object { $_.Step }) -join '; ')" }))")
$summary.Add("- Profile: $RunProfile")
$summary.Add("- Commit: $Commit")
$summary.Add("- Branch: $Branch")
$summary.Add("- Working tree at start: $(if ($DirtyAtStart.Count -eq 0) { 'clean' } else { "dirty ($($DirtyAtStart.Count) files, see working-tree-start.txt)" })")
$summary.Add("- Build output: artifacts/gate-build (separate from src/*/bin and the update-dev package)")
if ($TestCounts) {
    $summary.Add("- Tests: $($TestCounts.Passed) passed, $($TestCounts.Failed) failed, $($TestCounts.Skipped) skipped ($($TestCounts.Total) total)")
}
$summary.Add("- Total time: $(Format-Duration $runWatch.Elapsed)")
$summary.Add("- Machine: $env:COMPUTERNAME, $([Environment]::ProcessorCount) logical CPUs")
$summary.Add("")
$summary.Add("| Step | Kind | Result | Time (m:ss) | Log |")
$summary.Add("| --- | --- | --- | --- | --- |")
foreach ($result in $results) {
    $summary.Add("| $($result.Step) | $($result.Kind) | $($result.Status) | $($result.Time) | $($result.Log) |")
}
$summary.Add("")
$summary.Add("Required steps decide the verdict and the exit code. Informational steps are reported only.")
if ($perfLines.Count -gt 0) {
    $summary.Add("")
    $summary.Add("## Performance (synthetic library, informational)")
    $summary.Add("")
    $summary.Add("Full reports: performance/PERFORMANCE.md and performance/desktop-*.md.")
    $summary.Add("")
    $summary.AddRange($perfLines)
}

$summaryPath = Join-Path $OutDir "SUMMARY.md"
$summary | Set-Content -LiteralPath $summaryPath -Encoding UTF8
$zip = Join-Path $RepoRoot "artifacts/local-verification-$Stamp.zip"
Compress-Archive -Path (Join-Path $OutDir "*") -DestinationPath $zip -Force
Remove-Item -LiteralPath $SettingsDir -Recurse -Force -ErrorAction SilentlyContinue
$GateLock.Dispose()

Write-Host ""
$summary | ForEach-Object { Write-Host $_ }
Write-Host ""
Write-Host "Summary: $summaryPath"
Write-Host "Archive: $zip"
if ($Verdict -eq "PASS") {
    Write-Host "VERDICT: PASS - ready to merge" -ForegroundColor Green
    exit 0
}
Write-Host "VERDICT: FAIL - do not merge" -ForegroundColor Red
exit 1
