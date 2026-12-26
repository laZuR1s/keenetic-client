using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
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
        readonly StackPanel footer = new();
        Button primary = null!;
        Button cancel = null!;
        Control? first, last;
        string? configPath, listPath;
        Change? preview;
        int selectedMode = -1;
        const string Warning = "Изменения затронут все устройства, использующие политику „По умолчанию“";
        readonly TextBlock feedback = Label("");
        readonly bool rulesOnly;
        readonly string name = "KC"+Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        bool working, dirty, showingHistory;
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
            Focusable=false;
            FocusVisualStyle=null;
            KeyboardNavigation.SetTabNavigation(this,KeyboardNavigationMode.Cycle);
            GotKeyboardFocus += (_,e)=> { if (e.NewFocus is Button b) last=b; };
            var layout = new Grid();
            layout.RowDefinitions.Add(new RowDefinition());
            layout.RowDefinitions.Add(new RowDefinition {Height=GridLength.Auto});
            Content=layout;
            scroll.Focusable=false;
            scroll.SetResourceReference(StyleProperty,"DeviceScroll");
            scroll.Content=page;
            layout.Children.Add(scroll);
            Grid.SetRow(footer,1);
            layout.Children.Add(footer);
            var warning=Label(Warning,14);
            warning.Foreground=Brushes.SandyBrown;
            footer.Children.Add(warning);
            var actions=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
            footer.Children.Add(actions);
            cancel=Add("Отмена",owner.Dismiss,actions);
            primary=Add("Продолжить",()=>Run(Continue),actions,true);
            rules=Previous?.List;
            if (rules!=null) selectedMode=rules.Rules.SequenceEqual(Routes.All.Rules) ? 0 :
                rules.Name==Routes.BuiltIn.Name && rules.Rules.SequenceEqual(Routes.BuiltIn.Rules) ? 1 : 2;
            if (mode==2 || history.Entries.LastOrDefault()?.Result==KeeneticClients.TunnelHistory.Pending) History();
            else Edit();
            last=first;
        }

        internal void RestoreFocus()
        {
            Dispatcher.InvokeAsync(()=>{
                if (!IsVisible || working || !owner.IsActive) return;
                var target=last is {IsVisible:true,IsEnabled:true} ? last : first ?? cancel;
                target.Focus();
            },System.Windows.Threading.DispatcherPriority.Input);
        }

        void Reset(string title)
        {
            page.Children.Clear();
            last=first=null;
            scroll.ScrollToTop();
            primary.Visibility=Visibility.Collapsed;
            cancel.Content="Закрыть";
            Text(title,22);
        }

        void Edit()
        {
            preview=null;
            footer.Children[0].Visibility=Visibility.Visible;
            Reset(rulesOnly ? "Обновить маршруты" : "Загрузить конфигурацию");
            if (rulesOnly && Previous==null)
            {
                Text("Сначала загрузите конфигурацию для политики «По умолчанию». Старые привязки доступны в истории.");
                return;
            }
            if (!rulesOnly)
            {
                first=Add("Выбрать конфиг",()=>Pick(true));
                Text(configPath==null ? "Файл задаёт подключение к туннелю" : Path.GetFileName(configPath)+"  ·  Файл задаёт подключение к туннелю");
            }
            Text("Выбрать маршрутизацию",18);
            Text("Список определяет, какой трафик пойдёт через туннель");
            var row=new WrapPanel();
            page.Children.Add(row);
            string[] modes=["Весь IPv4","Авторский список","Свой список…"];
            string[] hints=["Через туннель пойдёт весь IPv4-трафик этой политики.",
                "Через туннель пойдут только адреса и домены из встроенного списка.",
                "Выберите текстовый файл. Укажите по одному IP-адресу, подсети или домену в строке."];
            for(int i=0;i<modes.Length;i++)
            {
                int index=i;
                var button=Add(modes[i],()=>Choose(index),row,i==selectedMode);
                button.ToolTip=hints[i];
                first??=button;
                if (i==selectedMode) last=button;
            }
            if (selectedMode>=0) Text(hints[selectedMode]);
            else Text("Весь IPv4 — весь IPv4-трафик политики. Авторский список — только встроенные адреса и домены. Свой список — по одному IP, подсети или домену в строке.");
            if (selectedMode==2) Text(listPath!=null ? Path.GetFileName(listPath) : rules?.Name ?? "");
            page.Children.Add(feedback);
            cancel.Content="Отмена";
            primary.Content="Продолжить";
            primary.Visibility=Visibility.Visible;
            RestoreFocus();
        }

        void Choose(int index)
        {
            if (index==2) { Pick(false); return; }
            selectedMode=index;
            rules=index==0 ? Routes.All : Routes.BuiltIn;
            listPath=null;
            dirty=true;
            feedback.Text="";
            Edit();
        }

        void Pick(bool config)
        {
            var dialog=new OpenFileDialog { Filter=config ? "WireGuard|*.conf" : "Маршруты|*.txt;*.list;*.cidr|Все файлы|*.*" };
            if (dialog.ShowDialog(owner)!=true) return;
            if (config) { file=null; configPath=dialog.FileName; }
            else { selectedMode=2; rules=null; listPath=dialog.FileName; }
            dirty=true;
            feedback.Text="";
            Edit();
            if (config) { last=first; RestoreFocus(); }
        }

        async void Run(Func<Task> job)
        {
            if (working) return;
            working=true;
            page.IsEnabled=footer.IsEnabled=false;
            try { await job(); }
            catch(Exception ex)
            {
                if (showingHistory)
                    Finish("Возврат не подтверждён. Проверьте доступ к роутеру и предыдущие правила.");
                else if (history.Entries.LastOrDefault()?.Result==KeeneticClients.TunnelHistory.Pending)
                    Finish("Результат не подтверждён. Проверьте доступ к роутеру и историю.");
                else
                {
                    feedback.Text=ex is InvalidDataException ? ex.Message : "Проверьте доступ к файлам, роутеру и истории.";
                    Edit();
                    last=primary;
                    scroll.ScrollToEnd();
                }
            }
            finally { page.IsEnabled=footer.IsEnabled=true; working=false; RestoreFocus(); }
        }

        async Task Continue()
        {
            var accepted=preview;
            if (accepted==null)
            {
                if (!rulesOnly) file=TunnelFile.Load(configPath ?? throw new InvalidDataException("Выберите файл .conf."));
                if (listPath!=null)
                {
                    rules=null;
                    rules=Routes.Load(listPath);
                }
                if (rules==null) throw new InvalidDataException("Выберите маршрутизацию.");
                rules.Validate(file?.Allowed ?? Previous!.Allowed);
            }
            Reset("Проверяю Keenetic…");
            var result=await owner.api.InspectTunnel(file,rules!,Previous,name);
            if (result.Plan is not { } plan)
            {
                feedback.Text=string.Join("\n",result.Results.Where(s=>!s.StartsWith("✓")));
                Edit();
                Text("Проверьте компоненты и версию в панели. После возможной перезагрузки нажмите «Продолжить».");
                last=Add("Открыть панель Keenetic",()=> {
                    try { Process.Start(new ProcessStartInfo(owner.router.AbsoluteUri){UseShellExecute=true}); }
                    catch { Text("Не удалось открыть браузер."); }
                });
                scroll.ScrollToEnd();
                return;
            }
            if (accepted==null || accepted.Next.Interface!=plan.Next.Interface)
            {
                preview=plan;
                Reset("Проверьте изменения");
                Text((configPath==null ? "Текущее подключение" : Path.GetFileName(configPath))+"  ·  "+plan.Next.Interface);
                Text((selectedMode switch { 0=>"Весь IPv4",1=>"Авторский список",_=>"Свой список" })+
                    "  ·  "+plan.Next.List.Name+"  ·  "+plan.Next.List.Version);
                Text("Меняются маршруты политики «По умолчанию». Назначения устройств сохраняются.");
                Text(string.Join("\n",result.Results.Take(2)));
                if (plan.Next.List.Domains) Text("Для доменных правил клиенты должны использовать DNS роутера.");
                if (owner.router.Scheme=="http" && file!=null) Text("При HTTP ключи передаются без шифрования.");
                first=Add("Назад",Edit);

                string[] before=Previous?.List.Rules ?? [];
                Text(string.Join("\n",plan.Next.List.Rules.Except(before).Select(x=>"+ "+x)
                    .Concat(before.Except(plan.Next.List.Rules).Select(x=>"− "+x)).DefaultIfEmpty("Правила без изменений")));
                cancel.Content="Отмена";
                primary.Content="Применить";
                primary.Visibility=Visibility.Visible;
                return;
            }
            Reset("Применяю изменения…");
            Finish(await owner.api.ApplyTunnel(history,plan,file));
        }

        void Finish(string status)
        {
            dirty=false;
            file=null;
            owner.updated=-60000;
            Reset("Результат");
            Text(status);
            first=Add("История",History);
        }
        void History()
        {
            showingHistory=true;
            Reset("История подключений");
            footer.Children[0].Visibility=Visibility.Collapsed;
            if (history.Entries.Count==0) Text("Сохранённых операций пока нет.");
            foreach (var entry in history.Entries.AsEnumerable().Reverse())
            {
                Text($"{entry.When.LocalDateTime:g} · {entry.Next.Interface} · {(entry.DefaultScope ? "По умолчанию" : entry.Next.Policy)}",18);
                Text($"{entry.Next.List.Name} · {entry.Next.List.Version} · {entry.Result}");
                if (entry!=history.Entries.Last() || entry.Result is not (KeeneticClients.TunnelHistory.Applied or KeeneticClients.TunnelHistory.Pending)) continue;
                if (!entry.DefaultScope)
                    Text(string.Join("\n",entry.Before.Select(p=>$"{p.Key} → {(p.Value=="" ? "По умолчанию" : p.Value)}")));
                first=Add(entry.DefaultScope ? "Вернуть прежние маршруты" : "Вернуть прежние привязки",()=> {
                    if (!Confirm(entry.DefaultScope ? Warning+". Вернуть прежние маршруты?" : "Восстановить указанные привязки устройств?")) return;
                    Run(async ()=> {
                        await owner.api.RestoreBindings(history,entry);
                        Finish(entry.DefaultScope ? "Маршруты восстановлены." : "Привязки восстановлены.");
                    });
                });
            }
        }
    }
}
