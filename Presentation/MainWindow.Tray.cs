using System.ComponentModel;
using System.Drawing;
using System.Windows;
using Forms = System.Windows.Forms;

namespace KeeneticClients;

public partial class MainWindow
{
    private Forms.NotifyIcon tray = null!;
    private TrayMenu? activeTrayMenu;
    private Icon trayImage = null!;
    private bool exitRequested;
    private static bool hintShown;

    private void InitializeTray()
    {
        var resource = Application.GetResourceStream(new Uri("/keenetic-client;component/Assets/keenetic-client.ico", UriKind.Relative));
        using var stream = resource.Stream;
        using var image = new Icon(stream, 32, 32);
        trayImage = (Icon)image.Clone();
        tray = new Forms.NotifyIcon { Icon = trayImage, Text = "keenetic-client", Visible = true };
        tray.MouseUp += (_, e) =>
        {
            if (e.Button != Forms.MouseButtons.Right || activeTrayMenu?.IsOpen == true) return;
            // Закрытое меню вне дерева окна может сохранить старые кисти Glass.
            var trayMenu = new TrayMenu();
            activeTrayMenu = trayMenu;
            trayMenu.Closed += (_, _) =>
            {
                if (activeTrayMenu == trayMenu) activeTrayMenu = null;
            };
            PopulateTray(trayMenu);
            trayMenu.IsOpen = true;
        };
        tray.DoubleClick += (_, _) => RestoreWindow();
        Closing += CloseToTray;
    }

    private void PopulateTray(TrayMenu trayMenu)
    {
        var primary = Primary;
        trayMenu.Add(Ui.T("Показать keenetic-client", "Show keenetic-client"), (_, _) => RestoreWindow());
        if (ModalOpen) return;
        trayMenu.Add(Ui.T("Закрыть keenetic-client", "Exit keenetic-client"), (_, _) =>
        {
            if (applyingPolicy || !IsEnabled) return;
            exitRequested = true;
            Close();
        }).IsEnabled = !applyingPolicy && IsEnabled;
        trayMenu.Add(Ui.T("Сменить основной клиент…", "Change primary device…"), (_, _) =>
        {
            RestoreWindow();
            Navigate(ProfileTab, new RoutedEventArgs());
            ChoosePrimary();
        }).IsEnabled = !busy && IsEnabled && selected == null && devices.Count > 0;
        trayMenu.Items.Add(new System.Windows.Controls.Separator());
        if (CheckButton.Tag is Release update)
        {
            trayMenu.Add((Ui.English ? $"Update to {UpdateCheck.Format(update.Version)}…" : $"Обновить до {UpdateCheck.Format(update.Version)}…"), (_, _) =>
            {
                WasInTray = !IsVisible;
                RestoreWindow();
                try { UpdateWindow.Offer(this, update); }
                finally { WasInTray = false; }
            }).IsEnabled = IsEnabled && !busy && selected == null && !ModalOpen;
        }
        var label = primary?.Name ?? (needsLogin ? Ui.T("Требуется вход в Keenetic", "Sign in to Keenetic") : Ui.T("Устройство не выбрано", "No device selected"));
        trayMenu.Add(Ui.T("Политики доступа · ", "Access policies · ") + label).IsEnabled = false;
        if (needsLogin)
        {
            trayMenu.Add(Ui.T("Войти в Keenetic…", "Sign in to Keenetic…"), (_, _) =>
            {
                RestoreWindow();
                ActionClick(this, new RoutedEventArgs());
            }).IsEnabled = !busy && IsEnabled;
        }
        if (primary != null)
        {
            foreach (var policy in policies)
            {
                var item = trayMenu.Add(policy.Name, async (_, _) =>
                {
                    if (busy || !IsEnabled || ModalOpen || Primary?.Mac != primary.Mac) return;
                    var message = await ChangePolicy(primary, policy);
                    Notify(message);
                });
                item.IsChecked = policy.Id == primary.PolicyId;
                item.IsEnabled = !busy && IsEnabled && primary.Registered && !item.IsChecked && selected == null;
            }
        }
    }

    internal void AnnounceUpdate(Release release)
    {
        ShowUpdate(release);
        Notify((Ui.English ? $"Version {UpdateCheck.Format(release.Version)} is available. Open the update in the tray menu." : $"Доступна версия {UpdateCheck.Format(release.Version)}. Откройте обновление в меню трея."));
    }

    internal void ExitForUpgrade()
    {
        if (busy || applyingPolicy || !IsEnabled || ModalOpen || LoggedOut) return;
        exitRequested = true;
        Close();
    }

    private void RestoreWindow()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        RefreshIfStale();
    }

    private void Notify(string message) =>
        tray.ShowBalloonTip(4000, "keenetic-client", message, Forms.ToolTipIcon.Info);

    private void CloseToTray(object? sender, CancelEventArgs e)
    {
        if (LoggedOut || exitRequested || UpdateWindow.Restarting || ModalOpen) return;
        e.Cancel = applyingPolicy || closeToTray;
        if (applyingPolicy || !closeToTray) return;
        Hide();
        if (!hintShown)
        {
            hintShown = true;
            Notify(Ui.T("Окно скрыто. Дважды щёлкните по значку keenetic-client, чтобы открыть его.", "Window hidden. Double-click the tray icon to reopen keenetic-client."));
        }
    }

    private void DisposeTray()
    {
        tray.Visible = false;
        tray.Dispose();
        if (activeTrayMenu != null) activeTrayMenu.IsOpen = false;
        trayImage.Dispose();
    }
}
