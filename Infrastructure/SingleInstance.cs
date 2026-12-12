using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace KeeneticClients;

internal static class SingleInstance
{
    // Keep this name stable across versions and installations within the same desktop session.
    private const string ActivationName = @"Local\keenetic-client.show-window";

    internal static void Run(Application app, bool automatic)
    {
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, ActivationName, out bool first);
        if (!first)
        {
            if (!automatic)
            {
                AllowOwnerForeground();
                signal.Set();
            }
            return;
        }

        if (ActivateLegacyWindow(automatic)) return;
        var registration = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) =>
        {
            app.Dispatcher.InvokeAsync(() =>
            {
                var window = app.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w.IsEnabled)
                    ?? app.MainWindow;
                if (window == null) return;
                if (!window.IsVisible) window.Show();
                if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                window.Activate();
            });
        }, null, Timeout.Infinite, false);
        try { app.Run(); }
        finally { registration.Unregister(null); }
    }

    private static IEnumerable<int> OtherClients()
    {
        using var current = Process.GetCurrentProcess();
        foreach (var name in new[] { "keenetic-client", "KeeneticClients" })
        foreach (var process in Process.GetProcessesByName(name))
        {
            using (process)
            {
                if (process.Id == current.Id || process.HasExited) continue;
                int session;
                try { session = process.SessionId; }
                catch (InvalidOperationException) { continue; }
                if (session == current.SessionId) yield return process.Id;
            }
        }
    }

    private static void AllowOwnerForeground()
    {
        foreach (var id in OtherClients()) AllowSetForegroundWindow(id);
    }

    // Older builds have no activation signal. Their hidden WPF window still has a native handle.
    private static bool ActivateLegacyWindow(bool automatic)
    {
        var ids = OtherClients().ToHashSet();
        if (ids.Count == 0) return false;
        IntPtr target = IntPtr.Zero;
        EnumWindows((handle, _) =>
        {
            GetWindowThreadProcessId(handle, out int id);
            if (!ids.Contains(id)) return true;
            var caption = new StringBuilder(128);
            GetWindowText(handle, caption, caption.Capacity);
            if (caption.ToString() is not ("keenetic-client" or "Клиенты Keenetic")) return true;
            target = handle;
            return false;
        }, IntPtr.Zero);
        if (target == IntPtr.Zero) return false;
        if (!automatic)
        {
            ShowWindowAsync(target, IsIconic(target) ? 9 : 5);
            SetForegroundWindow(target);
        }
        return true;
    }

    private delegate bool WindowCallback(IntPtr handle, IntPtr state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr state);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out int id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr handle, StringBuilder text, int length);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr handle, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int id);
}
