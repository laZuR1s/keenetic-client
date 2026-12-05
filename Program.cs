using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace KeeneticClients;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (!Uri.TryCreate(args.FirstOrDefault() ?? "http://192.168.1.1", UriKind.Absolute, out var router)
            || (router.Scheme != "http" && router.Scheme != "https") || router.UserInfo.Length > 0)
        {
            MessageBox.Show("Укажите HTTP- или HTTPS-адрес роутера без логина и пароля.", "Клиенты Keenetic");
            return;
        }
        Application.Run(new ClientsWindow(new Uri(router, "/devicesList")));
    }
}

internal sealed class ClientsWindow : Form
{
    private readonly WebView2 browser = new() { Dock = DockStyle.Fill };
    private readonly Uri clients;
    private readonly Label status = new() { Dock = DockStyle.Bottom, AutoSize = true };

    public ClientsWindow(Uri clients)
    {
        this.clients = clients;
        Text = $"Клиенты Keenetic — {clients.Authority}";
        Width = 1150;
        Height = 800;
        var home = new Button { Text = "К списку клиентов", AutoSize = true };
        home.Click += (_, _) => browser.CoreWebView2?.Navigate(clients.AbsoluteUri);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        bar.Controls.Add(home);
        Controls.Add(browser);
        Controls.Add(bar);
        Controls.Add(status);
        Shown += InitializeBrowser;
    }

    private async void InitializeBrowser(object? sender, EventArgs args)
    {
        try
        {
            var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "KeeneticClients", "WebView2");
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: profile);
            await browser.EnsureCoreWebView2Async(environment);
            var web = browser.CoreWebView2;
            web.Settings.IsPasswordAutosaveEnabled = false;
            web.NavigationStarting += (_, e) =>
            {
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var target)
                    || target.GetLeftPart(UriPartial.Authority) != clients.GetLeftPart(UriPartial.Authority))
                {
                    e.Cancel = true;
                    status.Text = "Переход на другой адрес остановлен.";
                    return;
                }
                status.Text = "";
            };
            web.NewWindowRequested += (_, e) => e.Handled = true;
            web.NavigationCompleted += (_, e) =>
            {
                if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                    status.Text = $"Не удалось открыть {clients.Authority} ({e.WebErrorStatus}). Проверьте подключение и нажмите «К списку клиентов».";
            };
            web.Navigate(clients.AbsoluteUri);
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, "Ошибка запуска WebView2");
            Close();
        }
    }
}
