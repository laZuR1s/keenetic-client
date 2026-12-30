using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace KeeneticClients;

public partial class MainWindow
{
    private readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromSeconds(3) };
    private (string Mac, int Detail)? tracking;
    private int generation;
    private bool loadingTraffic;
    private Traffic? traffic;

    private void InitializeTraffic()
    {
        poll.Tick += (_, _) => ReadTraffic();
        Period.SelectionChanged += (_, _) => TrackPrimary();
        ProfilePage.IsVisibleChanged += (_, _) => TrackPrimary();
        StateChanged += (_, _) => TrackPrimary();
        Closed += (_, _) => { generation++; poll.Stop(); };
    }

    // Пара MAC + период определяет, какой график сейчас нужен.
    // При смене пары увеличиваем generation, чтобы запоздалый ответ не затёр новый график.
    private void TrackPrimary()
    {
        var device = Primary;
        bool active = ProfilePage.IsVisible && WindowState != WindowState.Minimized && device != null && !LoggedOut;
        (string Mac, int Detail)? next = active ? (device!.Mac, Period.SelectedIndex) : null;
        if (tracking == next && (!active || device!.Registered == (poll.IsEnabled || loadingTraffic))) return;
        tracking = next;
        generation++;
        loadingTraffic = false;
        poll.Stop();
        traffic = null;
        Plot.Children.Clear();
        Measurements.Visibility = Visibility.Collapsed;
        TrafficCard.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (!active) return;
        if (!device!.Registered)
        {
            TrafficNote.Text = Ui.T("Статистика доступна для зарегистрированных устройств.", "Statistics are available for registered devices.");
            return;
        }
        TrafficNote.Text = Ui.T("Получаю статистику…", "Loading statistics…");
        ReadTraffic();
    }

    private async void ReadTraffic()
    {
        poll.Stop();
        if (tracking is not { } target) return;
        int id = generation;
        loadingTraffic = true;
        bool retry = true;
        try
        {
            if (busy || ModalOpen || needsLogin) return;
            var source = api;
            var result = await source.TrafficFor(target.Mac, target.Detail);
            if (generation != id || source != api || LoggedOut) return;
            poll.Interval = TimeSpan.FromSeconds(3);
            if (!result.Received.Any(x => x.HasValue) && !result.Sent.Any(x => x.HasValue))
                throw new System.Text.Json.JsonException();
            traffic = result;
            static string Volume(double?[] samples)
            {
                if (!samples.Any(v => v.HasValue)) return "—";
                var bytes = samples.Sum() ?? 0;
                return bytes >= 1e9 ? (bytes / 1e9).ToString("N2",Ui.Culture) + Ui.T(" ГБ"," GB")
                    : (bytes / 1e6).ToString("N2",Ui.Culture) + Ui.T(" МБ"," MB");
            }
            static string Speed(double? value) => value.HasValue ? value.Value.ToString("N2",Ui.Culture) + Ui.T(" Мбит/с"," Mbps") : "—";
            Received.Text = Volume(result.Received);
            Sent.Text = Volume(result.Sent);
            var both = result.Received.Concat(result.Sent).ToArray();
            Total.Text = Volume(both);
            Down.Text = "↓ " + Speed(result.Down);
            Up.Text = "↑ " + Speed(result.Up);
            TrafficNote.Text = both.Contains(null) ? Ui.T("Данные неполные. Сумма по доступным интервалам.", "Some data is missing. Totals cover available intervals only.") : "";
            RangeStart.Text = new[] { Ui.T("3 мин назад", "3 min ago"), Ui.T("1 ч назад", "1 hr ago"), Ui.T("3 ч назад", "3 hr ago"), Ui.T("24 ч назад", "24 hr ago") }[target.Detail];
            Measurements.Visibility = Visibility.Visible;
            DrawTraffic();
        }
        catch (Exception e)
        {
            if (generation != id) return;
            Measurements.Visibility = Visibility.Collapsed;
            if (Unauthorized(e))
            {
                needsLogin = true;
                Action.Content = Ui.T("Войти в Keenetic", "Sign in to Keenetic");
            }
            poll.Interval = TimeSpan.FromSeconds(15);
            TrafficNote.Text = e switch
            {
                LoginException login => login.Message,
                HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } => Ui.T("Не удалось восстановить сеанс. Войдите в Keenetic.", "Session recovery failed. Sign in to Keenetic."),
                HttpRequestException { StatusCode: HttpStatusCode.Forbidden } => Ui.T("Недостаточно прав для просмотра статистики.", "You do not have permission to view statistics."),
                HttpRequestException { StatusCode: null } or OperationCanceledException => Ui.T("Роутер не отвечает. Повторяю запрос…", "The router is not responding. Retrying…"),
                _ => Ui.T("Keenetic не предоставил статистику за этот период.", "Keenetic has no statistics for this period.")
            };
            retry = e is not LoginException && e is (HttpRequestException { StatusCode: null } or OperationCanceledException);
        }
        finally
        {
            if (generation == id)
            {
                loadingTraffic = false;
                if (tracking != null && retry) poll.Start();
            }
        }
    }

    private void ResizePlot(object sender, SizeChangedEventArgs e) => DrawTraffic();

    private void DrawTraffic()
    {
        Plot.Children.Clear();
        if (traffic is not { } data || Plot.ActualWidth <= 0) return;
        double w = Plot.ActualWidth, h = Plot.ActualHeight - 4;
        double peak = Math.Max(0.01, (data.Received.Concat(data.Sent).Max() ?? 0) * 8 / data.Step / 1e6);
        Scale.Text = "0 – " + peak.ToString("N2",Ui.Culture) + Ui.T(" Мбит/с"," Mbps");
        for (int i = 0; i <= 3; i++)
            Plot.Children.Add(new Line { X2 = w, Y1 = 2 + i*h/3, Y2 = 2 + i*h/3, Stroke = Brushes.White, Opacity = .1 });
        void Series(double?[] samples, Brush brush)
        {
            Point? previous = null;
            for (int i = 0; i < samples.Length; i++)
            {
                if (samples[i] is not double bytes) { previous = null; continue; }
                var point = new Point(2 + i * (w - 4) / (samples.Length - 1), 2 + h * (1 - bytes * 8 / data.Step / 1e6 / peak));
                var from = previous ?? point;
                Plot.Children.Add(new Line { X1 = from.X, Y1 = from.Y, X2 = point.X, Y2 = point.Y,
                    Stroke = brush, StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
                previous = point;
            }
        }
        Series(data.Received, new SolidColorBrush(Color.FromRgb(119,220,204)));
        Series(data.Sent, new SolidColorBrush(Color.FromRgb(255,179,101)));
    }
}
