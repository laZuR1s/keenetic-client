using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace KeeneticClients;

public partial class MainWindow
{
    private bool closeToTray = true;

    private void LoadSettings()
    {
        if (UpdateWindow.Available is { } update) ShowUpdate(update);
        try
        {
            var settings = StartupSettings.Read();
            if (Deployment.Installed && settings.Enabled && !settings.Matches(Environment.ProcessPath!))
            {
                StartupSettings.SetStartup(true, settings.Hidden);
                settings = StartupSettings.Read();
            }
            AutoStart.IsChecked = settings.Enabled;
            AutoStart.IsEnabled = !settings.Disabled;
            StartMinimized.IsEnabled = settings.Enabled && settings.Matches(Environment.ProcessPath!);
            StartMinimized.IsChecked = settings.Hidden;
            closeToTray = settings.CloseToTray;
            HideOnClose.IsChecked = closeToTray;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            SettingsMessage.Text = Ui.T("Не удалось прочитать настройки Windows.", "Could not read Windows settings.");
            AutoStart.IsEnabled = StartMinimized.IsEnabled = HideOnClose.IsEnabled = false;
        }
    }

    private void SettingsChanged(object sender, RoutedEventArgs e)
    {
        SettingsMessage.Text = "";
        try
        {
            if (sender == HideOnClose)
            {
                StartupSettings.SetCloseToTray(HideOnClose.IsChecked == true);
                closeToTray = HideOnClose.IsChecked == true;
            }
            else
            {
                var enabled = AutoStart.IsChecked == true;
                StartupSettings.SetStartup(enabled, StartMinimized.IsChecked == true);
                LoadSettings();
                if (!enabled) StartMinimized.IsChecked = false;
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            LoadSettings();
            SettingsMessage.Text = Ui.T("Windows не удалось сохранить настройку.", "Windows could not save this setting.");
        }
    }

    internal void ShowUpdate(Release release)
    {
        if (release.Asset == null || release.Digest == null)
        {
            CheckButton.Tag = null;
            UpdateMessage.Text = Ui.T("Сборка Windows x64 недоступна", "Windows x64 build unavailable");
            return;
        }
        CheckButton.Tag = release;
        UpdateMessage.Text = (Ui.English ? $"Version {UpdateCheck.Format(release.Version)}" : $"Версия {UpdateCheck.Format(release.Version)}");
    }

    private async void CheckUpdates(object sender, RoutedEventArgs e)
    {
        if (CheckButton.Tag is Release release)
        {
            UpdateWindow.Offer(this, release, true);
            return;
        }
        CheckButton.IsEnabled = false;
        UpdateMessage.Text = Ui.T("Проверяю…", "Checking…");
        try
        {
            var latest = await UpdateCheck.Check();
            if (latest.Version > UpdateCheck.Current)
            {
                UpdateWindow.Found(latest, true);
            }
            else UpdateMessage.Text = (Ui.English ? $"Version {UpdateCheck.Format(UpdateCheck.Current)} is up to date" : $"Версия {UpdateCheck.Format(UpdateCheck.Current)} актуальна");
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException
            or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            UpdateMessage.Text = Ui.T("GitHub недоступен. Повторите попытку позже.", "GitHub unavailable. Try later.");
        }
        finally { CheckButton.IsEnabled = true; }
    }

    private void LayoutFutureActions(object sender, SizeChangedEventArgs e) => ResizeFutureActions(e.NewSize.Width);

    private void ResizeFutureActions(double width)
    {
        var buttons = FutureActions.Children.OfType<Button>();
        var required = buttons.Max(button =>
        {
            var label = new TextBlock { Text = button.Content.ToString(), FontSize = button.FontSize, FontFamily = button.FontFamily };
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return label.DesiredSize.Width + button.Padding.Left + button.Padding.Right + button.Margin.Left + button.Margin.Right + 4;
        });
        FutureActions.Columns = width >= required * 2 ? 2 : 1;
    }

    private static BitmapFrame LargestIcon()
    {
        using var stream = Application.GetResourceStream(new Uri("/keenetic-client;component/Assets/keenetic-client.ico", UriKind.Relative)).Stream;
        var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        return decoder.Frames.MaxBy(frame => frame.PixelWidth)!;
    }
}
