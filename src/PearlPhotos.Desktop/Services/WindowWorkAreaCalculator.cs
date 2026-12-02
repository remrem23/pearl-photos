namespace PearlPhotos.Desktop;

public readonly record struct NativePixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;

    public int Height => Bottom - Top;
}

public readonly record struct MaximizedWindowPlacement(int X, int Y, int Width, int Height);

public static class WindowWorkAreaCalculator
{
    public static MaximizedWindowPlacement Calculate(NativePixelRect monitorArea, NativePixelRect workArea)
        => new(
            X: workArea.Left - monitorArea.Left,
            Y: workArea.Top - monitorArea.Top,
            Width: Math.Max(0, workArea.Width),
            Height: Math.Max(0, workArea.Height));
}
