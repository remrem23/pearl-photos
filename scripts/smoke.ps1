param(
    # Skip restore, build and the test run (scripts/run-local-verification.ps1 runs them as separate steps first).
    [switch] $NoBuild
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

function Resolve-DotNetCli {
    $candidates = @()

    if ($env:DOTNET_ROOT) {
        $candidates += Join-Path $env:DOTNET_ROOT "dotnet.exe"
    }

    if ($env:USERPROFILE) {
        $candidates += Join-Path $env:USERPROFILE ".dotnet\dotnet.exe"
    }

    $pathDotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($pathDotnet) {
        $candidates += $pathDotnet.Source
    }

    foreach ($candidate in $candidates | Select-Object -Unique) {
        if (-not (Test-Path $candidate)) {
            continue
        }

        $sdks = & $candidate --list-sdks 2>$null
        if ($LASTEXITCODE -eq 0 -and $sdks) {
            return $candidate
        }
    }

    Write-Error "The dotnet SDK was not found. Install the .NET SDK before running smoke checks."
    exit 1
}

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$Solution = Get-ChildItem -Path $RepoRoot -Filter "*.sln" -File -Recurse | Sort-Object FullName | Select-Object -First 1
$AppProject = Join-Path $RepoRoot "src\PearlPhotos.App\PearlPhotos.App.csproj"
$DesktopProject = Join-Path $RepoRoot "src\PearlPhotos.Desktop\PearlPhotos.Desktop.csproj"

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

function Test-ExifToolAvailable {
    if ($env:PEARL_EXIFTOOL_PATH -and (Test-Path $env:PEARL_EXIFTOOL_PATH -PathType Leaf)) {
        return $true
    }

    if (Get-Command exiftool -ErrorAction SilentlyContinue) {
        return $true
    }

    if (Get-Command exiftool.exe -ErrorAction SilentlyContinue) {
        return $true
    }

    return $false
}

function Get-SmokeOutputValue {
    param(
        [Parameter(Mandatory = $true)]
        [object[]] $Output,
        [Parameter(Mandatory = $true)]
        [string] $Prefix
    )

    $line = $Output | Where-Object { $_.StartsWith($Prefix) } | Select-Object -First 1
    if (-not $line) {
        Write-Error "Smoke failed: expected output line starting with '$Prefix'."
        exit 1
    }

    return $line.Substring($Prefix.Length).Trim()
}

function Resolve-SmokeLibraryPath {
    param(
        [Parameter(Mandatory = $true)]
        [string] $LibraryRoot,
        [Parameter(Mandatory = $true)]
        [string] $RelativePath
    )

    return (Join-Path $LibraryRoot ($RelativePath -replace '/', '\'))
}

function Resolve-SmokeStatusPath {
    param(
        [Parameter(Mandatory = $true)]
        [string] $LibraryRoot,
        [Parameter(Mandatory = $true)]
        [string] $StatusPath
    )

    $parts = $StatusPath -split ":", 2
    if ($parts.Count -eq 2) {
        return Resolve-SmokeLibraryPath -LibraryRoot $LibraryRoot -RelativePath $parts[1]
    }

    return Resolve-SmokeLibraryPath -LibraryRoot $LibraryRoot -RelativePath $StatusPath
}

if (-not $Solution) {
    Write-Error "No .sln file was found under '$RepoRoot'. Create the Pearl Photos solution before running smoke checks."
    exit 1
}

$DotNet = Resolve-DotNetCli
$ExifToolAvailable = Test-ExifToolAvailable
Write-Host "ExifTool available for optional metadata jobs: $ExifToolAvailable"

if ($NoBuild) {
    Write-Host "Restore, build and tests skipped (-NoBuild): using the existing Debug build"
}
else {
    Write-Host "Restoring $($Solution.FullName)"
    & $DotNet restore $Solution.FullName -m:1 --disable-build-servers
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host "Building $($Solution.FullName)"
    & $DotNet build $Solution.FullName --no-restore -m:1 --disable-build-servers
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host "Running tests for $($Solution.FullName)"
    & $DotNet test $Solution.FullName --no-restore -m:1 --disable-build-servers --filter "Category!=Hardware&Category!=RealIPhone&Category!=DeviceIntegration&Category!=RealRecycleBin"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

if (-not (Test-Path $AppProject)) {
    Write-Host "App smoke skipped: PearlPhotos.App project was not found."
    exit 0
}

Write-Host "Running PearlPhotos.App smoke check"
$output = & $DotNet run --project $AppProject --no-build
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host $output
if ($output -notcontains "Pearl Photos skeleton initialized.") {
    Write-Error "App smoke failed: expected skeleton initialization message was not printed."
    exit 1
}

Write-Host "Running PearlPhotos.App version smoke check"
$versionOutput = & $DotNet run --project $AppProject --no-build -- --version
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host $versionOutput
. (Join-Path $PSScriptRoot "release-version.ps1")
$expectedVersion = Get-PearlVersion -RepoRoot $RepoRoot
if (-not (($versionOutput -join "`n").Contains($expectedVersion))) {
    Write-Error "App smoke failed: version command did not report version $expectedVersion."
    exit 1
}

$tempRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
$settingsSmokeRoot = Join-Path $tempRoot ("PearlPhotosSettingsSmoke-" + [Guid]::NewGuid().ToString("N"))
$settingsSmokePath = Join-Path $settingsSmokeRoot "settings.json"
$settingsLibraryRoot = Join-Path $tempRoot ("PearlPhotosSettingsLibrarySmoke-" + [Guid]::NewGuid().ToString("N"))
$previousSettingsPath = $env:PEARL_PHOTOS_SETTINGS_PATH
try {
    Write-Host "Running PearlPhotos.App settings smoke check"
    $env:PEARL_PHOTOS_SETTINGS_PATH = $settingsSmokePath

    $settingsShowOutput = & $DotNet run --project $AppProject --no-build -- --settings-show
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $settingsShowOutput
    $settingsShowText = $settingsShowOutput -join "`n"
    foreach ($expectedSetting in @(
        "onboarding_completed: False",
        "theme: Light",
        "diagnostics_enabled: False",
        "local_first_mode: True",
        "allow_cloud_features: False",
        "allow_telemetry_upload: False",
        "face_recognition_enabled: False",
        "ocr_enabled: False",
        "semantic_search_enabled: False",
        "default_skip_exact_duplicates: True"
    )) {
        if (-not $settingsShowText.Contains($expectedSetting)) {
            Write-Error "App smoke failed: settings-show did not include '$expectedSetting'."
            exit 1
        }
    }

    $settingsResetOutput = & $DotNet run --project $AppProject --no-build -- --settings-reset-onboarding
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $settingsResetOutput
    if (-not (($settingsResetOutput -join "`n").Contains("Onboarding reset."))) {
        Write-Error "App smoke failed: settings-reset-onboarding did not report success."
        exit 1
    }

    $settingsThemeOutput = & $DotNet run --project $AppProject --no-build -- --settings-set-theme Light
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $settingsThemeOutput
    if (-not (($settingsThemeOutput -join "`n").Contains("Theme saved: Light"))) {
        Write-Error "App smoke failed: settings-set-theme did not report success."
        exit 1
    }

    $settingsLibraryOutput = & $DotNet run --project $AppProject --no-build -- --settings-set-library $settingsLibraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $settingsLibraryOutput
    if (-not (($settingsLibraryOutput -join "`n").Contains("Last library path saved:"))) {
        Write-Error "App smoke failed: settings-set-library did not report success."
        exit 1
    }

    if (Test-Path $DesktopProject) {
        Write-Host "Running PearlPhotos.Desktop no-library onboarding smoke-exit check"
        $desktopOnboardingOutput = & $DotNet run --project $DesktopProject --no-build -- --smoke-exit
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        Write-Host $desktopOnboardingOutput
        if (-not (($desktopOnboardingOutput -join "`n").Contains("Desktop smoke onboarding state:"))) {
            Write-Error "Desktop smoke failed: expected onboarding/welcome state was not printed."
            exit 1
        }
    }
}
finally {
    $env:PEARL_PHOTOS_SETTINGS_PATH = $previousSettingsPath
    foreach ($path in @($settingsSmokeRoot, $settingsLibraryRoot)) {
        $resolvedPath = [System.IO.Path]::GetFullPath($path)
        if ((Test-Path $resolvedPath) -and $resolvedPath.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) {
            Remove-Item -LiteralPath $resolvedPath -Recurse -Force
        }
    }
}

$librarySmokeRoot = Join-Path $tempRoot ("PearlPhotosSmoke-" + [Guid]::NewGuid().ToString("N"))
try {
    Write-Host "Running PearlPhotos.App create-library smoke check"
    $createOutput = & $DotNet run --project $AppProject --no-build -- --create-library $librarySmokeRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host $createOutput
    if ($createOutput -notcontains "Pearl Photos library initialized: $librarySmokeRoot") {
        Write-Error "App smoke failed: expected create-library success message was not printed."
        exit 1
    }

    $requiredFolders = @(
        "Originals",
        "Database",
        "Database\Backups",
        "Cache",
        "Cache\Thumbnails",
        "Staging",
        "Logs",
        "Sidecars",
        "Trash"
    )

    foreach ($folder in $requiredFolders) {
        $folderPath = Join-Path $librarySmokeRoot $folder
        if (-not (Test-Path $folderPath -PathType Container)) {
            Write-Error "App smoke failed: required folder was not created: $folder"
            exit 1
        }
    }

    # Video thumbnails live in Cache\Thumbnails; the old Cache\VideoStills folder is not part of a new library.
    if (Test-Path (Join-Path $librarySmokeRoot "Cache\VideoStills")) {
        Write-Error "App smoke failed: a new library should not create Cache\VideoStills."
        exit 1
    }

    $manifestPath = Join-Path $librarySmokeRoot "library_manifest.json"
    if (-not (Test-Path $manifestPath -PathType Leaf)) {
        Write-Error "App smoke failed: library_manifest.json was not created."
        exit 1
    }

    if (Test-Path $DesktopProject) {
        Write-Host "Running PearlPhotos.Desktop empty-library dashboard smoke-exit check"
        $desktopEmptyLibraryOutput = & $DotNet run --project $DesktopProject --no-build -- --library $librarySmokeRoot --smoke-exit
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        Write-Host $desktopEmptyLibraryOutput
        $desktopEmptyLibraryText = $desktopEmptyLibraryOutput -join "`n"
        if (-not ($desktopEmptyLibraryText.Contains("Dashboard state: Library dashboard loaded") -and $desktopEmptyLibraryText.Contains("Asset count: 0"))) {
            Write-Error "Desktop smoke failed: empty opened library did not report the dashboard state with zero assets."
            exit 1
        }
    }
}
finally {
    $resolvedSmokeRoot = [System.IO.Path]::GetFullPath($librarySmokeRoot)
    if ((Test-Path $resolvedSmokeRoot) -and $resolvedSmokeRoot.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $resolvedSmokeRoot -Recurse -Force
    }
}

$databaseSmokeRoot = Join-Path $tempRoot ("PearlPhotosDbSmoke-" + [Guid]::NewGuid().ToString("N"))
try {
    Write-Host "Running PearlPhotos.App init-db smoke check"
    $databaseOutput = & $DotNet run --project $AppProject --no-build -- --init-db $databaseSmokeRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host $databaseOutput
    if ($databaseOutput -notcontains "Pearl Photos database initialized: $databaseSmokeRoot") {
        Write-Error "App smoke failed: expected init-db success message was not printed."
        exit 1
    }

    $manifestPath = Join-Path $databaseSmokeRoot "library_manifest.json"
    if (-not (Test-Path $manifestPath -PathType Leaf)) {
        Write-Error "App smoke failed: library_manifest.json was not created during init-db."
        exit 1
    }

    $databasePath = Join-Path $databaseSmokeRoot "Database\library.sqlite"
    if (-not (Test-Path $databasePath -PathType Leaf)) {
        Write-Error "App smoke failed: Database/library.sqlite was not created."
        exit 1
    }

    Write-Host "Running PearlPhotos.App library-lock-status smoke check"
    $lockStatusOutput = & $DotNet run --project $AppProject --no-build -- --library-lock-status $databaseSmokeRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $lockStatusOutput
    $lockStatusText = $lockStatusOutput -join "`n"
    if (-not ($lockStatusText.Contains("Locked: False") -and $lockStatusText.Contains("Lock file:"))) {
        Write-Error "App smoke failed: library-lock-status did not report an unlocked library."
        exit 1
    }

    Write-Host "Running PearlPhotos.App library folders smoke check"
    # An existing photo folder outside the library: library folders are indexed in place, never inside the library.
    $libraryFolderMediaRoot = "$databaseSmokeRoot-PhoneDestination"
    New-Item -ItemType Directory -Path $libraryFolderMediaRoot -Force | Out-Null
    $libraryFolderMediaFile = Join-Path $libraryFolderMediaRoot "folder-root1.jpg"
    New-SmokeImage -Path $libraryFolderMediaFile -Format Jpeg

    $foldersBeforeOutput = & $DotNet run --project $AppProject --no-build -- --list-library-folders $databaseSmokeRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $foldersBeforeOutput
    if (-not (($foldersBeforeOutput -join "`n").Contains("Internal Originals"))) {
        Write-Error "App smoke failed: list-library-folders did not show the internal Originals folder."
        exit 1
    }

    $addFolderOutput = & $DotNet run --project $AppProject --no-build -- --add-library-folder $databaseSmokeRoot $libraryFolderMediaRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $addFolderOutput
    $addFolderText = $addFolderOutput -join "`n"
    if (-not ($addFolderText.Contains("Library folder added.") -and $addFolderText.Contains("No files were deleted or moved."))) {
        Write-Error "App smoke failed: add-library-folder did not report safe add behavior."
        exit 1
    }

    $setDefaultFolderOutput = & $DotNet run --project $AppProject --no-build -- --set-default-import-folder $databaseSmokeRoot $libraryFolderMediaRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $setDefaultFolderOutput
    if (-not (($setDefaultFolderOutput -join "`n").Contains("Default import destination updated."))) {
        Write-Error "App smoke failed: set-default-import-folder did not report success."
        exit 1
    }

    $rescanFolderOutput = & $DotNet run --project $AppProject --no-build -- --rescan-library-folder $databaseSmokeRoot $libraryFolderMediaRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $rescanFolderOutput
    $rescanFolderText = $rescanFolderOutput -join "`n"
    if (-not ($rescanFolderText.Contains("Library folder rescan completed.") -and $rescanFolderText.Contains("Indexed new assets: 1") -and $rescanFolderText.Contains("No files were copied, moved, renamed, or deleted."))) {
        Write-Error "App smoke failed: rescan-library-folder did not index one asset safely."
        exit 1
    }

    $folderAssetsOutput = & $DotNet run --project $AppProject --no-build -- --list-assets $databaseSmokeRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $folderAssetsOutput
    if (-not (($folderAssetsOutput -join "`n").Contains("folder-root1.jpg"))) {
        Write-Error "App smoke failed: rescanned library folder asset did not appear in list-assets."
        exit 1
    }

    $removeFolderOutput = & $DotNet run --project $AppProject --no-build -- --remove-library-folder $databaseSmokeRoot $libraryFolderMediaRoot --confirm
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $removeFolderOutput
    if (-not (($removeFolderOutput -join "`n").Contains("Files on disk were not deleted."))) {
        Write-Error "App smoke failed: remove-library-folder did not report non-destructive removal."
        exit 1
    }

    if (-not (Test-Path $libraryFolderMediaFile -PathType Leaf)) {
        Write-Error "App smoke failed: remove-library-folder deleted a media file."
        exit 1
    }

    $folderAssetsAfterRemoveOutput = & $DotNet run --project $AppProject --no-build -- --list-assets $databaseSmokeRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $folderAssetsAfterRemoveOutput
    if (($folderAssetsAfterRemoveOutput -join "`n").Contains("folder-root1.jpg")) {
        Write-Error "App smoke failed: removed library folder asset still appears in normal list-assets."
        exit 1
    }

    Write-Host "Physical iPhone smoke checks are excluded. Fake iPhone/WPD coverage runs in scripts/test.ps1; real hardware requires scripts/test-iphone-wpd-real.ps1 -AllowRealDevice."
}
finally {
    foreach ($smokePath in @($databaseSmokeRoot, "$databaseSmokeRoot-PhoneDestination")) {
        $resolvedDatabaseSmokeRoot = [System.IO.Path]::GetFullPath($smokePath)
        if ((Test-Path $resolvedDatabaseSmokeRoot) -and $resolvedDatabaseSmokeRoot.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) {
            Remove-Item -LiteralPath $resolvedDatabaseSmokeRoot -Recurse -Force
        }
    }
}

$syntheticSmokeRoot = Join-Path $tempRoot ("PearlPhotosSyntheticSmoke-" + [Guid]::NewGuid().ToString("N"))
try {
    Write-Host "Running PearlPhotos.App synthetic performance smoke check"
    $syntheticOutput = & $DotNet run --project $AppProject --no-build -- --create-synthetic-library $syntheticSmokeRoot 500
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $syntheticOutput
    $syntheticText = $syntheticOutput -join "`n"
    if (-not ($syntheticText.Contains("Assets inserted: 500") -and $syntheticText.Contains("No real media files were created"))) {
        Write-Error "App smoke failed: synthetic library command did not report the expected result."
        exit 1
    }

    $performanceOutput = & $DotNet run --project $AppProject --no-build -- --performance-summary $syntheticSmokeRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $performanceOutput
    if (-not (($performanceOutput -join "`n").Contains("Asset count: 500"))) {
        Write-Error "App smoke failed: performance-summary did not report synthetic asset count."
        exit 1
    }

    $syntheticSearchOutput = & $DotNet run --project $AppProject --no-build -- --search-assets $syntheticSmokeRoot IMG 20
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $syntheticSearchOutput
    if (-not (($syntheticSearchOutput -join "`n").Contains("Matched assets: 20"))) {
        Write-Error "App smoke failed: synthetic search did not return a bounded page."
        exit 1
    }

    $retryJobsOutput = & $DotNet run --project $AppProject --no-build -- --retry-failed-jobs $syntheticSmokeRoot 20
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $retryJobsOutput
    if (-not (($retryJobsOutput -join "`n").Contains("Failed jobs retried:"))) {
        Write-Error "App smoke failed: retry-failed-jobs did not report a result."
        exit 1
    }

    $syntheticOriginalsPath = Join-Path $syntheticSmokeRoot "Originals"
    $syntheticOriginalFiles = @(Get-ChildItem -Path $syntheticOriginalsPath -File -Recurse)
    if ($syntheticOriginalFiles.Count -ne 0) {
        Write-Error "App smoke failed: synthetic library created real media files."
        exit 1
    }
}
finally {
    $resolvedSyntheticSmokeRoot = [System.IO.Path]::GetFullPath($syntheticSmokeRoot)
    if ((Test-Path $resolvedSyntheticSmokeRoot) -and $resolvedSyntheticSmokeRoot.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $resolvedSyntheticSmokeRoot -Recurse -Force
    }
}

$planSmokeRoot = Join-Path $tempRoot ("PearlPhotosPlanSmoke-" + [Guid]::NewGuid().ToString("N"))
try {
    Write-Host "Running PearlPhotos.App plan-asset-path smoke check"
    $planOutput = & $DotNet run --project $AppProject --no-build -- --plan-asset-path $planSmokeRoot "IMG_0001.HEIC"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host $planOutput
    if ($planOutput -notcontains "Relative Originals path: Originals/Unknown/" -and -not ($planOutput -join "`n").Contains("Relative Originals path: Originals/Unknown/")) {
        Write-Error "App smoke failed: expected plan-asset-path relative Originals path was not printed."
        exit 1
    }

    if (-not (($planOutput -join "`n").Contains("Library filename:") -and ($planOutput -join "`n").Contains(".heic"))) {
        Write-Error "App smoke failed: expected plan-asset-path library filename was not printed."
        exit 1
    }

    if (-not (($planOutput -join "`n").Contains("Sidecar path: Sidecars/Unknown/"))) {
        Write-Error "App smoke failed: expected plan-asset-path sidecar path was not printed."
        exit 1
    }

    $originalsPath = Join-Path $planSmokeRoot "Originals"
    if (-not (Test-Path $originalsPath -PathType Container)) {
        Write-Error "App smoke failed: plan-asset-path did not create the library layout."
        exit 1
    }

    $plannedMediaFiles = @(Get-ChildItem -Path $originalsPath -File -Recurse)
    if ($plannedMediaFiles.Count -ne 0) {
        Write-Error "App smoke failed: plan-asset-path created media files in Originals."
        exit 1
    }
}
finally {
    $resolvedPlanSmokeRoot = [System.IO.Path]::GetFullPath($planSmokeRoot)
    if ((Test-Path $resolvedPlanSmokeRoot) -and $resolvedPlanSmokeRoot.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $resolvedPlanSmokeRoot -Recurse -Force
    }
}

$scanLibraryRoot = Join-Path $tempRoot ("PearlPhotosScanLibrarySmoke-" + [Guid]::NewGuid().ToString("N"))
$scanSourceRoot = Join-Path $tempRoot ("PearlPhotosScanSourceSmoke-" + [Guid]::NewGuid().ToString("N"))
try {
    Write-Host "Running PearlPhotos.App scan-folder smoke check"
    New-Item -ItemType Directory -Path $scanSourceRoot | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $scanSourceRoot "nested") | Out-Null
    Set-Content -LiteralPath (Join-Path $scanSourceRoot "photo1.jpg") -Value "photo" -NoNewline
    Set-Content -LiteralPath (Join-Path $scanSourceRoot "nested\photo2.HEIC") -Value "photo" -NoNewline
    Set-Content -LiteralPath (Join-Path $scanSourceRoot "video1.mov") -Value "video" -NoNewline
    Set-Content -LiteralPath (Join-Path $scanSourceRoot "notes.txt") -Value "notes" -NoNewline

    $scanOutput = & $DotNet run --project $AppProject --no-build -- --scan-folder $scanLibraryRoot $scanSourceRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host $scanOutput
    $scanOutputText = $scanOutput -join "`n"
    if (-not $scanOutputText.Contains("Folder import planned:")) {
        Write-Error "App smoke failed: expected scan-folder success message was not printed."
        exit 1
    }

    if (-not $scanOutputText.Contains("Total supported candidates: 3")) {
        Write-Error "App smoke failed: expected scan-folder candidate count was not printed."
        exit 1
    }

    if (-not $scanOutputText.Contains("Unsupported/skipped count: 1")) {
        Write-Error "App smoke failed: expected scan-folder unsupported count was not printed."
        exit 1
    }

    $scanOriginalsPath = Join-Path $scanLibraryRoot "Originals"
    $scanStagingPath = Join-Path $scanLibraryRoot "Staging"
    $scanSidecarsPath = Join-Path $scanLibraryRoot "Sidecars"
    foreach ($path in @($scanOriginalsPath, $scanStagingPath, $scanSidecarsPath)) {
        $files = @(Get-ChildItem -Path $path -File -Recurse)
        if ($files.Count -ne 0) {
            Write-Error "App smoke failed: scan-folder created files under $path."
            exit 1
        }
    }
}
finally {
    foreach ($path in @($scanLibraryRoot, $scanSourceRoot)) {
        $resolvedPath = [System.IO.Path]::GetFullPath($path)
        if ((Test-Path $resolvedPath) -and $resolvedPath.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) {
            Remove-Item -LiteralPath $resolvedPath -Recurse -Force
        }
    }
}

$importLibraryRoot = Join-Path $tempRoot ("PearlPhotosImportLibrarySmoke-" + [Guid]::NewGuid().ToString("N"))
$importSourceRoot = Join-Path $tempRoot ("PearlPhotosImportSourceSmoke-" + [Guid]::NewGuid().ToString("N"))
try {
    Write-Host "Running PearlPhotos.App import-folder smoke check"
    New-Item -ItemType Directory -Path $importSourceRoot | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $importSourceRoot "nested") | Out-Null
    Set-Content -LiteralPath (Join-Path $importSourceRoot "photo1.jpg") -Value "photo1" -NoNewline
    Set-Content -LiteralPath (Join-Path $importSourceRoot "nested\photo2.HEIC") -Value "photo2" -NoNewline
    Set-Content -LiteralPath (Join-Path $importSourceRoot "video1.mov") -Value "video1" -NoNewline
    Set-Content -LiteralPath (Join-Path $importSourceRoot "raw1.dng") -Value "raw1" -NoNewline
    Set-Content -LiteralPath (Join-Path $importSourceRoot "notes.txt") -Value "notes" -NoNewline
    $sourceHashesBefore = @{}
    foreach ($sourceFile in @("photo1.jpg", "nested\photo2.HEIC", "video1.mov", "raw1.dng", "notes.txt")) {
        $sourcePath = Join-Path $importSourceRoot $sourceFile
        $sourceHashesBefore[$sourceFile] = (Get-FileHash -LiteralPath $sourcePath -Algorithm SHA256).Hash
    }

    $importOutput = & $DotNet run --project $AppProject --no-build -- --import-folder $importLibraryRoot $importSourceRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host $importOutput
    $importOutputText = $importOutput -join "`n"
    if (-not $importOutputText.Contains("Folder import completed:")) {
        Write-Error "App smoke failed: expected import-folder success message was not printed."
        exit 1
    }

    if (-not $importOutputText.Contains("Imported count: 4")) {
        Write-Error "App smoke failed: expected import-folder imported count was not printed."
        exit 1
    }

    $importOriginalsPath = Join-Path $importLibraryRoot "Originals"
    $importSidecarsPath = Join-Path $importLibraryRoot "Sidecars"
    $importStagingPath = Join-Path $importLibraryRoot "Staging"
    $importedOriginals = @(Get-ChildItem -Path $importOriginalsPath -File -Recurse)
    $importedSidecars = @(Get-ChildItem -Path $importSidecarsPath -File -Recurse)
    $leftoverStaging = @(Get-ChildItem -Path $importStagingPath -File -Recurse)
    if ($importedOriginals.Count -ne 4) {
        Write-Error "App smoke failed: expected 4 imported originals, found $($importedOriginals.Count)."
        exit 1
    }

    if ($importedSidecars.Count -ne 4) {
        Write-Error "App smoke failed: expected 4 imported sidecars, found $($importedSidecars.Count)."
        exit 1
    }

    if ($leftoverStaging.Count -ne 0) {
        Write-Error "App smoke failed: staging contains leftover imported files."
        exit 1
    }

    Write-Host "Running PearlPhotos.App list-jobs smoke check"
    $listJobsOutput = & $DotNet run --project $AppProject --no-build -- --list-jobs $importLibraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host $listJobsOutput
    $listJobsOutputText = $listJobsOutput -join "`n"
    if (-not $listJobsOutputText.Contains("Total recent jobs: 5")) {
        Write-Error "App smoke failed: expected 5 post-import jobs (4 metadata, 1 Live Photo pass; thumbnails are not jobs)."
        exit 1
    }

    if (-not $listJobsOutputText.Contains("Pending count: 5")) {
        Write-Error "App smoke failed: expected 5 pending post-import jobs after import."
        exit 1
    }

    if (-not $listJobsOutputText.Contains("ExtractMetadata")) {
        Write-Error "App smoke failed: expected ExtractMetadata jobs after import."
        exit 1
    }

    $duplicateOutput = & $DotNet run --project $AppProject --no-build -- --import-folder $importLibraryRoot $importSourceRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host $duplicateOutput
    $duplicateOutputText = $duplicateOutput -join "`n"
    if (-not $duplicateOutputText.Contains("Skipped duplicates: 4")) {
        Write-Error "App smoke failed: repeated import did not report 4 skipped duplicates."
        exit 1
    }

    $originalsAfterDuplicate = @(Get-ChildItem -Path $importOriginalsPath -File -Recurse)
    $sidecarsAfterDuplicate = @(Get-ChildItem -Path $importSidecarsPath -File -Recurse)
    if ($originalsAfterDuplicate.Count -ne 4) {
        Write-Error "App smoke failed: duplicate import changed Originals file count."
        exit 1
    }

    if ($sidecarsAfterDuplicate.Count -ne 4) {
        Write-Error "App smoke failed: duplicate import changed Sidecars file count."
        exit 1
    }

    $jobsAfterDuplicateOutput = & $DotNet run --project $AppProject --no-build -- --list-jobs $importLibraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host $jobsAfterDuplicateOutput
    $jobsAfterDuplicateOutputText = $jobsAfterDuplicateOutput -join "`n"
    if (-not $jobsAfterDuplicateOutputText.Contains("Total recent jobs: 5")) {
        Write-Error "App smoke failed: duplicate import created extra jobs."
        exit 1
    }

    if (-not $jobsAfterDuplicateOutputText.Contains("Pending count: 5")) {
        Write-Error "App smoke failed: duplicate import left unexpected pending jobs."
        exit 1
    }

    if (-not $jobsAfterDuplicateOutputText.Contains("Completed count: 0")) {
        Write-Error "App smoke failed: mixed dummy import should not run jobs."
        exit 1
    }

    $locateOutput = & $DotNet run --project $AppProject --no-build -- --locate-imported-source-files $importLibraryRoot "photo1"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $locateOutput
    $locateOutputText = $locateOutput -join "`n"
    if (-not ($locateOutputText.Contains("Locate imported source files: 1 match(es)") -and $locateOutputText.Contains("This command is read-only"))) {
        Write-Error "App smoke failed: locate imported source helper did not report the imported file."
        exit 1
    }

    foreach ($sourceFile in @("photo1.jpg", "nested\photo2.HEIC", "video1.mov", "raw1.dng", "notes.txt")) {
        $sourcePath = Join-Path $importSourceRoot $sourceFile
        if (-not (Test-Path $sourcePath -PathType Leaf)) {
            Write-Error "App smoke failed: source file was removed or modified unexpectedly: $sourceFile"
            exit 1
        }

        $sourceHashAfter = (Get-FileHash -LiteralPath $sourcePath -Algorithm SHA256).Hash
        if ($sourceHashAfter -ne $sourceHashesBefore[$sourceFile]) {
            Write-Error "App smoke failed: source file hash changed unexpectedly: $sourceFile"
            exit 1
        }
    }
}
finally {
    foreach ($path in @($importLibraryRoot, $importSourceRoot)) {
        $resolvedPath = [System.IO.Path]::GetFullPath($path)
        if ((Test-Path $resolvedPath) -and $resolvedPath.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) {
            Remove-Item -LiteralPath $resolvedPath -Recurse -Force
        }
    }
}

$allowDuplicateLibraryRoot = Join-Path $tempRoot ("PearlPhotosAllowDuplicateLibrarySmoke-" + [Guid]::NewGuid().ToString("N"))
$allowDuplicateSourceRoot = Join-Path $tempRoot ("PearlPhotosAllowDuplicateSourceSmoke-" + [Guid]::NewGuid().ToString("N"))
try {
    Write-Host "Running PearlPhotos.App allow-duplicates smoke check"
    New-Item -ItemType Directory -Path $allowDuplicateSourceRoot | Out-Null
    Set-Content -LiteralPath (Join-Path $allowDuplicateSourceRoot "duplicate.jpg") -Value "same-bytes" -NoNewline

    $allowFirstOutput = & $DotNet run --project $AppProject --no-build -- --import-folder $allowDuplicateLibraryRoot $allowDuplicateSourceRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $allowFirstOutput

    $allowSecondOutput = & $DotNet run --project $AppProject --no-build -- --import-folder $allowDuplicateLibraryRoot $allowDuplicateSourceRoot --allow-duplicates
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $allowSecondOutput
    $allowSecondText = $allowSecondOutput -join "`n"
    if (-not $allowSecondText.Contains("Skip exact duplicates: False")) {
        Write-Error "App smoke failed: allow-duplicates import did not report disabled skip policy."
        exit 1
    }
    if (-not $allowSecondText.Contains("Imported duplicate copies: 1")) {
        Write-Error "App smoke failed: allow-duplicates import did not import one duplicate copy."
        exit 1
    }

    $allowSummaryOutput = & $DotNet run --project $AppProject --no-build -- --library-summary $allowDuplicateLibraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $allowSummaryOutput
    if (-not (($allowSummaryOutput -join "`n").Contains("Total assets: 2"))) {
        Write-Error "App smoke failed: allow-duplicates import did not increase asset count."
        exit 1
    }
    if (-not (Test-Path (Join-Path $allowDuplicateSourceRoot "duplicate.jpg") -PathType Leaf)) {
        Write-Error "App smoke failed: allow-duplicates source file was removed."
        exit 1
    }
}
finally {
    foreach ($path in @($allowDuplicateLibraryRoot, $allowDuplicateSourceRoot)) {
        $resolvedPath = [System.IO.Path]::GetFullPath($path)
        if ((Test-Path $resolvedPath) -and $resolvedPath.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) {
            Remove-Item -LiteralPath $resolvedPath -Recurse -Force
        }
    }
}

$thumbnailLibraryRoot = Join-Path $tempRoot ("PearlPhotosThumbnailLibrarySmoke-" + [Guid]::NewGuid().ToString("N"))
$thumbnailSourceRoot = Join-Path $tempRoot ("PearlPhotosThumbnailSourceSmoke-" + [Guid]::NewGuid().ToString("N"))
try {
    Write-Host "Running PearlPhotos.App real thumbnail smoke check"
    New-Item -ItemType Directory -Path $thumbnailSourceRoot | Out-Null
    New-SmokeImage -Path (Join-Path $thumbnailSourceRoot "photo1.png") -Format Png
    New-SmokeImage -Path (Join-Path $thumbnailSourceRoot "photo2.jpg") -Format Jpeg

    $thumbnailImportOutput = & $DotNet run --project $AppProject --no-build -- --import-folder $thumbnailLibraryRoot $thumbnailSourceRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host $thumbnailImportOutput
    $thumbnailImportOutputText = $thumbnailImportOutput -join "`n"
    $thumbnailSessionLine = $thumbnailImportOutput | Where-Object { $_.StartsWith("Folder import completed:") } | Select-Object -First 1
    $thumbnailSessionId = $thumbnailSessionLine.Split(":", 2)[1].Trim()
    if (-not $thumbnailImportOutputText.Contains("Imported count: 2")) {
        Write-Error "App smoke failed: thumbnail source did not import 2 still images."
        exit 1
    }

    $thumbnailOriginalsPath = Join-Path $thumbnailLibraryRoot "Originals"
    $thumbnailSidecarsPath = Join-Path $thumbnailLibraryRoot "Sidecars"
    $thumbnailOriginals = @(Get-ChildItem -Path $thumbnailOriginalsPath -File -Recurse)
    $thumbnailSidecars = @(Get-ChildItem -Path $thumbnailSidecarsPath -File -Recurse)
    if ($thumbnailOriginals.Count -ne 2) {
        Write-Error "App smoke failed: expected 2 thumbnail-smoke originals, found $($thumbnailOriginals.Count)."
        exit 1
    }

    if ($thumbnailSidecars.Count -ne 2) {
        Write-Error "App smoke failed: expected 2 thumbnail-smoke sidecars, found $($thumbnailSidecars.Count)."
        exit 1
    }

    $thumbnailJobsBefore = & $DotNet run --project $AppProject --no-build -- --list-jobs $thumbnailLibraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host $thumbnailJobsBefore
    $thumbnailJobsBeforeText = $thumbnailJobsBefore -join "`n"
    if (-not $thumbnailJobsBeforeText.Contains("Total recent jobs: 3")) {
        Write-Error "App smoke failed: expected 3 pending jobs (2 metadata, 1 Live Photo pass) for 2 still images."
        exit 1
    }

    if (-not $thumbnailJobsBeforeText.Contains("Pending count: 3")) {
        Write-Error "App smoke failed: expected 3 pending jobs before running jobs."
        exit 1
    }

    if (-not $thumbnailJobsBeforeText.Contains("ExtractMetadata")) {
        Write-Error "App smoke failed: expected ExtractMetadata jobs before running jobs."
        exit 1
    }

    $thumbnailRunOutput = & $DotNet run --project $AppProject --no-build -- --run-jobs $thumbnailLibraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host $thumbnailRunOutput
    $thumbnailRunOutputText = $thumbnailRunOutput -join "`n"
    $expectedProcessedJobs = 3
    $expectedCompletedJobs = 3
    $expectedPendingJobsAfterRun = 0

    if (-not $thumbnailRunOutputText.Contains("Jobs processed: $expectedProcessedJobs")) {
        Write-Error "App smoke failed: expected run-jobs to process $expectedProcessedJobs jobs."
        exit 1
    }

    if (-not $thumbnailRunOutputText.Contains("Completed count: $expectedCompletedJobs")) {
        Write-Error "App smoke failed: expected $expectedCompletedJobs completed jobs."
        exit 1
    }

    if (-not $thumbnailRunOutputText.Contains("Pending count: $expectedPendingJobsAfterRun")) {
        Write-Error "App smoke failed: expected $expectedPendingJobsAfterRun pending jobs after running jobs."
        exit 1
    }

    if (-not $thumbnailRunOutputText.Contains("Failed count: 0")) {
        Write-Error "App smoke failed: expected 0 failed jobs."
        exit 1
    }

    if (-not $thumbnailRunOutputText.Contains("Thumbnails requested: 4; generated: 4")) {
        Write-Error "App smoke failed: expected run-jobs to make 2 small and 2 medium thumbnails with the thumbnail service."
        exit 1
    }

    if ($thumbnailRunOutputText.Contains("GenerateSmallThumbnail") -or $thumbnailJobsBeforeText.Contains("GenerateSmallThumbnail")) {
        Write-Error "App smoke failed: retired thumbnail jobs must not be queued."
        exit 1
    }

    $smallThumbnailPath = Join-Path $thumbnailLibraryRoot "Cache\Thumbnails\v3\small"
    $mediumThumbnailPath = Join-Path $thumbnailLibraryRoot "Cache\Thumbnails\v3\medium"
    $smallThumbnails = @(Get-ChildItem -Path $smallThumbnailPath -File -Filter "*.jpg" -Recurse)
    $mediumThumbnails = @(Get-ChildItem -Path $mediumThumbnailPath -File -Filter "*.jpg" -Recurse)
    if ($smallThumbnails.Count -ne 2) {
        Write-Error "App smoke failed: expected 2 small thumbnails, found $($smallThumbnails.Count)."
        exit 1
    }

    if ($mediumThumbnails.Count -ne 2) {
        Write-Error "App smoke failed: expected 2 medium thumbnails, found $($mediumThumbnails.Count)."
        exit 1
    }

    $thumbnailListOutput = & $DotNet run --project $AppProject --no-build -- --list-thumbnails $thumbnailLibraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host $thumbnailListOutput
    $thumbnailListOutputText = $thumbnailListOutput -join "`n"
    if (-not $thumbnailListOutputText.Contains("Total thumbnail rows: 2")) {
        Write-Error "App smoke failed: expected 2 thumbnail status rows."
        exit 1
    }

    if (-not $thumbnailListOutputText.Contains("Completed")) {
        Write-Error "App smoke failed: expected completed thumbnail statuses."
        exit 1
    }

    $metadataListOutput = & $DotNet run --project $AppProject --no-build -- --list-metadata $thumbnailLibraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host $metadataListOutput
    $metadataListOutputText = $metadataListOutput -join "`n"
    $expectedMetadataRows = 2
    if (-not $metadataListOutputText.Contains("Total metadata rows: $expectedMetadataRows")) {
        Write-Error "App smoke failed: expected $expectedMetadataRows metadata rows."
        exit 1
    }

    Write-Host "Running PearlPhotos.App catalog smoke checks"
    $summaryOutput = & $DotNet run --project $AppProject --no-build -- --library-summary $thumbnailLibraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host $summaryOutput
    $summaryOutputText = $summaryOutput -join "`n"
    if (-not $summaryOutputText.Contains("Total assets: 2")) {
        Write-Error "App smoke failed: expected catalog summary asset count."
        exit 1
    }

    if (-not $summaryOutputText.Contains("Completed small thumbnails count: 2")) {
        Write-Error "App smoke failed: expected completed small thumbnail count."
        exit 1
    }

    if (-not $summaryOutputText.Contains("Recent import sessions count: 1")) {
        Write-Error "App smoke failed: expected one recent import session."
        exit 1
    }

    $assetsOutput = & $DotNet run --project $AppProject --no-build -- --list-assets $thumbnailLibraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host $assetsOutput
    $assetsOutputText = $assetsOutput -join "`n"
    if (-not $assetsOutputText.Contains("Total listed assets: 2")) {
        Write-Error "App smoke failed: expected 2 listed catalog assets."
        exit 1
    }

    if (-not ($assetsOutputText.Contains("photo1.png") -and $assetsOutputText.Contains("photo2.jpg"))) {
        Write-Error "App smoke failed: catalog asset list is missing imported filenames."
        exit 1
    }

    if (-not $assetsOutputText.Contains("small=Completed:Cache/Thumbnails/v3/small/")) {
        Write-Error "App smoke failed: catalog asset list is missing completed small thumbnail paths."
        exit 1
    }

    $assetDetailsLine = $assetsOutput | Where-Object { $_.Contains("photo1.png") } | Select-Object -First 1
    if (-not $assetDetailsLine) {
        Write-Error "App smoke failed: could not find an asset id for asset-details smoke."
        exit 1
    }

    $assetDetailsId = ($assetDetailsLine -split "\|", 2)[0].Trim()

    Write-Host "Running PearlPhotos.App search/filter/favorites smoke checks"
    $searchAssetsOutput = & $DotNet run --project $AppProject --no-build -- --search-assets $thumbnailLibraryRoot photo1 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $searchAssetsOutput
    $searchAssetsText = $searchAssetsOutput -join "`n"
    if (-not ($searchAssetsText.Contains("Matched assets: 1") -and $searchAssetsText.Contains("photo1.png"))) {
        Write-Error "App smoke failed: search-assets did not find photo1.png."
        exit 1
    }

    $filterAssetsOutput = & $DotNet run --project $AppProject --no-build -- --filter-assets $thumbnailLibraryRoot --media photo --import-session $thumbnailSessionId --sort filename --limit 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $filterAssetsOutput
    $filterAssetsText = $filterAssetsOutput -join "`n"
    if (-not ($filterAssetsText.Contains("Filtered assets: 2") -and $filterAssetsText.Contains("sort=FilenameAscending"))) {
        Write-Error "App smoke failed: filter-assets did not report expected photo filter results."
        exit 1
    }

    $favoriteOutput = & $DotNet run --project $AppProject --no-build -- --favorite $thumbnailLibraryRoot $assetDetailsId
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $favoriteOutput
    if (-not (($favoriteOutput -join "`n").Contains("Favorite set: $assetDetailsId"))) {
        Write-Error "App smoke failed: favorite command did not report success."
        exit 1
    }

    $favoritesOutput = & $DotNet run --project $AppProject --no-build -- --list-favorites $thumbnailLibraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $favoritesOutput
    $favoritesText = $favoritesOutput -join "`n"
    if (-not ($favoritesText.Contains("Favorite assets: 1") -and $favoritesText.Contains($assetDetailsId))) {
        Write-Error "App smoke failed: list-favorites did not include the favorited asset."
        exit 1
    }

    $unfavoriteOutput = & $DotNet run --project $AppProject --no-build -- --unfavorite $thumbnailLibraryRoot $assetDetailsId
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $unfavoriteOutput
    if (-not (($unfavoriteOutput -join "`n").Contains("Favorite cleared: $assetDetailsId"))) {
        Write-Error "App smoke failed: unfavorite command did not report success."
        exit 1
    }

    $favoritesAfterClearOutput = & $DotNet run --project $AppProject --no-build -- --list-favorites $thumbnailLibraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $favoritesAfterClearOutput
    if (-not (($favoritesAfterClearOutput -join "`n").Contains("Favorite assets: 0"))) {
        Write-Error "App smoke failed: list-favorites did not update after unfavorite."
        exit 1
    }

    $assetDetailsOutput = & $DotNet run --project $AppProject --no-build -- --asset-details $thumbnailLibraryRoot $assetDetailsId
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host $assetDetailsOutput
    $assetDetailsOutputText = $assetDetailsOutput -join "`n"
    if (-not $assetDetailsOutputText.Contains("Original filename: photo1.png")) {
        Write-Error "App smoke failed: asset-details output did not include the original filename."
        exit 1
    }

    if (-not $assetDetailsOutputText.Contains("Media type: Photo")) {
        Write-Error "App smoke failed: asset-details output did not include the media type."
        exit 1
    }

    if (-not $assetDetailsOutputText.Contains("SHA256:")) {
        Write-Error "App smoke failed: asset-details output did not include SHA256."
        exit 1
    }

    if (-not $assetDetailsOutputText.Contains("Small thumbnail: Completed:Cache/Thumbnails/v3/small/")) {
        Write-Error "App smoke failed: asset-details output did not include completed small thumbnail status."
        exit 1
    }

    if (-not $assetDetailsOutputText.Contains("Medium thumbnail: Completed:Cache/Thumbnails/v3/medium/")) {
        Write-Error "App smoke failed: asset-details output did not include completed medium thumbnail status."
        exit 1
    }

    $viewerCheckOutput = & $DotNet run --project $AppProject --no-build -- --viewer-check $thumbnailLibraryRoot $assetDetailsId
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host $viewerCheckOutput
    $viewerCheckText = $viewerCheckOutput -join "`n"
    if (-not ($viewerCheckText.Contains("Mode: Photo") -and $viewerCheckText.Contains("Original exists: True"))) {
        Write-Error "App smoke failed: viewer-check did not report a loadable photo original."
        exit 1
    }

    if (-not $viewerCheckText.Contains("Thumbnail fallback exists: True")) {
        Write-Error "App smoke failed: viewer-check did not report thumbnail fallback availability."
        exit 1
    }

    $timelineOutput = & $DotNet run --project $AppProject --no-build -- --timeline $thumbnailLibraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host $timelineOutput
    $timelineOutputText = $timelineOutput -join "`n"
    if (-not ($timelineOutputText.Contains("Timeline groups:") -and $timelineOutputText.Contains("count=2"))) {
        Write-Error "App smoke failed: timeline output did not include expected group count."
        exit 1
    }

    $recentImportsOutput = & $DotNet run --project $AppProject --no-build -- --recent-imports $thumbnailLibraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host $recentImportsOutput
    $recentImportsOutputText = $recentImportsOutput -join "`n"
    if (-not ($recentImportsOutputText.Contains("Recent import sessions: 1") -and $recentImportsOutputText.Contains($thumbnailSessionId))) {
        Write-Error "App smoke failed: recent imports output did not include the thumbnail import session."
        exit 1
    }

    $importAssetsOutput = & $DotNet run --project $AppProject --no-build -- --list-import-assets $thumbnailLibraryRoot $thumbnailSessionId 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host $importAssetsOutput
    $importAssetsOutputText = $importAssetsOutput -join "`n"
    if (-not ($importAssetsOutputText.Contains("Import session assets: 2") -and $importAssetsOutputText.Contains("photo1.png") -and $importAssetsOutputText.Contains("photo2.jpg"))) {
        Write-Error "App smoke failed: import-session asset list did not include expected filenames."
        exit 1
    }

    if (Test-Path $DesktopProject) {
        Write-Host "Running PearlPhotos.Desktop smoke-exit check"
        $desktopSmokeOutput = & $DotNet run --project $DesktopProject --no-build -- --library $thumbnailLibraryRoot --smoke-exit
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

        Write-Host $desktopSmokeOutput
        $desktopSmokeOutputText = $desktopSmokeOutput -join "`n"
        if (-not $desktopSmokeOutputText.Contains("Desktop smoke loaded library:")) {
            Write-Error "Desktop smoke failed: expected library load message was not printed."
            exit 1
        }

        if (-not $desktopSmokeOutputText.Contains("Dashboard state: Library dashboard loaded")) {
            Write-Error "Desktop smoke failed: expected dashboard load marker was not printed."
            exit 1
        }

        if (-not $desktopSmokeOutputText.Contains("Asset count: 2")) {
            Write-Error "Desktop smoke failed: expected asset count was not printed."
            exit 1
        }

        if (-not $desktopSmokeOutputText.Contains("Timeline group count: 1")) {
            Write-Error "Desktop smoke failed: expected timeline group count was not printed."
            exit 1
        }

        if (-not $desktopSmokeOutputText.Contains("First asset details loaded:")) {
            Write-Error "Desktop smoke failed: expected first asset details marker was not printed."
            exit 1
        }
    }

    $thumbnailDuplicateOutput = & $DotNet run --project $AppProject --no-build -- --import-folder $thumbnailLibraryRoot $thumbnailSourceRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host $thumbnailDuplicateOutput
    $thumbnailDuplicateOutputText = $thumbnailDuplicateOutput -join "`n"
    if (-not $thumbnailDuplicateOutputText.Contains("Skipped duplicates: 2")) {
        Write-Error "App smoke failed: repeated thumbnail import did not skip 2 duplicates."
        exit 1
    }

    $thumbnailJobsAfterDuplicate = & $DotNet run --project $AppProject --no-build -- --list-jobs $thumbnailLibraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host $thumbnailJobsAfterDuplicate
    $thumbnailJobsAfterDuplicateText = $thumbnailJobsAfterDuplicate -join "`n"
    if (-not $thumbnailJobsAfterDuplicateText.Contains("Total recent jobs: 3")) {
        Write-Error "App smoke failed: duplicate thumbnail import created extra jobs."
        exit 1
    }

    if (-not $thumbnailJobsAfterDuplicateText.Contains("Completed count: $expectedCompletedJobs")) {
        Write-Error "App smoke failed: completed job count changed after duplicate import."
        exit 1
    }

    if (-not $thumbnailJobsAfterDuplicateText.Contains("Pending count: $expectedPendingJobsAfterRun")) {
        Write-Error "App smoke failed: pending job count changed after duplicate import."
        exit 1
    }

    if (@(Get-ChildItem -Path $smallThumbnailPath -File -Filter "*.jpg" -Recurse).Count -ne 2) {
        Write-Error "App smoke failed: duplicate thumbnail import changed small thumbnail count."
        exit 1
    }

    if (@(Get-ChildItem -Path $mediumThumbnailPath -File -Filter "*.jpg" -Recurse).Count -ne 2) {
        Write-Error "App smoke failed: duplicate thumbnail import changed medium thumbnail count."
        exit 1
    }
}
finally {
    foreach ($path in @($thumbnailLibraryRoot, $thumbnailSourceRoot)) {
        $resolvedPath = [System.IO.Path]::GetFullPath($path)
        if ((Test-Path $resolvedPath) -and $resolvedPath.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) {
            Remove-Item -LiteralPath $resolvedPath -Recurse -Force
        }
    }
}

$livePhotoLibraryRoot = Join-Path $tempRoot ("PearlPhotosLivePhotoLibrarySmoke-" + [Guid]::NewGuid().ToString("N"))
$livePhotoSourceRoot = Join-Path $tempRoot ("PearlPhotosLivePhotoSourceSmoke-" + [Guid]::NewGuid().ToString("N"))
try {
    Write-Host "Running PearlPhotos.App Live Photo pairing smoke check"
    New-Item -ItemType Directory -Path $livePhotoSourceRoot | Out-Null
    $liveStillPath = Join-Path $livePhotoSourceRoot "IMG_9001.JPG"
    $liveMotionPath = Join-Path $livePhotoSourceRoot "IMG_9001.MOV"
    # Apple-style Live Photo files: the pair is recognised by the shared Apple content identifier, not the name.
    $liveFixtures = Join-Path $RepoRoot "tests\PearlPhotos.Tests\Fixtures\LivePhoto"
    Copy-Item -LiteralPath (Join-Path $liveFixtures "live-still.jpg") -Destination $liveStillPath
    Copy-Item -LiteralPath (Join-Path $liveFixtures "live-motion.mov") -Destination $liveMotionPath

    $liveImportOutput = & $DotNet run --project $AppProject --no-build -- --import-folder $livePhotoLibraryRoot $livePhotoSourceRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $liveImportOutput
    if (-not (($liveImportOutput -join "`n").Contains("Imported count: 2"))) {
        Write-Error "App smoke failed: Live Photo fixture did not import 2 resources."
        exit 1
    }

    $livePairOutput = & $DotNet run --project $AppProject --no-build -- --pair-live-photos $livePhotoLibraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $livePairOutput
    $livePairText = $livePairOutput -join "`n"
    if (-not $livePairText.Contains("Created pairs: 1")) {
        Write-Error "App smoke failed: expected one Live Photo pair to be created."
        exit 1
    }

    $liveListOutput = & $DotNet run --project $AppProject --no-build -- --list-live-photos $livePhotoLibraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $liveListOutput
    $liveListText = $liveListOutput -join "`n"
    foreach ($expectedLiveText in @("Live Photos listed: 1", "Complete", "IMG_9001.JPG", "IMG_9001.MOV")) {
        if (-not $liveListText.Contains($expectedLiveText)) {
            Write-Error "App smoke failed: list-live-photos did not include '$expectedLiveText'."
            exit 1
        }
    }

    $liveSummaryOutput = & $DotNet run --project $AppProject --no-build -- --library-summary $livePhotoLibraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $liveSummaryOutput
    if (-not (($liveSummaryOutput -join "`n").Contains("Total assets: 1"))) {
        Write-Error "App smoke failed: a Live Photo must count as one item in the library."
        exit 1
    }

    if (-not ((Test-Path $liveStillPath -PathType Leaf) -and (Test-Path $liveMotionPath -PathType Leaf))) {
        Write-Error "App smoke failed: Live Photo pairing removed source files."
        exit 1
    }

    $liveOriginals = @(Get-ChildItem -Path (Join-Path $livePhotoLibraryRoot "Originals") -File -Recurse)
    if ($liveOriginals.Count -ne 2) {
        Write-Error "App smoke failed: expected preserved still and motion originals, found $($liveOriginals.Count)."
        exit 1
    }
}
finally {
    foreach ($path in @($livePhotoLibraryRoot, $livePhotoSourceRoot)) {
        $resolvedPath = [System.IO.Path]::GetFullPath($path)
        if ((Test-Path $resolvedPath) -and $resolvedPath.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) {
            Remove-Item -LiteralPath $resolvedPath -Recurse -Force
        }
    }
}

$trashLibraryRoot = Join-Path $tempRoot ("PearlPhotosTrashLibrarySmoke-" + [Guid]::NewGuid().ToString("N"))
$trashSourceRoot = Join-Path $tempRoot ("PearlPhotosTrashSourceSmoke-" + [Guid]::NewGuid().ToString("N"))
try {
    Write-Host "Running PearlPhotos.App trash smoke check"
    New-Item -ItemType Directory -Path $trashSourceRoot | Out-Null
    New-SmokeImage -Path (Join-Path $trashSourceRoot "trash1.png") -Format Png
    New-SmokeImage -Path (Join-Path $trashSourceRoot "trash2.jpg") -Format Jpeg

    $trashImportOutput = & $DotNet run --project $AppProject --no-build -- --import-folder $trashLibraryRoot $trashSourceRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host $trashImportOutput
    if (-not (($trashImportOutput -join "`n").Contains("Imported count: 2"))) {
        Write-Error "App smoke failed: trash source did not import 2 still images."
        exit 1
    }

    $trashRunOutput = & $DotNet run --project $AppProject --no-build -- --run-jobs $trashLibraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $trashRunOutput

    $trashAssetsBefore = & $DotNet run --project $AppProject --no-build -- --list-assets $trashLibraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $trashAssetsBefore
    $trashAssetLine = $trashAssetsBefore | Where-Object { $_.Contains("trash1.png") } | Select-Object -First 1
    if (-not $trashAssetLine) {
        Write-Error "App smoke failed: could not find trash smoke asset id."
        exit 1
    }

    $trashAssetId = ($trashAssetLine -split "\|", 2)[0].Trim()
    $trashDetailsBefore = & $DotNet run --project $AppProject --no-build -- --asset-details $trashLibraryRoot $trashAssetId
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $trashDetailsBefore

    $trashOriginalPath = Resolve-SmokeLibraryPath -LibraryRoot $trashLibraryRoot -RelativePath (Get-SmokeOutputValue -Output $trashDetailsBefore -Prefix "Library path:")
    $trashSidecarPath = Resolve-SmokeLibraryPath -LibraryRoot $trashLibraryRoot -RelativePath (Get-SmokeOutputValue -Output $trashDetailsBefore -Prefix "Sidecar path:")
    $trashSmallPath = Resolve-SmokeStatusPath -LibraryRoot $trashLibraryRoot -StatusPath (Get-SmokeOutputValue -Output $trashDetailsBefore -Prefix "Small thumbnail:")
    $trashMediumPath = Resolve-SmokeStatusPath -LibraryRoot $trashLibraryRoot -StatusPath (Get-SmokeOutputValue -Output $trashDetailsBefore -Prefix "Medium thumbnail:")

    $moveOutput = & $DotNet run --project $AppProject --no-build -- --move-to-trash $trashLibraryRoot $trashAssetId "smoke-test"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $moveOutput

    $assetsAfterTrash = & $DotNet run --project $AppProject --no-build -- --list-assets $trashLibraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $trashListAfterMove = & $DotNet run --project $AppProject --no-build -- --list-trash $trashLibraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $assetsAfterTrash
    Write-Host $trashListAfterMove

    if (($assetsAfterTrash -join "`n").Contains($trashAssetId)) {
        Write-Error "App smoke failed: moved trash asset still appears in normal list-assets."
        exit 1
    }

    if (-not (($trashListAfterMove -join "`n").Contains($trashAssetId) -and ($trashListAfterMove -join "`n").Contains("smoke-test"))) {
        Write-Error "App smoke failed: moved asset did not appear in list-trash."
        exit 1
    }

    foreach ($managedPath in @($trashOriginalPath, $trashSidecarPath, $trashSmallPath, $trashMediumPath)) {
        if (-not (Test-Path $managedPath -PathType Leaf)) {
            Write-Error "App smoke failed: moving to Trash removed managed file unexpectedly: $managedPath"
            exit 1
        }
    }

    $restoreOutput = & $DotNet run --project $AppProject --no-build -- --restore-from-trash $trashLibraryRoot $trashAssetId
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $restoreOutput

    $assetsAfterRestore = & $DotNet run --project $AppProject --no-build -- --list-assets $trashLibraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $trashAfterRestore = & $DotNet run --project $AppProject --no-build -- --list-trash $trashLibraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $assetsAfterRestore
    Write-Host $trashAfterRestore

    if (-not (($assetsAfterRestore -join "`n").Contains($trashAssetId))) {
        Write-Error "App smoke failed: restored asset did not return to normal list-assets."
        exit 1
    }

    if (($trashAfterRestore -join "`n").Contains($trashAssetId)) {
        Write-Error "App smoke failed: restored asset still appears in list-trash."
        exit 1
    }

    $moveAgainOutput = & $DotNet run --project $AppProject --no-build -- --move-to-trash $trashLibraryRoot $trashAssetId "delete-smoke"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $moveAgainOutput

    $previousErrorActionPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = "Continue"
        $deleteNoConfirmOutput = & $DotNet run --project $AppProject --no-build -- --delete-permanently $trashLibraryRoot $trashAssetId 2>&1
        $deleteNoConfirmExit = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousErrorActionPreference
    }
    Write-Host $deleteNoConfirmOutput
    if ($deleteNoConfirmExit -eq 0) {
        Write-Error "App smoke failed: permanent delete succeeded without --confirm."
        exit 1
    }

    if (-not (Test-Path $trashOriginalPath -PathType Leaf)) {
        Write-Error "App smoke failed: refused permanent delete removed the original."
        exit 1
    }

    $deleteConfirmOutput = & $DotNet run --project $AppProject --no-build -- --delete-permanently $trashLibraryRoot $trashAssetId --confirm
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $deleteConfirmOutput

    foreach ($managedPath in @($trashOriginalPath, $trashSidecarPath, $trashSmallPath, $trashMediumPath)) {
        if (Test-Path $managedPath -PathType Leaf) {
            Write-Error "App smoke failed: confirmed permanent delete left managed file behind: $managedPath"
            exit 1
        }
    }

    $trashAfterDelete = & $DotNet run --project $AppProject --no-build -- --list-trash $trashLibraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $assetsAfterDelete = & $DotNet run --project $AppProject --no-build -- --list-assets $trashLibraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $trashAfterDelete
    Write-Host $assetsAfterDelete

    if (($trashAfterDelete -join "`n").Contains($trashAssetId) -or ($assetsAfterDelete -join "`n").Contains($trashAssetId)) {
        Write-Error "App smoke failed: permanently deleted asset still appears in user-facing lists."
        exit 1
    }

    foreach ($sourceFile in @("trash1.png", "trash2.jpg")) {
        if (-not (Test-Path (Join-Path $trashSourceRoot $sourceFile) -PathType Leaf)) {
            Write-Error "App smoke failed: Trash workflow changed a source file: $sourceFile"
            exit 1
        }
    }

    Write-Host "Running PearlPhotos.App diagnostics smoke checks"
    $diagnosticsSummaryOutput = & $DotNet run --project $AppProject --no-build -- --diagnostics-summary $trashLibraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $diagnosticsSummaryOutput
    $diagnosticsSummaryText = $diagnosticsSummaryOutput -join "`n"
    if (-not ($diagnosticsSummaryText.Contains("Total diagnostic events:") -and $diagnosticsSummaryText.Contains("Error count:"))) {
        Write-Error "App smoke failed: diagnostics summary did not include expected counts."
        exit 1
    }

    $diagnosticsListOutput = & $DotNet run --project $AppProject --no-build -- --list-diagnostics $trashLibraryRoot 80
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $diagnosticsListOutput
    $diagnosticsListText = $diagnosticsListOutput -join "`n"
    if (-not ($diagnosticsListText.Contains("Diagnostic events:") -and $diagnosticsListText.Contains("PermanentDeleteRefused"))) {
        Write-Error "App smoke failed: diagnostics list did not include refused permanent delete event."
        exit 1
    }

    $diagnosticsErrorsOutput = & $DotNet run --project $AppProject --no-build -- --list-errors $trashLibraryRoot 80
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $diagnosticsErrorsOutput
    if (-not (($diagnosticsErrorsOutput -join "`n").Contains("Diagnostic errors:"))) {
        Write-Error "App smoke failed: diagnostics errors command did not run."
        exit 1
    }

    $diagnosticsExportOutput = & $DotNet run --project $AppProject --no-build -- --export-diagnostics $trashLibraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $diagnosticsExportOutput
    $diagnosticsReportPath = Get-SmokeOutputValue -Output $diagnosticsExportOutput -Prefix "Diagnostic report exported:"
    if (-not (Test-Path $diagnosticsReportPath -PathType Leaf)) {
        Write-Error "App smoke failed: diagnostics export did not create a report file."
        exit 1
    }

    $diagnosticsReportText = Get-Content -LiteralPath $diagnosticsReportPath -Raw
    foreach ($forbiddenText in @("raw_json", "FaceEmbedding")) {
        if ($diagnosticsReportText.Contains($forbiddenText)) {
            Write-Error "App smoke failed: diagnostics report included forbidden private data marker: $forbiddenText"
            exit 1
        }
    }

    if ($diagnosticsReportText.Contains($trashLibraryRoot)) {
        Write-Error "App smoke failed: diagnostics report included the absolute library path without --include-paths."
        exit 1
    }
}
finally {
    foreach ($path in @($trashLibraryRoot, $trashSourceRoot)) {
        $resolvedPath = [System.IO.Path]::GetFullPath($path)
        if ((Test-Path $resolvedPath) -and $resolvedPath.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) {
            Remove-Item -LiteralPath $resolvedPath -Recurse -Force
        }
    }
}

$backupLibraryRoot = Join-Path $tempRoot ("PearlPhotosBackupLibrarySmoke-" + [Guid]::NewGuid().ToString("N"))
$backupSourceRoot = Join-Path $tempRoot ("PearlPhotosBackupSourceSmoke-" + [Guid]::NewGuid().ToString("N"))
try {
    Write-Host "Running PearlPhotos.App backup and library health smoke check"
    New-Item -ItemType Directory -Path $backupSourceRoot | Out-Null
    New-SmokeImage -Path (Join-Path $backupSourceRoot "backup1.png") -Format Png
    New-SmokeImage -Path (Join-Path $backupSourceRoot "backup2.jpg") -Format Jpeg

    $backupImportOutput = & $DotNet run --project $AppProject --no-build -- --import-folder $backupLibraryRoot $backupSourceRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $backupImportOutput
    if (-not (($backupImportOutput -join "`n").Contains("Imported count: 2"))) {
        Write-Error "App smoke failed: backup source did not import 2 still images."
        exit 1
    }

    $backupRunJobsOutput = & $DotNet run --project $AppProject --no-build -- --run-jobs $backupLibraryRoot 10
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $backupRunJobsOutput

    $backupOriginalsPath = Join-Path $backupLibraryRoot "Originals"
    $originalsBefore = @(Get-ChildItem -Path $backupOriginalsPath -File -Recurse)
    $originalWriteTimes = @{}
    foreach ($file in $originalsBefore) {
        $originalWriteTimes[$file.FullName] = $file.LastWriteTimeUtc
    }

    $libraryPathsOutput = & $DotNet run --project $AppProject --no-build -- --library-paths $backupLibraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $libraryPathsOutput
    if (-not (($libraryPathsOutput -join "`n").Contains("Database backups:"))) {
        Write-Error "App smoke failed: library-paths did not include Database backups."
        exit 1
    }

    $backupStatusBefore = & $DotNet run --project $AppProject --no-build -- --backup-status $backupLibraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $backupStatusBefore
    if (-not (($backupStatusBefore -join "`n").Contains("Backup recommended:"))) {
        Write-Error "App smoke failed: backup-status did not include recommendation state."
        exit 1
    }

    $backupOutput = & $DotNet run --project $AppProject --no-build -- --backup-database $backupLibraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $backupOutput
    $backupFilePath = Get-SmokeOutputValue -Output $backupOutput -Prefix "Database backup created:"
    if (-not (Test-Path $backupFilePath -PathType Leaf)) {
        Write-Error "App smoke failed: backup-database did not create a backup file."
        exit 1
    }

    if ((Get-Item -LiteralPath $backupFilePath).Length -le 0) {
        Write-Error "App smoke failed: database backup file is empty."
        exit 1
    }

    $listBackupsOutput = & $DotNet run --project $AppProject --no-build -- --list-backups $backupLibraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $listBackupsOutput
    if (-not (($listBackupsOutput -join "`n").Contains("Database backups: 1"))) {
        Write-Error "App smoke failed: list-backups did not report the created backup."
        exit 1
    }

    $manifestExportOutput = & $DotNet run --project $AppProject --no-build -- --export-manifest $backupLibraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $manifestExportOutput
    $manifestExportPath = Get-SmokeOutputValue -Output $manifestExportOutput -Prefix "Manifest exported:"
    if (-not (Test-Path $manifestExportPath -PathType Leaf)) {
        Write-Error "App smoke failed: export-manifest did not create a file."
        exit 1
    }

    $healthOutput = & $DotNet run --project $AppProject --no-build -- --library-health $backupLibraryRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host $healthOutput
    $healthText = $healthOutput -join "`n"
    # The one Library Health check: the catalog opens normally and every managed original is in place.
    if (-not ($healthText.Contains("Category database: Healthy") -and $healthText.Contains("Category managed: Healthy"))) {
        Write-Error "App smoke failed: library-health did not report a healthy imported library."
        exit 1
    }

    $originalsAfter = @(Get-ChildItem -Path $backupOriginalsPath -File -Recurse)
    if ($originalsAfter.Count -ne $originalsBefore.Count) {
        Write-Error "App smoke failed: backup/health changed Originals file count."
        exit 1
    }

    foreach ($file in $originalsAfter) {
        if (-not $originalWriteTimes.ContainsKey($file.FullName) -or $originalWriteTimes[$file.FullName] -ne $file.LastWriteTimeUtc) {
            Write-Error "App smoke failed: backup/health modified an original file timestamp: $($file.FullName)"
            exit 1
        }
    }
}
finally {
    foreach ($path in @($backupLibraryRoot, $backupSourceRoot)) {
        $resolvedPath = [System.IO.Path]::GetFullPath($path)
        if ((Test-Path $resolvedPath) -and $resolvedPath.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) {
            Remove-Item -LiteralPath $resolvedPath -Recurse -Force
        }
    }
}

exit 0
