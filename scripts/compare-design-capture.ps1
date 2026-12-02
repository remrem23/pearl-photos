param(
    # Two design-capture folders (scripts/capture-design.ps1): every PNG of -Before is compared with the same name in -After.
    [Parameter(Mandatory = $true)] [string] $Before,
    [Parameter(Mandatory = $true)] [string] $After,
    # Where the report (compare.md) and a picture of each difference go.
    [string] $OutputDirectory = "",
    # Largest difference of one channel (0-255) still counted as the same pixel. 0: exactly the same.
    [int] $Tolerance = 0,
    # The capture's own noise: pairs "runA|runB" of two captures of the SAME build. Pixels that differ between them (the
    # temporary folder's name, clock times, free disk space, the pretend iPhone's timing), widened by -NoiseMargin, are not
    # counted; what is left is a real difference between -Before and -After.
    [string[]] $Noise = @(),
    [int] $NoiseMargin = 6
)

# Pixel-by-pixel comparison of two design captures (T14a): for each page, how many pixels differ and where (the
# bounding box), outside the capture's own noise when -Noise is given, and a picture of the differences (red on a faded
# copy of the page; the noise mask in blue). Nothing is uploaded.

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$Before = (Resolve-Path $Before).Path
$After = (Resolve-Path $After).Path
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $After "compare" }
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null

Add-Type -ReferencedAssemblies PresentationCore, WindowsBase, System.Xaml -TypeDefinition @"
using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

public static class PearlCaptureCompare
{
    public sealed class Result
    {
        public int Width, Height, Differing, Masked, Left = int.MaxValue, Top = int.MaxValue, Right = -1, Bottom = -1, MaxDelta;
        public bool SizeDiffers;
    }

    static byte[] Read(string path, out int width, out int height)
    {
        var decoder = BitmapDecoder.Create(new Uri(path), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        BitmapSource frame = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0);
        width = frame.PixelWidth; height = frame.PixelHeight;
        var pixels = new byte[width * height * 4];
        frame.CopyPixels(pixels, width * 4, 0);
        return pixels;
    }

    static bool Differs(byte[] a, byte[] b, int i, int tolerance, out int delta)
    {
        delta = 0;
        for (var c = 0; c < 4; c++) delta = Math.Max(delta, Math.Abs(a[i + c] - b[i + c]));
        return delta > tolerance;
    }

    /// <summary>Pixels that differ between two captures of the same build, widened by margin.</summary>
    public static bool[] NoiseMask(string[] pairs, int width, int height, int tolerance, int margin)
    {
        var mask = new bool[width * height];
        foreach (var pair in pairs)
        {
            var parts = pair.Split('|');
            if (parts.Length != 2 || !File.Exists(parts[0]) || !File.Exists(parts[1])) continue;
            int w1, h1, w2, h2;
            var a = Read(parts[0], out w1, out h1);
            var b = Read(parts[1], out w2, out h2);
            if (w1 != width || w2 != width || h1 != height || h2 != height) continue;
            int delta;
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    if (!Differs(a, b, (y * width + x) * 4, tolerance, out delta)) continue;
                    for (var dy = -margin; dy <= margin; dy++)
                        for (var dx = -margin; dx <= margin; dx++)
                        {
                            int yy = y + dy, xx = x + dx;
                            if (yy >= 0 && yy < height && xx >= 0 && xx < width) mask[yy * width + xx] = true;
                        }
                }
        }

        return mask;
    }

    public static Result Compare(string before, string after, int tolerance, string diffPath, string[] noisePairs, int margin)
    {
        int w1, h1, w2, h2;
        var a = Read(before, out w1, out h1);
        var b = Read(after, out w2, out h2);
        var result = new Result { Width = w2, Height = h2 };
        if (w1 != w2 || h1 != h2) { result.SizeDiffers = true; result.Differing = Math.Max(w1 * h1, w2 * h2); return result; }
        var mask = noisePairs.Length > 0 ? NoiseMask(noisePairs, w1, h1, tolerance, margin) : null;
        var diff = new byte[a.Length];
        for (var y = 0; y < h1; y++)
        {
            for (var x = 0; x < w1; x++)
            {
                var i = (y * w1 + x) * 4;
                int delta;
                var grey = (byte)(255 - (255 - (a[i] + a[i + 1] + a[i + 2]) / 3) / 4);
                var noisy = mask != null && mask[y * w1 + x];
                if (Differs(a, b, i, tolerance, out delta) && !noisy)
                {
                    result.Differing++;
                    result.MaxDelta = Math.Max(result.MaxDelta, delta);
                    result.Left = Math.Min(result.Left, x); result.Top = Math.Min(result.Top, y);
                    result.Right = Math.Max(result.Right, x); result.Bottom = Math.Max(result.Bottom, y);
                    diff[i] = 0; diff[i + 1] = 0; diff[i + 2] = 255; diff[i + 3] = 255;
                }
                else if (noisy)
                {
                    if (Differs(a, b, i, tolerance, out delta)) result.Masked++;
                    diff[i] = 255; diff[i + 1] = (byte)(grey * 3 / 4); diff[i + 2] = (byte)(grey * 3 / 4); diff[i + 3] = 255;
                }
                else
                {
                    diff[i] = grey; diff[i + 1] = grey; diff[i + 2] = grey; diff[i + 3] = 255;
                }
            }
        }

        if ((result.Differing > 0 || result.Masked > 0) && diffPath != null)
        {
            var bitmap = BitmapSource.Create(w1, h1, 96, 96, PixelFormats.Bgra32, null, diff, w1 * 4);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(diffPath)) encoder.Save(stream);
        }

        return result;
    }
}
"@

$rows = @()
$beforeFiles = Get-ChildItem -LiteralPath $Before -Filter *.png | Sort-Object Name
foreach ($file in $beforeFiles) {
    $other = Join-Path $After $file.Name
    if (-not (Test-Path -LiteralPath $other)) {
        $rows += [pscustomobject]@{ Page = $file.Name; Differing = "missing in After"; Masked = ""; Box = ""; MaxDelta = "" }
        continue
    }

    $pairs = @($Noise | ForEach-Object {
        $p = $_.Split('|')
        (Join-Path $p[0] $file.Name) + "|" + (Join-Path $p[1] $file.Name)
    })
    $result = [PearlCaptureCompare]::Compare($file.FullName, $other, $Tolerance, (Join-Path $OutputDirectory ("diff-" + $file.Name)), [string[]]$pairs, $NoiseMargin)
    $box = if ($result.SizeDiffers) { "size differs" } elseif ($result.Differing -gt 0) { "x $($result.Left)-$($result.Right), y $($result.Top)-$($result.Bottom)" } else { "" }
    $rows += [pscustomobject]@{ Page = $file.Name; Differing = $result.Differing; Masked = $result.Masked; Box = $box; MaxDelta = $(if ($result.Differing -gt 0) { $result.MaxDelta } else { "" }) }
}

foreach ($file in Get-ChildItem -LiteralPath $After -Filter *.png | Where-Object { -not (Test-Path -LiteralPath (Join-Path $Before $_.Name)) }) {
    $rows += [pscustomobject]@{ Page = $file.Name; Differing = "new in After"; Masked = ""; Box = ""; MaxDelta = "" }
}

$same = @($rows | Where-Object { $_.Differing -is [int] -and $_.Differing -eq 0 }).Count
$report = @(
    "# Design capture compare",
    "",
    "- Before: $Before",
    "- After: $After",
    "- Tolerance: $Tolerance (largest channel difference counted as the same)",
    "- Noise (two captures of the same build; differences there are not counted, margin $NoiseMargin px): $(if ($Noise.Count) { $Noise -join '; ' } else { 'none' })",
    "- Pages: $($rows.Count); the same outside the noise: $same; different: $($rows.Count - $same)",
    "",
    "| Page | Differing pixels | In the noise | Where | Largest difference |",
    "| --- | --- | --- | --- | --- |"
) + ($rows | ForEach-Object { "| $($_.Page) | $($_.Differing) | $($_.Masked) | $($_.Box) | $($_.MaxDelta) |" })
$reportPath = Join-Path $OutputDirectory "compare.md"
$report | Set-Content -LiteralPath $reportPath -Encoding UTF8
$rows | Where-Object { -not ($_.Differing -is [int] -and $_.Differing -eq 0) } | Format-Table -AutoSize | Out-String -Width 200 | Write-Host
Write-Host "The same: $same of $($rows.Count). Report: $reportPath"
