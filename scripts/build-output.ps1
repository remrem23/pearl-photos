# Where a build of this checkout puts a project's output (dot-source this file).
#
# The local quality gate (run-local-verification.ps1) builds into its own folder: it sets PEARL_BUILD_ROOT and
# Directory.Build.props then moves every project's bin and obj there. So update-dev.cmd or an IDE build of the same
# checkout, which use src/<Project>/bin and obj, never replace or delete the files a gate step is running (T38).
# Without PEARL_BUILD_ROOT the usual src/<Project>/bin is used.

function Get-PearlOutputDirectory {
    param(
        [Parameter(Mandatory = $true)] [string] $Project,
        [Parameter(Mandatory = $true)] [string] $TargetFramework,
        [string] $Configuration = "Debug"
    )

    $repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
    $bin = if ($env:PEARL_BUILD_ROOT) { Join-Path $env:PEARL_BUILD_ROOT "bin/$Project" } else { Join-Path $repoRoot "src/$Project/bin" }
    return Join-Path $bin "$Configuration/$TargetFramework"
}

function Get-PearlAppDll([string] $Configuration = "Debug") {
    return Join-Path (Get-PearlOutputDirectory -Project "PearlPhotos.App" -TargetFramework "net8.0" -Configuration $Configuration) "PearlPhotos.App.dll"
}

function Get-PearlAppExe([string] $Configuration = "Debug") {
    return Join-Path (Get-PearlOutputDirectory -Project "PearlPhotos.App" -TargetFramework "net8.0" -Configuration $Configuration) "PearlPhotos.App.exe"
}

function Get-PearlDesktopExe([string] $Configuration = "Debug") {
    return Join-Path (Get-PearlOutputDirectory -Project "PearlPhotos.Desktop" -TargetFramework "net8.0-windows" -Configuration $Configuration) "PearlPhotos.Desktop.exe"
}
