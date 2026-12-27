using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace KeeneticClients;

internal static class SingleInstance
{
    // Keep this name stable across versions and installations within the same desktop session.
    private const string ActivationName = @"Local\keenetic-client.show-window";

    private const string UpgradePrefix = @"Local\keenetic-client.upgrade.";

    internal static void Run(Application app, bool automatic)
    {
        // Serialize competing launches, but never hold the gate during the UI loop.
        using var gate = new Mutex(false, ActivationName + ".startup");
        try { if (!gate.WaitOne(TimeSpan.FromSeconds(45))) return; }
        catch (AbandonedMutexException) { }
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, ActivationName, out bool first);
        EventWaitHandle upgrade;
        try
        {
            if (first)
            {
                if (ActivateLegacyWindow(automatic)) return;
            }
            else if (!TakeOver(automatic, signal)) return;
            upgrade = new EventWaitHandle(false, EventResetMode.AutoReset, UpgradePrefix + Environment.ProcessId);
        }
        finally { gate.ReleaseMutex(); }

        using var ownerSignal = upgrade;
        var replacement = ThreadPool.RegisterWaitForSingleObject(ownerSignal, (_, _) =>
        {
            app.Dispatcher.InvokeAsync(() =>
            {
                if (app.Windows.OfType<Window>().Any(w => w.IsVisible && w != app.MainWindow)) return;
                if (app.MainWindow is MainWindow main) main.ExitForUpgrade();
                else if (app.MainWindow is LoginWindow login && login.Submit.IsEnabled) login.Close();
            });
        }, null, Timeout.Infinite, false);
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
        finally { registration.Unregister(null); replacement.Unregister(null); }
    }

    private static bool TakeOver(bool automatic, EventWaitHandle signal)
    {
        bool newer = false;
        try
        {
            using var owner = PreviousClient.Find(UpgradePrefix);
            if (owner != null)
            {
                var info = owner.MainModule!.FileVersionInfo;
                var running = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
                newer = UpdateCheck.Current > running;
                if (newer)
                {
                    if (EventWaitHandle.TryOpenExisting(UpgradePrefix + owner.Id, out var request))
                    {
                        using (request)
                        {
                            for (int i = 0; i < 60; i++)
                            {
                                request.Set();
                                if (owner.WaitForExit(500)) return true;
                            }
                        }
                    }
                    else if (running == new Version(0, 2, 1, 0) &&
                             Task.Run(() => PreviousClient.CloseLegacy(owner)).GetAwaiter().GetResult())
                        return true;
                }
                if (owner.HasExited) return true;
                if (!automatic) AllowSetForegroundWindow(owner.Id);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception
            or UnauthorizedAccessException or COMException or TimeoutException or ArgumentException
            or System.Windows.Automation.ElementNotAvailableException or System.Windows.Automation.ElementNotEnabledException)
        {
            // If the existing instance cannot be identified or closed, preserve it.
        }
        if (!automatic)
        {
            AllowOwnerForeground();
            signal.Set();
            if (newer) MessageBox.Show(Ui.T("Старая версия занята или не может закрыться. Завершите операцию, выберите «Закрыть keenetic-client» в трее и снова запустите новую версию.", "The previous version is busy or cannot close. Finish your work, select Exit keenetic-client in the tray and start the new version again."), "keenetic-client");
        }
        return false;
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
