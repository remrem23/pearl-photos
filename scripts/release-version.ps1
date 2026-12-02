# T10: the version and the release package name, from Directory.Build.props (one place to change them).

function Get-PearlVersion {
    param([Parameter(Mandatory = $true)][string] $RepoRoot)

    [xml] $props = Get-Content -LiteralPath (Join-Path $RepoRoot "Directory.Build.props") -Raw
    # XPath, not member access: StrictMode refuses a property group without <Version>.
    $node = $props.SelectSingleNode("/Project/PropertyGroup/Version")
    $version = if ($null -ne $node) { $node.InnerText } else { $null }
    if ([string]::IsNullOrWhiteSpace($version)) {
        throw "Version was not found in Directory.Build.props."
    }

    return $version.Trim()
}

function Get-PearlReleaseName {
    param(
        [Parameter(Mandatory = $true)][string] $RepoRoot,
        [string] $RuntimeIdentifier = "win-x64"
    )

    return "PearlPhotos-$(Get-PearlVersion -RepoRoot $RepoRoot)-$RuntimeIdentifier"
}
