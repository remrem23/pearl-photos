param(
    # Test the package already in the artifact root instead of publishing it again first.
    [switch] $NoPublish,
    # The package to test. Default: artifacts/PearlPhotos-dev-win-x64; the local quality gate passes its own folder.
    [string] $ArtifactRoot = ""
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$PublishScript = Join-Path $RepoRoot "scripts\publish-dev.ps1"
if (-not $ArtifactRoot) {
    $ArtifactRoot = Join-Path $RepoRoot "artifacts\PearlPhotos-dev-win-x64"
}
$DesktopExe = Join-Path $ArtifactRoot "Desktop\PearlPhotos.Desktop.exe"
$CliExe = Join-Path $ArtifactRoot "Cli\PearlPhotos.App.exe"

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
        Write-Error "Publish smoke failed: expected output to contain '$Expected'."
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
        Write-Error "Publish smoke failed: expected output line starting with '$Prefix'."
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

function Invoke-PublishedDesktopSmoke {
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
        Write-Error "Publish smoke failed: published Desktop smoke-exit timed out."
        exit 1
    }

    $standardOutput = $process.StandardOutput.ReadToEnd()
    $standardError = $process.StandardError.ReadToEnd()

    if ($process.ExitCode -ne 0) {
        Write-Error "Publish smoke failed: published Desktop smoke-exit exited with $($process.ExitCode). $standardError"
        exit $process.ExitCode
    }

    return @($standardOutput -split "`r?`n" | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
}

if ($NoPublish) {
    Write-Host "Developer publish skipped (-NoPublish): testing the existing package"
}
else {
    if (-not (Test-Path $PublishScript -PathType Leaf)) {
        Write-Error "Publish script was not found: $PublishScript"
        exit 1
    }

    Write-Host "Running developer publish before publish smoke"
    & $PublishScript -ArtifactRoot $ArtifactRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

foreach ($exe in @($DesktopExe, $CliExe)) {
    if (-not (Test-Path $exe -PathType Leaf)) {
        Write-Error "Publish smoke failed: expected executable was not published: $exe"
        exit 1
    }
}

$tempRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
$libraryRoot = Join-Path $tempRoot ("PearlPhotosPublishSmokeLibrary-" + [Guid]::NewGuid().ToString("N"))
$sourceRoot = Join-Path $tempRoot ("PearlPhotosPublishSmokeSource-" + [Guid]::NewGuid().ToString("N"))
$settingsRoot = Join-Path $tempRoot ("PearlPhotosPublishSmokeSettings-" + [Guid]::NewGuid().ToString("N"))
$previousSettingsPath = $env:PEARL_PHOTOS_SETTINGS_PATH

try {
    $env:PEARL_PHOTOS_SETTINGS_PATH = Join-Path $settingsRoot "settings.json"
    New-Item -ItemType Directory -Path $sourceRoot | Out-Null
    New-SmokeImage -Path (Join-Path $sourceRoot "published1.png") -Format Png
    New-SmokeImage -Path (Join-Path $sourceRoot "published2.jpg") -Format Jpeg

    Write-Host "Running published CLI version"
    $versionOutput = & $CliExe --version
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $versionOutput
    . (Join-Path $PSScriptRoot "release-version.ps1")
    Assert-OutputContains -Output $versionOutput -Expected (Get-PearlVersion -RepoRoot $RepoRoot)

    Write-Host "Running published CLI settings-show"
    $settingsOutput = & $CliExe --settings-show
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $settingsOutput
    Assert-OutputContains -Output $settingsOutput -Expected "diagnostics_enabled: False"
    Assert-OutputContains -Output $settingsOutput -Expected "allow_cloud_features: False"
    Assert-OutputContains -Output $settingsOutput -Expected "allow_telemetry_upload: False"
    Assert-OutputContains -Output $settingsOutput -Expected "face_recognition_enabled: False"
    Assert-OutputContains -Output $settingsOutput -Expected "ocr_enabled: False"
    Assert-OutputContains -Output $settingsOutput -Expected "semantic_search_enabled: False"
    Assert-OutputContains -Output $settingsOutput -Expected "default_skip_exact_duplicates: True"

    Write-Host "Running published CLI import-folder"
    $importOutput = & $CliExe --import-folder $libraryRoot $sourceRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $importOutput
    Assert-OutputContains -Output $importOutput -Expected "Folder import completed:"
    Assert-OutputContains -Output $importOutput -Expected "Imported count: 2"

    Write-Host "Running published CLI run-jobs"
    $jobsOutput = & $CliExe --run-jobs $libraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $jobsOutput
    Assert-OutputContains -Output $jobsOutput -Expected "Jobs processed:"
    Assert-OutputContains -Output $jobsOutput -Expected "Failed count: 0"

    Write-Host "Running published CLI library-summary"
    $summaryOutput = & $CliExe --library-summary $libraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $summaryOutput
    Assert-OutputContains -Output $summaryOutput -Expected "Total assets: 2"
    Assert-OutputContains -Output $summaryOutput -Expected "Completed small thumbnails count: 2"

    Write-Host "Running published CLI library folders"
    # An existing photo folder outside the library: library folders are indexed in place, never inside the library.
    $phoneDestinationRoot = "$libraryRoot-PhoneDestination"
    New-Item -ItemType Directory -Path $phoneDestinationRoot -Force | Out-Null
    $phoneDestinationFile = Join-Path $phoneDestinationRoot "published-folder-root.jpg"
    New-SmokeImage -Path $phoneDestinationFile -Format Jpeg
    Add-Content -LiteralPath $phoneDestinationFile -Value "published-library-folder-unique-bytes" -Encoding ASCII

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
        Write-Error "Publish smoke failed: remove-library-folder deleted a media file."
        exit 1
    }

    Write-Host "Running published CLI viewer-check"
    $assetsOutput = & $CliExe --list-assets $libraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $assetsOutput
    $firstAssetLine = $assetsOutput | Where-Object { $_.Contains("published1.png") } | Select-Object -First 1
    if (-not $firstAssetLine) {
        Write-Error "Publish smoke failed: could not resolve asset id for viewer-check."
        exit 1
    }

    $firstAssetId = ($firstAssetLine -split "\|", 2)[0].Trim()
    Write-Host "Running published CLI search/filter/favorites"
    $searchOutput = & $CliExe --search-assets $libraryRoot published1 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $searchOutput
    Assert-OutputContains -Output $searchOutput -Expected "Matched assets: 1"
    Assert-OutputContains -Output $searchOutput -Expected "published1.png"

    $filterOutput = & $CliExe --filter-assets $libraryRoot --media photo --sort filename --limit 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $filterOutput
    Assert-OutputContains -Output $filterOutput -Expected "Filtered assets: 2"
    Assert-OutputContains -Output $filterOutput -Expected "sort=FilenameAscending"

    $favoriteOutput = & $CliExe --favorite $libraryRoot $firstAssetId
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $favoriteOutput
    Assert-OutputContains -Output $favoriteOutput -Expected "Favorite set:"

    $favoritesOutput = & $CliExe --list-favorites $libraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $favoritesOutput
    Assert-OutputContains -Output $favoritesOutput -Expected "Favorite assets: 1"
    Assert-OutputContains -Output $favoritesOutput -Expected $firstAssetId

    $unfavoriteOutput = & $CliExe --unfavorite $libraryRoot $firstAssetId
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $unfavoriteOutput
    Assert-OutputContains -Output $unfavoriteOutput -Expected "Favorite cleared:"

    $favoritesAfterClearOutput = & $CliExe --list-favorites $libraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $favoritesAfterClearOutput
    Assert-OutputContains -Output $favoritesAfterClearOutput -Expected "Favorite assets: 0"

    $viewerCheckOutput = & $CliExe --viewer-check $libraryRoot $firstAssetId
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $viewerCheckOutput
    Assert-OutputContains -Output $viewerCheckOutput -Expected "Mode: Photo"
    Assert-OutputContains -Output $viewerCheckOutput -Expected "Original exists: True"

    Write-Host "Running published CLI pair-live-photos"
    $pairLiveOutput = & $CliExe --pair-live-photos $libraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $pairLiveOutput
    Assert-OutputContains -Output $pairLiveOutput -Expected "Live Photo pairing completed."

    Write-Host "Running published CLI list-live-photos"
    $listLiveOutput = & $CliExe --list-live-photos $libraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $listLiveOutput
    Assert-OutputContains -Output $listLiveOutput -Expected "Live Photos listed:"

    Write-Host "Physical iPhone publish smoke checks are excluded; fake iPhone/WPD coverage remains in scripts/test.ps1."

    Write-Host "Running published CLI diagnostics-summary"
    $diagnosticsSummaryOutput = & $CliExe --diagnostics-summary $libraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $diagnosticsSummaryOutput
    Assert-OutputContains -Output $diagnosticsSummaryOutput -Expected "Total diagnostic events:"
    Assert-OutputContains -Output $diagnosticsSummaryOutput -Expected "Warning count:"

    Write-Host "Running published CLI performance-summary"
    $performanceSummaryOutput = & $CliExe --performance-summary $libraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $performanceSummaryOutput
    # T126 (D38): the removed folder leaves the library completely, so its photo is not counted any more.
    Assert-OutputContains -Output $performanceSummaryOutput -Expected "Asset count: 2"
    Assert-OutputContains -Output $performanceSummaryOutput -Expected "Performance diagnostics are local-only"

    Write-Host "Running published CLI export-diagnostics"
    $diagnosticsExportOutput = & $CliExe --export-diagnostics $libraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $diagnosticsExportOutput
    $diagnosticsReportPath = Get-OutputValue -Output $diagnosticsExportOutput -Prefix "Diagnostic report exported:"
    if (-not (Test-Path $diagnosticsReportPath -PathType Leaf)) {
        Write-Error "Publish smoke failed: published CLI did not create a diagnostic report."
        exit 1
    }

    Write-Host "Running published CLI library-lock-status"
    $lockStatusOutput = & $CliExe --library-lock-status $libraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $lockStatusOutput
    Assert-OutputContains -Output $lockStatusOutput -Expected "Locked: False"

    Write-Host "Running published CLI backup-database"
    $backupOutput = & $CliExe --backup-database $libraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $backupOutput
    Assert-OutputContains -Output $backupOutput -Expected "Database backup created:"
    $backupPath = Get-OutputValue -Output $backupOutput -Prefix "Database backup created:"
    if (-not (Test-Path $backupPath -PathType Leaf)) {
        Write-Error "Publish smoke failed: published CLI did not create a database backup."
        exit 1
    }

    Write-Host "Running published CLI backup-status"
    $backupStatusOutput = & $CliExe --backup-status $libraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $backupStatusOutput
    Assert-OutputContains -Output $backupStatusOutput -Expected "Backup recommended:"

    Write-Host "Running published CLI library-health"
    $healthOutput = & $CliExe --library-health $libraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $healthOutput
    Assert-OutputContains -Output $healthOutput -Expected "Category database: Healthy"

    Write-Host "Running published Desktop smoke-exit"
    $desktopOutput = Invoke-PublishedDesktopSmoke -ExePath $DesktopExe -LibraryPath $libraryRoot
    Write-Host $desktopOutput
    Assert-OutputContains -Output $desktopOutput -Expected "Desktop smoke loaded library:"
    Assert-OutputContains -Output $desktopOutput -Expected "Dashboard state: Library dashboard loaded"
    Assert-OutputContains -Output $desktopOutput -Expected "Asset count: 2"
    Assert-OutputContains -Output $desktopOutput -Expected "Timeline group count: 1"
    Assert-OutputContains -Output $desktopOutput -Expected "First asset details loaded:"
}
finally {
    $env:PEARL_PHOTOS_SETTINGS_PATH = $previousSettingsPath
    Remove-TempPath -Path $libraryRoot -TempRoot $tempRoot
    Remove-TempPath -Path "$libraryRoot-PhoneDestination" -TempRoot $tempRoot
    Remove-TempPath -Path $sourceRoot -TempRoot $tempRoot
    Remove-TempPath -Path $settingsRoot -TempRoot $tempRoot
}

Write-Host "Publish smoke passed."
