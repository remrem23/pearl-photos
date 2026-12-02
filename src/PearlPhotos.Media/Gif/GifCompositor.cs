namespace PearlPhotos.Media.Gif;

/// <summary>
/// T103: draws a GIF's frames one after another on one canvas (Bgra32, transparent where nothing is drawn), as browsers
/// do: a frame's transparent pixels let what is under them show; before the next frame its area stays, is cleared
/// (background) or goes back to what was there before it (previous). Only the canvas, one frame's indices and, for
/// "previous", that frame's area are held: memory doesn't grow with the number of frames.
/// </summary>
public sealed class GifCompositor
{
    /// <summary>
    /// Above this many pixels (about 3,460 × 3,460) a GIF is not animated: its first frame is shown. Animated, it holds about 13
    /// bytes a pixel (canvas, the picture on screen, one frame's indices, a "previous" area): 150 MB at most.
    /// </summary>
    public const long MaxCanvasPixels = 12_000_000;

    private readonly GifFile file;
    private readonly uint[] canvas;
    private byte[] indices = [];
    private uint[] saved = [];
    private GifFrame? shown;
    private int shownIndex = -1;

    public GifCompositor(GifFile file)
    {
        this.file = file;
        if ((long)file.Width * file.Height > MaxCanvasPixels)
        {
            throw new InvalidDataException("The GIF is too large to animate.");
        }

        canvas = new uint[file.Width * file.Height];
    }

    /// <summary>The picture as it stands, Bgra32 pixels row by row (alpha 0 or 255).</summary>
    public uint[] Canvas => canvas;

    public int Width => file.Width;

    public int Height => file.Height;

    /// <summary>The frame on the canvas (-1 before the first).</summary>
    public int FrameIndex => shownIndex;

    /// <summary>The bytes this compositor holds besides the file's index: canvas, indices and the "previous" area.</summary>
    public long BytesHeld => canvas.LongLength * 4 + indices.LongLength + saved.LongLength * 4;

    /// <summary>
    /// Draws frame <paramref name="index"/>. The next frame is drawn on what is there; any other one starts over from the
    /// first (the canvas is rebuilt frame by frame up to it).
    /// </summary>
    public void Render(int index)
    {
        if (index < 0 || index >= file.Frames.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        if (index == shownIndex)
        {
            return;
        }

        if (index != shownIndex + 1)
        {
            Reset();
        }

        while (shownIndex < index)
        {
            DrawNext();
        }
    }

    /// <summary>The next frame, or the first again after the last.</summary>
    public int RenderNext()
    {
        var next = shownIndex + 1 >= file.Frames.Count ? 0 : shownIndex + 1;
        Render(next);
        return next;
    }

    private void Reset()
    {
        Array.Clear(canvas);
        shown = null;
        shownIndex = -1;
    }

    private void DrawNext()
    {
        var nextIndex = shownIndex + 1;
        if (nextIndex == 0)
        {
            Array.Clear(canvas);
        }
        else if (shown is { } previous)
        {
            Dispose(previous);
        }

        var frame = file.Frames[nextIndex];
        if (frame.Disposal == GifDisposal.Previous)
        {
            Save(frame);
        }

        Draw(frame);
        shown = frame;
        shownIndex = nextIndex;
    }

    private void Dispose(GifFrame frame)
    {
        switch (frame.Disposal)
        {
            case GifDisposal.Background:
                ForEachRow(frame, (row, x0, length, _) => Array.Clear(canvas, row * Width + x0, length));
                break;
            case GifDisposal.Previous:
                ForEachRow(frame, (row, x0, length, line) => Array.Copy(saved, line * frame.Width + (x0 - frame.Left), canvas, row * Width + x0, length));
                break;
        }
    }

    private void Save(GifFrame frame)
    {
        var needed = frame.Width * frame.Height;
        if (saved.Length < needed)
        {
            saved = new uint[needed];
        }

        ForEachRow(frame, (row, x0, length, line) => Array.Copy(canvas, row * Width + x0, saved, line * frame.Width + (x0 - frame.Left), length));
    }

    private void Draw(GifFrame frame)
    {
        var count = frame.Width * frame.Height;
        if (count == 0)
        {
            return;
        }

        if (indices.Length < count)
        {
            indices = new byte[count];
        }

        int decoded;
        try
        {
            decoded = file.DecodeIndices(frame, indices);
        }
        catch (IOException)
        {
            // The file went away or can't be read now: the frame isn't drawn.
            return;
        }

        var palette = frame.Palette;
        var transparent = frame.TransparentIndex;
        ForEachRow(frame, (row, x0, length, line) =>
        {
            var source = line * frame.Width + (x0 - frame.Left);
            var target = row * Width + x0;
            for (var x = 0; x < length; x++, source++, target++)
            {
                if (source >= decoded)
                {
                    // A frame cut short: the rest of it isn't drawn.
                    return;
                }

                var index = indices[source];
                if (index != transparent)
                {
                    canvas[target] = palette.Length == 0 ? 0xFF000000u : palette[index];
                }
            }
        });
    }

    /// <summary>Each row of the frame inside the canvas: canvas row, first canvas x, how many pixels, the frame's own row.</summary>
    private void ForEachRow(GifFrame frame, Action<int, int, int, int> row)
    {
        var x0 = Math.Max(0, frame.Left);
        var x1 = Math.Min(Width, frame.Left + frame.Width);
        if (x1 <= x0)
        {
            return;
        }

        var y0 = Math.Max(0, frame.Top);
        var y1 = Math.Min(Height, frame.Top + frame.Height);
        for (var y = y0; y < y1; y++)
        {
            row(y, x0, x1 - x0, y - frame.Top);
        }
    }
}
