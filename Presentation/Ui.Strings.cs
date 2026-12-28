using System.Windows;

namespace KeeneticClients;

internal static partial class Ui
{
    // Записанные значения истории остаются совместимыми с предыдущими сборками.
    internal static string History(string value) => value switch
    {
        "Результат не подтверждён" when English => "Result unconfirmed",
        "Применено" when English => "Applied",
        "Привязки восстановлены" when English => "Assignments restored",
        "Маршруты восстановлены" when English => "Routes restored",
        "Подготовка прервана" when English => "Preparation interrupted",
        _ => value
    };

    internal static string RouteLabel(string name,string version) =>
        !English ? name : (name,version) switch
        {
            ("Весь трафик IPv4","1") => "All IPv4 traffic",
            ("keenetic-client · основные сервисы","2026.12") => "keenetic-client · core services",
            _ => name
        };

    internal static void ChangeLanguage(bool english)
    {
        SetCulture(english);
        var resources=Application.Current.Resources;
        resources["Text.Refresh"]=T("Обновить","Refresh");
        resources["Text.PrimaryDevice"]=T("Основное устройство","Primary device");
        resources["Text.SearchByNameIPOrMAC"]=T("Поиск по имени, IP или MAC","Search by name, IP or MAC");
        resources["Text.Select"]=T("Выбрать","Select");
        resources["Text.NoDevicesFound"]=T("Устройства не найдены","No devices found");
        resources["Text.Minimize"]=T("Свернуть","Minimize");
        resources["Text.MaximizeOrRestore"]=T("Развернуть или восстановить","Maximize or restore");
        resources["Text.Close"]=T("Закрыть","Close");
        resources["Text.SignInToKeenetic"]=T("Вход в Keenetic","Sign in to Keenetic");
        resources["Text.RouterAddress"]=T("Адрес роутера","Router address");
        resources["Text.Username"]=T("Логин","Username");
        resources["Text.Password"]=T("Пароль","Password");
        resources["Text.SavedSignIn"]=T("Вход сохранится в вашем профиле Windows.","Your sign-in is saved in your Windows profile.");
        resources["Text.SignIn"]=T("Войти","Sign in");
        resources["Text.keeneticClientUpdates"]=T("Обновления keenetic-client","keenetic-client updates");
        resources["Text.Later"]=T("Позже","Later");
        resources["Text.Update"]=T("Обновить","Update");
        resources["Text.Clients"]=T("Клиенты","Clients");
        resources["Text.MyProfile"]=T("Мой профиль","My profile");
        resources["Text.Settings"]=T("Настройки","Settings");
        resources["Text.SignOut"]=T("Выйти","Sign out");
        resources["Text.Device"]=T("Устройство","Device");
        resources["Text.AccessPolicy"]=T("Политика доступа","Access policy");
        resources["Text.Offline"]=T("Не в сети","Offline");
        resources["Text.Online"]=T("В сети","Online");
        resources["Text.ChangePrimaryDevice"]=T("Сменить основной клиент…","Change primary device…");
        resources["Text.3Minutes"]=T("3 минуты","3 minutes");
        resources["Text.1Hour"]=T("1 час","1 hour");
        resources["Text.3Hours"]=T("3 часа","3 hours");
        resources["Text.24Hours"]=T("24 часа","24 hours");
        resources["Text.Traffic"]=T("Трафик","Traffic");
        resources["Text.Received"]=T("↓ Получено","↓ Received");
        resources["Text.Sent"]=T("↑ Отправлено","↑ Sent");
        resources["Text.Total"]=T("Всего","Total");
        resources["Text.TotalDeviceTraffic"]=T("Общий трафик устройства","Total device traffic");
        resources["Text.Now"]=T("Сейчас","Now");
        resources["Text.StartWhenISignInToWindows"]=T("Запускать при входе в Windows","Start when I sign in to Windows");
        resources["Text.StartMinimized"]=T("Запускать свёрнутым","Start minimized");
        resources["Text.MinimizeToTrayOnClose"]=T("Сворачивать в трей при закрытии","Minimize to tray on close");
        resources["Text.AppearanceAndLanguage"]=T("Внешний вид и язык","Appearance and language");
        resources["Text.AppLanguage"]=T("Язык приложения","App language");
        resources["Text.Transparency"]=T("Прозрачность","Transparency");
        resources["Text.BackdropBlur"]=T("Размытие фона","Background blur");
        resources["Text.AccentColor"]=T("Акцентный цвет","Accent color");
        resources["Text.ResetAppearance"]=T("Сбросить оформление","Reset appearance");
        resources["Text.CheckForUpdates"]=T("Проверить обновления","Check for updates");
        resources["Text.About"]=T("О приложении  ›","About  ›");
        resources["Text.TunnelAndRoutes"]=T("Туннель и маршруты","Tunnel and routes");
        resources["Text.ImportConfiguration"]=T("Загрузить конфигурацию","Import configuration");
        resources["Text.UpdateRoutes"]=T("Обновить маршруты","Update routes");
        resources["Text.History"]=T("История","History");
        resources["Text.ComingSoon"]=T("›  В будущих версиях","›  Coming soon");
        resources["Text.DeviceManagement"]=T("Управление устройствами","Device management");
        resources["Text.BulkPolicyChanges"]=T("Групповая смена политики","Bulk policy changes");
        resources["Text.PolicyEditor"]=T("Редактор политик","Policy editor");
        resources["Text.RouterStatus"]=T("Состояние роутера","Router status");
        resources["Text.PresenceHistory"]=T("История присутствия","Presence history");
        resources["Text.SystemLog"]=T("Системный журнал","System log");
        resources["Text.ConnectionAndRouteCheck"]=T("Проверка связи и маршрута","Connection and route check");
        resources["Text.BackSettings"]=T("‹  Настройки","‹  Settings");
        resources["Text.AppDescription"]=T("Список устройств домашней сети и управление политиками доступа Keenetic.","View home network devices and manage Keenetic access policies.");
        resources["Text.Contact"]=T("Контакты","Contact");
        resources["Text.AlexanderLaZuR1sOnGitHub"]=T("Александр · @laZuR1s на GitHub","Alexander · @laZuR1s on GitHub");
        resources["Text.ReportAnIssue"]=T("Сообщить о проблеме","Report an issue");
        resources["Text.SourceCode"]=T("Исходный код","Source code");
        resources["Text.SetAsPrimary"]=T("Сделать основным","Set as primary");
        resources["Text.Apply"]=T("Применить","Apply");
    }
}
