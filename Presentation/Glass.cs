using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace KeeneticClients;

internal static class Glass
{
    private const int ImmersiveDarkMode = 20, SystemBackdropType = 38, TransientWindow = 3;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    // Общий материал для панелей. Блик и ободок рисуются отдельно от содержимого.
    private static LinearGradientBrush Gradient(string top, string middle, string bottom) => new()
    {
        StartPoint = new Point(0,0), EndPoint = new Point(.08,1),
        GradientStops = {
            new GradientStop(Parse(top),0), new GradientStop(Parse(middle),.36),
            new GradientStop(Parse(bottom),1)
        }
    };

    private static Color Parse(string value) => (Color)ColorConverter.ConvertFromString(value);

    private static void Panel(Border panel, bool dense = false)
    {
        panel.BorderBrush = Gradient("#68FFFFFF","#16FFFFFF","#38E5E5E5");
        panel.Background = dense
            ? Gradient("#E539393B","#DE202022","#DF29292B")
            : Gradient("#91404042","#8219191B","#8C272729");
    }

    private static Border Light(double x, double y, Color color) => new()
    {
        IsHitTestVisible = false,
        Background = new RadialGradientBrush(color, Color.FromArgb(0,color.R,color.G,color.B))
        {
            Center = new Point(x,y), GradientOrigin = new Point(x,y), RadiusX = .72, RadiusY = .85
        }
    };

    internal static void Apply(Window window, Grid root, Caption caption)
    {
        Panel(caption.Bar);
        if (window is MainWindow main)
        {
            Panel(main.NavigationBar);
            Panel(main.SettingsPanel);
            Panel(main.Card,true);
            Panel(main.Surface,true);
            main.Layer.Background = main.Overlay.Background = new SolidColorBrush(Parse("#7706070D"));
            main.ClientsPage.BorderBrush = Gradient("#61FFDEC6","#25FFFFFF","#4BC7C7C7");
        }

        // Цветовые пятна остаются видимыми и на системах без поддержки Acrylic.
        var tint = new Border { Background = new SolidColorBrush(Parse("#14141C")), IsHitTestVisible = false };
        root.Children.Insert(0,tint);
        root.Children.Insert(1,Light(.07,-.09,Parse("#65C67848")));
        root.Children.Insert(2,Light(.94,.93,Parse("#48585858")));
        if (!OperatingSystem.IsWindowsVersionAtLeast(10,0,22621)) return;
        window.SourceInitialized += (_,_) =>
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            int dark = 1, acrylic = TransientWindow;
            if (DwmSetWindowAttribute(hwnd,ImmersiveDarkMode,ref dark,sizeof(int)) != 0 ||
                DwmSetWindowAttribute(hwnd,SystemBackdropType,ref acrylic,sizeof(int)) != 0) return;

            // Стекло расширяем от нижнего края, не захватывая системную полосу заголовка.
            var chrome = WindowChrome.GetWindowChrome(window);
            void Extend() => chrome.GlassFrameThickness = new Thickness(0,0,0,Math.Max(0,window.ActualHeight-caption.Height));
            window.SizeChanged += (_,_) => Extend();
            Extend();
            window.Background = Brushes.Transparent;
            tint.Background = new SolidColorBrush(Parse("#94101012"));
        };
    }
}
