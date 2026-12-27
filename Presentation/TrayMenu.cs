using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace KeeneticClients;

internal sealed class TrayMenu : ContextMenuStrip
{
    private static readonly Color Panel = Color.FromArgb(24, 24, 26);
    private static Color Accent => Color.FromArgb(Glass.Accent.R,Glass.Accent.G,Glass.Accent.B);

    internal TrayMenu()
    {
        ShowImageMargin = false;
        ShowCheckMargin = true;
        BackColor = Panel;
        ForeColor = Color.WhiteSmoke;
        Renderer = new MenuRenderer();
        Padding = new Padding(3, 6, 3, 6);
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (Width < 20 || Height < 20) return;
        using var path = new GraphicsPath();
        int diameter = Math.Min(Math.Min(Width, Height), 16 * DeviceDpi / 96);
        path.AddArc(0, 0, diameter, diameter, 180, 90);
        path.AddArc(Width - diameter, 0, diameter, diameter, 270, 90);
        path.AddArc(Width - diameter, Height - diameter, diameter, diameter, 0, 90);
        path.AddArc(0, Height - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        Region = new Region(path);
    }

    private sealed class MenuRenderer : ToolStripProfessionalRenderer
    {
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using var pen = new Pen(Color.FromArgb(80,80,85));
            e.Graphics.DrawRectangle(pen,0,0,e.ToolStrip.Width-1,e.ToolStrip.Height-1);
        }
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            var bounds = e.ToolStrip.ClientRectangle;
            if (bounds.Width<=0 || bounds.Height<=0) return;
            using var fill = new LinearGradientBrush(bounds,Color.FromArgb(38,38,41),Panel,90f);
            e.Graphics.FillRectangle(fill,bounds);
        }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (e.Item.Selected && e.Item.Enabled)
            {
                using var fill = new SolidBrush(Color.FromArgb(e.Item.Pressed ? 95 : 54,Accent));
                e.Graphics.FillRectangle(fill, new Rectangle(Point.Empty, e.Item.Size));
            }
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            var color = e.Item is ToolStripMenuItem { Checked: true } ? Accent :
                e.Item.Enabled ? Color.WhiteSmoke : Color.FromArgb(184, 183, 194);
            TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, color, e.TextFormat);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var center = e.ImageRectangle;
            using var pen = new Pen(Accent, 2);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var x = center.Left + center.Width / 2;
            var y = center.Top + center.Height / 2;
            e.Graphics.DrawLines(pen, new Point[] { new(x - 5, y), new(x - 1, y + 4), new(x + 6, y - 4) });
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(Color.FromArgb(69, 68, 78));
            e.Graphics.DrawLine(pen, 8, e.Item.Height / 2, e.Item.Width - 8, e.Item.Height / 2);
        }
    }
}
