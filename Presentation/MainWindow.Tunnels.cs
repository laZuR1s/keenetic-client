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
        string? rollbackPath;
        bool needsRollbackKey;
        Change? preview;
        Replacement? replacement;
        bool creating;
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
            replacement=null;
            ((TextBlock)footer.Children[0]).Text=rulesOnly || creating ? Warning :
                Ui.T("Сначала проверим подключения. До подтверждения изменений не будет.", "We will check connections first. No changes until you confirm.");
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
                if (!creating)
                {
                    if (needsRollbackKey)
                    {
                        page.Children.Add(feedback);
                        Text(Ui.T("Для автоматического отката выберите исходный .conf. Если его нет, можно продолжить без отката. Перед заменой появится предупреждение.",
                            "Choose the original .conf for automatic rollback. You can continue without rollback after reviewing the warning."));
                        first=Add(Ui.T("Выбрать прежний .conf","Choose previous .conf"),()=>{
                            var picker=new OpenFileDialog {Filter="WireGuard / AmneziaWG|*.conf"};
                            if (picker.ShowDialog(owner)!=true) return;
                            rollbackPath=picker.FileName;
                            feedback.Text="";
                            Edit();
                        });
                        if(rollbackPath!=null)
                        {
                            Text(Path.GetFileName(rollbackPath));
                            Add(Ui.T("Убрать прежний файл","Clear previous file"),()=>{
                                rollbackPath=null;
                                feedback.Text="";
                                Edit();
                            });
                        }
                    }
                    else
                    {
                        Text(Ui.T("Если подключение WireGuard или AmneziaWG одно, заменим его с сохранением маршрутов. Если подключений нет, предложим создать новое. При нескольких туннелях замена заблокирована.",
                            "One WireGuard or AmneziaWG tunnel will be replaced with its routes preserved. If none exist, you can create one. Multiple tunnels block replacement."));
                        page.Children.Add(feedback);
                    }
                    cancel.Content=Ui.T("Отмена","Cancel");
                    primary.Content=needsRollbackKey && rollbackPath==null
                        ? Ui.T("Продолжить без отката","Continue without rollback") : Ui.T("Продолжить","Continue");
                    primary.Visibility=Visibility.Visible;
                    return;
                }
                Text(Ui.T("Туннелей WireGuard нет. Будет создано новое подключение.", "No WireGuard tunnels found. A new connection will be created."));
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
            var dialog=new OpenFileDialog { Filter=config ? "WireGuard / AmneziaWG|*.conf" : Ui.T("Маршруты|*.txt;*.list;*.cidr|Все файлы|*.*", "Routes|*.txt;*.list;*.cidr|All files|*.*") };
            if (dialog.ShowDialog(owner)!=true) return;
            if (config) { file=null; creating=false; configPath=dialog.FileName; rollbackPath=null; needsRollbackKey=false; }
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
                TunnelDiagnostics.Log("wizard.error",ex);
                if (ex is RollbackKeyRequiredException)
                {
                    needsRollbackKey=true;
                    feedback.Text=rollbackPath==null ? Ui.T("Keenetic не предоставил ключ для отката.","Keenetic did not provide a rollback key.") :
                        Ui.T("Ключ выбранного файла не совпадает с текущим VPN.","The selected key does not match the current VPN.");
                    rollbackPath=null;
                    Edit();
                }
                else if (showingHistory)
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

        void ProfileNotes()
        {
            if (file==null) return;
            Text(file.Amnezia ? $"AmneziaWG · KeeneticOS ≥ {file.MinimumOs}" : "WireGuard");
            Text("AllowedIPs · "+string.Join(", ",file.Allowed));
            if (file.HasIpv6) Text(Ui.T("IPv6 сохранится в AllowedIPs. Отдельные IPv6-маршруты не создаются.",
                "IPv6 is included in AllowedIPs. No additional IPv6 routes will be created."));
            if (file.Dns.Length>0) Text(Ui.T("DNS из файла не применяется. Сохраняются настройки DNS роутера.",
                "DNS from the file is skipped. Router DNS settings are preserved."));
            if (owner.router.Scheme=="http") Text(Ui.T("При HTTP ключи передаются без шифрования.", "HTTP transmits keys without encryption."));
        }

        async Task Continue()
        {
            TunnelDiagnostics.Log("wizard.continue");
            if (replacement is { } planToReplace)
            {
                var target=$"{planToReplace.Label} ({planToReplace.Id})";
                var prompt=planToReplace.CanRollback
                    ? Ui.T($"Заменить {target}? Подключение может прерваться. Убедитесь, что резервная копия Keenetic сохранена.",
                        $"Replace {target}? Connectivity may drop. Make sure you have a Keenetic backup.")
                    : Ui.T($"Заменить {target} файлом {Path.GetFileName(configPath)} БЕЗ ОТКАТА?\n\nПрежние ключи будут перезаписаны. Если VPN не заработает, устройства могут потерять доступ к интернету. Восстанавливать подключение придётся вручную.",
                        $"Replace {target} with {Path.GetFileName(configPath)} WITHOUT ROLLBACK?\n\nExisting keys will be overwritten. Devices may lose internet access. You will need to restore the connection manually.");
                if (!Confirm(prompt)) return;
                if (!planToReplace.CanRollback) TunnelDiagnostics.Log("wizard.no-rollback-confirmed");
                Reset(Ui.T("Замена VPN и проверка подключения…","Replacing VPN and checking connectivity…"));
                var status=await owner.api.ReplaceTunnel(planToReplace,file!,history,confirmedWithoutRollback:!planToReplace.CanRollback);
                Finish(status);
                return;
            }
            var accepted=preview;
            if (accepted==null)
            {
                if (!rulesOnly) file=TunnelFile.Load(configPath ?? throw new InvalidDataException(Ui.T("Выберите файл .conf.", "Choose a .conf file.")));
                if (!rulesOnly && !creating)
                {
                    Reset(Ui.T("Проверяю подключения…","Checking connections…"));
                    var id=await owner.api.DetectTunnel();
                    TunnelDiagnostics.Log(id==null ? "wizard.create" : "wizard.replace");
                    if (id==null)
                    {
                        creating=true;
                        feedback.Text="";
                        Edit();
                        return;
                    }
                    var rollbackKey=rollbackPath==null ? null : TunnelFile.ReadRollbackKey(rollbackPath);
                    replacement=await owner.api.InspectReplacement(id,file!,rollbackKey,withoutRollback:needsRollbackKey && rollbackPath==null);
                    TunnelDiagnostics.Log("wizard.preview");
                    Reset(Ui.T("Замена существующего VPN","Replace existing VPN"));
                    Text($"{replacement.Label} ({id})  ←  {Path.GetFileName(configPath)}",18);
                    if (replacement.Disabled) Text(Ui.T("Это подключение выключено. После замены оно будет включено.", "This connection is disabled. Replacement will enable it."));
                    Text(Ui.T("Заменим параметры туннеля и ключи. Название, IP-маршруты, доменные группы и назначения устройств сохраняются.",
                        "Tunnel parameters and keys will change. The name, IP routes, domain groups and device assignments stay in place."));
                    ProfileNotes();
                    Text(Ui.T("Перед сохранением проверим связь с сервером и маршруты.",
                        "The handshake and routes will be checked before saving."));
                    Text(replacement.CanRollback
                        ? Ui.T("При сбое попробуем вернуть прежний профиль из памяти. История приложения восстанавливает только маршруты.",
                            "On failure we will try to restore the previous profile from memory. App history restores routes only.")
                        : Ui.T("Прежние ключи будут перезаписаны. Если новый VPN не подключится, восстановление возможно только вручную.",
                            "The old keys will be overwritten. If the new VPN fails, manual recovery will be required."));
                    ((TextBlock)footer.Children[0]).Text=(replacement.CanRollback ? "" : Ui.T("Без автоматического отката. ","No automatic rollback. "))+
                        Ui.T("Затронуты все политики и устройства, использующие этот VPN.", "All policies and devices using this VPN are affected.");
                    first=Add(Ui.T("Назад","Back"),Edit);
                    primary.Content=replacement.CanRollback ? Ui.T("Заменить VPN","Replace VPN") : Ui.T("Заменить без отката","Replace without rollback");
                    primary.Visibility=Visibility.Visible;
                    cancel.Content=Ui.T("Отмена","Cancel");
                    return;
                }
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
                ProfileNotes();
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
            rollbackPath=null;
            replacement=null;
            footer.Children[0].Visibility=Visibility.Collapsed;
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
