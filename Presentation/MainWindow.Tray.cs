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
        trayMenu = new Forms.ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true };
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
        trayMenu.Items.Add(primary?.Name ?? "Основное устройство не выбрано").Enabled = false;
        if (primary != null)
        {
            foreach (var policy in policies)
            {
                var item = new Forms.ToolStripMenuItem(policy.Name.Replace("&", "&&")) {
                    Checked = policy.Id == primary.PolicyId,
                    Enabled = !busy && IsEnabled && primary.Registered && policy.Id != primary.PolicyId && !Overlay.IsVisible
                };
                item.Click += async (_, _) =>
                {
                    if (busy || !IsEnabled || Primary?.Mac != primary.Mac) return;
                    var message = await ChangePolicy(primary, policy);
                    if (needsLogin) message += " Войдите в Keenetic.";
                    Notify(message);
                };
                trayMenu.Items.Add(item);
            }
        }
        else if (needsLogin) trayMenu.Items.Add("Требуется вход в Keenetic").Enabled = false;
        trayMenu.Items.Add(new Forms.ToolStripSeparator());
        trayMenu.Items.Add("Сменить основной клиент…", null, (_, _) =>
        {
            RestoreWindow();
            Navigate(ProfileTab, new RoutedEventArgs());
            ChoosePrimary();
        }).Enabled = !busy && IsEnabled && selected == null && devices.Count > 0;
        trayMenu.Items.Add("Открыть окно", null, (_, _) => RestoreWindow());
        trayMenu.Items.Add("Закрыть приложение", null, (_, _) =>
        {
            if (busy || !IsEnabled) return;
            exitRequested = true;
            Close();
        }).Enabled = !busy && IsEnabled;
    }

    private void RestoreWindow()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void Notify(string message) =>
        tray.ShowBalloonTip(4000, "keenetic-client", message, Forms.ToolTipIcon.Info);

    private void CloseToTray(object? sender, CancelEventArgs e)
    {
        if (LoggedOut || exitRequested) return;
        e.Cancel = true;
        if (applyingPolicy) return;
        Hide();
        if (!hintShown)
        {
            hintShown = true;
            Notify("Окно скрыто. Дважды щёлкните по значку keenetic-client, чтобы открыть его.");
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
