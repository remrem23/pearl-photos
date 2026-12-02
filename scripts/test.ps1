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

    Write-Error "The dotnet SDK was not found. Install the .NET SDK before running tests."
    exit 1
}

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$Solution = Get-ChildItem -Path $RepoRoot -Filter "*.sln" -File -Recurse | Sort-Object FullName | Select-Object -First 1

if (-not $Solution) {
    Write-Error "No .sln file was found under '$RepoRoot'. Create the Pearl Photos solution before running tests."
    exit 1
}

$DotNet = Resolve-DotNetCli

Write-Host "Restoring $($Solution.FullName)"
& $DotNet restore $Solution.FullName
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "Testing $($Solution.FullName)"
& $DotNet test $Solution.FullName --no-restore --filter "Category!=Hardware&Category!=RealIPhone&Category!=DeviceIntegration&Category!=RealRecycleBin" --logger "trx;LogFileName=test-results.trx"
exit $LASTEXITCODE
