using System.Reflection;
using Microsoft.Win32;

namespace KeeneticClients;

internal static class Program
{
    private static Stream Payload() => Assembly.GetExecutingAssembly().GetManifestResourceStream("client.exe")
        ?? throw new IOException("Не найден установочный файл.");

    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        try
        {
            using var gate = new Mutex(true, @"Local\keenetic-client.setup", out bool first);
            if (!first) throw new IOException("Установка уже запущена.");
            if (args.FirstOrDefault() == "--replace")
            {
                string target = Deployment.InstalledPath ?? throw new IOException("Установка не найдена.");
                Finish(target, Deployment.Replace(args,true,Payload));
                return;
            }
            var registered = Deployment.InstalledPath;
            using var key = Registry.CurrentUser.OpenSubKey(Deployment.Registration);
            Version.TryParse(key?.GetValue("DisplayVersion") as string, out var version);
            if (registered != null && File.Exists(registered)) version = Deployment.Inspect(registered);
            if (version > Deployment.Version) throw new IOException("Уже установлена более новая версия.");
            var dir = registered == null ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","keenetic-client")
                : Path.GetDirectoryName(registered)!;
            using var form = new Form { Text = "Установка keenetic-client", Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
                ClientSize = new Size(540,255), StartPosition = FormStartPosition.CenterScreen, MaximizeBox = false,
                FormBorderStyle = FormBorderStyle.FixedDialog, AutoScaleMode = AutoScaleMode.Dpi,
                BackColor = Color.FromArgb(16,16,18), ForeColor = Color.White, Font = new Font("Segoe UI",10) };
            var title = new Label { Text = $"keenetic-client   {Deployment.Version.ToString(3)}", Font = new Font("Segoe UI",18,FontStyle.Bold), AutoSize = true, Left = 22, Top = 18 };
            var subtitle = new Label { Text = registered == null ? "Папка установки для текущего пользователя" : "Используется выбранная ранее папка", Left = 25, Top = 74, AutoSize = true };
            var folder = new TextBox { Text = dir, ReadOnly = registered != null, Left = 26, Top = 105, Width = registered == null ? 370 : 485,
                ForeColor = Color.White, BackColor = Color.FromArgb(33,33,36) };
            var browse = new Button { Text = "Обзор…", Left = 405, Top = 101, Width = 106, Height = 34, Visible = registered == null, FlatStyle = FlatStyle.Flat };
            browse.Click += (_,_) =>
            {
                using var picker = new FolderBrowserDialog { InitialDirectory = folder.Text, Description = "Папка keenetic-client" };
                if (picker.ShowDialog(form) == DialogResult.OK) folder.Text = picker.SelectedPath;
            };
            var install = new Button { Text = registered == null ? "Установить" : version == Deployment.Version ? "Восстановить" : "Обновить",
                FlatStyle = FlatStyle.Flat, Left = 325, Top = 183, Width = 186, Height = 42, BackColor = Color.FromArgb(255,179,101), ForeColor = Color.Black };
            var shortcut = new CheckBox { Text = "Ярлык на рабочем столе", AutoSize = true, Checked = true, Left = 26, Top = 192, Visible = registered == null };
            form.Controls.AddRange([title,subtitle,folder,browse,install,shortcut]);
            install.Click += (_,_) =>
            {
                install.Enabled = false;
                try
                {
                    if (!Path.IsPathFullyQualified(folder.Text)) throw new IOException("Укажите полный путь.");
                    string target = Path.Combine(Path.GetFullPath(folder.Text), Deployment.Client);
                    if (registered == null && File.Exists(target)) throw new IOException("В папке уже есть EXE. Выберите свободную папку.");
                    if (registered != null && EventWaitHandle.TryOpenExisting(@"Local\keenetic-client.show-window",out var active))
                    {
                        active.Dispose();
                        throw new IOException("Сначала закройте клиент через меню трея и повторите установку.");
                    }
                    var warning = Deployment.Install(target,Payload,true,false);
                    Finish(target, warning, registered == null && shortcut.Checked);
                    form.Close();
                }
                catch(Exception ex) { MessageBox.Show(form,ex.Message,"Установка"); install.Enabled = true; }
            };
            form.AcceptButton = install;
            Application.Run(form);
        }
        catch (Exception e) { MessageBox.Show(e.Message, "Установка keenetic-client"); }
    }

    private static void Finish(string path, string warning, bool desktop = false)
    {
        if (warning.Length != 0) MessageBox.Show(warning, "Автозапуск");
        using var key = Registry.CurrentUser.CreateSubKey(Deployment.Registration);
        key.SetValue("DisplayName","keenetic-client");
        key.SetValue("DisplayVersion",Deployment.Version.Revision > 0 ? Deployment.Version.ToString() : Deployment.Version.ToString(3));
        key.SetValue("InstallLocation",Path.GetDirectoryName(path)!);
        key.SetValue("DisplayIcon",path + ",0");
        key.SetValue("UninstallString",$"\"{path}\" --uninstall");
        key.SetValue("NoModify",1);
        key.SetValue("NoRepair",1);
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        foreach (var place in new[]{Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory})
        {
            var link = Path.Combine(Environment.GetFolderPath(place),"keenetic-client.lnk");
            if (place == Environment.SpecialFolder.DesktopDirectory && !desktop && !File.Exists(link)) continue;
            dynamic shortcut = shell.CreateShortcut(link);
            shortcut.TargetPath = path;
            shortcut.WorkingDirectory = Path.GetDirectoryName(path);
            shortcut.IconLocation = path + ",0";
            shortcut.Save();
        }
    }
}
