using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace KeeneticClients;

internal sealed class LoginWindow : Window
{
    private readonly WebView2 view = new();
    public LoginWindow(Uri router, CookieContainer cookies)
    {
        Title = $"Вход в Keenetic · {router.Authority}";
        Width = 570;
        Height = 650;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new DockPanel();
        var done = new Button { Content = "Я вошёл — открыть клиентов", Padding = new Thickness(12), IsEnabled = false };
        DockPanel.SetDock(done, Dock.Bottom);
        panel.Children.Add(done);
        panel.Children.Add(view);
        Content = panel;
        Loaded += async (_, _) =>
        {
            try
            {
                var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KeeneticClients", "WebView2");
                await view.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(userDataFolder: profile));
                if (!IsVisible) return;
                view.CoreWebView2.Settings.IsPasswordAutosaveEnabled = false;
                view.CoreWebView2.NavigationStarting += (_, e) =>
                    e.Cancel = !Uri.TryCreate(e.Uri, UriKind.Absolute, out var url) || !router.IsBaseOf(url);
                view.CoreWebView2.NewWindowRequested += (_, e) => e.Handled = true;
                view.CoreWebView2.Navigate(router.AbsoluteUri);
                done.IsEnabled = true;
            }
            catch (Exception e) { if (IsVisible) { MessageBox.Show(this, e.Message, Title); Close(); } }
        };
        done.Click += async (_, _) =>
        {
            try
            {
                done.IsEnabled = false;
                foreach (var c in await view.CoreWebView2.CookieManager.GetCookiesAsync(new Uri(router, "/rci/show/ip/hotspot").AbsoluteUri))
                    cookies.Add(router, new Cookie(c.Name, c.Value, c.Path) { Secure = c.IsSecure, HttpOnly = c.IsHttpOnly });
                DialogResult = true;
            }
            catch (Exception e) { MessageBox.Show(this, e.Message, Title); done.IsEnabled = true; }
        };
        Closed += (_, _) => view.Dispose();
    }
}
