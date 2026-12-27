using System.Reflection;
using Microsoft.Win32;

namespace KeeneticClients;

internal static class Program
{
    private static Stream Payload() => Assembly.GetExecutingAssembly().GetManifestResourceStream("client.exe")
        ?? throw new IOException(Ui.T("Не найден установочный файл.", "Setup file not found."));

    [STAThread]
    private static void Main(string[] args)
    {
        Ui.SetCulture(Ui.English);
        ApplicationConfiguration.Initialize();
        try
        {
            using var gate = new Mutex(true, @"Local\keenetic-client.setup", out bool first);
            if (!first) throw new IOException(Ui.T("Установка уже запущена.", "Setup is already running."));
            if (args.FirstOrDefault() == "--replace")
            {
                string target = Deployment.InstalledPath ?? throw new IOException(Ui.T("Установка не найдена.", "Installation not found."));
                Finish(target, Deployment.Replace(args,true,Payload));
                return;
            }
            var registered = Deployment.InstalledPath;
            using var key = Registry.CurrentUser.OpenSubKey(Deployment.Registration);
            Version.TryParse(key?.GetValue("DisplayVersion") as string, out var version);
            if (registered != null && File.Exists(registered)) version = Deployment.Inspect(registered);
            if (version > Deployment.Version) throw new IOException(Ui.T("Уже установлена более новая версия.", "A newer version is already installed."));
            var dir = registered == null ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","keenetic-client")
                : Path.GetDirectoryName(registered)!;
            using var form = new Form { Text = Ui.T("Установка keenetic-client", "keenetic-client setup"), Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
                ClientSize = new Size(540,255), StartPosition = FormStartPosition.CenterScreen, MaximizeBox = false,
                FormBorderStyle = FormBorderStyle.FixedDialog, AutoScaleMode = AutoScaleMode.Dpi,
                BackColor = Color.FromArgb(16,16,18), ForeColor = Color.White, Font = new Font("Segoe UI",10) };
            var title = new Label { Text = $"keenetic-client   {Deployment.Version.ToString(3)}", Font = new Font("Segoe UI",18,FontStyle.Bold), AutoSize = true, Left = 22, Top = 18 };
            var subtitle = new Label { Text = registered == null ? Ui.T("Папка установки для текущего пользователя", "Installation folder for this Windows account") : Ui.T("Используется выбранная ранее папка", "Using your previous installation folder"), Left = 25, Top = 74, AutoSize = true };
            var folder = new TextBox { Text = dir, ReadOnly = registered != null, Left = 26, Top = 105, Width = registered == null ? 370 : 485,
                ForeColor = Color.White, BackColor = Color.FromArgb(33,33,36) };
            var browse = new Button { Text = Ui.T("Обзор…", "Browse…"), Left = 405, Top = 101, Width = 106, Height = 34, Visible = registered == null, FlatStyle = FlatStyle.Flat };
            browse.Click += (_,_) =>
            {
                using var picker = new FolderBrowserDialog { InitialDirectory = folder.Text, Description = Ui.T("Папка keenetic-client", "keenetic-client folder") };
                if (picker.ShowDialog(form) == DialogResult.OK) folder.Text = picker.SelectedPath;
            };
            var install = new Button { Text = registered == null ? Ui.T("Установить", "Install") : version == Deployment.Version ? Ui.T("Восстановить", "Repair") : Ui.T("Обновить", "Update"),
                FlatStyle = FlatStyle.Flat, Left = 325, Top = 183, Width = 186, Height = 42, BackColor = Color.FromArgb(35,35,38) };
            var accent = ColorTranslator.FromHtml(Ui.Palette[Ui.Read("Accent",0,Ui.Palette.Length-1)]);
            install.ForeColor = install.FlatAppearance.BorderColor = accent;
            browse.FlatAppearance.BorderColor = Color.FromArgb(95,95,100);
            foreach (var button in new[] { browse,install })
            {
                button.FlatAppearance.MouseOverBackColor = Color.FromArgb(54,54,58);
                button.FlatAppearance.MouseDownBackColor = Color.FromArgb(24,24,26);
            }
            var shortcut = new CheckBox { Text = Ui.T("Ярлык на рабочем столе", "Create a desktop shortcut"), AutoSize = true, Checked = true, Left = 26, Top = 192, Visible = registered == null };
            form.Controls.AddRange([title,subtitle,folder,browse,install,shortcut]);
            install.Click += (_,_) =>
            {
                install.Enabled = false;
                try
                {
                    if (!Path.IsPathFullyQualified(folder.Text)) throw new IOException(Ui.T("Укажите полный путь.", "Enter the full path."));
                    string target = Path.Combine(Path.GetFullPath(folder.Text), Deployment.Client);
                    if (registered == null && File.Exists(target)) throw new IOException(Ui.T("В папке уже есть EXE. Выберите свободную папку.", "An executable already exists here. Choose another folder."));
                    if (registered != null && EventWaitHandle.TryOpenExisting(@"Local\keenetic-client.show-window",out var active))
                    {
                        active.Dispose();
                        throw new IOException(Ui.T("Сначала закройте клиент через меню трея и повторите установку.", "Exit the client from the tray menu and try again."));
                    }
                    var warning = Deployment.Install(target,Payload,true,false);
                    Finish(target, warning, registered == null && shortcut.Checked);
                    form.Close();
                }
                catch(Exception ex) { MessageBox.Show(form,ex.Message,Ui.T("Установка", "Setup")); install.Enabled = true; }
            };
            form.AcceptButton = install;
            Application.Run(form);
        }
        catch (Exception e) { MessageBox.Show(e.Message, Ui.T("Установка keenetic-client", "keenetic-client setup")); }
    }

    private static void Finish(string path, string warning, bool desktop = false)
    {
        if (warning.Length != 0) MessageBox.Show(warning, Ui.T("Автозапуск", "Startup"));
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
