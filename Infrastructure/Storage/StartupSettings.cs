using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace KeeneticClients;

internal static class StartupSettings
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Approval = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string Preferences = @"Software\keenetic-client";
    private const string Name = "keenetic-client";

    internal sealed record Entry(string? Command, string? Target, bool Hidden, bool Disabled, bool CloseToTray)
    {
        internal bool Configured => !string.IsNullOrWhiteSpace(Command);
        internal bool Enabled => Configured && !Disabled;
        internal bool Matches(string path) => string.Equals(Target, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)
            && File.Exists(path) && Regex.IsMatch(Command!,@"\s--startup(?:\s|$)",RegexOptions.IgnoreCase);
        internal string Description
        {
            get
            {
                if (Target == null) return Ui.T("Путь не распознан", "Unknown path");
                try
                {
                    if (!File.Exists(Target)) return Target + Ui.T(" · файл отсутствует", " · file missing");
                    return Target + " · " + FileVersionInfo.GetVersionInfo(Target).FileVersion;
                }
                catch { return Target; }
            }
        }
    }

    // Run задаёт команду запуска, StartupApproved отражает отключение через Windows.
    // Даже включённая запись может указывать на старую копию — путь проверяет Entry.Matches.
    internal static Entry Read()
    {
        using var run = Registry.CurrentUser.OpenSubKey(RunKey);
        using var prefs = Registry.CurrentUser.OpenSubKey(Preferences);
        using var approval = Registry.CurrentUser.OpenSubKey(Approval);
        var command = run?.GetValue(Name) as string;
        var match = Regex.Match(command ?? "", "^\\s*(?:\"(?<exe>[^\"]+\\.exe)\"|(?<exe>.+?\\.exe))(?<args>(?:\\s+.*)?)$", RegexOptions.IgnoreCase);
        var exe = match.Groups["exe"].Value;
        var args = match.Groups["args"].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        string? target = null;
        try { if (Path.IsPathFullyQualified(exe)) target = Path.GetFullPath(exe); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException) { }
        bool disabled = approval?.GetValue(Name) is byte[] { Length: > 0 } flag && (flag[0] & 1) != 0;
        return new(command, target, args.Contains("--tray", StringComparer.OrdinalIgnoreCase), disabled, prefs?.GetValue("CloseToTray") is not 0);
    }

    internal static void SetStartup(bool enabled, bool hidden, string? path = null)
    {
        var previous = Read();
        path ??= Environment.ProcessPath!;
        if (enabled && !File.Exists(path)) throw new IOException(Ui.T("Файл автозапуска отсутствует.", "Startup file not found."));
        try
        {
            Write(enabled ? $"\"{path}\" --startup" + (hidden ? " --tray" : "") : null);
            var result = Read();
            if (enabled ? !result.Matches(path) || result.Hidden != hidden : result.Configured)
                throw new IOException(Ui.T("Не удалось подтвердить автозапуск.", "Could not verify startup settings."));
        }
        catch { Write(previous.Command); throw; }
    }

    internal static void Write(string? command)
    {
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        if (command == null) run.DeleteValue(Name, false);
        else run.SetValue(Name, command);
    }

    internal static void SetCloseToTray(bool enabled)
    {
        using var preferences = Registry.CurrentUser.CreateSubKey(Preferences);
        preferences.SetValue("CloseToTray", enabled ? 1 : 0, RegistryValueKind.DWord);
    }
}
