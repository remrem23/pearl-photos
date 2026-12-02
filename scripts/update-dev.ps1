param(
    [string] $Branch = ""
)

# Rebuilds the developer package from the local repository, so the current work can be opened from
# artifacts\PearlPhotos-dev-win-x64\Desktop\PearlPhotos.Desktop.exe. The repository is local only: nothing is
# fetched or pulled, and the network is not used. Without -Branch it builds the branch that is checked out;
# with -Branch it first switches to that local branch.

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
Set-Location $RepoRoot
# Always the usual src/*/bin and obj: the local quality gate builds into artifacts/gate-build (PEARL_BUILD_ROOT),
# so the two can run at the same time without touching each other's files.
Remove-Item Env:PEARL_BUILD_ROOT -ErrorAction SilentlyContinue

function Invoke-Git {
    param([Parameter(ValueFromRemainingArguments = $true)] [string[]] $GitArgs)
    & git @GitArgs
    if ($LASTEXITCODE -ne 0) {
        throw "git $($GitArgs -join ' ') failed."
    }
}

if ($Branch) {
    & git rev-parse --verify --quiet "refs/heads/$Branch" | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Write-Host "There is no local branch '$Branch'. Nothing was built." -ForegroundColor Yellow
        Write-Host "Local branches:"
        & git branch --list | Write-Host
        exit 1
    }
}

$pending = & git status --porcelain --untracked-files=no
if ($pending) {
    Write-Host "There are uncommitted changes to tracked files:" -ForegroundColor Yellow
    $pending | Write-Host
    Write-Host "Commit or stash them (git stash) and run this script again. Nothing was built." -ForegroundColor Yellow
    exit 1
}

if ($Branch) {
    Invoke-Git checkout $Branch
}

$current = (& git rev-parse --abbrev-ref HEAD).Trim()
$commit = (& git log -1 --format="%h %s").Trim()
Write-Host "Building branch $current at $commit"

& (Join-Path $PSScriptRoot "publish-dev.ps1")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$DesktopExe = Join-Path $RepoRoot "artifacts\PearlPhotos-dev-win-x64\Desktop\PearlPhotos.Desktop.exe"
Write-Host ""
Write-Host "Ready: $DesktopExe" -ForegroundColor Green
Write-Host "Built from $current at $commit"
