using System.Windows;

namespace KeeneticClients;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var app = new Application();
        if (!Uri.TryCreate(args.FirstOrDefault() ?? "http://192.168.1.1", UriKind.Absolute, out var url)
            || (url.Scheme != "http" && url.Scheme != "https") || url.UserInfo.Length > 0)
        {
            MessageBox.Show("Укажите HTTP- или HTTPS-адрес роутера.", "Клиенты Keenetic");
            return;
        }
        app.Run(new MainWindow(new Uri(url.GetLeftPart(UriPartial.Authority))));
    }
}
