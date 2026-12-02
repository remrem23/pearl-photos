param(
    [Parameter(Mandatory = $true)]
    [string]$LibraryPath,

    [switch]$AllowRealDevice,

    [int]$TimeoutSeconds = 180,

    [switch]$RunImportLimit,

    [string]$DestinationFolder
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

if (-not $AllowRealDevice) {
    Write-Host "Real iPhone validation was NOT started. Re-run with -AllowRealDevice only after confirming the intended test device is connected and source media must remain read-only."
    exit 2
}

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
. (Join-Path $PSScriptRoot "release-version.ps1")
$Cli = Join-Path $RepoRoot "artifacts\$(Get-PearlReleaseName -RepoRoot $RepoRoot)\Cli\PearlPhotos.App.exe"
if (-not (Test-Path $Cli)) {
    $Cli = Join-Path $RepoRoot "artifacts\PearlPhotos-dev-win-x64\Cli\PearlPhotos.App.exe"
}

if (-not (Test-Path $Cli)) {
    Write-Error "Packaged CLI was not found. Run scripts/package-release.ps1 or scripts/publish-dev.ps1 first."
    exit 1
}

$LogRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("PearlPhotos-iPhoneWpd-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $LogRoot | Out-Null

function Invoke-IPhoneCommand {
    param(
        [string]$Name,
        [string[]]$Arguments,
        [int]$Timeout
    )

    $stdout = Join-Path $LogRoot "$Name.stdout.txt"
    $stderr = Join-Path $LogRoot "$Name.stderr.txt"
    $startInfo = [System.Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = $Cli
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.CreateNoWindow = $true
    $startInfo.Arguments = ($Arguments | ForEach-Object { '"' + ($_ -replace '"', '\"') + '"' }) -join " "

    $process = [System.Diagnostics.Process]::new()
    $process.StartInfo = $startInfo
    [void]$process.Start()
    $stdoutTask = $process.StandardOutput.ReadToEndAsync()
    $stderrTask = $process.StandardError.ReadToEndAsync()
    $completed = $process.WaitForExit([Math]::Max(1, $Timeout) * 1000)
    if (-not $completed) {
        try {
            $process.Kill($true)
        } catch {
        }

        Set-Content -LiteralPath $stdout -Value "" -Encoding UTF8
        Set-Content -LiteralPath $stderr -Value "" -Encoding UTF8
        Write-Host "${Name}: HUNG after $Timeout second(s)"
        Write-Host "  stdout: $stdout"
        Write-Host "  stderr: $stderr"
        return $false
    }

    $process.WaitForExit()
    $out = $stdoutTask.GetAwaiter().GetResult()
    $err = $stderrTask.GetAwaiter().GetResult()
    Set-Content -LiteralPath $stdout -Value $out -Encoding UTF8
    Set-Content -LiteralPath $stderr -Value $err -Encoding UTF8
    $exitCode = $process.ExitCode
    Write-Host "${Name}: exit $exitCode"
    if ($out) {
        $preview = $out.Split([Environment]::NewLine, [System.StringSplitOptions]::RemoveEmptyEntries) | Select-Object -First 8
        foreach ($line in $preview) {
            Write-Host "  $line"
        }
    }

    Write-Host "  stdout: $stdout"
    Write-Host "  stderr: $stderr"
    return ($exitCode -eq 0)
}

Write-Host "Pearl Photos iPhone WPD real-hardware validation"
Write-Host "CLI: $Cli"
Write-Host "Library: $LibraryPath"
Write-Host "Logs: $LogRoot"
if ([string]::IsNullOrWhiteSpace($DestinationFolder)) {
    $DestinationFolder = Join-Path $LibraryPath "ManualIPhoneImport"
}
New-Item -ItemType Directory -Path $DestinationFolder -Force | Out-Null
Write-Host "Import destination: $DestinationFolder"

$detectOk = Invoke-IPhoneCommand -Name "detect" -Arguments @("--detect-iphones", $LibraryPath) -Timeout $TimeoutSeconds
$compareOk = Invoke-IPhoneCommand -Name "count-compare" -Arguments @("--iphone-count-compare", $LibraryPath, "--timeout-seconds", "$TimeoutSeconds") -Timeout (($TimeoutSeconds * 4) + 20)
$photoImportOk = Invoke-IPhoneCommand -Name "photoimport-count" -Arguments @("--iphone-photoimport-count", $LibraryPath, "--timeout-seconds", "$TimeoutSeconds") -Timeout ($TimeoutSeconds + 5)
$shellOk = Invoke-IPhoneCommand -Name "shell-dcim-count" -Arguments @("--iphone-shell-dcim-count", $LibraryPath, "--timeout-seconds", "$TimeoutSeconds") -Timeout ($TimeoutSeconds + 5)
$dumpOk = Invoke-IPhoneCommand -Name "wpd-dump-json-sample" -Arguments @("--iphone-wpd-dump-json", $LibraryPath, "--max-depth", "5", "--limit", "100", "--timeout-seconds", "$TimeoutSeconds") -Timeout ($TimeoutSeconds + 5)
$wpdScanOk = Invoke-IPhoneCommand -Name "wpd-scan-json-full" -Arguments @("--iphone-wpd-scan-json", $LibraryPath, "--timeout-seconds", "$TimeoutSeconds") -Timeout ($TimeoutSeconds + 20)
$scanOk = Invoke-IPhoneCommand -Name "scan-json-full" -Arguments @("--scan-iphone-json", $LibraryPath, "--timeout-seconds", "$TimeoutSeconds") -Timeout ($TimeoutSeconds + 20)

$importOk = $true
if ($RunImportLimit) {
    $importOk = Invoke-IPhoneCommand -Name "import-json-limit3" -Arguments @("--import-iphone-json", $LibraryPath, "--destination-folder", $DestinationFolder, "--limit", "3", "--timeout-seconds", "$($TimeoutSeconds + 10)") -Timeout ($TimeoutSeconds + 15)
} else {
    Write-Host "import-json-limit3: SKIPPED (pass -RunImportLimit to copy up to 3 items into the destination folder)"
}

if ($detectOk -and $compareOk -and $photoImportOk -and $shellOk -and $dumpOk -and $wpdScanOk -and $scanOk -and $importOk) {
    Write-Host "Result: PASS"
    exit 0
}

Write-Host "Result: FAIL/HUNG"
exit 1
