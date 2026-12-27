using System.ComponentModel;
using System.Drawing;
using System.Windows;
using Forms = System.Windows.Forms;

namespace KeeneticClients;

public partial class MainWindow
{
    private Forms.NotifyIcon tray = null!;
    private Forms.ContextMenuStrip trayMenu = null!;
    private Icon trayImage = null!;
    private bool exitRequested;
    private static bool hintShown;

    private void InitializeTray()
    {
        var resource = Application.GetResourceStream(new Uri("/keenetic-client;component/Assets/keenetic-client.ico", UriKind.Relative));
        using var stream = resource.Stream;
        using var image = new Icon(stream, 32, 32);
        trayImage = (Icon)image.Clone();
        trayMenu = new TrayMenu();
        trayMenu.Opening += (_, _) => PopulateTray();
        PopulateTray();
        tray = new Forms.NotifyIcon { Icon = trayImage, Text = "keenetic-client", ContextMenuStrip = trayMenu, Visible = true };
        tray.DoubleClick += (_, _) => RestoreWindow();
        Closing += CloseToTray;
    }

    private void PopulateTray()
    {
        while (trayMenu.Items.Count > 0) trayMenu.Items[0].Dispose();
        var primary = Primary;
        if (ModalOpen) { trayMenu.Items.Add(Ui.T("Показать keenetic-client", "Show keenetic-client"), null, (_, _) => RestoreWindow()); return; }
        trayMenu.Items.Add(Ui.T("Показать keenetic-client", "Show keenetic-client"), null, (_, _) => RestoreWindow());
        trayMenu.Items.Add(Ui.T("Закрыть keenetic-client", "Exit keenetic-client"), null, (_, _) =>
        {
            if (applyingPolicy || !IsEnabled) return;
            exitRequested = true;
            Close();
        }).Enabled = !applyingPolicy && IsEnabled;
        trayMenu.Items.Add(Ui.T("Сменить основной клиент…", "Change primary device…"), null, (_, _) =>
        {
            RestoreWindow();
            Navigate(ProfileTab, new RoutedEventArgs());
            ChoosePrimary();
        }).Enabled = !busy && IsEnabled && selected == null && devices.Count > 0;
        trayMenu.Items.Add(new Forms.ToolStripSeparator());
        if (CheckButton.Tag is Release update)
        {
            trayMenu.Items.Add((Ui.English ? $"Update to {UpdateCheck.Format(update.Version)}…" : $"Обновить до {UpdateCheck.Format(update.Version)}…"), null, (_, _) =>
            {
                WasInTray = !IsVisible;
                RestoreWindow();
                try { UpdateWindow.Offer(this, update); }
                finally { WasInTray = false; }
            }).Enabled = IsEnabled && !busy && selected == null && !ModalOpen;
        }
        var label = primary?.Name ?? (needsLogin ? Ui.T("Требуется вход в Keenetic", "Sign in to Keenetic") : Ui.T("Устройство не выбрано", "No device selected"));
        trayMenu.Items.Add(Ui.T("Политики доступа · ", "Access policies · ") + label.Replace("&", "&&")).Enabled = false;
        if (needsLogin)
        {
            trayMenu.Items.Add(Ui.T("Войти в Keenetic…", "Sign in to Keenetic…"), null, (_, _) =>
            {
                RestoreWindow();
                ActionClick(this, new RoutedEventArgs());
            }).Enabled = !busy && IsEnabled;
        }
        if (primary != null)
        {
            foreach (var policy in policies)
            {
                var item = new Forms.ToolStripMenuItem(policy.Name.Replace("&", "&&")) {
                    Checked = policy.Id == primary.PolicyId,
                    Enabled = !busy && IsEnabled && primary.Registered && policy.Id != primary.PolicyId && selected == null
                };
                item.Click += async (_, _) =>
                {
                    if (busy || !IsEnabled || Primary?.Mac != primary.Mac) return;
                    var message = await ChangePolicy(primary, policy);
                    Notify(message);
                };
                trayMenu.Items.Add(item);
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
        trayMenu.Dispose();
        trayImage.Dispose();
    }
}
