using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace KeeneticClients;

internal sealed partial class TrayMenu : ContextMenu
{
    internal TrayMenu()
    {
        InitializeComponent();
        Placement = PlacementMode.MousePoint;
    }

    internal MenuItem Add(string label, RoutedEventHandler? action = null)
    {
        var item = new MenuItem { Header = label };
        if (action != null) item.Click += action;
        Items.Add(item);
        return item;
    }
}
