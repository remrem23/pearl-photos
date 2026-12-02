# Makes Pearl Dark's background picture (T14c) from Pearl Light's: the light picture's bright swirl becomes a faint lilac
# glow on a deep near-black with a lilac cast, its pastel tints stay as a hint of colour, and a little noise keeps the
# dark gradients from banding. Run it again after the light picture changes; it overwrites background-dark.png.
# Windows PowerShell 5.1 (the WPF imaging classes); nothing leaves the computer.
param(
    [string] $Source = "",
    [string] $Destination = ""
)

$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
if (-not $Source) { $Source = Join-Path $root "src/PearlPhotos.Desktop/Assets/Backgrounds/background.png" }
if (-not $Destination) { $Destination = Join-Path $root "src/PearlPhotos.Desktop/Assets/Backgrounds/background-dark.png" }

Add-Type -AssemblyName PresentationCore, WindowsBase
Add-Type -ReferencedAssemblies PresentationCore, WindowsBase, System.Xaml -TypeDefinition @"
using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

public static class PearlDarkBackground
{
    public static void Make(string source, string destination)
    {
        var decoder = BitmapDecoder.Create(new Uri(source), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var light = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0);
        int width = light.PixelWidth, height = light.PixelHeight, stride = width * 4;
        var pixels = new byte[stride * height];
        light.CopyPixels(pixels, stride, 0);

        // The night: Pearl Dark's app background, and the lilac of the glow.
        double baseR = 16 / 255.0, baseG = 15 / 255.0, baseB = 23 / 255.0;
        double glowR = 0.60, glowG = 0.52, glowB = 1.00;
        var noise = new Random(14);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            double b = pixels[i] / 255.0, g = pixels[i + 1] / 255.0, r = pixels[i + 2] / 255.0;
            double luminance = 0.2126 * r + 0.7152 * g + 0.0722 * b;
            double mean = (r + g + b) / 3;
            // The swirl is the brightest part of the light picture: only it glows, softly.
            double t = Math.Max(0, Math.Min(1, (luminance - 0.90) / 0.10));
            t = Math.Pow(t, 2.4);
            double tint = 0.55 * (0.35 + t);
            double dither = (noise.NextDouble() - 0.5) / 255.0;
            pixels[i + 2] = ToByte(baseR + t * 0.30 * glowR + (r - mean) * tint + dither);
            pixels[i + 1] = ToByte(baseG + t * 0.30 * glowG + (g - mean) * tint + dither);
            pixels[i] = ToByte(baseB + t * 0.30 * glowB + (b - mean) * tint + dither);
            pixels[i + 3] = 255;
        }

        var dark = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(dark));
        using (var stream = File.Create(destination))
        {
            encoder.Save(stream);
        }
    }

    private static byte ToByte(double value)
    {
        return (byte)Math.Max(0, Math.Min(255, Math.Round(value * 255)));
    }
}
"@

[PearlDarkBackground]::Make($Source, $Destination)
Write-Host "Dark background written: $Destination"
