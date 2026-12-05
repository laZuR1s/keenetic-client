using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace KeeneticClients;

public partial class MainWindow : Window
{
    private readonly Uri router;
    private readonly CookieContainer cookies = new();
    private readonly RouterApi api;
    private List<Policy> policies = [];
    private Device? selected;
    private bool needsLogin, busy;

    public MainWindow(Uri router)
    {
        InitializeComponent();
        this.router = router;
        api = new RouterApi(router, cookies);
        RouterName.Text = router.Authority;
        Loaded += async (_, _) => await Refresh();
        Closed += (_, _) => api.Dispose();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !busy) HideCard(); };
    }

    private async Task Refresh()
    {
        busy = true;
        Action.IsEnabled = Rows.IsEnabled = false;
        try
        {
            Status.Text = "Получаю данные с роутера…";
            policies = await api.Policies();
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
            needsLogin = ex is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized };
            Empty.Text = needsLogin ? "Войдите в Keenetic, чтобы увидеть устройства." : "Не удалось получить клиентов.";
            Status.Text = needsLogin ? "" : ex.Message;
        }
        finally
        {
            busy = false;
            Action.Content = needsLogin ? "Войти в Keenetic" : "Обновить";
            Action.IsEnabled = true;
        }
    }

    private async void ActionClick(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        if (needsLogin && new LoginWindow(router, cookies) { Owner = this }.ShowDialog() != true) return;
        await Refresh();
    }

    private void PickDevice(object sender, SelectionChangedEventArgs e)
    {
        if (busy || Rows.SelectedItem is not Device d) return;
        selected = d;
        DeviceName.Text = d.Name;
        DeviceInfo.Text = string.Join("   ·   ", new[] { d.Status, d.Ip, d.Mac }.Where(s => s.Length > 0));
        Choices.ItemsSource = policies;
        Choices.SelectedItem = policies.Find(x => x.Id == d.PolicyId);
        Choices.IsEnabled = d.Registered;
        CardMessage.Text = d.Registered ? "" : "Для смены политики зарегистрируйте устройство в Keenetic.";
        Overlay.Visibility = Visibility.Visible;
        Action.IsEnabled = Rows.IsEnabled = false;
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
        Action.IsEnabled = Rows.IsEnabled = true;
        Rows.Focus();
    }

    private void CancelClick(object sender, RoutedEventArgs e) => HideCard();

    private async void ApplyClick(object sender, RoutedEventArgs e)
    {
        if (busy || selected is not Device device || Choices.SelectedItem is not Policy policy) return;
        busy = true;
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
        Cancel.IsEnabled = true;
        HideCard();
        await Refresh();
        Status.Text = message + "  " + Status.Text;
    }
}
