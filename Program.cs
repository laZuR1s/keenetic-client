using System.IO;
using System.Net;
using System.Windows;

namespace KeeneticClients;

internal static partial class Program
{
    private static partial void ShowClients(Application app, Uri router, CookieContainer cookies, bool retrySavedLoginOnUnauthorized);
    private static partial void ShowLogin(Application app, string? initial, LoginProfile? saved);

    [STAThread]
    public static void Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("Presentation/Inputs.xaml", UriKind.Relative) });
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
        app.Startup += (_, _) =>
        {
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
        app.Run();
    }

    private static partial void ShowClients(Application app, Uri router, CookieContainer cookies, bool retrySavedLoginOnUnauthorized)
    {
        var main = new MainWindow(router, cookies, retrySavedLoginOnUnauthorized);
        app.MainWindow = main;
        main.Closed += (_, _) =>
        {
            if (main.LoggedOut)
                app.Dispatcher.BeginInvoke(new Action(() => ShowLogin(app, router.AbsoluteUri, null)));
            else
                app.Shutdown();
        };
        main.Show();
    }

    private static partial void ShowLogin(Application app, string? initial, LoginProfile? saved)
    {
        var login = new LoginWindow(initial, saved);
        if (login.ShowDialog() == true)
            ShowClients(app, login.Router!, login.Cookies, false);
        else
            app.Shutdown();
    }
}