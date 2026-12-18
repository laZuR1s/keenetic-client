using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace KeeneticClients;

internal static class PreviousClient
{
    // Window handles also identify a portable executable renamed by the downloader.
    private static List<(IntPtr Handle, int Pid, string Class)> Windows(int pid = 0)
    {
        var result = new List<(IntPtr, int, string)>();
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out int id);
            if (id == Environment.ProcessId || (pid != 0 && pid != id)) return true;
            var name = new StringBuilder(256);
            GetClassName(window, name, name.Capacity);
            result.Add((window, id, name.ToString()));
            return true;
        }, IntPtr.Zero);
        return result;
    }

    internal static Process? Find(string upgradePrefix)
    {
        using var self = Process.GetCurrentProcess();
        foreach (var id in Windows().Where(w => w.Class.StartsWith("HwndWrapper[keenetic-client;", StringComparison.Ordinal))
                     .Select(w => w.Pid).Distinct())
        {
            Process candidate;
            try { candidate = Process.GetProcessById(id); }
            catch (ArgumentException) { continue; }
            if (candidate.SessionId == self.SessionId &&
                candidate.MainModule?.FileVersionInfo is { ProductName: "keenetic-client", OriginalFilename: "keenetic-client.dll" } info)
            {
                // Ignore another new launcher still waiting for the startup mutex.
                if (EventWaitHandle.TryOpenExisting(upgradePrefix + id, out var ready))
                {
                    ready.Dispose();
                    return candidate;
                }
                if (info is { FileMajorPart: 0, FileMinorPart: 2, FileBuildPart: 1 }) return candidate;
            }
            candidate.Dispose();
        }
        return null;
    }

    // 0.2.1 predates the upgrade event. Invoke its real Exit action, which checks
    // applyingPolicy again at click time. WM_CLOSE alone would hide the main window.
    internal static bool CloseLegacy(Process owner)
    {
        var windows = Windows(owner.Id);
        foreach (var window in windows)
        {
            if (!window.Class.StartsWith("WindowsForms10.Window.", StringComparison.Ordinal)) continue;
            var icon = new IconIdentifier { Size = Marshal.SizeOf<IconIdentifier>(), Window = window.Handle, Id = 1 };
            if (Shell_NotifyIconGetRect(ref icon, out _) < 0) continue;
            const uint trayCallback = 0x0400 + 1024; // WinForms NotifyIcon, .NET 10
            const int rightButtonUp = 0x0205;
            if (!PostMessage(window.Handle, trayCallback, icon.Id, rightButtonUp)) return false;
            for (int attempt = 0; attempt < 40 && !owner.HasExited; attempt++)
            {
                Thread.Sleep(50);
                foreach (var menu in Windows(owner.Id).Where(w => IsWindowVisible(w.Handle) &&
                    w.Class.StartsWith("WindowsForms10.", StringComparison.Ordinal)))
                {
                    var root = AutomationElement.FromHandle(menu.Handle);
                    var exit = root.FindFirst(TreeScope.Children,
                        new PropertyCondition(AutomationElement.NameProperty, "Закрыть keenetic-client"));
                    if (exit == null) continue;
                    if (!exit.Current.IsEnabled || !exit.TryGetCurrentPattern(InvokePattern.Pattern, out var action))
                        return false;
                    ((InvokePattern)action).Invoke();
                    return owner.WaitForExit(5000);
                }
            }
            return owner.HasExited;
        }

        // The sign-in dialog has no tray icon. Never interrupt a sign-in request.
        foreach (var window in windows.Where(w => IsWindowVisible(w.Handle) &&
            w.Class.StartsWith("HwndWrapper[", StringComparison.Ordinal)))
        {
            var root = AutomationElement.FromHandle(window.Handle);
            var submit = root.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "Submit"));
            if (submit?.Current.IsEnabled != true || !root.TryGetCurrentPattern(WindowPattern.Pattern, out var dialog)) continue;
            ((WindowPattern)dialog).Close();
            return owner.WaitForExit(5000);
        }
        return owner.HasExited;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconIdentifier
    {
        public int Size;
        public IntPtr Window;
        public int Id;
        public Guid Guid;
    }

    private delegate bool Callback(IntPtr window, IntPtr state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Callback callback, IntPtr state);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int size);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, nint wParam, nint lParam);
    [DllImport("shell32.dll")] private static extern int Shell_NotifyIconGetRect(ref IconIdentifier id, out System.Drawing.Rectangle bounds);
}
