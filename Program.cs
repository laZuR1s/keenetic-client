using System.IO;
using System.Windows;

namespace KeeneticClients;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var profile = LoginProfile.Load();
        string? address = args.FirstOrDefault() ?? profile?.Router.AbsoluteUri;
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
        void ShowClients(Uri router, System.Net.CookieContainer cookies, bool restore)
        {
            var main = new MainWindow(router, cookies, restore);
            app.MainWindow = main;
            main.Closed += (_, _) =>
            {
                if (main.LoggedOut)
                    app.Dispatcher.BeginInvoke(new Action(() => ShowLogin(router.AbsoluteUri, null)));
                else
                    app.Shutdown();
            };
            main.Show();
        }

        void ShowLogin(string? initial, LoginProfile? saved)
        {
            var login = new LoginWindow(initial, saved);
            if (login.ShowDialog() == true)
                ShowClients(login.Router!, login.Cookies, false);
            else
                app.Shutdown();
        }

        app.Startup += (_, _) =>
        {
            if (profile != null && LoginWindow.ParseAddress(address ?? "") == profile.Router)
            {
                var cookies = new System.Net.CookieContainer();
                SessionCache.Restore(profile.Router, cookies);
                ShowClients(profile.Router, cookies, true);
            }
            else
                ShowLogin(address, profile);
            profile = null;
        };
        app.Run();
    }
}