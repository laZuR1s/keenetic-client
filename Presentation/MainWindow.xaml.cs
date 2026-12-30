using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace KeeneticClients;

// Карта главного окна. Разметка лежит в MainWindow.xaml, обработчики разделены по файлам.
// Здесь — список клиентов, профиль, выбор политики и общие диалоги.
// MainWindow.Traffic — график, .Tray — меню трея, .Settings — настройки, .Tunnels — мастер импорта.
public partial class MainWindow : Window
{
    private readonly Uri router;
    private RouterApi api;
    private List<Policy> policies = [];
    private List<Device> devices = [];
    private string? primaryMac;
    private Device? Primary => devices.Find(d => string.Equals(d.Mac, primaryMac, StringComparison.OrdinalIgnoreCase));
    private Device? selected;
    private bool needsLogin, busy;

    internal bool LoggedOut { get; private set; }
    private bool trySavedLogin;
    private bool applyingPolicy;
    private bool stateFresh;

    public MainWindow(Uri router, CookieContainer cookies, bool retrySavedLoginOnUnauthorized = false)
    {
        InitializeComponent();
        WindowAppearance.SetDarkCaption(this);
        Activated += (_,_) => { Wizard?.RestoreFocus(); RefreshIfStale(); };
        StateChanged += (_,_) => RefreshIfStale();
        this.router = router;
        try { primaryMac = PrimaryDevice.Read(router); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        { MessageBox.Show(ex.Message, Ui.T("Основное устройство", "Primary device")); }
        Navigate(ClientsTab, new RoutedEventArgs());
        trySavedLogin = retrySavedLoginOnUnauthorized;
        api = Connect(cookies);
        RouterName.Text = router.Authority;
        LoadSettings();
        InitializeAppearance();
        Loaded += InitialRefresh;
        InitializeTray();
        InitializeTraffic();
        Closed += (_, _) => { lifetime.Cancel(); DisposeTray(); api.Dispose(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && ModalOpen && !Choices.IsDropDownOpen)
            {
                e.Handled = true;
                Dismiss();
            }
        };
        Closing += (_,e) =>
        {
            if (UpdateWindow.Restarting) return;
            if (ModalOpen) { e.Cancel = true; Dismiss(); }
        };
    }

    private readonly CancellationTokenSource lifetime = new();
    private long updated = -60000;
    private bool retryPending;
    private bool refreshing;
    private RouterApi Connect(CookieContainer cookies)
    {
        var client = new RouterApi(router,cookies);
        client.Recovering += active =>
        {
            if (lifetime.IsCancellationRequested || client != api) return;
            if (active) Status.Text = Ui.T("Обновляю данные…", "Refreshing…");
            else if (Status.Text == Ui.T("Обновляю данные…", "Refreshing…")) Status.Text = "";
        };
        return client;
    }

    // Сюда сходятся активация окна, возврат из трея и открытие профиля.
    // Защита от параллельной загрузки находится в самом Refresh.
    private void RefreshIfStale()
    {
        if (!IsLoaded || !IsVisible || WindowState == WindowState.Minimized || busy || needsLogin ||
            ModalOpen || lifetime.IsCancellationRequested || Environment.TickCount64 - updated < 30000) return;
        _ = Refresh();
    }

    private async Task RetryRead()
    {
        if (retryPending) return;
        retryPending = true;
        try { await Task.Delay(15000,lifetime.Token); }
        catch (OperationCanceledException) { return; }
        finally { retryPending = false; }
        if (!stateFresh && !busy && !needsLogin && !ModalOpen && !LoggedOut) await Refresh();
    }

    private async void InitialRefresh(object sender, RoutedEventArgs e)
    {
        Loaded -= InitialRefresh;
        await Refresh();
    }

    internal void StartInTray()
    {
        Loaded -= InitialRefresh;
        _ = Refresh();
    }

    private async Task Refresh()
    {
        if (refreshing || lifetime.IsCancellationRequested) return;
        bool afterSignIn = !trySavedLogin && !applyingPolicy;
        refreshing = true;
        busy = true;
        Logout.IsEnabled = Action.IsEnabled = Rows.IsEnabled = false;
        try
        {
            Status.Text = Ui.T("Получаю данные с роутера…", "Loading router data…");
            if (!applyingPolicy) api.BeginAction(trySavedLogin && !LoggedOut);
            trySavedLogin = true;
            (policies, devices) = await api.ReadState();
            if (lifetime.IsCancellationRequested) return;
            updated = Environment.TickCount64;
            stateFresh = true;
            Rows.ItemsSource = devices;
            Empty.Text = devices.Count == 0 ? Ui.T("Роутер вернул пустой список клиентов.", "The router returned an empty client list.") : "";
            CountLabel.Text = (Ui.English ? $"Online: {devices.Count(d => d.Active)}   ·   Total: {devices.Count}" : $"В сети: {devices.Count(d => d.Active)}   ·   Всего: {devices.Count}");
            Status.Text = "";
            needsLogin = false;
            Rows.IsEnabled = true;
        }
        catch (Exception ex)
        {
            if (lifetime.IsCancellationRequested) return;
            stateFresh = false;
            CountLabel.Text = "";
            if (ex is not LoginException && ex is (OperationCanceledException or HttpRequestException { StatusCode: null })) _ = RetryRead();
            needsLogin = Unauthorized(ex);
            if (needsLogin)
            {
                devices = [];
                Rows.ItemsSource = null;
            }
            Rows.IsEnabled = devices.Count > 0;
            Empty.Text = devices.Count > 0 ? "" : needsLogin ? Ui.T("Войдите в Keenetic, чтобы увидеть устройства.", "Sign in to Keenetic to see your devices.") : Ui.T("Не удалось получить клиентов.", "Could not load clients.");
            Status.Text = afterSignIn && ex is not HttpRequestException { StatusCode: HttpStatusCode.Forbidden }
                ? new LoginException(LoginError.Data).Message : Explain(ex);
        }
        finally
        {
            refreshing = false;
            busy = false;
            UpdateProfile();
            Action.Content = needsLogin ? Ui.T("Войти в Keenetic", "Sign in to Keenetic") : Ui.T("Обновить", "Refresh");
            Logout.IsEnabled = Action.IsEnabled = true;
        }
    }

    private async void ActionClick(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        if (needsLogin)
        {
            var login = new LoginWindow(router.AbsoluteUri, LoginProfile.Load(), router) { Owner = this };
            if (WindowAppearance.Modal(this,login) != true) return;
            api.Dispose();
            generation++;
            loadingTraffic = false;
            poll.Stop();
            api = Connect(login.Cookies);
            trySavedLogin = false;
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
            Status.Text = (Ui.English ? $"Could not remove all saved credentials. {ex.Message}" : $"Не удалось полностью очистить сохранённый вход. {ex.Message}");
        }
    }

    private void PickDevice(object sender, SelectionChangedEventArgs e)
    {
        if (busy || Rows.SelectedItem is not Device d) return;
        selected = d;
        BlockPage();
        Navigation.IsEnabled = false;
        DeviceName.Text = d.Name;
        DeviceInfo.Text = string.Join("   ·   ", new[] { d.Active ? Ui.T("В сети", "Online") : Ui.T("Не в сети", "Offline"), d.Ip, d.Mac }.Where(s => s.Length > 0));
        Choices.ItemsSource = policies;
        Choices.SelectedItem = policies.Find(x => x.Id == d.PolicyId);
        Choices.IsEnabled = d.Registered;
        CardMessage.Text = d.Registered ? "" : Ui.T("Для смены политики зарегистрируйте устройство в Keenetic.", "Register this device in Keenetic to change its policy.");
        Overlay.Visibility = Visibility.Visible;
        Logout.IsEnabled = Action.IsEnabled = Rows.IsEnabled = false;
        UpdateApply();
        Cancel.Focus();
    }

    private void NavigationKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is not RadioButton current) return;
        var tabs = Navigation.Children;
        int index = tabs.IndexOf(current);
        int next = e.Key switch
        {
            Key.Left or Key.Up => (index + tabs.Count - 1) % tabs.Count,
            Key.Right or Key.Down => (index + 1) % tabs.Count,
            Key.Enter => index,
            _ => -1
        };
        if (next < 0) return;
        e.Handled = true;
        tabs[next].Focus();
        Navigate(tabs[next], e);
    }

    private void Navigate(object sender, RoutedEventArgs e)
    {
        foreach (var (tab, page) in new (RadioButton, FrameworkElement)[] {
            (ClientsTab, ClientsPage), (ProfileTab, ProfilePage), (SettingsTab, SettingsPage) })
        {
            page.Visibility = tab == sender ? Visibility.Visible : Visibility.Collapsed;
            tab.IsChecked = tab == sender;
        }
        AboutPage.Visibility = Visibility.Collapsed;

        if (sender == ProfileTab) RefreshIfStale();
        UpdateProfile();
    }

    private void ToggleFuture(object sender, RoutedEventArgs e)
    {
        bool expand = FutureActions.Visibility != Visibility.Visible;
        FutureActions.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        FutureToggle.Content = (expand ? "⌄" : "›") + Ui.T("  В будущих версиях", "  Coming soon");
    }

    private void OpenAbout(object sender, RoutedEventArgs e)
    {
        SettingsPage.Visibility = Visibility.Collapsed;
        AboutPage.Visibility = Visibility.Visible;

        AboutIcon.Source ??= LargestIcon();
        AppVersion.Text = (Ui.English ? $"Version {UpdateCheck.Format(UpdateCheck.Current)}" : $"Версия {UpdateCheck.Format(UpdateCheck.Current)}");
    }

    private void BackToSettings(object sender, RoutedEventArgs e) => Navigate(SettingsTab, e);

    private void OpenLink(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string url }) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception ex) { Status.Text = ex.Message; }
    }

    private void UpdateProfile()
    {
        var primary = Primary;
        TrackPrimary();
        PrimaryName.Text = primary?.Name ?? (primaryMac == null ? Ui.T("Выберите основное устройство", "Select a primary device") : Ui.T("Основное устройство недоступно", "Primary device unavailable"));
        PrimaryInfo.Text = primary == null ? "" : $"{(primary.Active ? Ui.T("В сети", "Online") : Ui.T("Не в сети", "Offline"))}   ·   {primary.PolicyName}";
        ProfilePolicies.Children.Clear();
        if (primary == null) return;
        foreach (var policy in policies)
        {
            var option = new RadioButton { Content = policy.Name, IsChecked = policy.Id == primary.PolicyId,
                Style = (Style)FindResource("PolicyOption"), Margin = new Thickness(0,4,8,4),
                IsEnabled = primary.Registered && !busy };
            option.Click += async (_, _) =>
            {
                if (busy || policy.Id == primary.PolicyId) return;
                await ChangePolicy(primary, policy);
            };
            ProfilePolicies.Children.Add(option);
        }
    }

    private void ChoosePrimaryClick(object sender, RoutedEventArgs e) => ChoosePrimary();
    private void ChoosePrimary()
    {
        if (busy) return;
        var picker = new DevicePicker(devices, Primary);
        picker.Accepted += device => { CloseLayer(); SetPrimary(device); };
        ShowLayer(picker);
    }

    private void SetPrimary(Device device)
    {
        try
        {
            PrimaryDevice.Save(router, device.Mac);
            primaryMac = device.Mac;
            UpdateProfile();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        { Status.Text = (Ui.English ? $"Could not save selection. {ex.Message}" : $"Не удалось сохранить выбор. {ex.Message}"); }
    }

    private void MakePrimaryClick(object sender, RoutedEventArgs e)
    {
        if (busy || selected == null) return;
        SetPrimary(selected);
        HideCard();
        Navigate(ProfileTab, e);
    }

    private void ChoiceChanged(object sender, SelectionChangedEventArgs e) => UpdateApply();
    private void UpdateApply() => Apply.IsEnabled = !busy && selected?.Registered == true && Choices.SelectedItem is Policy choice && choice.Id != selected.PolicyId;

    private IInputElement? previousFocus;
    private TunnelWizard? Wizard => Surface.Child as TunnelWizard;
    private bool ModalOpen => Overlay.Visibility == Visibility.Visible || Layer.Visibility == Visibility.Visible || OwnedWindows.Count > 0;
    internal bool CanUpdate => !busy && !applyingPolicy && !ModalOpen && !LoggedOut;
    internal bool WasInTray { get; private set; }

    // Карточка клиента и мастер открываются поверх страницы. Запоминаем фокус до блокировки элементов.
    private void BlockPage()
    {
        previousFocus = Keyboard.FocusedElement;
        // Размываем только страницу под диалогом, чтобы текст и иконки оставались резкими.
        Body.Effect = Glass.ModalBlur();
        Body.IsEnabled = HeaderActions.IsEnabled = false;
    }

    private void RestorePage()
    {
        Body.Effect = null;
        Body.IsEnabled = HeaderActions.IsEnabled = true;
        if (previousFocus != null) Keyboard.Focus(previousFocus);
        previousFocus = null;
    }

    private void ShowLayer(UIElement view)
    {
        BlockPage();
        Surface.Child = view;
        Layer.Visibility = Visibility.Visible;
        if (view is TunnelWizard wizard) wizard.RestoreFocus();
        else view.Focus();
    }

    private void CloseLayer()
    {
        Layer.Visibility = Visibility.Collapsed;
        Surface.Child = null;
        RestorePage();
        RefreshIfStale();
    }

    private void OnBackdrop(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource != sender) return;
        e.Handled = true;
        Dismiss();
    }

    private void Dismiss()
    {
        if (busy || applyingPolicy || Wizard?.CanLeave() == false) return;
        if (Layer.IsVisible) CloseLayer();
        else if (selected != null)
        {
            if (Apply.IsEnabled && MessageBox.Show(this,Ui.T("Отменить выбор политики?", "Discard the selected policy?"),Title,MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            HideCard();
        }
    }

    private void HideCard()
    {
        Overlay.Visibility = Visibility.Collapsed;
        selected = null;
        Navigation.IsEnabled = true;
        Rows.SelectedItem = null;
        Logout.IsEnabled = Action.IsEnabled = Rows.IsEnabled = true;
        RestorePage();
        Rows.Focus();
    }

    private void CancelClick(object sender, RoutedEventArgs e) => Dismiss();

    private async void ApplyClick(object sender, RoutedEventArgs e)
    {
        if (busy || selected is not Device device || Choices.SelectedItem is not Policy policy) return;
        await ChangePolicy(device, policy);
    }

    private static bool Unauthorized(Exception e) =>
        e.GetBaseException() is LoginException or HttpRequestException { StatusCode: HttpStatusCode.Unauthorized };

    private static string Explain(Exception e)
    {
        var cause = e.GetBaseException();
        var http = e as HttpRequestException ?? e.InnerException as HttpRequestException;
        var detail = http?.StatusCode switch
        {
            _ when cause is LoginException => cause.Message,
            HttpStatusCode.Unauthorized => Ui.T("Требуется вход в Keenetic. Проверьте логин и пароль.", "Sign in to Keenetic. Check your username and password."),
            HttpStatusCode.Forbidden => Ui.T("Недостаточно прав на роутере.", "Insufficient router permissions."),
            _ when e is OperationCanceledException || e.InnerException is OperationCanceledException => Ui.T("Истекло время ожидания. Повторите попытку.", "Request timed out. Try again."),
            _ when http != null => Ui.T("Роутер недоступен. Повторите попытку.", "Router unavailable. Try again."),
            _ => cause.Message
        };
        return e is InvalidOperationException && e.InnerException != null ? $"{e.Message} {detail}" : detail;
    }

    // Общий путь для карточки, профиля и трея. После попытки записи перечитываем состояние роутера.
    private async Task<string> ChangePolicy(Device device, Policy policy)
    {
        busy = true;
        applyingPolicy = true;
        IsEnabled = false;
        Apply.IsEnabled = Cancel.IsEnabled = Choices.IsEnabled = false;
        CardMessage.Text = Ui.T("Сохраняю политику…", "Saving policy…");
        string message;
        bool saved = false;
        try
        {
            api.BeginAction(!LoggedOut);
            await api.Apply(device, policy, policies);
            saved = true;
            message = (Ui.English ? $"{device.Name} — {policy.Name}. Changes saved." : $"{device.Name} — {policy.Name}. Изменение сохранено.");
        }
        catch (Exception ex)
        {
            message = Explain(ex);
            needsLogin = Unauthorized(ex);
        }
        bool loginRequested = needsLogin;
        if (loginRequested) api.BeginAction(false);
        if (selected != null) HideCard();
        await Refresh();
        if (!stateFresh && !needsLogin) message += Ui.T(" Список не обновлён.", " List could not be refreshed.");
        if (saved && stateFresh && devices.Find(d => d.Mac == device.Mac) is { } actual && actual.PolicyId != policy.Id)
            message = (Ui.English ? $"Policy changed again to “{actual.PolicyName}”. Select again." : $"Назначение снова изменилось. Сейчас «{actual.PolicyName}». Повторите выбор.");
        if (needsLogin && !loginRequested) message += Ui.T(" Войдите в Keenetic для обновления списка.", " Sign in to Keenetic to refresh the list.");
        Status.Text = message;
        applyingPolicy = false;
        IsEnabled = true;
        Cancel.IsEnabled = true;
        return message;
    }
}
