using System.IO;
using System.Net;
using System.Windows;

namespace KeeneticClients;

// Точка входа клиента. У установщика свой Main в Setup/Program.cs.
// Обычный запуск → SingleInstance → app.Startup → окно входа или список клиентов.
internal static partial class Program
{
    private static partial void ShowClients(Application app, Uri router, CookieContainer cookies, bool retrySavedLoginOnUnauthorized);
    private static partial void ShowLogin(Application app, string? initial, LoginProfile? saved);

    private static bool startHidden;

    [STAThread]
    public static void Main(string[] args)
    {
        // Замена EXE и удаление работают отдельным процессом до проверки единственного экземпляра.
        Ui.SetCulture(Ui.English);
        if (Maintenance.Handle(args)) return;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Glass.Initialize();
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("Presentation/Inputs.xaml", UriKind.Relative) });
        bool automatic = args.Contains("--startup");
        app.Startup += (_, _) =>
        {
            app.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                Deployment.Acknowledge(args);
                UpdateWindow.CheckAtStartup();
                _ = Task.Run(async () => { await Task.Delay(5000); try { Deployment.Cleanup(); } catch (IOException) { } });
            }));
            // LoginProfile хранит данные для входа, SessionCache — cookies конкретного роутера.
            // При истёкшей сессии повторным входом занимается RouterApi.
            var profile = LoginProfile.Load();
            startHidden = (automatic || args.Any(a => a.StartsWith("--installed="))) && args.Contains("--tray") && profile != null;
            string? address = args.FirstOrDefault(arg => !arg.StartsWith("--")) ?? profile?.Router.AbsoluteUri;
            if (address == null)
            {
                var path = Path.Combine(AppContext.BaseDirectory, ".env");
                try
                {
                    if (File.Exists(path))
                        address = File.ReadLines(path).Select(line => line.Split('=', 2))
                            .Where(pair => pair.Length == 2 && pair[0].Trim() == "KEENETIC_URL")
                            .Select(pair => pair[1].Trim().Trim('"')).LastOrDefault();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { address = null; }
            }
            if (profile != null && LoginWindow.ParseAddress(address ?? "") == profile.Router)
            {
                var cookies = new CookieContainer();
                SessionCache.Restore(profile.Router, cookies);
                ShowClients(app, profile.Router, cookies, true);
            }
            else
                ShowLogin(app, address, profile);
            profile = null;
        };
        SingleInstance.Run(app, automatic);
    }

    private static partial void ShowClients(Application app, Uri router, CookieContainer cookies, bool retrySavedLoginOnUnauthorized)
    {
        var main = new MainWindow(router, cookies, retrySavedLoginOnUnauthorized);
        app.MainWindow = main;
        WindowAppearance.Restore(main);
        main.Closed += (_, _) =>
        {
            if (main.LoggedOut)
                app.Dispatcher.BeginInvoke(new Action(() => ShowLogin(app, router.AbsoluteUri, null)));
            else
                app.Shutdown();
        };
        if (startHidden) main.StartInTray();
        else main.Show();
        startHidden = false;
    }

    private static partial void ShowLogin(Application app, string? initial, LoginProfile? saved)
    {
        var login = new LoginWindow(initial, saved);
        app.MainWindow = login;
        WindowAppearance.Restore(login);
        if (login.ShowDialog() == true)
            ShowClients(app, login.Router!, login.Cookies, false);
        else
            app.Shutdown();
    }
}
