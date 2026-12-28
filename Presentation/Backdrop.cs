using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;

namespace KeeneticClients;

// WPF рисует прозрачное окно через WS_EX_LAYERED. На том же HWND композиция
// перекрывает текст, поэтому системный фон живёт сразу под окном, без фокуса.
internal sealed class Backdrop : IDisposable
{
    private static Compositor? compositor;
    private static Windows.System.DispatcherQueueController? queue;
    internal static bool Supported { get; private set; } = OperatingSystem.IsWindowsVersionAtLeast(10,0,22000);

    private readonly HwndSource source;
    private readonly bool rounded;
    private nint layer;
    private DesktopWindowTarget? target;
    private SpriteVisual? visual;
    private CompositionRoundedRectangleGeometry? bounds;

    internal Backdrop(HwndSource source, bool rounded = false)
    {
        this.source = source;
        this.rounded = rounded;
        source.AddHook(WindowMessage);
        source.Disposed += OnDisposed;
        Glass.Changed += Update;
        Update();
    }

    private void OnDisposed(object? sender, EventArgs e) => Dispose();

    public void Dispose()
    {
        Glass.Changed -= Update;
        source.Disposed -= OnDisposed;
        if (!source.IsDisposed) source.RemoveHook(WindowMessage);
        ReleaseLayer();
    }

    private void ReleaseLayer()
    {
        if (layer == 0) return;
        DestroyWindow(layer);
        layer = 0;
        target?.Dispose();
        visual?.Dispose();
        bounds?.Dispose();
        target = null;
        visual = null;
        bounds = null;
    }

    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int WM_WINDOWPOSCHANGED = 0x47, WM_SHOWWINDOW = 0x18;
        if (message == WM_SHOWWINDOW && wParam == 0) ReleaseLayer();
        if (message == WM_WINDOWPOSCHANGED) Update();
        return 0;
    }

    private void Update()
    {
        var hwnd = source.Handle;
        if (!Supported || Glass.Blur == 0 || Glass.Transparency == 0 || !Glass.EffectsEnabled ||
            !IsWindowVisible(hwnd) || IsIconic(hwnd) || !GetWindowRect(hwnd, out var rect))
        {
            ReleaseLayer();
            return;
        }
        try
        {
            if (layer == 0) CreateLayer();
            int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
            if (bounds != null)
            {
                bounds.Size = new Vector2(width, height);
                bounds.CornerRadius = new Vector2(10 * GetDpiForWindow(hwnd) / 96f);
            }
            // Интенсивность смешивает живой размытый фон Windows с исходным.
            visual!.Opacity = Glass.Blur / 100f;
            const int SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40, SWP_NOOWNERZORDER = 0x200;
            if (!SetWindowPos(layer, hwnd, rect.Left, rect.Top, width, height,
                SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_NOOWNERZORDER)) ReleaseLayer();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or NotSupportedException
            or ArgumentException or UnauthorizedAccessException or InvalidCastException)
        {
            Supported = false;
            ReleaseLayer();
        }
    }

    private void CreateLayer()
    {
        if (Windows.System.DispatcherQueue.GetForCurrentThread() == null)
        {
            // DQTYPE_THREAD_CURRENT, DQTAT_COM_STA. Одна очередь на UI-поток.
            Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(new(12,2,2), out var controller));
            try { queue = Windows.System.DispatcherQueueController.FromAbi(controller); }
            finally { Marshal.Release(controller); }
        }
        compositor ??= new Compositor();
        const int NoActivate = 0x08000000, NoRedirectionBitmap = 0x00200000, ToolWindow = 0x80, Transparent = 0x20;
        layer = CreateWindowEx(NoActivate | NoRedirectionBitmap | ToolWindow | Transparent,
            "STATIC", "", 0x80000000, 0, 0, 1, 1, 0, 0, 0, 0);
        if (layer == 0) throw new InvalidOperationException();
        const int DWMWA_USE_HOSTBACKDROPBRUSH = 17;
        int enabled = 1;
        Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(layer, DWMWA_USE_HOSTBACKDROPBRUSH, ref enabled, 4));
        compositor.As<IDesktopInterop>().CreateDesktopWindowTarget(layer, 0, out var handle);
        try { target = DesktopWindowTarget.FromAbi(handle); }
        finally { Marshal.Release(handle); }
        visual = compositor.CreateSpriteVisual();
        visual.RelativeSizeAdjustment = Vector2.One;
        visual.Brush = compositor.CreateHostBackdropBrush();
        if (rounded)
        {
            bounds = compositor.CreateRoundedRectangleGeometry();
            visual.Clip = compositor.CreateGeometricClip(bounds);
        }
        target.Root = visual;
    }

    [ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopInterop { void CreateDesktopWindowTarget(nint hwnd, int topmost, out nint result); }

    [StructLayout(LayoutKind.Sequential)]
    private record struct Options(int Size, int Thread, int Apartment);
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("CoreMessaging.dll")] private static extern int CreateDispatcherQueueController(Options options, out nint controller);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    private static extern nint CreateWindowEx(int ex, string cls, string title, uint style, int x, int y, int w, int h,
        nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, int flags);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
}
