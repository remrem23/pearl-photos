<#
.SYNOPSIS
    Makes Pearl's application icon (PearlPhotos.ico) from the brand logo (T115).

.DESCRIPTION
    The logo (src/PearlPhotos.Desktop/Assets/Brand/logo.png, 1024 x 1024) is a pearl on a grey square. The icon is the
    pearl alone: the circle is cut out with a soft edge and everything outside is transparent, so the icon sits on a
    light or a dark taskbar. Sizes 16, 20, 24, 32, 40, 48, 64 and 256. The small sizes (up to 48) get a little more
    contrast and a thin outline, so the light pearl does not vanish on a light taskbar or a white Explorer window.

    Windows' own WPF imaging only (PresentationCore): nothing to install. 256 is stored as PNG, the others as 32-bit
    bitmaps (what every part of Windows reads, the resource compiler and Inno Setup included).

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\icons\make-app-icon.ps1
    Writes src\PearlPhotos.Desktop\Assets\Brand\PearlPhotos.ico (and, with -PreviewFolder, one PNG per size).
#>
param(
    [string]$Logo = (Join-Path $PSScriptRoot '..\..\src\PearlPhotos.Desktop\Assets\Brand\logo.png'),
    [string]$Output = (Join-Path $PSScriptRoot '..\..\src\PearlPhotos.Desktop\Assets\Brand\PearlPhotos.ico'),
    [string]$PreviewFolder = ''
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase

Add-Type -ReferencedAssemblies PresentationCore, WindowsBase, System.Xaml -TypeDefinition @'
using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

public static class PearlIconMaker
{
    // Where the pearl is on the 1024 logo (measured from its bright rim: left 224, right 812, top 195, bottom 770).
    const double CenterX = 518, CenterY = 482.5, Radius = 297;

    public static BitmapSource Render(BitmapSource logo, int size)
    {
        bool small = size <= 48;
        // The pearl fills the square; at small sizes half a pixel stays for the outline's outer half.
        double outline = small ? Math.Max(1.0, size / 24.0) : size / 128.0;
        double r = size / 2.0 - (small ? outline / 2 : 0.5);
        double scale = r / Radius;
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.Fant);
        using (var dc = visual.RenderOpen())
        {
            var centre = new Point(size / 2.0, size / 2.0);
            dc.PushClip(new EllipseGeometry(centre, r, r));
            dc.DrawImage(logo, new Rect(centre.X - CenterX * scale, centre.Y - CenterY * scale, logo.PixelWidth * scale, logo.PixelHeight * scale));
            if (small)
            {
                // A touch of shade over the pearl's face so the light blades and the dark centre read at 16 px.
                var shade = new RadialGradientBrush(Color.FromArgb(0, 40, 34, 70), Color.FromArgb(70, 40, 34, 70))
                {
                    Center = new Point(0.5, 0.5), GradientOrigin = new Point(0.5, 0.5), RadiusX = 0.5, RadiusY = 0.5
                };
                dc.DrawEllipse(shade, null, centre, r, r);
            }

            dc.Pop();
            var edge = new SolidColorBrush(small ? Color.FromArgb(230, 88, 80, 118) : Color.FromArgb(110, 88, 80, 118));
            dc.DrawEllipse(null, new Pen(edge, outline), centre, r, r);
        }

        var target = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        target.Freeze();
        return target;
    }

    public static byte[] Png(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using (var stream = new MemoryStream())
        {
            encoder.Save(stream);
            return stream.ToArray();
        }
    }

    /// <summary>A 32-bit DIB for an ICO entry: header, bottom-up BGRA rows, then the 1-bit AND mask.</summary>
    public static byte[] Dib(BitmapSource image)
    {
        int size = image.PixelWidth;
        var straight = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[size * size * 4];
        straight.CopyPixels(pixels, size * 4, 0);
        int maskStride = ((size + 31) / 32) * 4;
        using (var stream = new MemoryStream())
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(40); writer.Write(size); writer.Write(size * 2);
            writer.Write((short)1); writer.Write((short)32); writer.Write(0);
            writer.Write(size * size * 4 + maskStride * size); writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(0);
            for (int y = size - 1; y >= 0; y--)
            {
                writer.Write(pixels, y * size * 4, size * 4);
            }

            for (int y = size - 1; y >= 0; y--)
            {
                var row = new byte[maskStride];
                for (int x = 0; x < size; x++)
                {
                    if (pixels[(y * size + x) * 4 + 3] == 0)
                    {
                        row[x / 8] |= (byte)(0x80 >> (x % 8));
                    }
                }

                writer.Write(row);
            }

            return stream.ToArray();
        }
    }

    public static void WriteIco(string path, int[] sizes, byte[][] images)
    {
        using (var stream = File.Create(path))
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write((short)0); writer.Write((short)1); writer.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                writer.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); writer.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                writer.Write((byte)0); writer.Write((byte)0);
                writer.Write((short)1); writer.Write((short)32);
                writer.Write(images[i].Length); writer.Write(offset);
                offset += images[i].Length;
            }

            foreach (var image in images)
            {
                writer.Write(image);
            }
        }
    }
}
'@

$logoPath = (Resolve-Path $Logo).Path
$source = New-Object System.Windows.Media.Imaging.BitmapImage
$source.BeginInit(); $source.UriSource = [Uri]$logoPath; $source.CacheOption = 'OnLoad'; $source.EndInit(); $source.Freeze()

$sizes = [int[]](16, 20, 24, 32, 40, 48, 64, 256)
$images = New-Object 'byte[][]' $sizes.Length
for ($i = 0; $i -lt $sizes.Length; $i++) {
    $frame = [PearlIconMaker]::Render($source, $sizes[$i])
    $images[$i] = if ($sizes[$i] -ge 256) { [PearlIconMaker]::Png($frame) } else { [PearlIconMaker]::Dib($frame) }
    if ($PreviewFolder) {
        New-Item -ItemType Directory -Force $PreviewFolder | Out-Null
        [IO.File]::WriteAllBytes((Join-Path $PreviewFolder "icon-$($sizes[$i]).png"), [PearlIconMaker]::Png($frame))
    }
}

$outputPath = [IO.Path]::GetFullPath($Output)
[PearlIconMaker]::WriteIco($outputPath, $sizes, $images)
"Written: $outputPath ($((Get-Item $outputPath).Length) bytes, sizes $($sizes -join ', '))"
