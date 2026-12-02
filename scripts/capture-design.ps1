param(
    [string] $OutputDirectory = "",
    [switch] $NoBuild,
    # "iphone" captures only iPhone Import's states (with a pretend iPhone; no real device is touched); "history" only
    # Import history (after folder and pretend-iPhone imports) and the grid filtered to one import; "duplicates" only
    # the Duplicates screen (synthetic copies in temporary folders, a pretend Recycle Bin; the real one is not touched);
    # "scrubber" only the year scrubber (synthetic photos over many years, then one year); "smooth-scroll" the grid's
    # smooth pixel scrolling and sticky day header (synthetic days of many photos); "gallery" the library page's gallery
    # toolbar (Home and All Photos as one page, the toolbar stuck, the Filters row, Favorites); "text" the text modes lab
    # and close-ups of text at 100, 125 and 150 % (and from the screen, with -Video).
    # "settings" the six Settings sections, a setting just saved, and the first run's steps; "health" Library Health in
    # its five states, its cards, every check and For support opened, and the report dialog; "controls" Recently Added, an
    # open drop-down list, a tooltip and the recovery screen (each theme's look of the shared controls, T14c).
    # "walkthrough" the tray menu, the Exit question, the program-folder warning, Settings → General's closing row and
    # the first run's free space (T117, T123).
    [ValidateSet("", "iphone", "history", "duplicates", "scrubber", "smooth-scroll", "gallery", "text", "settings", "health", "controls", "viewer", "longnames", "quickview", "import", "dialogs", "picker", "checkbar", "walkthrough", "update")] [string] $Only = "",
    # With -Only gallery: also records the window at real speed (ffmpeg on PATH) to gallery-demo.mp4; with -Only text:
    # also grabs the text from the screen.
    [switch] $Video,
    # The theme drawn: Light (Pearl Light) or Dark (Pearl Dark, T14c).
    [ValidateSet("Light", "Dark")] [string] $Theme = "Light",
    # Every page in each theme: OutputDirectory\light and OutputDirectory\dark, each from its own fresh library.
    [switch] $AllThemes,
    # The language Pearl speaks in the pictures (T86); empty follows the capture's settings (Windows' language).
    [ValidateSet("", "English", "Russian")] [string] $Language = "",
    # Where the throwaway library and settings are made (a folder of their own inside it); empty is the user's Temp.
    [string] $WorkDirectory = ""
)

# Renders the main Desktop pages and the viewer to PNG files for comparison with the
# reference designs in Pages/. Uses a throwaway library seeded from tools/design-capture/samples.
# Everything stays local; the app does not upload anything.

$ErrorActionPreference = "Stop"

if ($AllThemes) {
    $root = if ($OutputDirectory) { $OutputDirectory } else { Join-Path (Resolve-Path (Join-Path $PSScriptRoot "..")).Path "artifacts/design-capture" }
    foreach ($each in @("Light", "Dark")) {
        $arguments = @{ OutputDirectory = (Join-Path $root $each.ToLowerInvariant()); Theme = $each; Only = $Only; Language = $Language; WorkDirectory = $WorkDirectory }
        if ($NoBuild -or $each -ne "Light") { $arguments.NoBuild = $true }
        if ($Video) { $arguments.Video = $true }
        & $PSCommandPath @arguments
        if (-not $?) { throw "Design capture failed for the $each theme." }
    }

    return
}
Set-StrictMode -Version Latest

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $RepoRoot "artifacts\design-capture"
}

$Configuration = "Debug"
$AppProject = Join-Path $RepoRoot "src\PearlPhotos.App\PearlPhotos.App.csproj"
$DesktopProject = Join-Path $RepoRoot "src\PearlPhotos.Desktop\PearlPhotos.Desktop.csproj"
$Samples = Join-Path $RepoRoot "tools\design-capture\samples"
$TrashSamples = Join-Path $RepoRoot "tools\design-capture\trash-samples"

. (Join-Path $PSScriptRoot "build-output.ps1")
$Cli = Get-PearlAppExe $Configuration
$DesktopExe = Get-PearlDesktopExe $Configuration

# -NoBuild still builds when an earlier step (a publish smoke) cleaned the build output.
if (-not $NoBuild -or -not (Test-Path -LiteralPath $DesktopExe) -or -not (Test-Path -LiteralPath $Cli)) {
    & dotnet build $DesktopProject -c $Configuration -m:1 --disable-build-servers
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & dotnet build $AppProject -c $Configuration -m:1 --disable-build-servers
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$WorkParent = if ($WorkDirectory) { $WorkDirectory } else { [System.IO.Path]::GetTempPath() }
$WorkRoot = Join-Path $WorkParent ("pearl-design-capture-" + [Guid]::NewGuid().ToString("N"))
$Library = Join-Path $WorkRoot "Library"
New-Item -ItemType Directory -Force -Path $WorkRoot | Out-Null
# Marks the throwaway library as the capture's own: only then may the Duplicates capture change (synthetic) files.
Set-Content -LiteralPath (Join-Path $WorkRoot ".pearl-design-capture") -Value "Pearl Photos design capture work folder" -Encoding UTF8
# Keep the developer's real settings (last library, theme) untouched.
$env:PEARL_PHOTOS_SETTINGS_PATH = Join-Path $WorkRoot "settings.json"

function Invoke-Cli {
    param([Parameter(ValueFromRemainingArguments = $true)] [string[]] $CliArgs)
    $output = & $Cli @CliArgs
    if ($LASTEXITCODE -ne 0) {
        $output | Write-Host
        throw "CLI failed: $($CliArgs -join ' ')"
    }

    return $output
}

Invoke-Cli --create-library $Library | Out-Null
Invoke-Cli --import-folder $Library $Samples --skip-duplicates | Out-Null
# Trash holds the April photos and one real video (T52): IMG_2024_0420_060912.JPG is a picture of a video tile (a
# VIDEO badge drawn in its pixels), so the capture puts a movie in its place instead (the test fixture's: the samples'
# own movie is the Live Photo's, which the import skips as a duplicate).
$TrashSet = Join-Path $WorkRoot "Trash samples"
New-Item -ItemType Directory -Force -Path $TrashSet | Out-Null
Get-ChildItem -LiteralPath $TrashSamples -File | Where-Object { $_.Name -ne "IMG_2024_0420_060912.JPG" } | Copy-Item -Destination $TrashSet
Copy-Item -LiteralPath (Join-Path $RepoRoot "tests\PearlPhotos.Tests\Fixtures\LivePhoto\live-motion-no-identifier.mov") -Destination (Join-Path $TrashSet "IMG_2024_0420_060912.MOV")
Invoke-Cli --import-folder $Library $TrashSet --skip-duplicates | Out-Null
# The viewer's video player (T54, -Only viewer): a portrait 1080 x 1920 clip of 6 s made with ffmpeg when it is on PATH
# (else the turned test clip), and a ProRes movie Windows can't play.
if ($Only -eq "viewer") {
    $VideoSet = Join-Path $WorkRoot "Video samples"
    New-Item -ItemType Directory -Force -Path $VideoSet | Out-Null
    $Fixtures = Join-Path $RepoRoot "tests\PearlPhotos.Tests\Fixtures\Video"
    $ffmpeg = Get-Command ffmpeg -ErrorAction SilentlyContinue
    $clip = Join-Path $VideoSet "IMG_0274.MOV"
    if ($ffmpeg) {
        & $ffmpeg.Source -y -hide_banner -loglevel error -f lavfi -i "gradients=s=1080x1920:d=6:c0=0x2b2340:c1=0x8a6fd0:c2=0xf2b8c6:speed=0.012" `
            -f lavfi -i "sine=frequency=330:duration=6" -c:v libx264 -pix_fmt yuv420p -c:a aac -shortest $clip
    }
    if (-not (Test-Path -LiteralPath $clip)) {
        Copy-Item -LiteralPath (Join-Path $Fixtures "rotated-h264.mov") -Destination $clip
    }
    Copy-Item -LiteralPath (Join-Path $Fixtures "prores-unsupported.mov") -Destination (Join-Path $VideoSet "Studio master.mov")
    # T100: a DVD tape (the test fixture: PAL 4:3 interlaced MPEG-2 with AC-3, 4 s) and a WEBM (VP9 and Opus, with ffmpeg).
    Copy-Item -LiteralPath (Join-Path $Fixtures "dvd-pal.vob") -Destination (Join-Path $VideoSet "Tape 1.VOB")
    # T100 stage C: a disc folder added in place (VIDEO_TS with the fixture cut into two title VOBs): one DVD movie.
    $DiscFolder = Join-Path $WorkRoot "Tapes\Family tape\VIDEO_TS"
    New-Item -ItemType Directory -Force -Path $DiscFolder | Out-Null
    $discBytes = [System.IO.File]::ReadAllBytes((Join-Path $Fixtures "dvd-pal.vob"))
    $cut = 40 * 2048
    [System.IO.File]::WriteAllBytes((Join-Path $DiscFolder "VTS_01_1.VOB"), $discBytes[0..($cut - 1)])
    [System.IO.File]::WriteAllBytes((Join-Path $DiscFolder "VTS_01_2.VOB"), $discBytes[$cut..($discBytes.Length - 1)])
    [System.IO.File]::WriteAllBytes((Join-Path $DiscFolder "VTS_01_0.VOB"), $discBytes[0..(4 * 2048 - 1)])
    if ($ffmpeg) {
        & $ffmpeg.Source -y -hide_banner -loglevel error -f lavfi -i "testsrc2=size=1280x720:rate=30:duration=8" `
            -f lavfi -i "sine=frequency=440:duration=8" -c:v libvpx-vp9 -b:v 1M -deadline realtime -cpu-used 8 -c:a libopus (Join-Path $VideoSet "Clip.webm")
    }
    Invoke-Cli --import-folder $Library $VideoSet --skip-duplicates | Out-Null
    Invoke-Cli --add-library-folder $Library (Join-Path $WorkRoot "Tapes") | Out-Null
    Invoke-Cli --rescan-library-folder $Library (Join-Path $WorkRoot "Tapes") | Out-Null
}
# The quick viewer (T57b, -Only quickview): a folder beside the library, never imported, with copies of six samples, the
# Live Photo pair among them, and a video (the turned test clip).
if ($Only -eq "quickview") {
    $QuickSet = Join-Path $WorkRoot "Quick viewer"
    New-Item -ItemType Directory -Force -Path $QuickSet | Out-Null
    Get-ChildItem -LiteralPath $Samples -File | Where-Object { $_.Name -like "IMG_2024_0501_1*" } | Sort-Object Name | Select-Object -Last 6 |
        Copy-Item -Destination $QuickSet
    Copy-Item -LiteralPath (Join-Path $RepoRoot "tests\PearlPhotos.Tests\Fixtures\Video\rotated-h264.mov") -Destination (Join-Path $QuickSet "IMG_0274.MOV")
}
Invoke-Cli --run-jobs $Library | Out-Null
Invoke-Cli --run-jobs $Library | Out-Null
# T100 stage C: the pass that makes the disc's VOBs one movie (Pearl runs it by itself in the background).
if ($Only -eq "viewer") {
    Invoke-Cli --pair-live-photos $Library | Out-Null
}

$assets = @(Invoke-Cli --list-assets $Library | Where-Object { $_ -match "^\S+ \| " } | ForEach-Object {
    $parts = $_ -split " \| "
    [pscustomobject]@{ Id = $parts[0].Trim(); Name = $parts[2].Trim() }
} | Sort-Object Name)

Write-Host "Seeded $($assets.Count) assets."
# Favorites match the hearts in Pages/design.png; the April set fills Trash like Pages/designTrash.png.
foreach ($asset in $assets) {
    if ($asset.Name -in @("IMG_2024_0501_153242.JPG", "IMG_2024_0501_134142.JPG")) {
        Invoke-Cli --favorite $Library $asset.Id | Out-Null
    }
    elseif ($asset.Name -like "IMG_2024_0420_*") {
        Invoke-Cli --move-to-trash $Library $asset.Id | Out-Null
    }
}

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$env:PEARL_PHOTOS_DESIGN_CAPTURE_THEME = $Theme
$env:PEARL_PHOTOS_DESIGN_CAPTURE_LANGUAGE = $Language
$env:PEARL_PHOTOS_DESIGN_CAPTURE_ONLY = $Only
$env:PEARL_PHOTOS_DESIGN_CAPTURE_VIDEO = if ($Video) { (Get-Command ffmpeg -ErrorAction Stop).Source } else { "" }
# The Duplicates capture copies a Live Photo (still and movie) from the test fixtures.
$env:PEARL_PHOTOS_DESIGN_CAPTURE_LIVE = Join-Path $RepoRoot "tests\PearlPhotos.Tests\Fixtures\LivePhoto"
$process = Start-Process -FilePath $DesktopExe `
    -ArgumentList @("--library", "`"$Library`"", "--design-capture", "`"$OutputDirectory`"") `
    -PassThru -Wait -NoNewWindow
if ($process.ExitCode -ne 0) {
    throw "Desktop design capture failed with exit code $($process.ExitCode)."
}

Get-ChildItem $OutputDirectory -Filter *.png | ForEach-Object { Write-Host "Captured $($_.Name)" }
Remove-Item -Recurse -Force $WorkRoot -ErrorAction SilentlyContinue
