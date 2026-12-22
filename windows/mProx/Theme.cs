using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace MProx;

internal static class Theme
{
    internal static readonly Color Background = Color.FromArgb(0, 0, 0);
    internal static readonly Color Surface = Color.FromArgb(13, 13, 13);
    internal static readonly Color Raised = Color.FromArgb(31, 31, 31);
    internal static readonly Color Hover = Color.FromArgb(24, 24, 24);
    internal static readonly Color Border = Color.FromArgb(30, 30, 30);
    internal static readonly Color Grid = Color.FromArgb(27, 27, 27);
    internal static readonly Color Text = Color.FromArgb(237, 237, 237);
    internal static readonly Color Muted = Color.FromArgb(139, 139, 139);
    internal static readonly Color Faint = Color.FromArgb(96, 96, 96);
    internal static readonly Color Codex = Color.FromArgb(77, 148, 255);
    internal static readonly Color Claude = Color.FromArgb(244, 140, 56);
    internal static readonly Color OtherProvider = Color.FromArgb(150, 150, 150);
    internal static readonly Color Green = Color.FromArgb(130, 211, 166);

    static readonly HashSet<string> Installed = new InstalledFontCollection().Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
    static string Pick(params string[] names) => names.FirstOrDefault(Installed.Contains) ?? "Segoe UI";
    // Windows 11 ships Segoe UI Variable; Windows 10 falls back to Segoe UI.
    static readonly string TextFamily = Pick("Segoe UI Variable Text", "Segoe UI");
    static readonly string TextSemibold = Pick("Segoe UI Variable Text Semibold", "Segoe UI Semibold");
    static readonly string DisplaySemibold = Pick("Segoe UI Variable Display Semib", "Segoe UI Variable Display Semibold", "Segoe UI Semibold");
    static readonly string IconFamily = Pick("Segoe Fluent Icons", "Segoe MDL2 Assets");

    internal static Font Font(float size = 10, bool bold = false) => new(bold ? TextSemibold : TextFamily, size, FontStyle.Regular);
    internal static Font Display(float size) => new(DisplaySemibold, size, FontStyle.Regular);
    internal static Font Icons(float size = 11) => new(IconFamily, size, FontStyle.Regular);

    internal static Color ProviderColor(string provider) => provider switch { "codex" => Codex, "claude" => Claude, _ => OtherProvider };
    internal static Color Shade(Color color, double amount)
    {
        var target = amount >= 0 ? 255 : 0; var blend = Math.Clamp(Math.Abs(amount), 0, 1);
        int Mix(int component) => (int)Math.Round(component + (target - component) * blend);
        return Color.FromArgb(color.A, Mix(color.R), Mix(color.G), Mix(color.B));
    }

    internal static GraphicsPath Round(RectangleF bounds, float radius = 12)
    {
        var p = new GraphicsPath(); var d = radius * 2;
        p.AddArc(bounds.X, bounds.Y, d, d, 180, 90); p.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        p.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90); p.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90); p.CloseFigure(); return p;
    }
    internal static void TextAt(Graphics g, string text, Font font, Color color, Rectangle bounds, TextFormatFlags extra = 0) =>
        TextRenderer.DrawText(g, text, font, bounds, color, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | extra);
    internal static int Measure(string text, Font font) => TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPadding).Width;

    static readonly Dictionary<string, Bitmap> providerIcons = [];
    // Neutral, original provider marks: a tinted tile with a letter, never a vendor logo.
    internal static Bitmap ProviderIcon(string provider, int size = 18)
    {
        var key = provider + size;
        if (providerIcons.TryGetValue(key, out var cached)) return cached;
        var (a, b, letter) = provider switch
        {
            "codex" => (Shade(Codex, .12), Shade(Codex, -.25), ">"),
            "claude" => (Shade(Claude, .12), Shade(Claude, -.22), "C"),
            _ => (Color.FromArgb(120, 120, 120), Color.FromArgb(80, 80, 80), provider.Length > 0 ? provider[..1].ToUpperInvariant() : "?"),
        };
        var bitmap = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var shape = Round(new RectangleF(0, 0, size - 1, size - 1), size / 4.5f);
            using var fill = new LinearGradientBrush(new Rectangle(0, 0, size, size), a, b, 45); g.FillPath(fill, shape);
            using var font = new Font(TextSemibold, size * .42f, FontStyle.Regular, GraphicsUnit.Pixel);
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(letter, font, Brushes.White, new RectangleF(0, 0, size, size + 1), format);
        }
        providerIcons[key] = bitmap; return bitmap;
    }
}

internal sealed class ActionButton : Button
{
    internal bool Selected;
    internal bool Navigation;
    internal bool Dropdown;
    internal bool Flat;
    internal string Glyph = "";
    internal string Badge = "";
    internal Image? Picture;
    internal ContextMenuStrip? Menu;
    bool hover;
    static readonly Font Chevron = Theme.Icons(8), NavIcons = Theme.Icons(13), ButtonIcons = Theme.Icons(11);
    internal ActionButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0;
        BackColor = Theme.Surface; ForeColor = Theme.Text; Cursor = Cursors.Hand;
        Font = Theme.Font(); Height = 36; Margin = new Padding(0, 0, 8, 0); Padding = new Padding(12, 0, 12, 0);
    }
    // Width that fits glyph, picture, label, badge and chevron.
    internal int Preferred
    {
        get
        {
            var w = Theme.Measure(Text, Font) + 28;
            if (Glyph.Length > 0) w += 24;
            if (Picture != null) w += Picture.Width + 9;
            if (Badge.Length > 0) w += Theme.Measure(Badge, Font) + 10;
            if (Dropdown) w += 22;
            return w;
        }
    }
    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        Menu?.Show(this, new Point(0, Height + 4));
    }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Background);
        var color = Selected ? Theme.Raised : hover && Enabled ? (Flat ? Theme.Hover : ControlPaint.Light(BackColor, .08f)) : Flat ? Parent?.BackColor ?? BackColor : BackColor;
        using (var shape = Theme.Round(new RectangleF(0, 0, Width - 1, Height - 1), 8)) using (var fill = new SolidBrush(color)) g.FillPath(fill, shape);
        var textColor = Enabled ? ForeColor : Theme.Faint;
        var icons = Navigation ? NavIcons : ButtonIcons;
        var textWidth = Theme.Measure(Text, Font);
        var content = textWidth + (Glyph.Length > 0 ? 24 : 0) + (Picture != null ? Picture.Width + 9 : 0) +
            (Badge.Length > 0 ? Theme.Measure(Badge, Font) + 10 : 0) + (Dropdown ? 22 : 0);
        var x = Navigation ? 13 : Math.Max(8, (Width - content) / 2);
        if (Glyph.Length > 0)
        {
            Theme.TextAt(g, Glyph, icons, Navigation ? (Selected ? Theme.Text : Theme.Muted) : textColor, new Rectangle(x, 0, 22, Height), TextFormatFlags.VerticalCenter);
            x += Navigation ? 34 : 24;
        }
        if (Picture != null) { g.DrawImage(Picture, x, (Height - Picture.Height) / 2); x += Picture.Width + 9; }
        Theme.TextAt(g, Text, Font, textColor, new Rectangle(x, 0, Math.Max(1, Width - x - 6), Height), TextFormatFlags.VerticalCenter);
        x += textWidth + 10;
        if (Badge.Length > 0) { Theme.TextAt(g, Badge, Font, Theme.Faint, new Rectangle(x, 0, Math.Max(1, Width - x), Height), TextFormatFlags.VerticalCenter); x += Theme.Measure(Badge, Font) + 10; }
        if (Dropdown) Theme.TextAt(g, "", Chevron, Theme.Muted, new Rectangle(x, 0, 16, Height), TextFormatFlags.VerticalCenter);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -3, -3), textColor, color);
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
    internal bool Outline = true;
    internal SurfacePanel() { DoubleBuffered = true; BackColor = Theme.Surface; Padding = new Padding(24); }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Background); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var p = Theme.Round(new RectangleF(0, 0, Width - 1, Height - 1), 14); using var brush = new SolidBrush(BackColor); e.Graphics.FillPath(brush, p);
        if (Outline) { using var pen = new Pen(Theme.Border); e.Graphics.DrawPath(pen, p); }
    }
}

// A rounded container used for segmented controls.
internal sealed class SegmentPanel : FlowLayoutPanel
{
    internal SegmentPanel()
    {
        DoubleBuffered = true; AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink; WrapContents = false;
        BackColor = Color.FromArgb(17, 17, 17); Padding = new Padding(3); Margin = new Padding(0, 0, 12, 0);
    }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Background); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var p = Theme.Round(new RectangleF(0, 0, Width - 1, Height - 1), 10); using var brush = new SolidBrush(BackColor); e.Graphics.FillPath(brush, p);
    }
}

internal sealed class DarkMenuRenderer() : ToolStripProfessionalRenderer(new DarkColors())
{
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { e.TextColor = e.Item.Selected ? Theme.Text : Color.FromArgb(205, 205, 205); base.OnRenderItemText(e); }
    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        using var font = Theme.Icons(9);
        Theme.TextAt(e.Graphics, "", font, Theme.Text, new Rectangle(e.ImageRectangle.X, e.Item.ContentRectangle.Y, 20, e.Item.ContentRectangle.Height), TextFormatFlags.VerticalCenter);
    }
    sealed class DarkColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Color.FromArgb(22, 22, 22);
        public override Color MenuBorder => Color.FromArgb(44, 44, 44);
        public override Color MenuItemBorder => Color.FromArgb(38, 38, 38);
        public override Color MenuItemSelected => Color.FromArgb(38, 38, 38);
        public override Color ImageMarginGradientBegin => Color.FromArgb(22, 22, 22);
        public override Color ImageMarginGradientMiddle => Color.FromArgb(22, 22, 22);
        public override Color ImageMarginGradientEnd => Color.FromArgb(22, 22, 22);
        public override Color CheckBackground => Color.FromArgb(22, 22, 22);
        public override Color CheckSelectedBackground => Color.FromArgb(38, 38, 38);
        public override Color CheckPressedBackground => Color.FromArgb(38, 38, 38);
    }
}
