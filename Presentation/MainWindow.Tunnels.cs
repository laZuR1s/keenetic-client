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
        catch { Status.Text = Ui.T("Не удалось открыть историю. Изменения заблокированы до восстановления резервных данных.", "Cannot open history. Changes are blocked until backup data is restored."); }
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
        static string Warning => Ui.T("Изменения затронут все устройства, использующие политику „По умолчанию“", "Changes affect every device using the Default policy");
        readonly TextBlock feedback = Label("");
        readonly bool rulesOnly;
        readonly string name = "KC"+Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        bool working, dirty, showingHistory;
        TunnelFile? file;
        Routes? rules;
        TunnelProfile? Previous => history.Current;
        internal bool CanLeave() => !working && (!dirty || Confirm(Ui.T("Отменить несохранённые изменения?", "Discard unsaved changes?")));
        bool Confirm(string message) => MessageBox.Show(owner,message,"keenetic-client",MessageBoxButton.YesNo,
            MessageBoxImage.Warning,MessageBoxResult.No) == MessageBoxResult.Yes;

        static TextBlock Label(string text,int size=15) => new() { Text=text,FontSize=size,
            Foreground= size > 16 ? Brushes.White : Brushes.LightGray, TextWrapping=TextWrapping.Wrap,
            Margin=new Thickness(0,3,8,5) };
        void Text(string text,int size=15) => page.Children.Add(Label(text,size));
        Button Add(string caption,Action action,Panel? panel=null,bool accent=false)
        {
            var button = new Button { Content=caption,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,4,8,4) };
            if (accent) button.SetResourceReference(StyleProperty,"ChooseButton");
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
            warning.Margin=new Thickness(0,7,0,5);
            warning.SetResourceReference(TextBlock.ForegroundProperty,"Glass.Accent");
            footer.Children.Add(warning);
            var actions=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
            footer.Children.Add(actions);
            cancel=Add(Ui.T("Отмена", "Cancel"),owner.Dismiss,actions);
            primary=Add(Ui.T("Продолжить", "Continue"),()=>Run(Continue),actions,true);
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
            cancel.Content=Ui.T("Закрыть", "Close");
            Text(title,22);
        }

        void Edit()
        {
            preview=null;
            footer.Children[0].Visibility=Visibility.Visible;
            Reset(rulesOnly ? Ui.T("Обновить маршруты", "Update routes") : Ui.T("Загрузить конфигурацию", "Import configuration"));
            if (rulesOnly && Previous==null)
            {
                Text(Ui.T("Сначала загрузите конфигурацию для политики «По умолчанию». Старые привязки доступны в истории.", "Import a configuration for the Default policy first. Previous assignments are available in history."));
                return;
            }
            if (!rulesOnly)
            {
                first=Add(Ui.T("Выбрать конфиг", "Choose config"),()=>Pick(true));
                Text(configPath==null ? Ui.T("Файл задаёт подключение к туннелю", "This file defines the tunnel connection") : Path.GetFileName(configPath)+Ui.T("  ·  Файл задаёт подключение к туннелю", "  ·  This file defines the tunnel connection"));
            }
            Text(Ui.T("Выбрать маршрутизацию", "Choose routing"),18);
            Text(Ui.T("Список определяет, какой трафик пойдёт через туннель", "The list determines which traffic uses the tunnel"));
            var row=new WrapPanel();
            page.Children.Add(row);
            string[] modes=[Ui.T("Весь IPv4", "All IPv4"),Ui.T("Авторский список", "Built-in list"),Ui.T("Свой список…", "Custom list…")];
            string[] hints=[Ui.T("Через туннель пойдёт весь IPv4-трафик этой политики.", "All IPv4 traffic under this policy will use the tunnel."),
                Ui.T("Через туннель пойдут только адреса и домены из встроенного списка.", "Only addresses and domains on the built-in list will use the tunnel."),
                Ui.T("Выберите текстовый файл. Укажите по одному IP-адресу, подсети или домену в строке.", "Choose a text file with one IP address, subnet or domain per line.")];
            for(int i=0;i<modes.Length;i++)
            {
                int index=i;
                var button=Add((i==selectedMode ? "✓  " : "")+modes[i],()=>Choose(index),row,i==selectedMode);
                button.ToolTip=hints[i];
                first??=button;
                if (i==selectedMode) last=button;
            }
            if (selectedMode>=0) Text(hints[selectedMode]);
            else Text(Ui.T("Выберите режим, чтобы увидеть подробности.", "Select a mode to see details."));
            if (selectedMode==2) Text(listPath!=null ? Path.GetFileName(listPath) : rules?.Name ?? "");
            page.Children.Add(feedback);
            cancel.Content=Ui.T("Отмена", "Cancel");
            primary.Content=Ui.T("Продолжить", "Continue");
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
            var dialog=new OpenFileDialog { Filter=config ? "WireGuard|*.conf" : Ui.T("Маршруты|*.txt;*.list;*.cidr|Все файлы|*.*", "Routes|*.txt;*.list;*.cidr|All files|*.*") };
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
                    Finish(Ui.T("Возврат не подтверждён. Проверьте доступ к роутеру и предыдущие правила.", "Restore unconfirmed. Check router access and previous rules."));
                else if (history.Entries.LastOrDefault()?.Result==KeeneticClients.TunnelHistory.Pending)
                    Finish(Ui.T("Результат не подтверждён. Проверьте доступ к роутеру и историю.", "Result unconfirmed. Check router access and history."));
                else
                {
                    feedback.Text=ex is InvalidDataException ? ex.Message : Ui.T("Проверьте доступ к файлам, роутеру и истории.", "Check access to files, router and history.");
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
                if (!rulesOnly) file=TunnelFile.Load(configPath ?? throw new InvalidDataException(Ui.T("Выберите файл .conf.", "Choose a .conf file.")));
                if (listPath!=null)
                {
                    rules=null;
                    rules=Routes.Load(listPath);
                }
                if (rules==null) throw new InvalidDataException(Ui.T("Выберите маршрутизацию.", "Select a routing mode."));
                rules.Validate(file?.Allowed ?? Previous!.Allowed);
            }
            Reset(Ui.T("Проверяю Keenetic…", "Checking Keenetic…"));
            var result=await owner.api.InspectTunnel(file,rules!,Previous,name);
            if (result.Plan is not { } plan)
            {
                feedback.Text=string.Join("\n",result.Results.Where(s=>!s.StartsWith("✓")));
                Edit();
                Text(Ui.T("Проверьте компоненты и версию в панели. После возможной перезагрузки нажмите «Продолжить».", "Check components and firmware in the dashboard. After any restart, click Continue."));
                last=Add(Ui.T("Открыть панель Keenetic", "Open Keenetic dashboard"),()=> {
                    try { Process.Start(new ProcessStartInfo(owner.router.AbsoluteUri){UseShellExecute=true}); }
                    catch { Text(Ui.T("Не удалось открыть браузер.", "Unable to open browser.")); }
                });
                scroll.ScrollToEnd();
                return;
            }
            if (accepted==null || accepted.Next.Interface!=plan.Next.Interface)
            {
                preview=plan;
                Reset(Ui.T("Проверьте изменения", "Review changes"));
                Text((configPath==null ? Ui.T("Текущее подключение", "Current connection") : Path.GetFileName(configPath))+"  ·  "+plan.Next.Interface);
                Text((selectedMode switch { 0=>Ui.T("Весь IPv4", "All IPv4"),1=>Ui.T("Авторский список", "Built-in list"),_=>Ui.T("Свой список", "Custom list") })+
                    "  ·  "+Ui.RouteLabel(plan.Next.List.Name,plan.Next.List.Version)+"  ·  "+plan.Next.List.Version);
                Text(Ui.T("Меняются маршруты политики «По умолчанию». Назначения устройств сохраняются.", "Default policy routes will change. Device assignments will stay the same."));
                Text(string.Join("\n",result.Results.Take(2)));
                if (plan.Next.List.Domains) Text(Ui.T("Для доменных правил клиенты должны использовать DNS роутера.", "Domain rules require clients to use the router for DNS."));
                if (owner.router.Scheme=="http" && file!=null) Text(Ui.T("При HTTP ключи передаются без шифрования.", "HTTP transmits keys without encryption."));
                first=Add(Ui.T("Назад", "Back"),Edit);

                string[] before=Previous?.List.Rules ?? [];
                Text(string.Join("\n",plan.Next.List.Rules.Except(before).Select(x=>"+ "+x)
                    .Concat(before.Except(plan.Next.List.Rules).Select(x=>"− "+x)).DefaultIfEmpty(Ui.T("Правила без изменений", "Rules unchanged"))));
                cancel.Content=Ui.T("Отмена", "Cancel");
                primary.Content=Ui.T("Применить", "Apply");
                primary.Visibility=Visibility.Visible;
                return;
            }
            Reset(Ui.T("Применяю изменения…", "Applying changes…"));
            Finish(await owner.api.ApplyTunnel(history,plan,file));
        }

        void Finish(string status)
        {
            dirty=false;
            file=null;
            owner.updated=-60000;
            Reset(Ui.T("Результат", "Result"));
            Text(status);
            first=Add(Ui.T("История", "History"),History);
        }
        void History()
        {
            showingHistory=true;
            Reset(Ui.T("История подключений", "Connection history"));
            footer.Children[0].Visibility=Visibility.Collapsed;
            if (history.Entries.Count==0) Text(Ui.T("Сохранённых операций пока нет.", "No saved operations yet."));
            foreach (var entry in history.Entries.AsEnumerable().Reverse())
            {
                Text($"{entry.When.LocalDateTime.ToString("g",Ui.Culture)} · {entry.Next.Interface} · {(entry.DefaultScope ? Ui.T("По умолчанию", "Default") : entry.Next.Policy)}",18);
                Text($"{Ui.RouteLabel(entry.Next.List.Name,entry.Next.List.Version)} · {entry.Next.List.Version} · {Ui.History(entry.Result)}");
                if (entry!=history.Entries.Last() || entry.Result is not (KeeneticClients.TunnelHistory.Applied or KeeneticClients.TunnelHistory.Pending)) continue;
                if (!entry.DefaultScope)
                    Text(string.Join("\n",entry.Before.Select(p=>$"{p.Key} → {(p.Value=="" ? Ui.T("По умолчанию", "Default") : p.Value)}")));
                first=Add(entry.DefaultScope ? Ui.T("Вернуть прежние маршруты", "Restore previous routes") : Ui.T("Вернуть прежние привязки", "Restore previous assignments"),()=> {
                    if (!Confirm(entry.DefaultScope ? Warning+Ui.T(". Вернуть прежние маршруты?", ". Restore previous routes?") : Ui.T("Восстановить указанные привязки устройств?", "Restore these device assignments?"))) return;
                    Run(async ()=> {
                        await owner.api.RestoreBindings(history,entry);
                        Finish(entry.DefaultScope ? Ui.T("Маршруты восстановлены.", "Routes restored.") : Ui.T("Привязки восстановлены.", "Assignments restored."));
                    });
                });
            }
        }
    }
}
