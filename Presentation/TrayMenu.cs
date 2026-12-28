using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Runtime.InteropServices;

namespace KeeneticClients;

internal sealed partial class TrayMenu : ContextMenu
{
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hwnd);

    private HwndSource? popup;
    private Backdrop? backdrop;

    internal TrayMenu()
    {
        InitializeComponent();
        Placement = PlacementMode.MousePoint;
        StaysOpen = false;
        Opened += (_, _) =>
        {
            // У NotifyIcon нет активного окна-владельца, когда клиент свёрнут.
            popup = PresentationSource.FromVisual(this) as HwndSource;
            if (popup == null) return;
            popup.AddHook(OnPopupMessage);
            backdrop = new Backdrop(popup, rounded: true);
            SetForegroundWindow(popup.Handle);
            Focus();
        };
        Closed += (_, _) =>
        {
            backdrop?.Dispose();
            backdrop = null;
            if (popup is { IsDisposed: false }) popup.RemoveHook(OnPopupMessage);
            popup = null;
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            IsOpen = false;
        };
    }

    private nint OnPopupMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int WM_CANCELMODE = 0x001F, WM_ACTIVATEAPP = 0x001C;
        if (message == WM_CANCELMODE || (message == WM_ACTIVATEAPP && wParam == 0))
            Dispatcher.InvokeAsync(() => IsOpen = false);
        return 0;
    }

    internal MenuItem Add(string label, RoutedEventHandler? action = null)
    {
        var item = new MenuItem { Header = label };
        if (action != null) item.Click += action;
        Items.Add(item);
        return item;
    }
}
