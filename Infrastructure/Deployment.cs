using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace KeeneticClients;

// Общий код клиента и Setup. Установленная копия получает новый EXE из ресурсов Setup,
// переносимая — из скачанного клиента. Оба варианта используют Install.
internal static class Deployment
{
    internal const string Client = "keenetic-client.exe";
    internal const string Setup = "keenetic-client-setup.exe";
    internal const string Registration = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\keenetic-client";
    internal static Version Version => typeof(Deployment).Assembly.GetName().Version!;
    internal static string? InstalledPath
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(Registration);
            return key?.GetValue("InstallLocation") is string dir && Path.IsPathFullyQualified(dir)
                ? Path.Combine(Path.GetFullPath(dir), Client) : null;
        }
    }
    internal static bool Installed => Same(InstalledPath, Environment.ProcessPath);
    internal static bool Same(string? a, string? b) => a != null && string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    internal static Version Inspect(string file, bool setup = false)
    {
        var meta = FileVersionInfo.GetVersionInfo(file);
        if (meta.OriginalFilename != (setup ? "keenetic-client-setup.dll" : "keenetic-client.dll"))
            throw new InvalidDataException(Ui.T("Неверный тип приложения.", "Unexpected application type."));
        return new(meta.FileMajorPart, meta.FileMinorPart, meta.FileBuildPart, meta.FilePrivatePart);
    }

    private static Process Launch(string file, params string[] args)
    {
        var start = new ProcessStartInfo(file) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(file)! };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return Process.Start(start) ?? throw new IOException(Ui.T("Не удалось запустить приложение.", "Could not start the application."));
    }

    internal static async Task HandOff(string file, Version expected, bool tray)
    {
        if (Inspect(file, Installed) != expected || expected <= Version)
            throw new InvalidDataException(Ui.T("Версия файла отличается от указанной в релизе.", "File version does not match the release."));
        string id = Guid.NewGuid().ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\kc-stage-" + id);
        using var worker = Launch(file, "--replace", Environment.ProcessId.ToString(), id, tray ? "--tray" : "--window");
        if (!await Task.Run(() => ready.WaitOne(20000)) || worker.HasExited)
            throw new IOException(Ui.T("Процесс обновления не готов. Клиент продолжает работу.", "Updater not ready. The client will remain open."));
    }

    internal static string Replace(string[] args, bool setup, Func<Stream> payload)
    {
        if (args.Length != 4 || !Guid.TryParseExact(args[2], "N", out _)) throw new InvalidDataException();
        using var parent = Process.GetProcessById(int.Parse(args[1]));
        string target = parent.MainModule!.FileName;
        if (Inspect(target) >= Version || setup != Same(target, InstalledPath)) throw new InvalidDataException();
        using var ready = EventWaitHandle.OpenExisting(@"Local\kc-stage-" + args[2]);
        return Install(target, payload, setup, args[3] == "--tray", () =>
        {
            ready.Set();
            if (!parent.WaitForExit(30000)) throw new IOException(Ui.T("Приложение не завершилось.", "The application did not exit."));
        });
    }

    internal static string Install(string target, Func<Stream> payload, bool setup, bool tray, Action? release = null)
    {
        var dir = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(dir);
        var stamp = Guid.NewGuid().ToString("N");
        string staged = target + "." + stamp + ".tmp", backup = staged + ".bak";
        bool existed = File.Exists(target), replaced = false, stopped = false;
        if (existed && Inspect(target) > Version) throw new IOException(Ui.T("Установлена более новая версия.", "A newer version is installed."));
        string warning = "";
        try
        {
            using (var src = payload())
            using (var dst = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                src.CopyTo(dst);
            if (Inspect(staged) != Version) throw new InvalidDataException(Ui.T("Проверка версии не пройдена.", "Version verification failed."));
            // Файл уже подготовлен. При автообновлении здесь ждём выхода старого процесса перед заменой.
            release?.Invoke();
            stopped = true;
            if (existed) File.Replace(staged, target, backup);
            else File.Move(staged, target);
            replaced = true;
            // Новая копия подтверждает запуск через Acknowledge в Program.cs. До сигнала держим резервный EXE.
            string token = Guid.NewGuid().ToString("N");
            using var started = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\kc-start-" + token);
            using var app = Launch(target, "--installed=" + token, tray ? "--tray" : "--window");
            var clock = Stopwatch.StartNew();
            while (!started.WaitOne(150))
                if (app.HasExited || clock.Elapsed.TotalSeconds > 35)
                    throw new IOException(Ui.T("Новая версия не подтвердила запуск.", "New version did not confirm startup."));
            if (app.HasExited || Inspect(target) != Version) throw new IOException(Ui.T("Не удалось проверить запущенную версию.", "Unable to verify the running version."));
        }
        catch (Exception failure)
        {
            try
            {
                if (replaced && existed) File.Replace(backup, target, null);
                else if (replaced) File.Delete(target);
                if (existed && stopped && release != null)
                    Launch(target, tray ? "--startup" : "--window", tray ? "--tray" : "--retry-update");
            }
            catch (Exception rollback)
            {
                throw new IOException((Ui.English ? $"Automatic rollback unconfirmed. Backup file: {backup}. {rollback.Message}" : $"Автоматический возврат не подтверждён. Резервный файл {backup}. {rollback.Message}"), failure);
            }
            throw;
        }
        finally { TryDelete(staged); }

        // Commit Windows integration only after startup has been acknowledged.
        TryDelete(backup);
        try
        {
            var entry = StartupSettings.Read();
            if (setup && entry.Enabled && !entry.Matches(target))
                StartupSettings.SetStartup(true, entry.Hidden, target);
        }
        catch (Exception e) { warning = Ui.T("Приложение обновлено. Проверьте автозапуск в настройках. ", "Application updated. Check startup settings. ") + e.Message; }
        return warning;
    }

    internal static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal static void Acknowledge(string[] args)
    {
        var arg = args.FirstOrDefault(a => a.StartsWith("--installed=", StringComparison.Ordinal));
        if (arg == null || !Guid.TryParseExact(arg[12..], "N", out _)) return;
        if (EventWaitHandle.TryOpenExisting(@"Local\kc-start-" + arg[12..],out var started))
            using (started) started.Set();
    }

    internal static string TempRoot => Path.Combine(Path.GetTempPath(), "keenetic-client");
    internal static void Cleanup()
    {
        if (!Directory.Exists(TempRoot) || (File.GetAttributes(TempRoot) & FileAttributes.ReparsePoint) != 0) return;
        foreach (var folder in Directory.EnumerateDirectories(TempRoot))
        {
            if (!Guid.TryParseExact(Path.GetFileName(folder),"N",out _) ||
                (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) continue;
            foreach (var name in new[]{Client, Setup})
            {
                string file = Path.Combine(folder,name);
                if (File.Exists(file) && !Same(file,Environment.ProcessPath) &&
                    (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddHours(-1) ||
                    File.Exists(Path.Combine(folder,"completed")))) TryDelete(file);
            }
            if (!File.Exists(Path.Combine(folder,Client)) && !File.Exists(Path.Combine(folder,Setup)))
                TryDelete(Path.Combine(folder,"completed"));
            try { Directory.Delete(folder); } catch (IOException) { }
        }
    }
}
