param(
    # Where the package goes. Default: artifacts/PearlPhotos-dev-win-x64 (update-dev.cmd). The local quality gate
    # passes its own folder, so the two never write the same files.
    [string] $ArtifactRoot = ""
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

    Write-Error "The dotnet SDK was not found. Install the .NET SDK before publishing Pearl Photos."
    exit 1
}

# T90: the check of what may be removed lives in its own file, so tests can call it without publishing.
. (Join-Path $PSScriptRoot "publish-output-safety.ps1")

function Remove-DesktopGeneratedBuildFiles {
    param(
        [Parameter(Mandatory = $true)]
        [string] $RepoRoot,
        [Parameter(Mandatory = $true)]
        [string] $DesktopProject
    )

    $resolvedRepoRoot = [System.IO.Path]::GetFullPath($RepoRoot)
    $desktopDirectory = Split-Path -Parent $DesktopProject
    $resolvedDesktopDirectory = [System.IO.Path]::GetFullPath($desktopDirectory)

    if (-not $resolvedDesktopDirectory.StartsWith($resolvedRepoRoot, [StringComparison]::OrdinalIgnoreCase)) {
        Write-Error "Refusing to clean Desktop build files outside the repository: $resolvedDesktopDirectory"
        exit 1
    }

    # With PEARL_BUILD_ROOT (the local quality gate) the Desktop project builds into that folder: clean those.
    $generatedRoots = if ($env:PEARL_BUILD_ROOT) {
        $buildRoot = [System.IO.Path]::GetFullPath($env:PEARL_BUILD_ROOT)
        if (-not $buildRoot.StartsWith($resolvedRepoRoot, [StringComparison]::OrdinalIgnoreCase)) {
            Write-Error "Refusing to clean Desktop build files outside the repository: $buildRoot"
            exit 1
        }
        @{ bin = Join-Path $buildRoot "bin\PearlPhotos.Desktop"; obj = Join-Path $buildRoot "obj\PearlPhotos.Desktop" }
    }
    else {
        @{ bin = Join-Path $resolvedDesktopDirectory "bin"; obj = Join-Path $resolvedDesktopDirectory "obj" }
    }

    foreach ($generatedDirectoryName in @("bin", "obj")) {
        $generatedDirectory = $generatedRoots[$generatedDirectoryName]
        if (Test-Path $generatedDirectory) {
            $resolvedGeneratedDirectory = [System.IO.Path]::GetFullPath($generatedDirectory)
            if (-not $resolvedGeneratedDirectory.StartsWith($resolvedRepoRoot, [StringComparison]::OrdinalIgnoreCase)) {
                Write-Error "Refusing to remove generated directory outside Desktop project: $resolvedGeneratedDirectory"
                exit 1
            }

            Remove-Item -LiteralPath $resolvedGeneratedDirectory -Recurse -Force
        }
    }

    Get-ChildItem -Path $resolvedDesktopDirectory -Filter "*_wpftmp.*" -File -Force |
        ForEach-Object {
            $resolvedTempFile = [System.IO.Path]::GetFullPath($_.FullName)
            if (-not $resolvedTempFile.StartsWith($resolvedDesktopDirectory, [StringComparison]::OrdinalIgnoreCase)) {
                Write-Error "Refusing to remove generated WPF temp file outside Desktop project: $resolvedTempFile"
                exit 1
            }

            Remove-Item -LiteralPath $resolvedTempFile -Force
        }
}

function Write-RunReadme {
    param(
        [Parameter(Mandatory = $true)]
        [string] $Path
    )

    $content = @"
# Pearl Photos Developer Test Build

This package is a local developer test build. It is not a final release, signed installer, MSIX package, Store package, or public distribution build.

## Launch Desktop

```powershell
Desktop\PearlPhotos.Desktop.exe --library "G:\test"
```

You can also double-click `Desktop\PearlPhotos.Desktop.exe` and open or create a library from the welcome screen.

## Run CLI Commands

```powershell
Cli\PearlPhotos.App.exe --library-summary "G:\test"
Cli\PearlPhotos.App.exe --import-folder "G:\test" "G:\ImportSource"
Cli\PearlPhotos.App.exe --import-folder "G:\test" "G:\ImportSource" --allow-duplicates
Cli\PearlPhotos.App.exe --run-jobs "G:\test"
Cli\PearlPhotos.App.exe --detect-iphones "G:\test"
Cli\PearlPhotos.App.exe --iphone-count-compare "G:\test" --timeout-seconds 180
Cli\PearlPhotos.App.exe --scan-iphone "G:\test"
Cli\PearlPhotos.App.exe --scan-iphone "G:\test" --verbose
Cli\PearlPhotos.App.exe --iphone-scan-items "G:\test" <scan-session-id> --limit 20
Cli\PearlPhotos.App.exe --iphone-select-eligible "G:\test" <scan-session-id> --status new
Cli\PearlPhotos.App.exe --iphone-selected-count "G:\test" <scan-session-id>
Cli\PearlPhotos.App.exe --import-iphone "G:\test" --destination-folder "G:\PearlIPhoneImport" --session <scan-session-id> --limit 5
Cli\PearlPhotos.App.exe --performance-summary "G:\test"
Cli\PearlPhotos.App.exe --retry-failed-jobs "G:\test" 20
```

## Recommended Testing

- Use a test Pearl Photos library.
- Use copies of photos and videos.
- Do not test against the only copy of a personal archive.
- Keep source folders separate from the Pearl Photos library folder.

## Known Limitations

- iPhone USB import is best-effort through Windows-exposed readable media streams. Some Windows/iPhone combinations may detect or enumerate media but fail to open streams; diagnostics and recovery actions are local.
- No official installer yet.
- No ExifTool binary is bundled; metadata extraction uses a user-provided external executable.
- HEIC support depends on the current thumbnail backend and installed/runtime decoder support.
- Design polish and official release hardening are later work.
"@

    Set-Content -LiteralPath $Path -Value $content -Encoding UTF8
}

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$DesktopProject = Join-Path $RepoRoot "src\PearlPhotos.Desktop\PearlPhotos.Desktop.csproj"
$CliProject = Join-Path $RepoRoot "src\PearlPhotos.App\PearlPhotos.App.csproj"
if (-not $ArtifactRoot) {
    $ArtifactRoot = Join-Path $RepoRoot "artifacts\PearlPhotos-dev-win-x64"
}
$ArtifactRoot = [System.IO.Path]::GetFullPath($ArtifactRoot)
$DesktopOutput = Join-Path $ArtifactRoot "Desktop"
$CliOutput = Join-Path $ArtifactRoot "Cli"
$ReadmePath = Join-Path $ArtifactRoot "README_RUN.md"

if (-not (Test-Path $DesktopProject -PathType Leaf)) {
    Write-Error "Desktop project not found: $DesktopProject"
    exit 1
}

if (-not (Test-Path $CliProject -PathType Leaf)) {
    Write-Error "CLI project not found: $CliProject"
    exit 1
}

$DotNet = Resolve-DotNetCli

Write-Host "Publishing Pearl Photos developer package with SDK:"
& $DotNet --version
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$problem = Get-PublishOutputProblem -RepoRoot $RepoRoot -ArtifactRoot $ArtifactRoot
if ($problem) {
    Write-Error $problem
    exit 1
}

Remove-PublishOutput -RepoRoot $RepoRoot -ArtifactRoot $ArtifactRoot
New-Item -ItemType Directory -Path $DesktopOutput -Force | Out-Null
New-Item -ItemType Directory -Path $CliOutput -Force | Out-Null

Write-Host "Publishing Desktop to $DesktopOutput"
Remove-DesktopGeneratedBuildFiles -RepoRoot $RepoRoot -DesktopProject $DesktopProject
& $DotNet restore $DesktopProject -r win-x64 -m:1 --disable-build-servers
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& $DotNet build $DesktopProject -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:PublishTrimmed=false --no-restore --no-incremental -m:1 --disable-build-servers
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& $DotNet publish $DesktopProject -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:PublishTrimmed=false --no-build -m:1 --disable-build-servers -o $DesktopOutput
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "Publishing CLI to $CliOutput"
& $DotNet publish $CliProject -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:PublishTrimmed=false -m:1 --disable-build-servers -o $CliOutput
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$DesktopExe = Join-Path $DesktopOutput "PearlPhotos.Desktop.exe"
$CliExe = Join-Path $CliOutput "PearlPhotos.App.exe"

if (-not (Test-Path $DesktopExe -PathType Leaf)) {
    Write-Error "Publish failed: missing Desktop executable at $DesktopExe"
    exit 1
}

if (-not (Test-Path $CliExe -PathType Leaf)) {
    Write-Error "Publish failed: missing CLI executable at $CliExe"
    exit 1
}

Write-RunReadme -Path $ReadmePath

Write-Host "Developer package created:"
Write-Host "  $ArtifactRoot"
Write-Host "  Desktop: $DesktopExe"
Write-Host "  CLI:     $CliExe"
Write-Host "  README:  $ReadmePath"
