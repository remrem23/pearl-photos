param(
    # The release the testers have now (a git ref: a tag or commit). Its source builds the "before" Pearl.
    [Parameter(Mandatory = $true)] [string] $Previous,
    # A new folder of its own for this check (installs, libraries, logs). Nothing outside it is touched.
    [string] $Work = "",
    # The current package and test installer are already built (artifacts\), do not build them again.
    [switch] $SkipBuildCurrent
)

# T118 (the owner: a must): an update never loses data. Before every beta the PM runs:
#   pwsh scripts\check-upgrade.ps1 -Previous <ref of the beta testers have>
# 1. The previous release is built from its own source (a worktree of that ref), with its TEST installer (its own
#    AppId: an installed Pearl on this computer is never touched) and its zip.
# 2. Installer: the previous release is installed into <Work>\install; a library is made the previous release's way
#    (tools\upgrade-check, built against that source): a photo folder, a Live Photo, an album, a favorite, Trash, an
#    iPhone import from a pretend iPhone, a note in the work log. Snapshot. The current release is installed over it
#    and opens the library (its migrations run). Snapshot. Everything of before must be there after: rows, files, the
#    library's id, the settings. Then the test install is removed.
# 3. Zip: the same with the previous zip unzipped and the current zip unzipped over it.
# The result: <Work>\upgrade-check.md; exit code 0 when both pass.
$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest
$Repo = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
if (-not $Work) { $Work = Join-Path "G:\PearlPhotos-iPhoneTests\upgrade-check" (Get-Date -Format "yyyyMMdd-HHmmss") }
if (Test-Path $Work) { throw "$Work exists: give a new folder." }
New-Item -ItemType Directory -Path $Work | Out-Null
$Report = Join-Path $Work "upgrade-check.md"
function Say([string]$text) { $text | Tee-Object -FilePath $Report -Append }
function Run([string]$exe, [string[]]$arguments) {
    $output = & $exe @arguments 2>&1
    if ($LASTEXITCODE -ne 0) { $output | ForEach-Object { Say "    $_" }; throw "$exe $($arguments -join ' ') failed ($LASTEXITCODE)" }
    return $output
}

"# Update check: $Previous → current ($(git -C $Repo rev-parse --short HEAD)) $(Get-Date -Format 'yyyy-MM-dd HH:mm')" | Set-Content $Report

# 1. Both releases, their test installers and zips; the helper built against each source.
$PreviousSrc = Join-Path $Work "previous-src"
git -C $Repo worktree add --detach $PreviousSrc $Previous | Out-Null
try {
    Copy-Item -Recurse -Force (Join-Path $Repo "tools\upgrade-check") (Join-Path $PreviousSrc "tools")
    foreach ($tree in @($PreviousSrc) + $(if ($SkipBuildCurrent) { @() } else { @($Repo) })) {
        Run "pwsh" @("-NoProfile", "-File", (Join-Path $tree "scripts\package-release.ps1")) | Out-Null
        Run "pwsh" @("-NoProfile", "-File", (Join-Path $tree "scripts\package-installer.ps1"), "-TestNoRegister") | Out-Null
    }

    Run "dotnet" @("build", (Join-Path $PreviousSrc "tools\upgrade-check\PearlUpgradeSeeder.csproj"), "-c", "Release", "-o", (Join-Path $Work "helper-previous"), "-nologo", "-v", "q") | Out-Null
    Run "dotnet" @("build", (Join-Path $Repo "tools\upgrade-check\PearlUpgradeSeeder.csproj"), "-c", "Release", "-o", (Join-Path $Work "helper-current"), "-nologo", "-v", "q") | Out-Null
    $seed = Join-Path $Work "helper-previous\PearlUpgradeSeeder.exe"
    $check = Join-Path $Work "helper-current\PearlUpgradeSeeder.exe"
    $prevSetup = Get-ChildItem (Join-Path $PreviousSrc "artifacts") -Filter "*-setup-test.exe" | Select-Object -First 1
    $prevZip = Get-ChildItem (Join-Path $PreviousSrc "artifacts") -Filter "*-win-x64.zip" | Select-Object -First 1
    $newSetup = Get-ChildItem (Join-Path $Repo "artifacts") -Filter "*-setup-test.exe" | Sort-Object LastWriteTime | Select-Object -Last 1
    $newZip = Get-ChildItem (Join-Path $Repo "artifacts") -Filter "*-win-x64.zip" | Sort-Object LastWriteTime | Select-Object -Last 1
    Say "- Previous: $($prevSetup.Name), $($prevZip.Name); current: $($newSetup.Name), $($newZip.Name)"

    $fixtures = Join-Path $Repo "tests\PearlPhotos.Tests\Fixtures"
    $results = @()
    foreach ($kind in @("installer", "zip")) {
        $case = Join-Path $Work $kind
        $program = Join-Path $case "program"
        $library = Join-Path $case "library"
        $photos = Join-Path $case "photos"
        $iphone = Join-Path $case "iPhone"
        New-Item -ItemType Directory -Path $case | Out-Null
        $env:PEARL_PHOTOS_SETTINGS_PATH = Join-Path $case "settings.json"
        @{ onboarding_completed = $true; last_library_path = $library; open_with_asked = $true; theme = "Dark"; ui_language = "Russian" } |
            ConvertTo-Json | Set-Content $env:PEARL_PHOTOS_SETTINGS_PATH -Encoding UTF8

        if ($kind -eq "installer") {
            $p = Start-Process $prevSetup.FullName -ArgumentList @("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/DIR=`"$program`"", "/MERGETASKS=`"!desktopicon`"", "/LOG=`"$(Join-Path $case 'install-previous.log')`"") -PassThru -Wait
            if ($p.ExitCode -ne 0) { throw "previous setup exit $($p.ExitCode)" }
        } else {
            Expand-Archive -Path $prevZip.FullName -DestinationPath $program
        }

        $cli = Join-Path $program "Cli\PearlPhotos.App.exe"
        Say "- $($kind): previous $((Run $cli @('--version')) | Select-Object -First 1)"
        Run $seed @("seed", $library, $photos, $iphone, $fixtures) | ForEach-Object { Say "    $_" }
        Run $cli @("--library-summary", $library) | Out-Null
        Run $check @("snapshot", $library, $env:PEARL_PHOTOS_SETTINGS_PATH, (Join-Path $case "before.json"), $photos, $iphone) | ForEach-Object { Say "    $_" }

        if ($kind -eq "installer") {
            $p = Start-Process $newSetup.FullName -ArgumentList @("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/DIR=`"$program`"", "/MERGETASKS=`"!desktopicon`"", "/LOG=`"$(Join-Path $case 'install-current.log')`"") -PassThru -Wait
            if ($p.ExitCode -ne 0) { throw "current setup exit $($p.ExitCode)" }
        } else {
            Expand-Archive -Path $newZip.FullName -DestinationPath $program -Force
        }

        Say "- $($kind): current $((Run $cli @('--version')) | Select-Object -First 1)"
        # The current release opens the library as Pearl does when it starts: its migrations run.
        Run $cli @("--library-summary", $library) | Out-Null
        Run $check @("snapshot", $library, $env:PEARL_PHOTOS_SETTINGS_PATH, (Join-Path $case "after.json"), $photos, $iphone) | ForEach-Object { Say "    $_" }
        $compare = & $check compare (Join-Path $case "before.json") (Join-Path $case "after.json") 2>&1
        $compare | ForEach-Object { Say "    $_" }
        $results += [pscustomobject]@{ Kind = $kind; Passed = ($LASTEXITCODE -eq 0) }

        if ($kind -eq "installer") {
            $uninstaller = Join-Path $program "unins000.exe"
            if (Test-Path $uninstaller) {
                Start-Process $uninstaller -ArgumentList @("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART") -Wait | Out-Null
                $clock = [Diagnostics.Stopwatch]::StartNew()
                while ((Test-Path $uninstaller) -and $clock.Elapsed.TotalSeconds -lt 60) { Start-Sleep -Milliseconds 500 }
                Say "- installer: test install removed; the library stays: $(Test-Path (Join-Path $library 'Database'))"
            }
        }
    }
}
finally {
    git -C $Repo worktree remove --force $PreviousSrc 2>$null | Out-Null
}

Say ""
foreach ($result in $results) { Say "- $($result.Kind): $(if ($result.Passed) { 'PASS' } else { 'FAIL' })" }
if ($results.Count -eq 2 -and -not ($results | Where-Object { -not $_.Passed })) { Say "UPDATE CHECK PASSED"; exit 0 }
Say "UPDATE CHECK FAILED"
exit 1
