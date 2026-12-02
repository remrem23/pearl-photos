using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PearlPhotos.Desktop;

public sealed class RoundedClipBorder : Border
{
    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        UpdateClip();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == CornerRadiusProperty)
        {
            UpdateClip();
        }
    }

    private void UpdateClip()
    {
        var radius = Math.Max(0, CornerRadius.TopLeft);
        Clip = new RectangleGeometry(new Rect(RenderSize), radius, radius);
    }
}
