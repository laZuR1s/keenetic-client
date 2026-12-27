using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Microsoft.Win32;

namespace KeeneticClients;

internal static class Glass
{
    internal const int DefaultTransparency = 50;
    internal static string[] Palette => Ui.Palette;
    internal static int Index { get; private set; }
    internal static int Transparency { get; private set; }
    internal static Color Accent => Parse(Palette[Index]);
    internal static bool Enabled => WindowAppearance.Effects && Transparency > 0;

    internal static void Initialize()
    {
        Index = Ui.Read("Accent",0,Palette.Length-1);
        Transparency = Ui.Read("Transparency",DefaultTransparency,100);
        Ui.ChangeLanguage(Ui.English);
        Paint();
    }

    internal static void Set(int index,int transparency)
    {
        Index=index;
        Transparency=transparency;
        Paint();
    }

    private static Color Parse(string value) => (Color)ColorConverter.ConvertFromString(value);

    // Меняем только кисти. Текст, значки и график не наследуют прозрачность панели.
    internal static void Paint()
    {
        var resources = Application.Current.Resources;
        double amount = Enabled ? Transparency / 100d : 0;
        Color Fade(Color c,int minimum) => Color.FromArgb((byte)Math.Round(255-(255-minimum)*amount),c.R,c.G,c.B);
        Color Mix(Color a,Color b,double share) => Color.FromRgb(
            (byte)(a.R+(b.R-a.R)*share),(byte)(a.G+(b.G-a.G)*share),(byte)(a.B+(b.B-a.B)*share));
        void Put(string key,Brush brush)
        {
            brush.Freeze();
            resources[key]=brush;
        }
        void Surface(string key,string top,string bottom,int alpha,int start=255)
        {
            // При 0% под панелями виден градиент на непрозрачном графите.
            Color Layer(Color c,int minimum) => Color.FromArgb(
                (byte)Math.Round(start+(minimum-start)*amount),c.R,c.G,c.B);
            var light=Parse(top);
            var dark=Parse(bottom);
            Put(key,new LinearGradientBrush
            {
                StartPoint=new Point(0,0), EndPoint=new Point(0,1),
                GradientStops={
                    new GradientStop(Layer(light,Math.Min(255,alpha+22)),0),
                    new GradientStop(Layer(dark,alpha),.48),
                    new GradientStop(Layer(Mix(dark,light,.22),alpha),1)
                }
            });
        }
        Surface("Glass.Panel","#29292C","#111114",17,148);
        Surface("Glass.Dialog","#2D2D30","#161619",132);
        Surface("Glass.Field","#242428","#101013",118);
        Surface("Glass.Popup","#29292C","#141416",225);
        Surface("Glass.Button","#39393D","#222225",120);
        Surface("Glass.Hover","#45454A","#303034",155);
        Surface("Glass.Track","#353538","#242426",125);
        Put("Glass.Edge",new LinearGradientBrush(Parse("#62FFFFFF"),Parse("#29FFFFFF"),90));
        Put("Glass.Accent",new SolidColorBrush(Accent));
        Put("Glass.Line",new SolidColorBrush(Parse("#20FFFFFF")));
        Put("Glass.Selected",new LinearGradientBrush(Fade(Mix(Parse("#1C1C20"),Accent,.32),185),
            Fade(Mix(Parse("#161618"),Accent,.13),155),90));
        Put("Glass.Tint",new SolidColorBrush(Fade(Parse("#0D0D0F"),14)));
        Put("Glass.Shade",new SolidColorBrush(Fade(Parse("#08080B"),85)));
        Put("Glass.Glow",new RadialGradientBrush(Color.FromArgb(76,Accent.R,Accent.G,Accent.B),
            Color.FromArgb(0,Accent.R,Accent.G,Accent.B))
        {
            Center=new Point(.05,-.14),GradientOrigin=new Point(.05,-.14),RadiusX=.73,RadiusY=.86
        });
        var shadow = new DropShadowEffect { Color=Colors.Black, BlurRadius=3, ShadowDepth=0,
            Opacity=Math.Clamp((amount-.45)*1.8,0,.98) };
        shadow.Freeze();
        resources["Glass.Contrast"]=shadow;
    }

    internal static void Apply(Grid root, Border frame)
    {
        frame.SetResourceReference(UIElement.EffectProperty,"Glass.Contrast");
        var tint=new Border { IsHitTestVisible=false };
        var glow=new Border { IsHitTestVisible=false };
        tint.SetResourceReference(Border.BackgroundProperty,"Glass.Tint");
        glow.SetResourceReference(Border.BackgroundProperty,"Glass.Glow");
        root.Children.Insert(0,tint);
        root.Children.Insert(1,glow);
    }
}
