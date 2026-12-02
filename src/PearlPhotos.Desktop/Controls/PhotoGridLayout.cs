namespace PearlPhotos.Desktop;

/// <summary>Column count and tile size of the photo grid for a given width (the same rules as ResponsivePhotoWrapPanel).</summary>
public readonly record struct PhotoGridLayout(int Columns, double TileWidth, double TileHeight)
{
    public static PhotoGridLayout Calculate(double width, double minItemWidth, double maxItemWidth, double spacing, double aspectRatio)
    {
        var validWidth = !double.IsInfinity(width) && !double.IsNaN(width) && width > 0;
        var columns = validWidth ? CalculateColumns(width, minItemWidth, maxItemWidth, spacing) : 1;
        var tileWidth = validWidth ? Math.Floor((width - (columns - 1) * spacing) / columns) : minItemWidth;
        tileWidth = Math.Min(maxItemWidth, tileWidth);
        if (validWidth)
        {
            tileWidth = Math.Min(width, tileWidth);
        }

        tileWidth = Math.Max(1, tileWidth);
        return new PhotoGridLayout(columns, tileWidth, Math.Round(tileWidth * aspectRatio));
    }

    private static int CalculateColumns(double width, double minItemWidth, double maxItemWidth, double spacing)
    {
        var initial = Math.Max(1, (int)Math.Floor((width + spacing) / (minItemWidth + spacing)));
        var columns = initial;
        while (columns > 1)
        {
            var candidate = Math.Floor((width - (columns - 1) * spacing) / columns);
            if (candidate <= maxItemWidth)
            {
                return columns;
            }

            columns++;
            if (columns > 24)
            {
                break;
            }
        }

        return initial;
    }
}
