$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

# This release smoke is hardware-neutral. Physical iPhone checks require the explicit real-device script.

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$PackageScript = Join-Path $RepoRoot "scripts\package-release.ps1"
$VerifyScript = Join-Path $RepoRoot "scripts\verify-release.ps1"
. (Join-Path $PSScriptRoot "release-version.ps1")
$ExpectedVersion = Get-PearlVersion -RepoRoot $RepoRoot
$ReleaseName = Get-PearlReleaseName -RepoRoot $RepoRoot
$ReleaseRoot = Join-Path $RepoRoot "artifacts\$ReleaseName"
$ReleaseZip = Join-Path $RepoRoot "artifacts\$ReleaseName.zip"
$ReleaseZipChecksum = "$ReleaseZip.sha256"
$DesktopExe = Join-Path $ReleaseRoot "Desktop\PearlPhotos.Desktop.exe"
$CliExe = Join-Path $ReleaseRoot "Cli\PearlPhotos.App.exe"

Add-Type -AssemblyName System.Drawing

function New-SmokeImage {
    param(
        [Parameter(Mandatory = $true)]
        [string] $Path,
        [Parameter(Mandatory = $true)]
        [ValidateSet("Png", "Jpeg")]
        [string] $Format
    )

    $bitmap = New-Object System.Drawing.Bitmap 640, 480
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        if ($Format -eq "Png") {
            $graphics.Clear([System.Drawing.Color]::FromArgb(174, 231, 232))
            $bitmap.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
        }
        else {
            $graphics.Clear([System.Drawing.Color]::FromArgb(200, 182, 255))
            $bitmap.Save($Path, [System.Drawing.Imaging.ImageFormat]::Jpeg)
        }
    }
    finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

function Assert-OutputContains {
    param(
        [Parameter(Mandatory = $true)]
        [object[]] $Output,
        [Parameter(Mandatory = $true)]
        [string] $Expected
    )

    $text = $Output -join "`n"
    if (-not $text.Contains($Expected)) {
        Write-Error "Release smoke failed: expected output to contain '$Expected'."
        exit 1
    }
}

function Assert-FileExists {
    param([Parameter(Mandatory = $true)][string] $Path)

    if (-not (Test-Path $Path -PathType Leaf)) {
        Write-Error "Release smoke failed: expected file was missing: $Path"
        exit 1
    }
}

function Get-OutputValue {
    param(
        [Parameter(Mandatory = $true)]
        [object[]] $Output,
        [Parameter(Mandatory = $true)]
        [string] $Prefix
    )

    $line = $Output | Where-Object { $_.StartsWith($Prefix) } | Select-Object -First 1
    if (-not $line) {
        Write-Error "Release smoke failed: expected output line starting with '$Prefix'."
        exit 1
    }

    return $line.Substring($Prefix.Length).Trim()
}

function Remove-TempPath {
    param(
        [Parameter(Mandatory = $true)]
        [string] $Path,
        [Parameter(Mandatory = $true)]
        [string] $TempRoot
    )

    $resolvedPath = [System.IO.Path]::GetFullPath($Path)
    if ((Test-Path $resolvedPath) -and $resolvedPath.StartsWith($TempRoot, [StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $resolvedPath -Recurse -Force
    }
}

function Invoke-PackagedDesktopSmoke {
    param(
        [Parameter(Mandatory = $true)]
        [string] $ExePath,
        [Parameter(Mandatory = $true)]
        [string] $LibraryPath
    )

    $processStartInfo = New-Object System.Diagnostics.ProcessStartInfo
    $processStartInfo.FileName = $ExePath
    $processStartInfo.Arguments = "--library `"$LibraryPath`" --smoke-exit"
    $processStartInfo.UseShellExecute = $false
    $processStartInfo.RedirectStandardOutput = $true
    $processStartInfo.RedirectStandardError = $true

    $process = [System.Diagnostics.Process]::Start($processStartInfo)
    if (-not $process.WaitForExit(30000)) {
        Stop-Process -Id $process.Id -Force
        Write-Error "Release smoke failed: packaged Desktop smoke-exit timed out."
        exit 1
    }

    $standardOutput = $process.StandardOutput.ReadToEnd()
    $standardError = $process.StandardError.ReadToEnd()
    if ($process.ExitCode -ne 0) {
        Write-Error "Release smoke failed: packaged Desktop exited with $($process.ExitCode). $standardError"
        exit $process.ExitCode
    }

    return @($standardOutput -split "`r?`n" | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
}

if (-not (Test-Path $PackageScript -PathType Leaf)) {
    Write-Error "Release package script was not found: $PackageScript"
    exit 1
}
if (-not (Test-Path $VerifyScript -PathType Leaf)) {
    Write-Error "Release verification script was not found: $VerifyScript"
    exit 1
}

Write-Host "Building portable release package"
& $PackageScript
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

foreach ($requiredFile in @(
    $DesktopExe,
    $CliExe,
    (Join-Path $ReleaseRoot "README_FIRST.md"),
    (Join-Path $ReleaseRoot "RELEASE_MANIFEST.json"),
    (Join-Path $ReleaseRoot "checksums.sha256"),
    $ReleaseZip,
    $ReleaseZipChecksum
)) {
    Assert-FileExists -Path $requiredFile
}

foreach ($docName in @(
    "USER_GUIDE.md",
    "KNOWN_LIMITATIONS.md",
    "PRIVACY_SUMMARY.md",
    "TROUBLESHOOTING.md",
    "THIRD_PARTY_NOTICES.md"
)) {
    Assert-FileExists -Path (Join-Path $ReleaseRoot "Docs\$docName")
}

$manifest = Get-Content -LiteralPath (Join-Path $ReleaseRoot "RELEASE_MANIFEST.json") -Raw | ConvertFrom-Json
if ($manifest.version -ne $ExpectedVersion) {
    Write-Error "Release smoke failed: manifest version $($manifest.version) is not $ExpectedVersion."
    exit 1
}

if ($manifest.feature_flags.cloud_sync -ne $false -or $manifest.feature_flags.accounts -ne $false -or $manifest.feature_flags.telemetry_upload -ne $false -or $manifest.feature_flags.face_recognition -ne $false -or $manifest.feature_flags.ocr -ne $false -or $manifest.feature_flags.semantic_search -ne $false) {
    Write-Error "Release smoke failed: disabled post-MVP feature flags were not false."
    exit 1
}

$trackedArtifacts = & git -C $RepoRoot ls-files artifacts
if ($LASTEXITCODE -eq 0 -and $trackedArtifacts) {
    Write-Error "Release smoke failed: artifacts are tracked by git."
    exit 1
}

Write-Host "Verifying release package integrity"
& $VerifyScript -ReleaseRoot $ReleaseRoot -ZipPath $ReleaseZip -ZipChecksumPath $ReleaseZipChecksum
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$tempRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
$libraryRoot = Join-Path $tempRoot ("PearlPhotosReleaseSmokeLibrary-" + [Guid]::NewGuid().ToString("N"))
$sourceRoot = Join-Path $tempRoot ("PearlPhotosReleaseSmokeSource-" + [Guid]::NewGuid().ToString("N"))
$liveSourceRoot = Join-Path $tempRoot ("PearlPhotosReleaseSmokeLiveSource-" + [Guid]::NewGuid().ToString("N"))
$settingsRoot = Join-Path $tempRoot ("PearlPhotosReleaseSmokeSettings-" + [Guid]::NewGuid().ToString("N"))
$previousSettingsPath = $env:PEARL_PHOTOS_SETTINGS_PATH

try {
    $env:PEARL_PHOTOS_SETTINGS_PATH = Join-Path $settingsRoot "settings.json"
    New-Item -ItemType Directory -Path $sourceRoot -Force | Out-Null
    New-Item -ItemType Directory -Path $liveSourceRoot -Force | Out-Null
    New-SmokeImage -Path (Join-Path $sourceRoot "release1.png") -Format Png
    New-SmokeImage -Path (Join-Path $sourceRoot "release2.jpg") -Format Jpeg

    Write-Host "Running packaged CLI --version"
    $versionOutput = & $CliExe --version
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $versionOutput
    Assert-OutputContains -Output $versionOutput -Expected "Pearl Photos"
    Assert-OutputContains -Output $versionOutput -Expected $ExpectedVersion
    Assert-OutputContains -Output $versionOutput -Expected "no account, no cloud sync, no telemetry upload"

    Write-Host "Running packaged folder import"
    $importOutput = & $CliExe --import-folder $libraryRoot $sourceRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $importOutput
    Assert-OutputContains -Output $importOutput -Expected "Folder import completed:"
    Assert-OutputContains -Output $importOutput -Expected "Imported count: 2"

    Write-Host "Running packaged jobs"
    $jobsOutput = & $CliExe --run-jobs $libraryRoot 20
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $jobsOutput
    Assert-OutputContains -Output $jobsOutput -Expected "Jobs processed:"

    Write-Host "Running packaged library summary"
    $summaryOutput = & $CliExe --library-summary $libraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $summaryOutput
    Assert-OutputContains -Output $summaryOutput -Expected "Total assets: 2"

    Write-Host "Running packaged library folder commands"
    # An existing photo folder outside the library: library folders are indexed in place, never inside the library.
    $phoneDestinationRoot = "$libraryRoot-PhoneDestination"
    New-Item -ItemType Directory -Path $phoneDestinationRoot -Force | Out-Null
    $phoneDestinationFile = Join-Path $phoneDestinationRoot "release-folder-root.jpg"
    New-SmokeImage -Path $phoneDestinationFile -Format Jpeg
    Add-Content -LiteralPath $phoneDestinationFile -Value "release-library-folder-unique-bytes" -Encoding ASCII

    $foldersOutput = & $CliExe --list-library-folders $libraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $foldersOutput
    Assert-OutputContains -Output $foldersOutput -Expected "Internal Originals"

    $addFolderOutput = & $CliExe --add-library-folder $libraryRoot $phoneDestinationRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $addFolderOutput
    Assert-OutputContains -Output $addFolderOutput -Expected "Library folder added."
    Assert-OutputContains -Output $addFolderOutput -Expected "No files were deleted or moved."

    $defaultFolderOutput = & $CliExe --set-default-import-folder $libraryRoot $phoneDestinationRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $defaultFolderOutput
    Assert-OutputContains -Output $defaultFolderOutput -Expected "Default import destination updated."

    $rescanFolderOutput = & $CliExe --rescan-library-folder $libraryRoot $phoneDestinationRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $rescanFolderOutput
    Assert-OutputContains -Output $rescanFolderOutput -Expected "Library folder rescan completed."
    Assert-OutputContains -Output $rescanFolderOutput -Expected "Indexed new assets: 1"
    Assert-OutputContains -Output $rescanFolderOutput -Expected "No files were copied, moved, renamed, or deleted."

    $removeFolderOutput = & $CliExe --remove-library-folder $libraryRoot $phoneDestinationRoot --confirm
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $removeFolderOutput
    Assert-OutputContains -Output $removeFolderOutput -Expected "Files on disk were not deleted."
    if (-not (Test-Path $phoneDestinationFile -PathType Leaf)) {
        Write-Error "Release smoke failed: remove-library-folder deleted a media file."
        exit 1
    }

    $assetsOutput = & $CliExe --list-assets $libraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $assetsOutput
    $firstAssetLine = $assetsOutput | Where-Object { $_.Contains("release1.png") } | Select-Object -First 1
    if (-not $firstAssetLine) {
        Write-Error "Release smoke failed: could not resolve imported asset id."
        exit 1
    }

    $firstAssetId = ($firstAssetLine -split "\|", 2)[0].Trim()

    Write-Host "Running packaged search/filter/favorite"
    $searchOutput = & $CliExe --search-assets $libraryRoot release1 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $searchOutput
    Assert-OutputContains -Output $searchOutput -Expected "Matched assets: 1"

    $filterOutput = & $CliExe --filter-assets $libraryRoot --media photo --sort filename --limit 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $filterOutput
    Assert-OutputContains -Output $filterOutput -Expected "Filtered assets:"

    $favoriteOutput = & $CliExe --favorite $libraryRoot $firstAssetId
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $favoriteOutput
    Assert-OutputContains -Output $favoriteOutput -Expected "Favorite set:"

    $unfavoriteOutput = & $CliExe --unfavorite $libraryRoot $firstAssetId
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $unfavoriteOutput
    Assert-OutputContains -Output $unfavoriteOutput -Expected "Favorite cleared:"

    Write-Host "Running packaged viewer-check"
    $viewerOutput = & $CliExe --viewer-check $libraryRoot $firstAssetId
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $viewerOutput
    Assert-OutputContains -Output $viewerOutput -Expected "Mode: Photo"

    Write-Host "Running packaged Live Photo pairing"
    $liveStillPath = Join-Path $liveSourceRoot "IMG_9101.JPG"
    $liveMotionPath = Join-Path $liveSourceRoot "IMG_9101.MOV"
    New-SmokeImage -Path $liveStillPath -Format Jpeg
    Add-Content -LiteralPath $liveStillPath -Value "release-live-photo-still-unique-bytes" -Encoding ASCII
    [System.IO.File]::WriteAllBytes($liveMotionPath, [byte[]](0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70, 0x71, 0x74, 0x20, 0x20, 0x4C, 0x69, 0x76, 0x65))

    $liveImportOutput = & $CliExe --import-folder $libraryRoot $liveSourceRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $liveImportOutput
    Assert-OutputContains -Output $liveImportOutput -Expected "Imported count: 2"

    $pairOutput = & $CliExe --pair-live-photos $libraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $pairOutput
    Assert-OutputContains -Output $pairOutput -Expected "Live Photo pairing completed."

    $listLiveOutput = & $CliExe --list-live-photos $libraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $listLiveOutput
    Assert-OutputContains -Output $listLiveOutput -Expected "Live Photos listed:"

    Write-Host "Running packaged diagnostics/backup/health/performance"
    $diagnosticsSummaryOutput = & $CliExe --diagnostics-summary $libraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $diagnosticsSummaryOutput
    Assert-OutputContains -Output $diagnosticsSummaryOutput -Expected "Total diagnostic events:"

    $diagnosticsExportOutput = & $CliExe --export-diagnostics $libraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $diagnosticsExportOutput
    $diagnosticsReportPath = Get-OutputValue -Output $diagnosticsExportOutput -Prefix "Diagnostic report exported:"
    Assert-FileExists -Path $diagnosticsReportPath

    $backupOutput = & $CliExe --backup-database $libraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $backupOutput
    $backupPath = Get-OutputValue -Output $backupOutput -Prefix "Database backup created:"
    Assert-FileExists -Path $backupPath

    $healthOutput = & $CliExe --library-health $libraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $healthOutput
    Assert-OutputContains -Output $healthOutput -Expected "Library health:"

    $performanceOutput = & $CliExe --performance-summary $libraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $performanceOutput
    Assert-OutputContains -Output $performanceOutput -Expected "Performance diagnostics are local-only"

    $lockOutput = & $CliExe --library-lock-status $libraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $lockOutput
    Assert-OutputContains -Output $lockOutput -Expected "Locked: False"

    Write-Host "Physical iPhone release smoke checks are excluded; real hardware validation is an explicit opt-in script."

    Write-Host "Running packaged Desktop smoke-exit"
    $desktopOutput = Invoke-PackagedDesktopSmoke -ExePath $DesktopExe -LibraryPath $libraryRoot
    Write-Host $desktopOutput
    Assert-OutputContains -Output $desktopOutput -Expected "Desktop smoke loaded library:"
    Assert-OutputContains -Output $desktopOutput -Expected "Dashboard state: Library dashboard loaded"
}
finally {
    $env:PEARL_PHOTOS_SETTINGS_PATH = $previousSettingsPath
    Remove-TempPath -Path $libraryRoot -TempRoot $tempRoot
    Remove-TempPath -Path "$libraryRoot-PhoneDestination" -TempRoot $tempRoot
    Remove-TempPath -Path $sourceRoot -TempRoot $tempRoot
    Remove-TempPath -Path $liveSourceRoot -TempRoot $tempRoot
    Remove-TempPath -Path $settingsRoot -TempRoot $tempRoot
}

Write-Host "Release smoke passed."
