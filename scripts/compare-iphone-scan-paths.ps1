param(
    [Parameter(Mandatory = $true)]
    [string]$LibraryPath,
    [switch]$AllowRealDevice,
    [switch]$OriginalLargeIPhoneConnected,
    [int]$TimeoutSeconds = 900,
    [string]$HelperPath = "",
    [switch]$IncludeActualDesktop
)

$ErrorActionPreference = "Stop"

if (-not $AllowRealDevice -or -not $OriginalLargeIPhoneConnected) {
    throw "Real-device comparison requires both -AllowRealDevice and -OriginalLargeIPhoneConnected. No device was queried."
}

$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($HelperPath)) {
    $HelperPath = Join-Path $root "artifacts\PearlPhotos-dev-win-x64\Cli\PearlPhotos.App.exe"
}
$HelperPath = [System.IO.Path]::GetFullPath($HelperPath)
if (-not (Test-Path -LiteralPath $HelperPath)) {
    throw "Matching published helper not found: $HelperPath. Run scripts/publish-dev.ps1 first."
}

$running = Get-Process -Name PearlPhotos.App,PearlPhotos.Desktop -ErrorAction SilentlyContinue
if ($running) {
    throw "Pearl Photos processes are already running. Close them before the comparison; the script will not kill them."
}

$evidence = Join-Path $root "artifacts\audit-h48-scan-divergence"
New-Item -ItemType Directory -Force -Path $evidence | Out-Null
$requestDir = Join-Path ([System.IO.Path]::GetTempPath()) "PearlPhotos\IPhoneHelperRequests"
New-Item -ItemType Directory -Force -Path $requestDir | Out-Null

function Invoke-ScanRun {
    param([string]$Label, [bool]$DesktopEquivalent)

    $requestPath = $null
    $arguments = @("--scan-iphone-json", $LibraryPath)
    if ($DesktopEquivalent) {
        $requestPath = Join-Path $requestDir ("h48-scan-{0}.json" -f ([Guid]::NewGuid().ToString("N")))
        $request = [ordered]@{
            schema_version = 1
            options = [ordered]@{
                timeout_seconds = $TimeoutSeconds
                max_depth = 12
                item_limit = 0
                candidate_limit = 0
                fresh_scan = $true
                preferred_backend = "WPD"
            }
            parent_process_type = "DesktopEquivalent"
            invocation_mode = "H48Comparison"
            request_source = "RequestFile"
        }
        $request | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $requestPath -Encoding UTF8
        $arguments += @("--request-file", $requestPath)
    }
    else {
        $arguments += @("--timeout-seconds", $TimeoutSeconds)
    }

    $stdoutPath = Join-Path $evidence "$Label.raw.json"
    $stderrPath = Join-Path $evidence "$Label.stderr.txt"
    $started = [DateTimeOffset]::UtcNow
    try {
        & $HelperPath @arguments 1> $stdoutPath 2> $stderrPath
        $exitCode = $LASTEXITCODE
    }
    finally {
        if ($requestPath) { Remove-Item -LiteralPath $requestPath -Force -ErrorAction SilentlyContinue }
    }
    $finished = [DateTimeOffset]::UtcNow
    $result = Get-Content -LiteralPath $stdoutPath -Raw | ConvertFrom-Json
    $summary = [ordered]@{
        label = $Label
        exit_code = $exitCode
        started_at_utc = $started.ToString("O")
        finished_at_utc = $finished.ToString("O")
        elapsed_ms = [int64]($finished - $started).TotalMilliseconds
        session_id = $result.import_session_id
        helper_filename = [System.IO.Path]::GetFileName($HelperPath)
        helper_sha256 = (Get-FileHash -Algorithm SHA256 -LiteralPath $HelperPath).Hash
        app_version = $result.provenance.app_version
        build_version = $result.provenance.build_version
        parent_process_type = $result.provenance.parent_process_type
        request_source = $result.provenance.request_source
        backend = $result.backend
        status = $result.status
        termination_reason = $result.termination_reason
        objects_visited = $result.object_count
        folders_visited = $result.folder_count
        candidates_enumerated = $result.provenance.candidates_enumerated
        candidates_persisted = $result.provenance.candidates_persisted
        db_candidate_rows = $result.provenance.db_candidate_row_count
        helper_json_candidates = $result.provenance.candidates_returned_in_json
        candidate_count = $result.candidate_count
        timeout_seconds = $result.provenance.timeout_seconds
        max_depth = $result.provenance.max_depth
        item_limit = $result.provenance.item_limit
        warning_count = @($result.warnings).Count
        warning_codes = @($result.warnings |
            ForEach-Object { ($_ -split ':', 2)[0] } |
            Group-Object |
            Sort-Object Count -Descending |
            Select-Object -First 20 |
            ForEach-Object { [ordered]@{ code = $_.Name; count = $_.Count } })
    }
    $summary | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $evidence "$Label.summary.redacted.json") -Encoding UTF8
    return [pscustomobject]$summary
}

$results = @()
$results += Invoke-ScanRun -Label "cli-a" -DesktopEquivalent $false
$results += Invoke-ScanRun -Label "desktop-helper-a" -DesktopEquivalent $true
$results += Invoke-ScanRun -Label "cli-b" -DesktopEquivalent $false
$results += Invoke-ScanRun -Label "desktop-helper-b" -DesktopEquivalent $true
$results | Format-Table label,status,termination_reason,objects_visited,folders_visited,candidate_count,db_candidate_rows,elapsed_ms -AutoSize
$results | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $evidence "comparison-summary.redacted.json") -Encoding UTF8

if ($IncludeActualDesktop) {
    Write-Warning "Actual Desktop UI scan is not automated by this script. Launch the matching Desktop package and validate the fresh session manually."
}

Write-Host "Privacy-safe evidence: $evidence"
