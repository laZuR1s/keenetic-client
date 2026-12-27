using System.Windows;
using System.Windows.Controls;

namespace KeeneticClients;

public partial class Caption : UserControl
{
    private readonly Window window;
    internal Caption(Window window)
    {
        InitializeComponent();
        this.window = window;
        Label.Text = window is UpdateWindow ? "keenetic-client" : window.Title;
        BuildLabel.Text = UpdateCheck.Format(UpdateCheck.Current);
        if (window.ResizeMode == ResizeMode.NoResize) Min.Visibility = Max.Visibility = Visibility.Collapsed;
        window.StateChanged += (_,_) => Max.Content = window.WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }
    private void Minimize(object sender,RoutedEventArgs e) => SystemCommands.MinimizeWindow(window);
    private void Maximize(object sender,RoutedEventArgs e)
    {
        if (window.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(window);
        else SystemCommands.MaximizeWindow(window);
    }
    private void ExitClick(object sender,RoutedEventArgs e) => window.Close();
}
