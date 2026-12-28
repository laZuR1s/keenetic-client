using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Win32;

namespace KeeneticClients;

internal static class WindowAppearance
{
    private static Rect? previous;
    private static bool maximized;
    internal static bool Effects => !SystemParameters.HighContrast &&
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","EnableTransparency",1) is not 0;

    internal static void Restore(Window w)
    {
        if (previous is not { } bounds || bounds.IsEmpty) return;
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = bounds.Left;
        w.Top = bounds.Top;
        w.Width = bounds.Width;
        w.Height = bounds.Height;
        if (maximized) w.WindowState = WindowState.Maximized;
    }

    internal static void SetDarkCaption(Window window)
    {
        window.WindowStyle = WindowStyle.None;
        // Попиксельную прозрачность включаем до создания HWND. Содержимое остаётся непрозрачным.
        window.AllowsTransparency = true;
        window.SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(window) is System.Windows.Interop.HwndSource source)
                _ = new Backdrop(source);
        };
        window.Background = Brushes.Transparent;
        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            CaptionHeight = 48, GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0),
            ResizeBorderThickness = new Thickness(window.ResizeMode == ResizeMode.NoResize ? 0 : 6),
            UseAeroCaptionButtons = false
        });
        var caption = new Caption(window);
        var content = (UIElement)window.Content;
        window.Content = null;
        if (window is MainWindow main)
        {
            main.HeaderHolder.Children.Remove(main.HeaderActions);
            caption.Actions.Content = main.HeaderActions;
        }
        var dock = new DockPanel();
        DockPanel.SetDock(caption,Dock.Top);
        dock.Children.Add(caption);
        dock.Children.Add(content);
        var frame = new Border { Child = dock };
        window.StateChanged += (_,_) => frame.Padding = new Thickness(window.WindowState == WindowState.Maximized ? 7 : 0);
        var root = new Grid { Children = { frame } };
        window.Content = root;
        Glass.Apply(root);
        window.Closing += (_,_) =>
        {
            if (window.Owner != null || window is not (LoginWindow or MainWindow) || !window.IsVisible) return;
            maximized = window.WindowState == WindowState.Maximized;
            previous = window.WindowState == WindowState.Normal
                ? new Rect(window.Left,window.Top,window.ActualWidth,window.ActualHeight) : window.RestoreBounds;
        };
    }

    internal static bool? Modal(Window owner, Window dialog)
    {
        var grid = (Grid)owner.Content;
        var veil = new Border();
        veil.SetResourceReference(Border.BackgroundProperty,"Glass.Shade");
        var frame = (Border)grid.Children[^1];
        var previousEffect = frame.Effect;
        frame.Effect = Glass.ModalBlur();
        grid.Children.Add(veil);
        try { return dialog.ShowDialog(); }
        finally { grid.Children.Remove(veil); frame.Effect=previousEffect; }
    }
}
