using System.Windows;
using System.Windows.Controls;

namespace KeeneticClients;

public partial class DevicePicker : UserControl
{
    private readonly IReadOnlyList<Device> devices;
    internal Device? Selected => Results.SelectedItem as Device;
    internal DevicePicker(IReadOnlyList<Device> devices, Device? current)
    {
        this.devices = devices;
        InitializeComponent();

        Filter(null, null);
        Results.SelectedItem = current;
        Loaded += (_, _) => Search.Focus();
    }

    private void Filter(object? sender, TextChangedEventArgs? e)
    {
        var query = Search.Text.Trim();
        var matches = devices.Where(d => new[] { d.Name, d.Ip, d.Mac }
            .Any(s => s.Contains(query, StringComparison.OrdinalIgnoreCase))).ToList();
        Results.ItemsSource = matches;
        Empty.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Choose.IsEnabled = Selected != null;
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e) => Choose.IsEnabled = Selected != null;
    internal event Action<Device>? Accepted;
    private void Accept(object sender, RoutedEventArgs e) { if (Selected is { } device) Accepted?.Invoke(device); }
}
