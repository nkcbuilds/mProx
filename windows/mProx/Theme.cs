using System.Drawing.Drawing2D;

namespace MProx;

internal static class Theme
{
    internal static readonly Color Background = Color.FromArgb(3, 3, 3);
    internal static readonly Color Surface = Color.FromArgb(16, 16, 16);
    internal static readonly Color Raised = Color.FromArgb(30, 30, 30);
    internal static readonly Color Border = Color.FromArgb(43, 43, 43);
    internal static readonly Color Text = Color.FromArgb(239, 239, 239);
    internal static readonly Color Muted = Color.FromArgb(145, 145, 145);
    internal static readonly Color Blue = Color.FromArgb(128, 174, 255);
    internal static readonly Color Coral = Color.FromArgb(239, 146, 117);
    internal static readonly Color Green = Color.FromArgb(130, 211, 166);
    internal static GraphicsPath Round(RectangleF bounds, float radius = 12)
    {
        var p = new GraphicsPath(); var d = radius * 2;
        p.AddArc(bounds.X, bounds.Y, d, d, 180, 90); p.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        p.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90); p.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90); p.CloseFigure(); return p;
    }
    internal static void TextAt(Graphics g, string text, Font font, Color color, Rectangle bounds, TextFormatFlags extra = 0) =>
        TextRenderer.DrawText(g, text, font, bounds, color, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | extra);
    internal static Font Font(float size = 10, bool bold = false) => new("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular);
}

internal sealed class ActionButton : Button
{
    internal bool Selected;
    internal bool Navigation;
    internal string Glyph = "";
    bool hover;
    internal ActionButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0;
        BackColor = Theme.Surface; ForeColor = Theme.Text; Cursor = Cursors.Hand;
        Font = Theme.Font(); Height = 40; Margin = new Padding(0, 0, 8, 0); Padding = new Padding(14, 0, 14, 0);
    }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Background);
        var color = Selected ? Theme.Raised : hover && Enabled ? Color.FromArgb(40, 40, 40) : BackColor;
        using var shape = Theme.Round(new RectangleF(0, 0, Width - 1, Height - 1), 9);
        using var fill = new SolidBrush(color); g.FillPath(fill, shape);
        var textColor = Enabled ? ForeColor : Theme.Muted;
        var left = Navigation ? 42 : 0;
        if (Glyph.Length > 0)
        {
            using var icons = new Font("Segoe MDL2 Assets", 13);
            Theme.TextAt(g, Glyph, icons, Selected ? Theme.Text : Theme.Muted, new Rectangle(13, 0, 24, Height), TextFormatFlags.VerticalCenter);
        }
        Theme.TextAt(g, Text, Font, textColor, new Rectangle(left, 0, Width - left - (Navigation ? 10 : 0), Height),
            TextFormatFlags.VerticalCenter | (Navigation ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter));
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -4, -4), textColor, color);
    }
}

internal sealed class PixelLogo : Control
{
    static readonly Lazy<Image> Art = new(() =>
    {
        using var stream = typeof(PixelLogo).Assembly.GetManifestResourceStream("mprox.png")
            ?? throw new InvalidOperationException("Missing resource mprox.png");
        return Image.FromStream(stream);
    });
    internal PixelLogo() { SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true); BackColor = Color.Transparent; }
    protected override void OnPaint(PaintEventArgs e)
    {
        // Pixel art stays crisp only with nearest-neighbor scaling.
        e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
        var side = Math.Min(Width, Height);
        e.Graphics.DrawImage(Art.Value, new Rectangle((Width - side) / 2, (Height - side) / 2, side, side));
    }
}

internal sealed class SurfacePanel : Panel
{
    internal SurfacePanel() { DoubleBuffered = true; BackColor = Theme.Surface; Padding = new Padding(24); }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Background); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var p = Theme.Round(new RectangleF(0, 0, Width - 1, Height - 1)); using var brush = new SolidBrush(BackColor); e.Graphics.FillPath(brush, p);
    }
}
