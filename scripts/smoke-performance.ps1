param(
    [int] $AssetCount = 10000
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

    Write-Error "The dotnet SDK was not found. Install the .NET SDK before running performance smoke."
    exit 1
}

function Invoke-TimedCommand {
    param(
        [Parameter(Mandatory = $true)]
        [string] $Label,
        [Parameter(Mandatory = $true)]
        [scriptblock] $Command
    )

    Write-Host "Running $Label"
    $output = $null
    $elapsed = Measure-Command {
        $output = & $Command
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }

    Write-Host $output
    Write-Host "$Label elapsed ms: $([int]$elapsed.TotalMilliseconds)"
    return $output
}

if ($AssetCount -lt 1) {
    Write-Error "AssetCount must be greater than zero."
    exit 2
}

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$AppProject = Join-Path $RepoRoot "src\PearlPhotos.App\PearlPhotos.App.csproj"
$DesktopProject = Join-Path $RepoRoot "src\PearlPhotos.Desktop\PearlPhotos.Desktop.csproj"
$PublishedDesktopExe = Join-Path $RepoRoot "artifacts\PearlPhotos-dev-win-x64\Desktop\PearlPhotos.Desktop.exe"
$DotNet = Resolve-DotNetCli
$tempRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
$libraryRoot = Join-Path $tempRoot ("PearlPhotosPerformanceSmoke-" + [Guid]::NewGuid().ToString("N"))

try {
    Invoke-TimedCommand -Label "create synthetic library ($AssetCount assets)" -Command {
        & $DotNet run --project $AppProject --no-build -- --create-synthetic-library $libraryRoot $AssetCount
    } | Out-Null

    Invoke-TimedCommand -Label "library summary" -Command {
        & $DotNet run --project $AppProject --no-build -- --library-summary $libraryRoot
    } | Out-Null

    Invoke-TimedCommand -Label "catalog first page" -Command {
        & $DotNet run --project $AppProject --no-build -- --list-assets $libraryRoot 200
    } | Out-Null

    Invoke-TimedCommand -Label "basic search" -Command {
        & $DotNet run --project $AppProject --no-build -- --search-assets $libraryRoot IMG 200
    } | Out-Null

    Invoke-TimedCommand -Label "photo filter" -Command {
        & $DotNet run --project $AppProject --no-build -- --filter-assets $libraryRoot --media photo --limit 200
    } | Out-Null

    Invoke-TimedCommand -Label "performance summary" -Command {
        & $DotNet run --project $AppProject --no-build -- --performance-summary $libraryRoot
    } | Out-Null

    if (Test-Path $PublishedDesktopExe) {
        Invoke-TimedCommand -Label "desktop smoke-exit" -Command {
            & $PublishedDesktopExe --library $libraryRoot --smoke-exit
        } | Out-Null
    } elseif (Test-Path $DesktopProject) {
        Write-Host "Skipping desktop smoke-exit; published Desktop executable was not found. Run scripts/publish-dev.ps1 first."
    }
}
finally {
    $resolvedLibraryRoot = [System.IO.Path]::GetFullPath($libraryRoot)
    if ((Test-Path $resolvedLibraryRoot) -and $resolvedLibraryRoot.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $resolvedLibraryRoot -Recurse -Force
    }
}

Write-Host "Performance smoke completed."
