using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace KeeneticClients;

public partial class MainWindow
{
    private bool updatingAppearance;

    private void InitializeAppearance()
    {
        updatingAppearance=true;
        LanguageChoice.SelectedIndex=Ui.English ? 1 : 0;
        GlassSlider.Value=Glass.Transparency;
        // При открытом диалоге IsEnabled наследуется от страницы и не отражает настройки Windows.
        bool supported=WindowAppearance.Effects;
        GlassSlider.IsEnabled=supported;
        BlurSlider.Value=Glass.Blur;
        BlurSlider.IsEnabled=supported && Backdrop.Supported;
        BlurValue.Text=supported && Backdrop.Supported ? $"{Glass.Blur}%" : "0%";
        GlassValue.Text=supported ? $"{Glass.Transparency}%" : "0%";
        GlassReason.Text=supported ? "" : SystemParameters.HighContrast
            ? Ui.T("Высокая контрастность Windows отключает прозрачность.", "Windows high contrast disables transparency.")
            : Ui.T("Включите эффекты прозрачности в настройках Windows.", "Enable transparency effects in Windows settings.");
        Swatches.Children.Clear();
        if (supported && !Backdrop.Supported)
            GlassReason.Text=Ui.T("Системное размытие недоступно. Требуется Windows 11 с поддержкой композиции.", "Background blur requires Windows 11 with composition support.");
        string[] names=[Ui.T("Оранжевый", "Orange"),Ui.T("Голубой", "Blue"),Ui.T("Бирюзовый", "Teal"),Ui.T("Зелёный", "Green"),Ui.T("Фиолетовый", "Purple"),Ui.T("Розовый", "Pink")];
        for(int i=0;i<names.Length;i++)
        {
            int index=i;
            var row=new StackPanel {Orientation=Orientation.Horizontal};
            row.Children.Add(new Ellipse {Width=13,Height=13,Margin=new Thickness(0,0,7,0),
                Fill=new SolidColorBrush((Color)ColorConverter.ConvertFromString(Glass.Palette[i]))});
            row.Children.Add(new TextBlock {Text=names[i]});
            row.Children.Add(new TextBlock {Text="✓",Margin=new Thickness(6,0,0,0),Visibility=i==Glass.Index ? Visibility.Visible : Visibility.Hidden});
            var button=new Button {Content=row,Margin=new Thickness(0,0,6,6),Padding=new Thickness(4,6,4,6)};
            System.Windows.Automation.AutomationProperties.SetName(button,names[i]);
            if (i==Glass.Index) button.SetResourceReference(StyleProperty,"ChooseButton");
            button.Click+=(_,_)=>{
                ChangeAppearance(index,Glass.Transparency);
                ((Button)Swatches.Children[index]).Focus();
            };
            Swatches.Children.Add(button);
        }
        updatingAppearance=false;
    }

    private void ChangeAppearance(int index,int transparency,int? blur=null)
    {
        Glass.Set(index,transparency,blur);
        SaveAppearance();
        InitializeAppearance();
    }

    private void SaveAppearance()
    {
        SettingsMessage.Text=Ui.Save(Glass.Index,Glass.Transparency,Glass.Blur) ? "" : Ui.T("Не удалось сохранить оформление в профиле Windows.", "Unable to save appearance to your Windows profile.");
    }

    private void ResetAppearance(object sender,RoutedEventArgs e) => ChangeAppearance(0,Glass.DefaultTransparency,Glass.DefaultBlur);

    private void AdjustBlur(object sender,RoutedPropertyChangedEventArgs<double> e)
    {
        if (updatingAppearance || !IsLoaded) return;
        Glass.Set(Glass.Index,Glass.Transparency,(int)e.NewValue);
        BlurValue.Text=$"{Glass.Blur}%";
        SaveAppearance();
    }

    private void AdjustGlass(object sender,RoutedPropertyChangedEventArgs<double> e)
    {
        if (updatingAppearance || !IsLoaded) return;
        Glass.Set(Glass.Index,(int)e.NewValue);
        GlassValue.Text=$"{Glass.Transparency}%";
        SaveAppearance();
    }

    private void LanguageChanged(object sender,SelectionChangedEventArgs e)
    {
        if (updatingAppearance || !IsLoaded || LanguageChoice.SelectedIndex<0) return;
        Ui.ChangeLanguage(LanguageChoice.SelectedIndex==1);
        InitializeAppearance();
        SaveAppearance();
        // Только встроенная политика имеет пустой ID. Имена из роутера не переводим.
        policies=policies.Select(p=>p.Id=="" ? p with {Name=Ui.T("По умолчанию", "Default")} : p).ToList();
        devices=devices.Select(d=>d.PolicyId=="" ? d with {PolicyName=Ui.T("По умолчанию", "Default")} : d).ToList();
        Rows.ItemsSource=devices;
        CountLabel.Text=stateFresh ? (Ui.English ? $"Online: {devices.Count(d => d.Active)}   ·   Total: {devices.Count}" : $"В сети: {devices.Count(d => d.Active)}   ·   Всего: {devices.Count}") : "";
        Empty.Text=devices.Count>0 ? "" : needsLogin ? Ui.T("Войдите в Keenetic, чтобы увидеть устройства.", "Sign in to Keenetic to see your devices.") :
            stateFresh ? Ui.T("Роутер вернул пустой список клиентов.", "The router returned an empty client list.") : Ui.T("Не удалось получить клиентов.", "Could not load clients.");
        Status.Text=busy ? Ui.T("Обновляю данные…", "Refreshing…") : "";
        Action.Content=needsLogin ? Ui.T("Войти в Keenetic", "Sign in to Keenetic") : Ui.T("Обновить", "Refresh");
        FutureToggle.Content=(FutureActions.IsVisible ? "⌄" : "›")+Ui.T("  В будущих версиях", "  Coming soon");
        UpdateMessage.Text="";
        if (UpdateWindow.Available is { } latest) ShowUpdate(latest);
        UpdateProfile();
        Dispatcher.InvokeAsync(()=>ResizeFutureActions(FutureActions.ActualWidth));
    }
}
