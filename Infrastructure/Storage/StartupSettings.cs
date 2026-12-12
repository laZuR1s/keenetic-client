using Microsoft.Win32;

namespace KeeneticClients;

internal static class StartupSettings
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Preferences = @"Software\keenetic-client";
    private const string Name = "keenetic-client";

    internal static (bool Enabled, bool Hidden, bool CloseToTray) Read()
    {
        using var run = Registry.CurrentUser.OpenSubKey(RunKey);
        using var preferences = Registry.CurrentUser.OpenSubKey(Preferences);
        var command = run?.GetValue(Name) as string;
        return (!string.IsNullOrEmpty(command), command?.EndsWith(" --tray", StringComparison.OrdinalIgnoreCase) == true,
            preferences?.GetValue("CloseToTray") is not 0);
    }

    internal static void SetStartup(bool enabled, bool hidden)
    {
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        if (!enabled)
        {
            run.DeleteValue(Name, false);
            return;
        }
        var command = $"\"{Environment.ProcessPath}\" --startup";
        if (hidden) command += " --tray";
        run.SetValue(Name, command);
    }

    internal static void SetCloseToTray(bool enabled)
    {
        using var preferences = Registry.CurrentUser.CreateSubKey(Preferences);
        preferences.SetValue("CloseToTray", enabled ? 1 : 0, RegistryValueKind.DWord);
    }
}
