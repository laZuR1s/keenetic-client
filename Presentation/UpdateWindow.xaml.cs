using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace KeeneticClients;

public partial class UpdateWindow : Window
{
    private readonly CancellationTokenSource stop = new();
    private Release release;
    internal static Release? Available { get; private set; }
    private static Version? seen;
    private static bool showing, pending, installing;
    internal static bool Restarting { get; private set; }
    private static readonly DispatcherTimer deferred = new() { Interval = TimeSpan.FromMilliseconds(800) };

    internal static async void CheckAtStartup()
    {
        deferred.Tick += (_,_) => Present();
        int delay = 5;
        while (Application.Current != null)
        {
            try
            {
                var latest = await UpdateCheck.Check();
                if (latest.Version > UpdateCheck.Current) Found(latest);
                return;
            }
            catch (Exception)
            {
                await Task.Delay(TimeSpan.FromSeconds(delay));
                delay = Math.Min(delay * 2, 120);
            }
        }
    }

    internal static void Found(Release latest, bool manual = false)
    {
        if (Application.Current == null || Restarting) return;
        Available = latest;
        if (Application.Current.MainWindow is MainWindow main)
        {
            main.ShowUpdate(latest);
            if (!main.IsVisible || main.WindowState == WindowState.Minimized) main.AnnounceUpdate(latest);
        }
        if (showing || (!manual && seen == latest.Version)) return;
        pending = true;
        deferred.Start();
        Present();
    }

    // pending сохраняет предложение, пока окно занято или скрыто. После «Позже» версию помнит seen.
    private static void Present()
    {
        if (!pending || showing || Available == null) return;
        var owner = Application.Current?.MainWindow;
        if (owner is not (MainWindow or LoginWindow) || !owner.IsVisible || !owner.IsEnabled ||
            owner.WindowState == WindowState.Minimized || owner is MainWindow { CanUpdate: false } ||
            owner is LoginWindow login && !login.Submit.IsEnabled) return;
        Offer(owner, Available);
    }

    internal static void Offer(Window owner, Release latest, bool start = false)
    {
        if (showing || Restarting) return;
        if (owner is MainWindow { CanUpdate: false }) { Found(latest, true); return; }
        showing = true;
        pending = false;
        deferred.Stop();
        seen = latest.Version;
        try
        {
            var dialog = new UpdateWindow(latest) { Owner = owner };
            if (start && latest.Asset != null && latest.Digest != null) dialog.Loaded += dialog.DownloadClick;
            WindowAppearance.Modal(owner,dialog);
        }
        finally { showing = false; }
    }

    private UpdateWindow(Release latest)
    {
        InitializeComponent();
        WindowAppearance.SetDarkCaption(this);
        release = latest;
        Describe();
        Closing += (_,e) => e.Cancel = installing && !Restarting;
        Closed += (_, _) => stop.Cancel();
    }

    private void Describe()
    {
        Versions.Text = (Ui.English ? $"Version {UpdateCheck.Format(UpdateCheck.Current)}  →  {UpdateCheck.Format(release.Version)}" : $"Версия {UpdateCheck.Format(UpdateCheck.Current)}  →  {UpdateCheck.Format(release.Version)}");
        Message.Text = Ui.T("Обновить приложение и перезапустить?\n","Update and restart?\n") +
            (Deployment.Installed ? Ui.T("Установленная версия","Installed version") : Ui.T("Переносимая версия","Portable version")) +
            "  ·  " + (release.Size / 1e6).ToString("F1",Ui.Culture) + Ui.T(" МБ"," MB");
        if (release.Asset == null || release.Digest == null)
        {
            Message.Text = Ui.T("В релизе нет подходящей сборки с контрольной суммой.", "No matching build with a checksum is available.");
            Download.Content = Ui.T("Проверить снова", "Check again");
        }
    }

    private async void DownloadClick(object sender, RoutedEventArgs e)
    {
        Loaded -= DownloadClick;
        Download.Visibility = Visibility.Collapsed;
        Later.Content = Ui.T("Отмена", "Cancel");
        try
        {
            if (release.Asset == null || release.Digest == null)
            {
                release = await UpdateCheck.Check();
                if (stop.IsCancellationRequested) return;
                if (release.Version <= UpdateCheck.Current) { Close(); return; }
                Download.Content = Ui.T("Обновить", "Update");
                Describe();
                return;
            }
            Progress.Value = 0;
            Progress.Visibility = Visibility.Visible;
            Message.Text = Ui.T("Загрузка…", "Downloading…");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            var file = await UpdateCheck.Download(release, new Progress<int>(value =>
            {
                if (Progress.IsVisible && !installing) { Progress.Value = value; Message.Text = (Ui.English ? $"Downloading  ·  {value}%" : $"Загрузка  ·  {value}%"); }
            }), timeout.Token);
            stop.Token.ThrowIfCancellationRequested();
            installing = true;
            Later.IsEnabled = false;
            Message.Text = Ui.T("Подготовка к перезапуску…", "Preparing to restart…");
            // Закрываем клиент только после сигнала готовности от скачанного процесса обновления.
            await Deployment.HandOff(file,release.Version,Owner is MainWindow { WasInTray: true });
            try { File.WriteAllText(Path.Combine(Path.GetDirectoryName(file)!,"completed"),""); }
            catch (Exception err) when (err is IOException or UnauthorizedAccessException) { }
            Restarting = true;
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            Message.Text = ex switch
            {
                IOException or InvalidDataException => ex.Message,
                OperationCanceledException => Ui.T("Загрузка прервана.", "Download cancelled."),
                UnauthorizedAccessException => Ui.T("Нет доступа к папке приложения.", "Cannot access the application folder."),
                _ => Ui.T("Не удалось получить обновление. Проверьте соединение.", "Could not get the update. Check your connection.")
            };
            Download.Content = Ui.T("Повторить", "Retry");
        }
        finally
        {
            installing = false;
            Progress.Visibility = Visibility.Collapsed;
            Download.Visibility = Visibility.Visible;
            Later.IsEnabled = true;
            Later.Content = Ui.T("Позже", "Later");
        }
    }
}
