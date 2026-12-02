param(
    # The public copy of the source code (github.com/remrem23/pearl-photos), one commit per update, no private history.
    # Fills -Output with HEAD minus the files that stay private: internal PM notes, early design pictures and their
    # crops (unclear provenance), and a QA report with local paths.
    [Parameter(Mandatory = $true)][string]$Output
)

$ErrorActionPreference = "Stop"
$repo = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$private = @(
    "docs/pm",
    "Design",
    "ForDesign",
    "Pages",
    "design-qa.md",
    "docs/QA_RC1_REPORT.md",
    "tools/design-capture"
)

if ((Test-Path -LiteralPath $Output) -and (Get-ChildItem -LiteralPath $Output -Force | Where-Object Name -ne ".git")) {
    throw "Output must be empty or hold only .git: $Output"
}

New-Item -ItemType Directory -Force -Path $Output | Out-Null
$zip = Join-Path ([IO.Path]::GetTempPath()) ("pearl-public-" + [Guid]::NewGuid().ToString("N") + ".zip")
try {
    git -C $repo archive --format=zip -o $zip HEAD
    if ($LASTEXITCODE -ne 0) { throw "git archive failed" }
    Expand-Archive -LiteralPath $zip -DestinationPath $Output
}
finally {
    Remove-Item -LiteralPath $zip -Force -ErrorAction SilentlyContinue
}

foreach ($path in $private) {
    $full = Join-Path $Output $path
    if (Test-Path -LiteralPath $full) { Remove-Item -LiteralPath $full -Recurse -Force }
}

Write-Host "Public copy of $(git -C $repo rev-parse --short HEAD) written to $Output"
