# T90: what publish-dev.ps1 may remove before it publishes again. Dot-source this file; tests call the function directly
# on a temporary folder, so the publish itself never has to run with a dangerous path.
#
# Only the publish's own output is removed (Desktop\, Cli\, README_RUN.md) and the folder itself stays, so anything else in
# it survives. The folder must lie strictly inside <repo>\artifacts, never be artifacts itself, a folder next to it
# (artifacts-old) or the owner's library folder (artifacts\design-qa-h57), never be reached through a link, and the parts to
# remove must hold no Pearl library.

$script:ProtectedArtifactFolders = @("design-qa-h57")

function Get-PublishOutputProblem {
    param(
        [Parameter(Mandatory = $true)] [string] $RepoRoot,
        [Parameter(Mandatory = $true)] [string] $ArtifactRoot
    )

    $artifacts = [System.IO.Path]::GetFullPath((Join-Path $RepoRoot "artifacts")).TrimEnd('\')
    $target = [System.IO.Path]::GetFullPath($ArtifactRoot).TrimEnd('\')
    if (-not $target.StartsWith($artifacts + '\', [StringComparison]::OrdinalIgnoreCase)) {
        return "The publish folder must be a folder inside $artifacts, not $target."
    }

    foreach ($name in $script:ProtectedArtifactFolders) {
        $protected = Join-Path $artifacts $name
        if ($target.Equals($protected, [StringComparison]::OrdinalIgnoreCase) -or
            $target.StartsWith($protected + '\', [StringComparison]::OrdinalIgnoreCase)) {
            return "The publish folder may not be $protected or a folder inside it: it holds a Pearl library."
        }
    }

    # Every folder from artifacts down to the target: none may be a junction or a symbolic link.
    $current = $target
    while ($current.Length -gt $artifacts.Length) {
        if ((Test-Path -LiteralPath $current) -and ((Get-Item -LiteralPath $current -Force).Attributes -band [System.IO.FileAttributes]::ReparsePoint)) {
            return "The publish folder is reached through a link ($current)."
        }

        $current = [System.IO.Path]::GetDirectoryName($current)
    }

    foreach ($part in Get-PublishOutputParts -ArtifactRoot $target) {
        if (-not (Test-Path -LiteralPath $part -PathType Container)) {
            continue
        }

        $library = Get-ChildItem -LiteralPath $part -Recurse -Force -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -in @("library_manifest.json", "library.sqlite") } |
            Select-Object -First 1
        if ($library) {
            return "Refusing to remove $part : it holds a Pearl library ($($library.FullName))."
        }
    }

    return $null
}

function Get-PublishOutputParts {
    param([Parameter(Mandatory = $true)] [string] $ArtifactRoot)
    return @("Desktop", "Cli", "README_RUN.md") | ForEach-Object { Join-Path $ArtifactRoot $_ }
}

function Remove-PublishOutput {
    param(
        [Parameter(Mandatory = $true)] [string] $RepoRoot,
        [Parameter(Mandatory = $true)] [string] $ArtifactRoot
    )

    $problem = Get-PublishOutputProblem -RepoRoot $RepoRoot -ArtifactRoot $ArtifactRoot
    if ($problem) {
        throw $problem
    }

    $target = [System.IO.Path]::GetFullPath($ArtifactRoot).TrimEnd('\')
    foreach ($part in Get-PublishOutputParts -ArtifactRoot $target) {
        if (Test-Path -LiteralPath $part) {
            Remove-Item -LiteralPath $part -Recurse -Force
        }
    }
}
