using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace KeeneticClients;

internal static class Maintenance
{
    internal static bool Handle(string[] args)
    {
        if (args.Length == 0 || args[0] is not ("--replace" or "--uninstall" or "--remove-installed")) return false;
        try
        {
            if (args[0] == "--replace")
            {
                string warning = Deployment.Replace(args,false,() => File.OpenRead(Environment.ProcessPath!));
                if (warning.Length != 0) MessageBox.Show(warning,Ui.T("Автозапуск", "Startup"));
            }
            else if (args[0] == "--uninstall" && Deployment.Installed)
            {
                if (EventWaitHandle.TryOpenExisting(@"Local\keenetic-client.show-window", out var active))
                {
                    active.Dispose();
                    throw new IOException(Ui.T("Закройте клиент через меню трея перед удалением.", "Exit the client from the tray before uninstalling."));
                }
                if (MessageBox.Show(Ui.T("Удалить keenetic-client? Локальный профиль и настройки сохранятся.", "Uninstall keenetic-client? Your local profile and preferences will be kept."),
                        Ui.T("Удаление", "Uninstall"),MessageBoxButton.YesNo) != MessageBoxResult.Yes) return true;
                string folder = Path.Combine(Deployment.TempRoot, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                var copy = Path.Combine(folder,Deployment.Client);
                File.Copy(Environment.ProcessPath!, copy);
                string token = Guid.NewGuid().ToString("N");
                using var ready = new EventWaitHandle(false,EventResetMode.ManualReset,@"Local\kc-remove-"+token);
                using var worker = Process.Start(new ProcessStartInfo(copy) { UseShellExecute = false,
                    ArgumentList = { "--remove-installed", Environment.ProcessId.ToString(), token } });
                if (!ready.WaitOne(20000)) throw new IOException(Ui.T("Не удалось начать удаление.", "Could not start uninstall."));
            }
            else if (args[0] == "--remove-installed" && Deployment.InstalledPath is { } target)
            {
                using var old = Process.GetProcessById(int.Parse(args[1]));
                if (!Deployment.Same(target,old.MainModule?.FileName) || !Guid.TryParseExact(args[2],"N",out _)) return true;
                using var ready = EventWaitHandle.OpenExisting(@"Local\kc-remove-"+args[2]);
                ready.Set();
                if (!old.WaitForExit(10000)) throw new IOException(Ui.T("Клиент ещё работает.", "The client is still running."));
                Deployment.Inspect(target);
                var startup = StartupSettings.Read();
                File.Delete(target);
                if (Deployment.Same(startup.Target,target)) StartupSettings.Write(null);
                foreach (var place in new[]{Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory})
                {
                    string path = Path.Combine(Environment.GetFolderPath(place),"keenetic-client.lnk");
                    if (!File.Exists(path)) continue;
                    dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
                    if (Deployment.Same((string)shell.CreateShortcut(path).TargetPath,target)) File.Delete(path);
                }
                Registry.CurrentUser.DeleteSubKey(Deployment.Registration,false);
            }
        }
        catch(Exception ex) { MessageBox.Show(ex.Message + Ui.T("\nПовторите попытку после устранения ошибки.", "\nResolve the issue and try again."),"keenetic-client"); }
        return true;
    }
}
