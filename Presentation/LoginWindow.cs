using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;

namespace KeeneticClients;

public partial class LoginWindow : Window
{
    private readonly LoginProfile? profile;
    private readonly Uri? fixedRouter;
    private Uri? previousAddress;
    internal Uri? Router { get; private set; }
    internal CookieContainer Cookies { get; private set; } = new();

    internal LoginWindow(string? initialAddress, LoginProfile? profile, Uri? fixedRouter = null)
    {
        InitializeComponent();
        WindowAppearance.SetDarkCaption(this);
        this.profile = profile;
        this.fixedRouter = fixedRouter;
        Address.ItemsSource = new[] { "192.168.0.1", "192.168.1.1", "192.168.2.1", "10.0.1.1" };
        Address.Text = string.IsNullOrWhiteSpace(initialAddress) ? "192.168.1.1" : initialAddress;
        Address.IsEnabled = fixedRouter == null;
        UpdateAccount();
        Address.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((sender, e) =>
        {
            if (e.OriginalSource is TextBox editor) UpdateAccount(editor.Text);
        }));
        Loaded += (_, _) => { if (profile?.Router == previousAddress && profile != null) Submit.Focus(); else Address.Focus(); };
    }

    internal static Uri? ParseAddress(string value)
    {
        var text = value.Trim();
        if (!text.Contains("://")) text = "http://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            || uri.UserInfo.Length != 0 || uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            return null;
        return uri;
    }

    private void UpdateAccount(string? text = null)
    {
        var router = ParseAddress(text ?? Address.Text);
        if (previousAddress == router) return;
        previousAddress = router;
        var account = profile?.Router == router ? profile : null;
        Username.Text = account?.Login ?? "";
        Secret.Password = account?.Password ?? "";
    }

    private async void SignInClick(object sender, RoutedEventArgs e)
    {
        var router = fixedRouter ?? ParseAddress(Address.Text);
        var login = Username.Text.Trim();
        var password = Secret.Password;
        if (router == null) { Status.Text = Ui.T("Введите IP или HTTP(S)-адрес роутера.", "Enter the router IP or HTTP(S) address."); Address.Focus(); return; }
        if (login.Length == 0) login = "admin";
        Submit.IsEnabled = Address.IsEnabled = Username.IsEnabled = Secret.IsEnabled = false;
        Status.Text = Ui.T("Выполняется вход…", "Signing in…");
        try
        {
            var cookies = new CookieContainer();
            using var api = new RouterApi(router, cookies);
            await api.SignIn(login, password);
            if (!IsVisible) return;
            Router = router;
            Cookies = cookies;
            try
            {
                SessionCache.Save(router, cookies);
                new LoginProfile(router, login, password).Save();
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            {
                MessageBox.Show(this, Ui.T("Вход выполнен. Windows не удалось сохранить данные для следующего запуска.", "Signed in. Windows could not save your credentials for next time."), Title);
            }
            DialogResult = true;
        }
        catch (TaskCanceledException) { Status.Text = Ui.T("Роутер не ответил вовремя. Проверьте адрес и подключение.", "Router timed out. Check the address and connection."); }
        catch (HttpRequestException ex) { Status.Text = ex.StatusCode == HttpStatusCode.Forbidden ? Ui.T("У этой учётной записи нет доступа к политикам.", "This account cannot access policies.") : (Ui.English ? $"Could not connect to Keenetic. {ex.Message}" : $"Не удалось подключиться к Keenetic. {ex.Message}"); }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally
        {
            Submit.IsEnabled = Username.IsEnabled = Secret.IsEnabled = true;
            Address.IsEnabled = fixedRouter == null;
        }
    }
}
