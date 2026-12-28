using Microsoft.Win32;
using System.Globalization;

namespace KeeneticClients;

// Общие настройки клиента и установщика. Отдельный раздел не затрагивает вход и автозапуск.
internal static partial class Ui
{
    private const string Preferences = @"Software\keenetic-client\Appearance";
    internal static bool English { get; private set; } = Read("English",0,1)==1;
    internal static CultureInfo Culture => CultureInfo.GetCultureInfo(English ? "en-US" : "ru-RU");
    internal static readonly string[] Palette = ["#FFB365","#73BDFF","#56DED0","#91DE87","#C0A2FF","#FF95BE"];

    internal static string T(string russian,string english) => English ? english : russian;

    internal static int Read(string name,int fallback,int maximum)
    {
        try
        {
            using var key=Registry.CurrentUser.OpenSubKey(Preferences);
            return key?.GetValue(name) is int n && n>=0 && n<=maximum ? n : fallback;
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { return fallback; }
    }

    internal static bool Save(int index,int transparency,int blur)
    {
        try
        {
            using var key=Registry.CurrentUser.CreateSubKey(Preferences);
            key.SetValue("English",English ? 1 : 0);
            key.SetValue("Accent",index);
            key.SetValue("Transparency",transparency);
            key.SetValue("BackdropBlur",blur);
            return true;
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { return false; }
    }

    internal static void SetCulture(bool english)
    {
        English=english;
        var culture=Culture;
        CultureInfo.DefaultThreadCurrentCulture=CultureInfo.CurrentCulture=culture;
        CultureInfo.DefaultThreadCurrentUICulture=CultureInfo.CurrentUICulture=culture;
    }
}
