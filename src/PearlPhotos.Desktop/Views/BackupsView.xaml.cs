using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace PearlPhotos.Desktop.Views;

public partial class BackupsView : UserControl
{
    public BackupsView()
    {
        InitializeComponent();
    }

    /// <summary>A place's "More" opens its menu (Turn off / Turn on, Forget) under the button.</summary>
    private void PlaceMore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }
}
