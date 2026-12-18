using System.Diagnostics;
using System.IO;
using System.Windows;

namespace KeeneticClients;

public partial class UpdateWindow : Window
{
    private readonly CancellationTokenSource stop = new();
    private Release release;
    private string? file;
    internal static Release? Available { get; private set; }

    internal static async void CheckAtStartup()
    {
        try
        {
            if (!UpdateCheck.FirstLaunch()) return;
            var latest = await UpdateCheck.Latest();
            if (latest.Version <= UpdateCheck.Current || Application.Current == null) return;
            Available = latest;
            if (Application.Current.MainWindow is MainWindow settings)
            {
                settings.ShowUpdate(latest);
                if (settings.SettingsPage.IsVisible) return;
            }
            var windows = Application.Current.Windows.OfType<Window>();
            if (windows.Any(w => w is UpdateWindow)) return;
            var owner = windows.FirstOrDefault(w => w.IsVisible && w.IsEnabled && w.WindowState != WindowState.Minimized && w is MainWindow or LoginWindow);
            if (owner != null) Offer(owner, latest);
            else if (Application.Current.MainWindow is MainWindow main) main.AnnounceUpdate(latest);
        }
        catch (Exception) { /* Automatic checks never block login or manual checks. */ }
    }

    internal static void Offer(Window owner, Release latest)
    {
        new UpdateWindow(latest) { Owner = owner }.ShowDialog();
    }

    internal static void DownloadNow(Window owner, Release latest)
    {
        var dialog = new UpdateWindow(latest) { Owner = owner };
        dialog.Loaded += dialog.DownloadClick;
        dialog.ShowDialog();
    }

    private UpdateWindow(Release latest)
    {
        InitializeComponent();
        WindowAppearance.SetDarkCaption(this);
        release = latest;
        Describe();
        Closed += (_, _) => stop.Cancel();
    }

    private void Describe()
    {
        Versions.Text = $"Версия {UpdateCheck.Format(UpdateCheck.Current)}  →  {UpdateCheck.Format(release.Version)}";
        Message.Text = $"Скачать новую версию?\nWindows x64  ·  {release.Size / 1e6:F1} МБ  ·  Загрузки";
        if (release.Asset == null || release.Digest == null)
        {
            Message.Text = "В релизе нет сборки Windows x64 с контрольной суммой.";
            Download.Content = "Проверить снова";
        }
    }

    private async void DownloadClick(object sender, RoutedEventArgs e)
    {
        Loaded -= DownloadClick;
        if (file != null)
        {
            try { Process.Start("explorer.exe", $"/select,\"{file}\""); }
            catch (System.ComponentModel.Win32Exception) { Message.Text = file; }
            return;
        }
        Download.Visibility = Visibility.Collapsed;
        Later.Content = "Отмена";
        try
        {
            if (release.Asset == null || release.Digest == null)
            {
                Message.Text = "Проверяю релиз…";
                release = await UpdateCheck.Latest();
                if (release.Version <= UpdateCheck.Current) { Close(); return; }
                Describe();
                Download.Content = release.Asset != null && release.Digest != null ? "Скачать" : "Проверить снова";
                return;
            }
            Progress.Value = 0;
            Progress.Visibility = Visibility.Visible;
            Message.Text = "Загрузка…";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            file = await UpdateCheck.Download(release, new Progress<int>(value =>
            {
                if (Progress.IsVisible) { Progress.Value = value; Message.Text = $"Загрузка  ·  {value}%"; }
            }), timeout.Token);
            Message.Text = $"Файл сохранён в «Загрузки».\n{Path.GetFileName(file)}";
            Download.Content = "Показать в папке";
        }
        catch (Exception ex)
        {
            Message.Text = ex switch
            {
                InvalidDataException => ex.Message,
                OperationCanceledException => "Истекло время ожидания загрузки.",
                IOException or UnauthorizedAccessException => "Не удалось записать файл. Проверьте доступ и свободное место.",
                _ => "Не удалось загрузить данные с GitHub. Проверьте соединение."
            };
            Download.Content = "Повторить";
        }
        finally
        {
            Progress.Visibility = Visibility.Collapsed;
            Download.Visibility = Visibility.Visible;
            Later.Content = file == null ? "Позже" : "Закрыть";
        }
    }
}
