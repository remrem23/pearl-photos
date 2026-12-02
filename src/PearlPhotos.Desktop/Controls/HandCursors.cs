using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PearlPhotos.Desktop;

/// <summary>
/// The open and the closed hand (T122): a photo larger than the window shows the open hand, and the closed one while it
/// is dragged. Windows has no such cursors (its "hand" is the pointing finger of a link), so Pearl draws them: white with
/// a dark outline, like Windows' own arrow, at the size of the screen's scaling, the hot spot in the palm.
/// </summary>
public static class HandCursors
{
    private static readonly Dictionary<(bool Closed, int Size), Cursor> Made = [];

    public static Cursor Open(Visual onScreen) => Get(closed: false, onScreen);

    public static Cursor Closed(Visual onScreen) => Get(closed: true, onScreen);

    private static Cursor Get(bool closed, Visual onScreen)
    {
        var scale = VisualTreeHelper.GetDpi(onScreen).DpiScaleX;
        var size = (int)Math.Round(32 * Math.Clamp(scale, 1, 3));
        if (!Made.TryGetValue((closed, size), out var cursor))
        {
            try
            {
                cursor = new Cursor(new MemoryStream(Cur(Draw(closed, size), size / 2, size / 2)), scaleWithDpi: false);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                // A cursor file Windows will not take: the four arrows, as before.
                cursor = Cursors.SizeAll;
            }

            Made[(closed, size)] = cursor;
        }

        return cursor;
    }

    /// <summary>The hand on a 32-unit square: four fingers with gaps, the palm, the thumb; folded fingers for the closed one.</summary>
    internal static Geometry Shape(bool closed)
    {
        Geometry hand = new RectangleGeometry(new Rect(9, 13, 15.5, 14.5), 5, 5);
        double[] tops = closed ? [10, 9, 9.5, 11] : [4, 2.5, 3.5, 6.5];
        for (var finger = 0; finger < 4; finger++)
        {
            var left = 9 + finger * 4.05;
            var bottom = closed ? 17 : 18;
            hand = Geometry.Combine(hand, new RectangleGeometry(new Rect(left, tops[finger], 3.35, bottom - tops[finger]), 1.7, 1.7), GeometryCombineMode.Union, null);
        }

        var thumb = closed
            ? new RectangleGeometry(new Rect(6.5, 15.5, 4.5, 7), 2.2, 2.2, new RotateTransform(-12, 10, 22))
            : new RectangleGeometry(new Rect(6.8, 13.5, 4.4, 12.5), 2.2, 2.2, new RotateTransform(-22, 9, 26));
        hand = Geometry.Combine(hand, thumb, GeometryCombineMode.Union, null);
        hand.Freeze();
        return hand;
    }

    private static BitmapSource Draw(bool closed, int size)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.PushTransform(new ScaleTransform(size / 32.0, size / 32.0));
            var outline = new Pen(new SolidColorBrush(Color.FromRgb(20, 20, 24)), 1.35) { LineJoin = PenLineJoin.Round };
            context.DrawGeometry(Brushes.White, outline, Shape(closed));
            if (closed)
            {
                // The folded fingers' knuckles.
                for (var finger = 1; finger < 4; finger++)
                {
                    var x = 9 + finger * 4.05 - 0.35;
                    context.DrawLine(new Pen(outline.Brush, 0.9), new Point(x, 12.5), new Point(x, 16));
                }
            }

            context.Pop();
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>A .cur file: one 32-bit image with its hot spot.</summary>
    internal static byte[] Cur(BitmapSource image, int hotX, int hotY)
    {
        var size = image.PixelWidth;
        var pixels = new byte[size * size * 4];
        new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, size * 4, 0);
        var maskStride = (size + 31) / 32 * 4;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var imageBytes = 40 + size * size * 4 + maskStride * size;
        writer.Write((short)0);
        writer.Write((short)2);
        writer.Write((short)1);
        writer.Write((byte)(size >= 256 ? 0 : size));
        writer.Write((byte)(size >= 256 ? 0 : size));
        writer.Write((byte)0);
        writer.Write((byte)0);
        writer.Write((short)hotX);
        writer.Write((short)hotY);
        writer.Write(imageBytes);
        writer.Write(6 + 16);
        writer.Write(40);
        writer.Write(size);
        writer.Write(size * 2);
        writer.Write((short)1);
        writer.Write((short)32);
        writer.Write(0);
        writer.Write(size * size * 4 + maskStride * size);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        for (var y = size - 1; y >= 0; y--)
        {
            writer.Write(pixels, y * size * 4, size * 4);
        }

        for (var y = size - 1; y >= 0; y--)
        {
            var row = new byte[maskStride];
            for (var x = 0; x < size; x++)
            {
                if (pixels[(y * size + x) * 4 + 3] == 0)
                {
                    row[x / 8] |= (byte)(0x80 >> (x % 8));
                }
            }

            writer.Write(row);
        }

        writer.Flush();
        return stream.ToArray();
    }
}
