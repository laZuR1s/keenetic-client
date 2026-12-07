using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace KeeneticClients;

public partial class MainWindow : Window
{
    private readonly Uri router;
    private RouterApi api;
    private List<Policy> policies = [];
    private Device? selected;
    private bool needsLogin, busy;

    internal bool LoggedOut { get; private set; }
    private bool trySavedLogin;
    private bool applyingPolicy;

    public MainWindow(Uri router, CookieContainer cookies, bool retrySavedLoginOnUnauthorized = false)
    {
        InitializeComponent();
        this.router = router;
        trySavedLogin = retrySavedLoginOnUnauthorized;
        api = new RouterApi(router, cookies);
        RouterName.Text = router.Authority;
        Loaded += async (_, _) => await Refresh();
        Closing += (_, e) => { if (applyingPolicy) e.Cancel = true; };
        Closed += (_, _) => api.Dispose();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && Overlay.IsVisible && !busy) HideCard(); };
    }

    private async Task Refresh()
    {
        busy = true;
        Logout.IsEnabled = Action.IsEnabled = Rows.IsEnabled = false;
        try
        {
            Status.Text = "Получаю данные с роутера…";
            try { policies = await api.Policies(); }
            catch (HttpRequestException ex) when (trySavedLogin && ex.StatusCode == HttpStatusCode.Unauthorized)
            {
                trySavedLogin = false;
                var saved = LoginProfile.Load();
                if (saved?.Router != router) throw;
                var freshCookies = new CookieContainer();
                api.Dispose();
                api = new RouterApi(router, freshCookies);
                needsLogin = true;
                await api.SignIn(saved.Login, saved.Password);
                needsLogin = false;
                SessionCache.Save(router, freshCookies);
                policies = await api.Policies();
            }
            trySavedLogin = false;
            var devices = await api.Devices(policies);
            Rows.ItemsSource = devices;
            Empty.Text = devices.Count == 0 ? "Роутер вернул пустой список клиентов." : "";
            Status.Text = $"В сети: {devices.Count(d => d.Active)}   ·   Всего: {devices.Count}";
            needsLogin = false;
            Rows.IsEnabled = true;
        }
        catch (Exception ex)
        {
            Rows.ItemsSource = null;
            needsLogin = needsLogin || ex is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized };
            Empty.Text = needsLogin ? "Войдите в Keenetic, чтобы увидеть устройства." : "Не удалось получить клиентов.";
            Status.Text = ex.Message;
        }
        finally
        {
            busy = false;
            Action.Content = needsLogin ? "Войти в Keenetic" : "Обновить";
            Logout.IsEnabled = Action.IsEnabled = true;
        }
    }

    private async void ActionClick(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        if (needsLogin)
        {
            var login = new LoginWindow(router.AbsoluteUri, LoginProfile.Load(), router) { Owner = this };
            if (login.ShowDialog() != true) return;
            api.Dispose();
            api = new RouterApi(router, login.Cookies);
            needsLogin = false;
        }
        await Refresh();
    }

    private void LogoutClick(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        try
        {
            LoginProfile.Forget();
            LoggedOut = true;
            Close();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            Status.Text = $"Не удалось полностью очистить сохранённый вход. {ex.Message}";
        }
    }

    private void PickDevice(object sender, SelectionChangedEventArgs e)
    {
        if (busy || Rows.SelectedItem is not Device d) return;
        selected = d;
        DeviceName.Text = d.Name;
        DeviceInfo.Text = string.Join("   ·   ", new[] { d.Active ? "В сети" : "Не в сети", d.Ip, d.Mac }.Where(s => s.Length > 0));
        Choices.ItemsSource = policies;
        Choices.SelectedItem = policies.Find(x => x.Id == d.PolicyId);
        Choices.IsEnabled = d.Registered;
        CardMessage.Text = d.Registered ? "" : "Для смены политики зарегистрируйте устройство в Keenetic.";
        Overlay.Visibility = Visibility.Visible;
        Logout.IsEnabled = Action.IsEnabled = Rows.IsEnabled = false;
        UpdateApply();
        Cancel.Focus();
    }

    private void ChoiceChanged(object sender, SelectionChangedEventArgs e) => UpdateApply();
    private void UpdateApply() => Apply.IsEnabled = !busy && selected?.Registered == true && Choices.SelectedItem is Policy choice && choice.Id != selected.PolicyId;

    private void HideCard()
    {
        Overlay.Visibility = Visibility.Collapsed;
        selected = null;
        Rows.SelectedItem = null;
        Logout.IsEnabled = Action.IsEnabled = Rows.IsEnabled = true;
        Rows.Focus();
    }

    private void CancelClick(object sender, RoutedEventArgs e) => HideCard();

    private async void ApplyClick(object sender, RoutedEventArgs e)
    {
        if (busy || selected is not Device device || Choices.SelectedItem is not Policy policy) return;
        busy = true;
        applyingPolicy = true;
        Apply.IsEnabled = Cancel.IsEnabled = Choices.IsEnabled = false;
        CardMessage.Text = "Сохраняю политику…";
        string message;
        try
        {
            await api.Apply(device, policy, policies);
            message = $"{device.Name} — {policy.Name}. Изменение сохранено.";
        }
        catch (Exception ex) { message = $"Проверьте состояние устройства. {ex.Message}"; }
        busy = false;
        applyingPolicy = false;
        Cancel.IsEnabled = true;
        HideCard();
        await Refresh();
        Status.Text = message + "  " + Status.Text;
    }
}
