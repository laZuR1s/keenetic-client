using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace KeeneticClients;

public partial class MainWindow
{
    private void ImportTunnel(object sender,RoutedEventArgs e) => OpenWizard(0);
    private void ImportRoutes(object sender,RoutedEventArgs e) => OpenWizard(1);
    private void TunnelHistory(object sender,RoutedEventArgs e) => OpenWizard(2);

    // Входы из настроек — 0 для .conf, 1 для списка маршрутов, 2 для истории.
    // После неопределённого результата мастер сначала показывает историю.
    private void OpenWizard(int mode)
    {
        if (!CanUpdate) return;
        try
        {
            var history = new TunnelHistory(router);
            history.Read();
            ShowLayer(new TunnelWizard(this,mode,history));
        }
        catch { Status.Text = "Не удалось открыть историю. Изменения заблокированы до восстановления резервных данных."; }
    }

    private sealed class TunnelWizard : UserControl
    {
        readonly MainWindow owner;
        readonly TunnelHistory history;
        readonly StackPanel page = new();
        readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        readonly Dictionary<Device,CheckBox> clients = [];
        readonly CheckBox dns = new() { Content="Клиенты используют DNS роутера без стороннего DoH", Foreground=Brushes.White };
        readonly TextBlock feedback = Label("");
        readonly bool rulesOnly;
        readonly string name = "KC"+Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        bool working, dirty;
        TunnelFile? file;
        Routes? rules;
        TunnelProfile? Previous => history.Current;
        internal bool CanLeave() => !working && (!dirty || Confirm("Отменить несохранённые изменения?"));
        bool Confirm(string message) => MessageBox.Show(owner,message,"keenetic-client",MessageBoxButton.YesNo,
            MessageBoxImage.Warning,MessageBoxResult.No) == MessageBoxResult.Yes;

        static TextBlock Label(string text,int size=15) => new() { Text=text,FontSize=size,
            Foreground= size > 16 ? Brushes.White : Brushes.LightGray, TextWrapping=TextWrapping.Wrap,
            Margin=new Thickness(0,4,8,8) };
        void Text(string text,int size=15) => page.Children.Add(Label(text,size));
        Button Add(string caption,Action action,Panel? panel=null,bool accent=false)
        {
            var button = new Button { Content=caption,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,4,8,4) };
            if (accent) { button.Foreground=Brushes.Black; button.Background=new SolidColorBrush(Color.FromRgb(255,179,101)); }
            button.Click += (_,_)=>action();
            (panel ?? page).Children.Add(button);
            return button;
        }

        internal TunnelWizard(MainWindow window,int mode,TunnelHistory store)
        {
            owner=window;
            history=store;
            rulesOnly=mode==1;
            Focusable=true;
            var layout = new DockPanel();
            Content=layout;
            var close=Add("Закрыть",owner.Dismiss,layout);
            DockPanel.SetDock(close,Dock.Bottom);
            scroll.Content=page;
            layout.Children.Add(scroll);
            rules=Previous?.List;
            dns.Click += (_,_)=>dirty=true;
            foreach (var device in owner.devices.Where(d=>d.Registered))
            {
                var box = new CheckBox { Content=Label($"{device.Name} · {device.Ip} · {device.PolicyName}"),
                    IsChecked=Previous?.Clients.Contains(device.Mac)==true,IsEnabled=Previous==null };
                box.Click += (_,_)=>dirty=true;
                clients.Add(device,box);
            }
            if (mode==2 || history.Entries.LastOrDefault()?.Result==KeeneticClients.TunnelHistory.Pending) History();
            else Edit();
        }

        void Reset(string title)
        {
            page.Children.Clear();
            scroll.ScrollToTop();
            Text(title,23);
        }
        void Edit()
        {
            Reset(rulesOnly ? "Обновить маршруты" : "Загрузить конфигурацию");
            if (rulesOnly && Previous==null) { Text("Сначала создайте подключение через мастер. Сторонние интерфейсы не изменяются."); return; }
            if (!rulesOnly)
            {
                Add("Выбрать .conf",()=>Pick(true));
                Text(file==null ? "WireGuard · один Peer, IPv4 /32" : $"{file.Endpoint}  ·  {file.Address}/32");
            }
            Text("Маршрутизация",18);
            if (Previous==null || rulesOnly)
            {
                var row=new WrapPanel();
                page.Children.Add(row);
                Add("Весь IPv4",()=>Choose(Routes.All),row);
                Add("Авторский список",()=>Choose(Routes.BuiltIn),row);
                Add("Свой список…",()=>Pick(false),row);
                Text("TXT · по одному IPv4, CIDR или домену в строке. Встроенный набор — базовые домены ChatGPT, TikTok и Instagram.");
            }
            if (rules!=null) Text($"{rules.Name} · {rules.Version} · правил {rules.Rules.Length}");
            if (rules?.Domains==true) page.Children.Add(dns);
            Text("Устройства",18);
            foreach (var box in clients.Values.Where(x=>Previous==null || x.IsChecked==true)) page.Children.Add(box);
            if (clients.Count==0) Text("Зарегистрируйте устройство в Keenetic и обновите список.");
            page.Children.Add(feedback);
            Add("Проверить",()=>Run(()=>Check(null)),accent:true);
        }
        void Choose(Routes value) { rules=value; dirty=true; feedback.Text=""; Edit(); }
        void Pick(bool config)
        {
            var dialog=new OpenFileDialog { Filter=config ? "WireGuard|*.conf" : "Маршруты|*.txt;*.list;*.cidr|Все файлы|*.*" };
            if (dialog.ShowDialog(owner)!=true) return;
            try
            {
                if (config) { file=TunnelFile.Load(dialog.FileName); dirty=true; feedback.Text=""; Edit(); }
                else Choose(Routes.Load(dialog.FileName));
            }
            catch(Exception ex)
            {
                if (config) file=null; else rules=null;
                feedback.Text=ex is InvalidDataException ? ex.Message : "Не удалось прочитать файл UTF-8.";
                Edit();
                scroll.ScrollToEnd();
            }
        }
        async void Run(Func<Task> job)
        {
            if (working) return;
            working=true;
            IsEnabled=false;
            try { await job(); }
            catch(Exception ex)
            {
                Reset("Операция остановлена");
                Text(ex is InvalidDataException ? ex.Message : "Результат не подтверждён. Проверьте доступ к роутеру и локальной истории.");
                Add("История",History);
                if (history.Entries.LastOrDefault()?.Result!=KeeneticClients.TunnelHistory.Pending) Add("Назад",Edit);
            }
            finally { IsEnabled=true; working=false; }
        }
        // Первый проход строит предпросмотр. После подтверждения проверяем роутер ещё раз.
        // Если сменился интерфейс или провайдер, возвращаем пользователя к предпросмотру.
        async Task Check(Change? accepted)
        {
            var chosen=clients.Where(p=>p.Value.IsChecked==true).Select(p=>p.Key).ToArray();
            if ((!rulesOnly && file==null) || rules==null || chosen.Length==0)
            { feedback.Text="Выберите файл, маршруты и хотя бы одно устройство."; scroll.ScrollToEnd(); return; }
            rules.Validate(file?.Allowed ?? Previous!.Allowed);
            Reset("Проверяю Keenetic…");
            var result=await owner.api.InspectTunnel(file,rules,chosen,Previous,name,dns.IsChecked==true);
            Reset("Готовность роутера");
            foreach (string line in result.Results) Text(line);
            Add("Назад",Edit);
            if (result.Plan is not { } plan)
            {
                Text("Требования не подтверждены. Проверьте версию, компоненты и доступ в панели. Обновление системы может перезагрузить роутер.");
                Add("Открыть панель управления",()=> {
                    try { Process.Start(new ProcessStartInfo(owner.router.AbsoluteUri){UseShellExecute=true}); }
                    catch { Text("Не удалось открыть браузер."); }
                });
                Add("Проверить",()=>Run(()=>Check(null)),accent:true);
                return;
            }
            if (accepted==null || accepted.Next.Interface!=plan.Next.Interface || accepted.Next.Provider!=plan.Next.Provider)
            {
                Add("Далее",()=>Preview(plan,chosen),accent:true);
                return;
            }
            Reset("Подготовка и проверка маршрутов…");
            Text("Дождитесь завершения операции.");
            string status=await owner.api.ApplyTunnel(history,plan,file);
            Finish(status);
        }
        void Finish(string status)
        {
            dirty=false;
            file=null;
            owner.updated=-60000;
            Reset("Результат");
            Text(status);
            Add("История",History);
        }
        void Preview(Change plan,Device[] chosen)
        {
            Reset("Предпросмотр");
            var next=plan.Next;
            Text($"{next.Interface} · {next.Endpoint} · {next.Address}/32\n{(rulesOnly ? "Ключи и сервер сохраняются" : "Создаётся отдельный интерфейс")} · новая политика {next.Policy}");
            foreach (var d in chosen) Text($"{d.Name} · {d.Mac} · {d.PolicyName} → {next.Policy}");
            Text("Сегменты и другие клиенты не переназначаются. Старые объекты остаются на роутере. DNS из файла не применяется. IPv6 не включён в правила.");
            Text(next.Provider=="" ? "Без туннеля нет резервного выхода IPv4." : $"Другие адреса — через {next.Provider}. Для правил запрашивается блокировка при отказе VPN.");
            if (next.List.Domains) Text("Доменные маршруты зависят от DNS роутера. При стороннем DNS возможен прямой выход.");
            if (owner.router.Scheme=="http" && file!=null) Text("Внимание! При HTTP ключи передаются роутеру без шифрования. Используйте только доверенную сеть.");
            Text($"{next.List.Name} · {next.List.Version}",18);
            string[] before=Previous?.List.Rules ?? [];
            Text(string.Join("\n",next.List.Rules.Except(before).Select(x=>"+ "+x).Concat(before.Except(next.List.Rules).Select(x=>"− "+x)).DefaultIfEmpty("Правила без изменений")));
            Add("Назад",Edit);
            Add("Применить",()=> {
                if (Confirm($"Подготовить {next.Interface} и переключить устройств: {chosen.Length}? Возможен обрыв связи."))
                    Run(()=>Check(plan));
            },accent:true);
        }
        void History()
        {
            Reset("История подключений");
            if (history.Entries.Count==0) Text("Сохранённых операций пока нет.");
            foreach (var entry in history.Entries.AsEnumerable().Reverse())
            {
                Text($"{entry.When.LocalDateTime:g} · {entry.Next.Interface} · {entry.Next.Policy}",18);
                Text($"{entry.Next.List.Name} · {entry.Next.List.Version} · {entry.Result}");
                if (entry!=history.Entries.Last() || entry.Result is not (KeeneticClients.TunnelHistory.Applied or KeeneticClients.TunnelHistory.Pending)) continue;
                Text(string.Join("\n",entry.Before.Select(p=>$"{p.Key} → {(p.Value=="" ? "По умолчанию" : p.Value)}")));
                Add("Сверить и вернуть привязки",()=> {
                    if (!Confirm("Перечитать состояние и восстановить указанные политики? Новые объекты останутся на роутере.")) return;
                    Run(async ()=> {
                        await owner.api.RestoreBindings(history,entry);
                        Finish("Привязки восстановлены.");
                    });
                });
            }
        }
    }
}
